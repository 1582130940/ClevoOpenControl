// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Read-only Intel PCH temperature reader through the signed PawnIO driver and the
/// official IntelPCHThermal module. Legacy PCI thermal BAR0 route: (raw &amp; 0x1FF) * 0.5 - 50 °C.
/// Modern fixed PWRM route: bit 0x200 = valid, (raw &amp; 0x1FF) = °C.
/// </summary>
public sealed class PawnIoPchTemperature : IDisposable
{
    private readonly object _gate = new();
    private PawnIoDevice? _device;
    private bool _initAttempted;

    /// <summary>Loads the signed module once; returns false when PawnIO or the module is unavailable.</summary>
    public bool TryInitialize()
    {
        lock (_gate)
        {
            if (_initAttempted) return _device is not null;
            _initAttempted = true;
            if (AppEnvironment.IsSafeMode) return false;

            var device = PawnIoDevice.TryLoadModule("IntelPCHThermal.bin", out var error);
            if (device is null)
            {
                AppEnvironment.Log("PCH temperature: " + error);
                return false;
            }
            _device = device;
            AppEnvironment.Log("PCH temperature: loaded IntelPCHThermal.bin through PawnIO");
            return true;
        }
    }

    public bool TryRead(out double temperatureC, out string source)
    {
        temperatureC = 0;
        source = string.Empty;
        if (AppEnvironment.IsSafeMode) return false;
        lock (_gate)
        {
            if (_device is null && !TryInitialize()) return false;
            try
            {
                if (_device is null || !_device.TryExecute("ioctl_read_raw", null, 2, out var raw)) return false;
                ulong value = raw[0];
                ulong route = raw[1];
                if (route == 1)
                {
                    int code = (int)(value & 0x1FF);
                    if (code == 0 || code == 0x1FF) return false;
                    temperatureC = code * 0.5 - 50.0;
                    source = "PawnIO PCI BAR0";
                }
                else if (route == 2)
                {
                    if ((value & 0x200) == 0) return false;
                    int code = (int)(value & 0x1FF);
                    if (code == 0 || code == 0x1FF) return false;
                    temperatureC = code;
                    source = "PawnIO PWRM";
                }
                else
                {
                    return false;
                }
                return temperatureC is > 5 and < 115;
            }
            catch (Exception ex)
            {
                AppEnvironment.Log("PCH temperature read failed", ex);
                return false;
            }
        }
    }

    public string? DescribeIdentity()
    {
        if (AppEnvironment.IsSafeMode) return null;
        lock (_gate)
        {
            if (_device is null && !TryInitialize()) return null;
            try
            {
                if (_device is null || !_device.TryExecute("ioctl_identity", null, 5, out var o)) return null;
                return $"route={o[0]} didvid=0x{o[1]:X8} bdf=0x{o[2]:X} mmio=0x{o[3]:X} size=0x{o[4]:X}";
            }
            catch { return null; }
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
