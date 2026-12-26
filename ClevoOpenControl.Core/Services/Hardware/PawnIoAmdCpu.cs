// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Read-only AMD Zen CPU telemetry through the signed PawnIO AMDFamily17 module. Only the
/// module's read-only MSR/SMN IOCTLs are called: no SMU mailbox commands, no MSR writes and no
/// PM-table transfer. Reads are bounded by the module allow-lists and validated for plausibility
/// before being exposed to the UI.
/// </summary>
public sealed class PawnIoAmdCpu : IDisposable
{
    private const uint MsrPwrUnit = 0xC0010299;
    private const uint MsrPkgEnergyStat = 0xC001029B;
    private const uint F17hM01hSvi = 0x0005A000;
    private const uint F17hM01hThmTconCurTmp = 0x00059800;
    private const uint TempOffsetFlag = 1u << 19;
    private static readonly object PciMutexGate = new();
    private static Mutex? _pciMutex;
    private static bool _pciMutexProbed;

    private readonly object _gate = new();
    private PawnIoDevice? _device;
    private bool _initialized;
    private bool _available;
    private bool _energyBaseline;
    private uint _lastEnergy;
    private long _lastEnergyTimestamp;
    private double _lastPowerWatts;

    public bool IsAvailable
    {
        get { lock (_gate) return _available; }
    }

    /// <summary>Initializes the module and probes which read-only sensors are usable.</summary>
    public bool TryInitialize(out bool temperature, out bool power, out bool voltage)
    {
        temperature = power = voltage = false;
        if (AppEnvironment.IsSafeMode) return false;
        lock (_gate)
        {
            if (!_initialized)
            {
                _initialized = true;
                if (CpuIdentity.SupportsAmdFamily17Module)
                {
                    var device = PawnIoDevice.TryLoadModule("AMDFamily17.bin", out _);
                    if (device is not null)
                    {
                        _device = device;
                        _available = true;
                    }
                }
            }
            if (!_available) return false;

            temperature = TryReadTemperatureLocked(out _);
            power = ReadPowerBaselineLocked();
            voltage = TryReadVoltageLocked(out _);
            return temperature || power || voltage;
        }
    }

    public bool TryReadCpuTemperature(out double temperatureC)
    {
        temperatureC = 0;
        if (AppEnvironment.IsSafeMode) { temperatureC = 54; return true; }
        lock (_gate)
        {
            if (!_available) return false;
            return TryReadTemperatureLocked(out temperatureC);
        }
    }

    public bool TryReadCpuPower(out double watts)
    {
        watts = 0;
        if (AppEnvironment.IsSafeMode) { watts = 42; return true; }
        lock (_gate)
        {
            if (!_available) return false;
            if (!TryReadMsrLocked(MsrPwrUnit, out ulong unitRaw) ||
                !TryReadMsrLocked(MsrPkgEnergyStat, out ulong energyRaw))
                return false;
            int esu = (int)((unitRaw >> 8) & 0x1F);
            if (esu > 24) return false;
            double unitJoules = Math.Pow(0.5, esu);
            uint energy = (uint)energyRaw;
            long now = Stopwatch.GetTimestamp();
            if (!_energyBaseline)
            {
                _lastEnergy = energy;
                _lastEnergyTimestamp = now;
                _energyBaseline = true;
                return false;
            }
            double seconds = (now - _lastEnergyTimestamp) / (double)Stopwatch.Frequency;
            if (seconds < 0.2)
            {
                if (_lastPowerWatts <= 0) return false;
                watts = _lastPowerWatts;
                return true;
            }
            uint delta = energy >= _lastEnergy
                ? energy - _lastEnergy
                : unchecked(0xFFFFFFFFu - _lastEnergy + energy + 1u);
            _lastEnergy = energy;
            _lastEnergyTimestamp = now;
            double value = unitJoules * delta / seconds;
            if (!double.IsFinite(value) || value < 0 || value > SensorPlausibility.MaxCpuPackagePowerW) return false;
            _lastPowerWatts = value;
            watts = value;
            return true;
        }
    }

    public bool TryReadCpuVoltage(out double volts)
    {
        volts = 0;
        if (AppEnvironment.IsSafeMode) { volts = 1.235; return true; }
        lock (_gate)
        {
            if (!_available) return false;
            return TryReadVoltageLocked(out volts);
        }
    }

    private bool ReadPowerBaselineLocked()
    {
        if (!TryReadMsrLocked(MsrPwrUnit, out ulong unitRaw) ||
            !TryReadMsrLocked(MsrPkgEnergyStat, out ulong energyRaw))
            return false;
        int esu = (int)((unitRaw >> 8) & 0x1F);
        if (esu > 24) return false;
        _lastEnergy = (uint)energyRaw;
        _lastEnergyTimestamp = Stopwatch.GetTimestamp();
        _energyBaseline = true;
        return true;
    }

    private bool TryReadTemperatureLocked(out double temperatureC)
    {
        temperatureC = 0;
        if (!TryReadSmnLocked(F17hM01hThmTconCurTmp, out uint raw)) return false;
        double value = ((raw >> 21) * 125) * 0.001;
        if ((raw & TempOffsetFlag) != 0) value -= 49.0;
        string name = CpuIdentity.Name;
        if (name.Contains("1600X", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("1700X", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("1800X", StringComparison.OrdinalIgnoreCase))
            value -= 20.0;
        else if (name.Contains("Threadripper 19", StringComparison.OrdinalIgnoreCase) ||
                 name.Contains("Threadripper 29", StringComparison.OrdinalIgnoreCase))
            value -= 27.0;
        else if (name.Contains("2700X", StringComparison.OrdinalIgnoreCase))
            value -= 10.0;
        if (!double.IsFinite(value) || value <= 5 || value >= 125) return false;
        temperatureC = value;
        return true;
    }

    private bool TryReadVoltageLocked(out double volts)
    {
        volts = 0;
        // LHM documents SVI2 readout as unavailable on Raphael/Granite Ridge (models 0x61/0x44).
        int model = CpuIdentity.Model;
        if (model is 0x61 or 0x44) return false;
        if (!TryReadSmnLocked(F17hM01hSvi + 0x8, out uint flags)) return false;
        if ((flags & 0x01) != 0) return false;
        uint planeOffset = model switch
        {
            0x31 => F17hM01hSvi + 0x14,
            0x71 or 0x21 => F17hM01hSvi + 0x10,
            _ => F17hM01hSvi + 0x0C,
        };
        if (!TryReadSmnLocked(planeOffset, out uint raw)) return false;
        uint code = (raw >> 16) & 0xFF;
        double value = 1.550 - 0.00625 * code;
        if (!double.IsFinite(value) || value < 0.5 || value > 1.8) return false;
        volts = value;
        return true;
    }

    private bool TryReadMsrLocked(uint msr, out ulong value)
    {
        value = 0;
        var device = _device;
        if (device is null) return false;
        try
        {
            if (!device.TryExecute("ioctl_read_msr", [msr], 1, out var output) || output.Length < 1)
                return false;
            value = output[0];
            return true;
        }
        catch { return false; }
    }

    private bool TryReadSmnLocked(uint offset, out uint value)
    {
        value = 0;
        var device = _device;
        if (device is null) return false;
        bool locked = false;
        var mutex = GetPciMutex();
        try
        {
            if (mutex is not null)
            {
                try { locked = mutex.WaitOne(2000); }
                catch (AbandonedMutexException) { locked = true; }
                if (!locked) return false;
            }
            if (!device.TryExecute("ioctl_read_smn", [offset], 1, out var output) || output.Length < 1)
                return false;
            value = (uint)output[0];
            return true;
        }
        catch { return false; }
        finally
        {
            if (locked) { try { mutex!.ReleaseMutex(); } catch { } }
        }
    }

    private static Mutex? GetPciMutex()
    {
        lock (PciMutexGate)
        {
            if (_pciMutexProbed) return _pciMutex;
            _pciMutexProbed = true;
            try
            {
                if (Mutex.TryOpenExisting(@"Global\Access_PCI", out var existing))
                    _pciMutex = existing;
                else
                    _pciMutex = new Mutex(false, @"Global\Access_PCI");
            }
            catch
            {
                try { _pciMutex = new Mutex(false, "Access_PCI"); } catch { _pciMutex = null; }
            }
            return _pciMutex;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _available = false;
            try { _device?.Dispose(); } catch { }
            _device = null;
        }
    }
}
