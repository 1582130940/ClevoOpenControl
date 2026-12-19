// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Threading;

namespace ClevoOpenControl.Services.Hardware;

public sealed class MemoryTemperatureReading
{
    public int SmbusAddress { get; init; }
    public double TemperatureC { get; init; }
}

/// <summary>
/// Read-only DDR5 SPD5118 temperature reader through PawnIO and the signed SmbusI801 module.
/// DDR5 DIMMs expose a JEDEC SPD5118 hub at SMBus addresses 0x50-0x57. The temperature
/// register (MR49:MR50, command 0x31) holds a signed 11-bit value in quarter-degree Celsius
/// steps. Only byte/word data reads are issued; no SMBus writes are performed.
/// </summary>
public sealed class PawnIoSmbusMemoryTemperature : IDisposable
{
    private const int SpdMinAddress = 0x50;
    private const int SpdMaxAddress = 0x57;
    private const int RegType = 0x00;
    private const int RegCapability = 0x05;
    private const int RegTempConfig = 0x1A;
    private const int RegTemperature = 0x31;
    private const ulong SmbusIdentityI801 = 0x31303869UL; // 'i801' little-endian
    private const ulong SmbusRead = 1;
    private const ulong SmbusByteData = 2;
    private const ulong SmbusWordData = 3;
    private const string SmbusMutexName = @"Global\Access_SMBUS.HTP.Method";

    private readonly object _gate = new();
    private PawnIoDevice? _device;
    private bool _initAttempted;

    public bool TryInitialize()
    {
        lock (_gate)
        {
            if (_initAttempted) return _device is not null;
            _initAttempted = true;
            if (AppEnvironment.IsSafeMode) return false;
            if (!CpuIdentity.IsIntel) return false;
            var device = PawnIoDevice.TryLoadModule("SmbusI801.bin", out var error);
            if (device is null)
            {
                AppEnvironment.Log("Memory temperature: " + error);
                return false;
            }
            if (!device.TryExecute("ioctl_identity", null, 3, out var identity) ||
                identity.Length == 0 || identity[0] != SmbusIdentityI801)
            {
                AppEnvironment.Log("Memory temperature: SmbusI801 identity check failed");
                device.Dispose();
                return false;
            }
            _device = device;
            return true;
        }
    }

    /// <summary>Reads the highest valid DDR5 SPD5118 temperature. Returns false if none is present.</summary>
    public bool TryRead(out double temperatureC, out string source)
    {
        temperatureC = 0;
        source = string.Empty;
        if (!TryReadAll(out var readings) || readings.Count == 0) return false;
        temperatureC = readings.Max(r => r.TemperatureC);
        source = $"PawnIO SMBus (SPD5118 ×{readings.Count})";
        return true;
    }

    /// <summary>Reads every DDR5 SPD5118 hub with a temperature sensor in SMBus address order.</summary>
    public bool TryReadAll(out List<MemoryTemperatureReading> readings)
    {
        readings = new List<MemoryTemperatureReading>();
        if (AppEnvironment.IsSafeMode) return false;
        lock (_gate)
        {
            if (_device is null && !TryInitialize()) return false;
            if (_device is null) return false;

            Mutex? mutex = null;
            bool owns = false;
            try
            {
                try
                {
                    mutex = new Mutex(false, SmbusMutexName);
                    try { owns = mutex.WaitOne(350); } catch (AbandonedMutexException) { owns = true; }
                }
                catch { mutex = null; }
                // Never touch the SMBus without the cross-process mutex; another tool may be
                // performing a transfer and a failed lock is a normal transient condition.
                if (!owns) return false;

                for (int address = SpdMinAddress; address <= SpdMaxAddress; address++)
                {
                    if (!TryReadSpd5118(address, out var temp)) continue;
                    readings.Add(new MemoryTemperatureReading { SmbusAddress = address, TemperatureC = temp });
                }
                return readings.Count > 0;
            }
            catch (Exception ex)
            {
                AppEnvironment.Log("Memory temperature read failed", ex);
                readings.Clear();
                return false;
            }
            finally
            {
                if (owns) { try { mutex?.ReleaseMutex(); } catch { } }
                mutex?.Dispose();
            }
        }
    }

    private bool TryReadSpd5118(int address, out double temperatureC)
    {
        temperatureC = 0;
        if (!TryReadWord(address, RegType, out var type)) return false;
        // Raw SMBus word read returns MR0 (0x51) in the low byte and MR1 (0x18) in the high byte.
        // Accept either byte order so firmware quirks do not hide a valid SPD5118.
        if (type != 0x1851 && type != 0x5118) return false;
        if (!TryReadByte(address, RegCapability, out var capability)) return false;
        if ((capability & 0x02) == 0) return false; // temperature sensor not supported
        if (!TryReadByte(address, RegTempConfig, out var config)) return false;
        if ((config & 0x01) != 0) return false; // temperature sensor disabled

        if (!TryReadWord(address, RegTemperature, out var raw)) return false;
        int signed = (int)((raw >> 2) & 0x7FF);
        if ((signed & 0x400) != 0) signed -= 0x800;
        double temp = signed * 0.25;
        if (double.IsNaN(temp) || temp < -25 || temp > 125) return false;
        temperatureC = temp;
        return true;
    }

    private bool TryReadWord(int address, int command, out ushort value)
    {
        value = 0;
        if (_device is null || !_device.TryExecute("ioctl_smbus_xfer",
                [(ulong)address, SmbusRead, (ulong)command, SmbusWordData, 0, 0, 0, 0, 0], 5, out var output))
            return false;
        value = (ushort)(output[0] & 0xFFFF);
        return true;
    }

    private bool TryReadByte(int address, int command, out byte value)
    {
        value = 0;
        if (_device is null || !_device.TryExecute("ioctl_smbus_xfer",
                [(ulong)address, SmbusRead, (ulong)command, SmbusByteData, 0, 0, 0, 0, 0], 5, out var output))
            return false;
        value = (byte)(output[0] & 0xFF);
        return true;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            try { _device?.Dispose(); } catch { }
            _device = null;
        }
    }
}
