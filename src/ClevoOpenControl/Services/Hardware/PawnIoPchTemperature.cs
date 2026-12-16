// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Read-only Intel PCH temperature reader through the signed PawnIO driver and the
/// official IntelPCHThermal module. Mirrors the direct DeviceIoControl protocol used by
/// Colorful Control Center (PawnIO load binary + execute function IOCTLs).
/// Legacy PCI thermal BAR route: (raw &amp; 0x1FF) * 0.5 - 50 °C.
/// Modern fixed PWRM route: bit 0x200 = valid, (raw &amp; 0x1FF) = °C.
/// </summary>
public sealed class PawnIoPchTemperature : IDisposable
{
    private const string DevicePath = @"\\.\PawnIO";
    private const uint IoctlLoadBinary = (41394u << 16) | (0x821u << 2);
    private const uint IoctlExecuteFn = (41394u << 16) | (0x841u << 2);
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x1;
    private const uint FileShareWrite = 0x2;
    private const uint OpenExisting = 3;
    private const int InvalidHandleValue = -1;

    private static readonly IntPtr InvalidHandle = new(InvalidHandleValue);

    private readonly object _gate = new();
    private IntPtr _handle = InvalidHandle;
    private bool _moduleLoaded;
    private bool _initAttempted;

    /// <summary>Loads the signed module once; returns false when PawnIO or the module is unavailable.</summary>
    public bool TryInitialize()
    {
        lock (_gate)
        {
            if (_initAttempted) return _moduleLoaded;
            _initAttempted = true;
            try
            {
                var modulePath = FindModulePath();
                if (modulePath is null)
                {
                    AppEnvironment.Log("PCH temperature: IntelPCHThermal.bin module not found");
                    return false;
                }

                _handle = CreateFileW(DevicePath, GenericRead | GenericWrite, FileShareRead | FileShareWrite,
                    IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
                if (_handle == IntPtr.Zero || _handle == InvalidHandle)
                {
                    int error = Marshal.GetLastWin32Error();
                    AppEnvironment.Log($"PCH temperature: open {DevicePath} failed (Win32={error})");
                    _handle = InvalidHandle;
                    return false;
                }

                var blob = File.ReadAllBytes(modulePath);
                var blobPtr = Marshal.AllocHGlobal(blob.Length);
                try
                {
                    Marshal.Copy(blob, 0, blobPtr, blob.Length);
                    if (!DeviceIoControl(_handle, IoctlLoadBinary, blobPtr, (uint)blob.Length,
                            IntPtr.Zero, 0, out _, IntPtr.Zero))
                    {
                        int error = Marshal.GetLastWin32Error();
                        AppEnvironment.Log($"PCH temperature: PawnIO rejected IntelPCHThermal module (Win32={error})");
                        CloseHandle(_handle);
                        _handle = InvalidHandle;
                        return false;
                    }
                }
                finally { Marshal.FreeHGlobal(blobPtr); }

                _moduleLoaded = true;
                AppEnvironment.Log($"PCH temperature: loaded {Path.GetFileName(modulePath)} through PawnIO");
                return true;
            }
            catch (Exception ex)
            {
                AppEnvironment.Log("PCH temperature: PawnIO initialization failed", ex);
                if (_handle != IntPtr.Zero && _handle != InvalidHandle)
                {
                    try { CloseHandle(_handle); } catch { }
                }
                _handle = InvalidHandle;
                return false;
            }
        }
    }

    private static string? FindModulePath()
    {
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "PawnIO", "IntelPCHThermal.bin"),
            Path.Combine(AppContext.BaseDirectory, "IntelPCHThermal.bin"),
            Path.Combine(AppContext.BaseDirectory, "Assets", "PawnIO", "IntelPCHThermal.bin"),
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    public bool TryRead(out double temperatureC, out string source)
    {
        temperatureC = 0;
        source = string.Empty;
        if (AppEnvironment.IsSafeMode) return false;
        lock (_gate)
        {
            if (!_moduleLoaded && !TryInitialize()) return false;
            try
            {
                if (!TryExecute("ioctl_read_raw", null, 2, out var raw)) return false;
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
            if (!_moduleLoaded && !TryInitialize()) return null;
            try
            {
                if (!TryExecute("ioctl_identity", null, 5, out var o)) return null;
                return $"route={o[0]} didvid=0x{o[1]:X8} bdf=0x{o[2]:X} mmio=0x{o[3]:X} size=0x{o[4]:X}";
            }
            catch { return null; }
        }
    }

    private bool TryExecute(string name, ulong[]? input, int outputLength, out ulong[] output)
    {
        output = new ulong[outputLength];
        var nameBytes = new byte[32];
        Encoding.ASCII.GetBytes(name, 0, Math.Min(name.Length, 31), nameBytes, 0);
        int inBytes = 32 + (input?.Length ?? 0) * 8;
        var inBuf = new byte[inBytes];
        Array.Copy(nameBytes, inBuf, 32);
        if (input is not null)
        {
            for (int i = 0; i < input.Length; i++)
                BitConverter.GetBytes(input[i]).CopyTo(inBuf, 32 + i * 8);
        }
        var outBuf = new byte[outputLength * 8];
        var inPtr = Marshal.AllocHGlobal(inBuf.Length);
        var outPtr = Marshal.AllocHGlobal(outBuf.Length);
        try
        {
            Marshal.Copy(inBuf, 0, inPtr, inBuf.Length);
            bool ok = DeviceIoControl(_handle, IoctlExecuteFn, inPtr, (uint)inBuf.Length,
                outPtr, (uint)outBuf.Length, out uint returned, IntPtr.Zero);
            if (!ok)
            {
                int error = Marshal.GetLastWin32Error();
                AppEnvironment.Log($"PCH temperature: {name} failed (Win32={error})");
                return false;
            }
            if (returned != outBuf.Length) return false;
            Marshal.Copy(outPtr, outBuf, 0, outBuf.Length);
            for (int i = 0; i < outputLength; i++)
                output[i] = BitConverter.ToUInt64(outBuf, i * 8);
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(inPtr);
            Marshal.FreeHGlobal(outPtr);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_handle != IntPtr.Zero && _handle != InvalidHandle)
            {
                try { CloseHandle(_handle); } catch { }
            }
            _handle = InvalidHandle;
            _moduleLoaded = false;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(IntPtr hDevice, uint dwIoControlCode, IntPtr lpInBuffer,
        uint nInBufferSize, IntPtr lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
