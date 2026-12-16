// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Clevo light bar controller. Uses the OEM HID_Device.dll shipped with the installed
/// FnKey package (resolved at runtime, never copied into the repository) and the
/// CC 4.0 protocol: report ID 0xCD, command 0xE2, 19-byte state persisted at
/// AppSettings linear address 620: [mode, colorId, speed, brightness, brightness2, ...].
/// The light bar HID collection is VID_048D / PID_8911 / usage page FF89 / usage 00CD.
/// </summary>
public sealed class LightBarService : IDisposable
{
    public const int AppLightBarStateAddress = 620;
    private const byte ReportId = 205;
    private const byte Command = 226;
    private const string HidDeviceDll = "HID_Device.dll";

    private delegate byte InitHidFn(int vid, int pid, int usagePage, int usage);
    private delegate int WriteDataFn(byte reportId, byte length, byte command, byte[] data);
    private delegate int ReadDataFn(byte reportId, byte length, byte command, byte[] data, byte[] response);

    private readonly object _gate = new();
    private IntPtr _module;
    private InitHidFn? _init;
    private WriteDataFn? _write;
    private ReadDataFn? _read;
    private bool _initialized;
    private bool _available;
    private bool _hidOpened;

    public bool IsAvailable
    {
        get { lock (_gate) return _available; }
    }

    /// <summary>Read-only presence check (no HID open): VID_048D/PID_8911 collection or OEM flag.</summary>
    public static bool IsHardwarePresent()
    {
        try
        {
            using var hid = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\HID");
            if (hid is not null && hid.GetSubKeyNames().Any(n => n.Contains("VID_048D&PID_8911", StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        catch { }
        try
        {
            var flag = Registry.CurrentUser.OpenSubKey(@"Software\hotkey")?.GetValue("SupportLightbar")?.ToString();
            if (flag == "1") return true;
        }
        catch { }
        return false;
    }

    public bool TryInitialize()
    {
        lock (_gate)
        {
            if (_initialized) return _available;
            _initialized = true;
            if (AppEnvironment.IsSafeMode) return false;
            try
            {
                var dll = ResolveHidDll();
                if (dll is null)
                {
                    AppEnvironment.Log("Light bar: HID_Device.dll not found");
                    return false;
                }
                if (!NativeLibrary.TryLoad(dll, out _module))
                {
                    AppEnvironment.Log($"Light bar: failed to load {dll}");
                    return false;
                }
                _init = GetExport<InitHidFn>("Init_HIDdevice");
                _write = GetExport<WriteDataFn>("WriteData");
                _read = GetExport<ReadDataFn>("ReadData");
                if (_init is null || _write is null)
                {
                    AppEnvironment.Log("Light bar: HID_Device.dll missing exports");
                    return false;
                }
                _hidOpened = _init(0x048D, 0x8911, 0xFF89, 0x00CD) != 0;
                _available = _hidOpened;
                AppEnvironment.Log($"Light bar: HID open={_hidOpened} ({dll})");
                return _available;
            }
            catch (Exception ex)
            {
                AppEnvironment.Log("Light bar initialization failed", ex);
                return false;
            }
        }
    }

    private T? GetExport<T>(string name) where T : Delegate
    {
        if (!NativeLibrary.TryGetExport(_module, name, out var address)) return null;
        return Marshal.GetDelegateForFunctionPointer<T>(address);
    }

    private static string? ResolveHidDll()
    {
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, HidDeviceDll),
            Path.Combine(AppContext.BaseDirectory, "Native", HidDeviceDll),
        };
        try
        {
            const string windowsApps = @"C:\Program Files\WindowsApps";
            if (Directory.Exists(windowsApps))
            {
                foreach (var dir in Directory.EnumerateDirectories(windowsApps, "CLEVOCO.FnhotkeysandOSD_*"))
                {
                    candidates.Add(Path.Combine(dir, "FnKey", "Device_HID", "lightbar", HidDeviceDll));
                    candidates.Add(Path.Combine(dir, "FnKey", "HID_Device.dll"));
                }
            }
        }
        catch { }
        candidates.Add(@"C:\Program Files (x86)\ControlCenter\HID_Device.dll");
        candidates.Add(@"C:\Program Files (x86)\ControlCenter\FnKey\Device_HID\lightbar\HID_Device.dll");
        candidates.Add(@"C:\Program Files (x86)\ControlCenter\CC40\HID_Device.dll");
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>Reads the 19-byte AppSettings light bar block from the firmware.</summary>
    public bool TryReadPersistedState(out byte[] state)
    {
        state = new byte[19];
        if (AppEnvironment.IsSafeMode) return false;
        if (!DchuProtocol.TryReadAppLinear(AppLightBarStateAddress, 19, out var raw)) return false;
        state = raw;
        return state[0] <= 5 && state[1] is >= 1 and <= 7 && state[2] <= 4 && state[3] <= 4;
    }

    /// <summary>Applies effect, brightness (0–4), speed (1–3) and palette color.</summary>
    public bool Apply(int firmwareMode, int brightness, int speed, int colorId)
    {
        if (AppEnvironment.IsSafeMode) return true;
        lock (_gate)
        {
            if (!TryInitialize()) return false;
            try
            {
                firmwareMode = Math.Clamp(firmwareMode, 0, 5);
                brightness = Math.Clamp(brightness, 0, 4);
                speed = Math.Clamp(speed, 1, 3);
                colorId = Math.Clamp(colorId, 1, 7);
                byte speedIndex = (byte)(speed - 1); // firmware expects 0..4, transmitted as 1..5

                Send([(byte)colorId]); // command 1: color palette id
                Send([(byte)(firmwareMode + 5)]); // command 5..10: effect
                Send([3, (byte)brightness]); // command 3: brightness
                Send([2, (byte)(speedIndex + 1)]); // command 2: speed

                var state = new byte[19];
                state[0] = (byte)firmwareMode;
                state[1] = (byte)colorId;
                state[2] = speedIndex;
                state[3] = (byte)brightness;
                state[4] = (byte)brightness;
                bool saved = DchuProtocol.WriteAppLinearBytes(AppLightBarStateAddress, state);
                AppEnvironment.Log($"Light bar applied: mode={firmwareMode} brightness={brightness} speed={speed} color={colorId} saved={saved}");
                return saved;
            }
            catch (Exception ex)
            {
                AppEnvironment.Log("Light bar apply failed", ex);
                return false;
            }
        }
    }

    private void Send(byte[] payload)
    {
        if (_write is null) return;
        _write(ReportId, (byte)payload.Length, Command, payload);
    }

    public static int ColorToPaletteId(int rgb)
    {
        int r = (rgb >> 16) & 0xFF;
        int g = (rgb >> 8) & 0xFF;
        int b = rgb & 0xFF;
        (int Rgb, int Id)[] palette =
        [
            (0xFF0000, 1), (0xFFFF00, 2), (0x80FF00, 3), (0x00FF00, 4),
            (0x00FFFF, 5), (0x0000FF, 6), (0x8000FF, 7),
        ];
        return palette.OrderBy(p =>
        {
            int pr = (p.Rgb >> 16) & 0xFF, pg = (p.Rgb >> 8) & 0xFF, pb = p.Rgb & 0xFF;
            return (pr - r) * (pr - r) + (pg - g) * (pg - g) + (pb - b) * (pb - b);
        }).First().Id;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_module != IntPtr.Zero)
            {
                try { NativeLibrary.Free(_module); } catch { }
                _module = IntPtr.Zero;
            }
            _initialized = false;
            _available = false;
            _hidOpened = false;
        }
    }
}
