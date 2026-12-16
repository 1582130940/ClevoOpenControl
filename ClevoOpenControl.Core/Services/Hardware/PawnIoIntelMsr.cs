// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Read-only CPU thermal and RAPL package power telemetry through the signed PawnIO IntelMSR module.
/// Uses MSR_IA32_PACKAGE_THERM_STATUS (0x1B1), MSR_IA32_THERM_STATUS (0x19C), MSR_IA32_TEMPERATURE_TARGET (0x1A2),
/// MSR_RAPL_POWER_UNIT (0x606) and MSR_PKG_ENERGY_STATUS (0x611).
/// </summary>
public sealed class PawnIoIntelMsr : IDisposable
{
    private const uint MsrThermStatus = 0x19C;
    private const uint MsrTempTarget = 0x1A2;
    private const uint MsrPackageThermStatus = 0x1B1;
    private const uint MsrRapPowerUnit = 0x606;
    private const uint MsrPkgPowerLimit = 0x610;
    private const uint MsrPkgEnergyStatus = 0x611;

    private readonly object _gate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private PawnIoDevice? _device;
    private bool _initAttempted;
    private double _energyUnit;
    private bool _hasEnergyUnit;
    private bool _hasEnergySample;
    private double _lastEnergyJ;
    private double _lastEnergySeconds;

    public bool TryInitialize()
    {
        lock (_gate)
        {
            if (_initAttempted) return _device is not null;
            _initAttempted = true;
            if (AppEnvironment.IsSafeMode) return false;
            var device = PawnIoDevice.TryLoadModule("IntelMSR.bin", out var error);
            if (device is null)
            {
                AppEnvironment.Log("CPU MSR telemetry: " + error);
                return false;
            }
            _device = device;
            AppEnvironment.Log("CPU MSR telemetry: loaded IntelMSR.bin through PawnIO");
            return true;
        }
    }

    private bool TryReadMsrLocked(uint index, out ulong value)
    {
        value = 0;
        if (_device is null) return false;
        try
        {
            if (!_device.TryExecute("ioctl_read_msr", [(ulong)index], 1, out var result)) return false;
            value = result[0];
            return value != ulong.MaxValue;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"CPU MSR 0x{index:X} read failed", ex);
            return false;
        }
    }

    /// <summary>Reads CPU package temperature from Intel thermal MSRs.</summary>
    public bool TryReadCpuTemperature(out double temperatureC)
    {
        temperatureC = 0;
        if (AppEnvironment.IsSafeMode) return false;
        lock (_gate)
        {
            if (_device is null && !TryInitialize()) return false;
            if (_device is null) return false;

            int target = 100;
            if (TryReadMsrLocked(MsrTempTarget, out var targetMsr))
            {
                int t = (int)((targetMsr >> 16) & 0xFF);
                if (t is >= 60 and <= 125) target = t;
            }

            bool valid = false;
            int readout = 0;
            if (TryReadMsrLocked(MsrPackageThermStatus, out var pkg) && (pkg & (1UL << 31)) != 0)
            {
                readout = (int)((pkg >> 16) & 0xFF);
                valid = readout > 0;
            }
            if (!valid && TryReadMsrLocked(MsrThermStatus, out var therm) && (therm & (1UL << 31)) != 0)
            {
                readout = (int)((therm >> 16) & 0xFF);
                valid = readout > 0;
            }
            if (!valid) return false;
            double temp = target - readout;
            if (temp is < 5 or > 115) return false;
            temperatureC = temp;
            return true;
        }
    }

    private bool TryReadEnergyLocked(out double joules, out double unit)
    {
        joules = 0;
        unit = _energyUnit;
        if (!_hasEnergyUnit)
        {
            if (!TryReadMsrLocked(MsrRapPowerUnit, out var unitMsr)) return false;
            int exp = (int)((unitMsr >> 8) & 0x1F);
            if (exp > 24) return false;
            _energyUnit = unit = Math.Pow(2, -exp);
            _hasEnergyUnit = true;
        }
        if (!TryReadMsrLocked(MsrPkgEnergyStatus, out var energy)) return false;
        uint counter = (uint)(energy & 0xFFFFFFFF);
        if (counter == 0 && !_hasEnergySample) return false;
        joules = counter * unit;
        return true;
    }

    /// <summary>
    /// Reads the live package RAPL PL1/PL2 MSRs (MSR 0x610). This reflects limits written by
    /// other tools such as ThrottleStop, not just the DCHU cached values.
    /// </summary>
    public bool TryReadRapPowerLimits(out double pl1W, out double pl2W)
    {
        pl1W = pl2W = 0;
        if (AppEnvironment.IsSafeMode) return false;
        lock (_gate)
        {
            if (_device is null && !TryInitialize()) return false;
            if (_device is null) return false;
            if (!TryReadMsrLocked(MsrRapPowerUnit, out var unitMsr)) return false;
            int powerExp = (int)(unitMsr & 0x0F);
            if (powerExp > 15) return false;
            double powerUnit = Math.Pow(2, -powerExp);
            if (!TryReadMsrLocked(MsrPkgPowerLimit, out var limitMsr)) return false;
            int pl1Raw = (int)(limitMsr & 0x7FFF);
            int pl2Raw = (int)((limitMsr >> 32) & 0x7FFF);
            if (pl1Raw <= 0 && pl2Raw <= 0) return false;
            double p1 = pl1Raw * powerUnit;
            double p2 = pl2Raw * powerUnit;
            if (p1 is < 1 or > 1000 || p2 is < 1 or > 1000) return false;
            pl1W = p1;
            pl2W = p2;
            return true;
        }
    }

    /// <summary>Checks whether the RAPL power unit and package energy counter are readable.</summary>
    public bool TryProbePackageEnergy()
    {
        if (AppEnvironment.IsSafeMode) return false;
        lock (_gate)
        {
            if (_device is null && !TryInitialize()) return false;
            if (_device is null) return false;
            return TryReadEnergyLocked(out _, out _);
        }
    }

    /// <summary>
    /// Computes average package power from the 32-bit RAPL energy counter since the previous call.
    /// The first call establishes the baseline and returns false.
    /// </summary>
    public bool TryReadPackagePower(out double watts)
    {
        watts = 0;
        if (AppEnvironment.IsSafeMode) return false;
        lock (_gate)
        {
            if (_device is null && !TryInitialize()) return false;
            if (_device is null) return false;
            if (!TryReadEnergyLocked(out var energy, out var unit)) return false;
            double now = _clock.Elapsed.TotalSeconds;
            bool ok = false;
            if (_hasEnergySample)
            {
                double dt = now - _lastEnergySeconds;
                double de = energy - _lastEnergyJ;
                if (de < 0) de += Math.Pow(2, 32) * unit; // 32-bit counter wrap
                if (dt >= 0.2 && de >= 0)
                {
                    double w = de / dt;
                    if (w is >= 0 and < 500) { watts = w; ok = true; }
                }
            }
            _hasEnergySample = true;
            _lastEnergyJ = energy;
            _lastEnergySeconds = now;
            return ok;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _device?.Dispose();
            _device = null;
        }
    }
}
