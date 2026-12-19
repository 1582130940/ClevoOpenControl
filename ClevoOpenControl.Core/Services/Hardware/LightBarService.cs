// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Clevo light bar controller implemented directly over the HID collection
/// VID_048D / PID_8911 / usage page FF89 / usage 00CD (64-byte feature reports
/// starting with 0xCD 0xE2). State is persisted at AppSettings linear 620 (19 bytes):
/// [effect 0..5, speed 1..3, brightness 0..4, staticColor 1..7, scanColor 1..7, ...].
/// No OEM DLL or Control Center file is required.
/// </summary>
public sealed class LightBarService : IDisposable
{
    public const int AppLightBarStateAddress = 620;
    private const byte ReportId = 0xCD;
    private const byte Command = 0xE2;
    // The OEM light bar DLL always sends a 64-byte feature report. The HID descriptor on
    // some X58 units advertises a shorter length (here 9) but the MCU expects 64 bytes.
    private const int ReportLength = 64;
    private const int ErrorNoMoreItems = 259;
    private const uint DigcfPresent = 0x00000002;
    private const uint DigcfDeviceInterface = 0x00000010;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;
    private static readonly IntPtr InvalidHandle = new(-1);

    private readonly object _gate = new();
    private IntPtr _handle = InvalidHandle;
    private bool _initialized;
    private bool _available;
    private string _lastSignature = string.Empty;
    private long _lastApplyTick;

    public bool IsAvailable
    {
        get { lock (_gate) return _available; }
    }

    /// <summary>Read-only presence check: VID_048D/PID_8911 collection or OEM hotkey flag.</summary>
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
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\hotkey");
            var flag = key?.GetValue("SupportLightbar")?.ToString();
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
                if (TryOpenDevice(out IntPtr handle, out int featureLength, out string error))
                {
                    _handle = handle;
                    _available = true;
                    return true;
                }
                AppEnvironment.Log("Light bar: " + error);
                return false;
            }
            catch (Exception ex)
            {
                AppEnvironment.Log("Light bar initialization failed", ex);
                return false;
            }
        }
    }

    private static bool TryOpenDevice(out IntPtr handle, out int featureLength, out string error)
    {
        handle = InvalidHandle;
        featureLength = 0;
        error = string.Empty;
        Guid hidGuid;
        HidD_GetHidGuid(out hidGuid);
        IntPtr set = SetupDiGetClassDevsW(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (set == InvalidHandle || set == IntPtr.Zero)
        {
            error = "SetupDiGetClassDevs failed";
            return false;
        }
        IntPtr found = InvalidHandle;
        int foundLength = 0;
        int matches = 0;
        try
        {
            for (uint index = 0; index < 256; index++)
            {
                var interfaceData = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, index, ref interfaceData))
                {
                    if (Marshal.GetLastWin32Error() == ErrorNoMoreItems) break;
                    continue;
                }
                SetupDiGetDeviceInterfaceDetailW(set, ref interfaceData, IntPtr.Zero, 0, out uint needed, IntPtr.Zero);
                if (needed < 8 || needed > 65536) continue;
                IntPtr detail = Marshal.AllocHGlobal((int)needed);
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetailW(set, ref interfaceData, detail, needed, out _, IntPtr.Zero)) continue;
                    string path = Marshal.PtrToStringUni(detail + 4) ?? string.Empty;
                    if (!path.Contains("vid_048d&pid_8911", StringComparison.OrdinalIgnoreCase)) continue;
                    IntPtr h = CreateFileW(path, GenericRead | GenericWrite, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
                    if (h == InvalidHandle || h == IntPtr.Zero) continue;
                    bool matched = false;
                    int length = 0;
                    try
                    {
                        if (HidD_GetPreparsedData(h, out IntPtr preparsed))
                        {
                            try
                            {
                                IntPtr caps = Marshal.AllocHGlobal(256);
                                try
                                {
                                    if (HidP_GetCaps(preparsed, caps) == 0x00110000)
                                    {
                                        ushort usage = (ushort)Marshal.ReadInt16(caps, 0);
                                        ushort usagePage = (ushort)Marshal.ReadInt16(caps, 2);
                                        ushort feature = (ushort)Marshal.ReadInt16(caps, 8);
                                        var attrs = new HIDD_ATTRIBUTES { Size = (uint)Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                                        if (usage == 0x00CD && usagePage == 0xFF89 && feature is >= 4 and <= 64 &&
                                            HidD_GetAttributes(h, ref attrs) &&
                                            attrs.VendorID == 0x048D && attrs.ProductID == 0x8911)
                                        {
                                            matched = true;
                                            length = feature;
                                        }
                                    }
                                }
                                finally { Marshal.FreeHGlobal(caps); }
                            }
                            finally { HidD_FreePreparsedData(preparsed); }
                        }
                    }
                    finally
                    {
                        if (!matched) CloseHandle(h);
                    }
                    if (matched)
                    {
                        matches++;
                        if (matches == 1) { found = h; foundLength = length; }
                        else CloseHandle(h);
                    }
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        if (matches == 1)
        {
            handle = found;
            featureLength = foundLength;
            return true;
        }
        if (found != InvalidHandle) CloseHandle(found);
        error = matches == 0 ? "light bar HID not found" : $"multiple light bar HID devices ({matches})";
        return false;
    }

    /// <summary>
    /// Reads the 19-byte X58 light bar block from AppSettings page 2 offset 108:
    /// [0] effect 0..5, [1] speed 1..3, [2] brightness 0..4, [3] static color 1..7,
    /// [4] scan color 1..7. Older app versions wrote a different layout; invalid blocks
    /// return false so the caller can use its own saved fallback.
    /// </summary>
    public bool TryReadPersistedState(out byte[] state)
    {
        state = new byte[19];
        if (AppEnvironment.IsSafeMode) return false;
        if (!DchuProtocol.TryReadAppLinear(AppLightBarStateAddress, 19, out var raw)) return false;
        state = raw;
        if (state[0] > 5 || state[1] is < 1 or > 3 || state[2] > 4) return false;
        if (state[3] > 7 || state[4] > 7) return false;
        if (state[0] == 0 && state[3] is < 1 or > 7) return false;
        if (state[0] == 4 && state[4] is < 1 or > 7) return false;
        return true;
    }

    /// <summary>
    /// Applies an X58 light bar state. The firmware command order is speed (1), effect (5..10),
    /// color for static/scan modes (3), then brightness (2, encoded as brightness+1). All
    /// feature reports are 64 bytes (report ID 0xCD, command 0xE2, payload at bytes 2..).
    /// </summary>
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
                string signature = $"{firmwareMode}:{brightness}:{speed}:{colorId}";
                long now = Environment.TickCount64;
                if (signature == _lastSignature && now - _lastApplyTick < 150) return true;

                var state = new byte[19];
                if (DchuProtocol.TryReadAppLinear(AppLightBarStateAddress, 19, out var existing))
                    Array.Copy(existing, state, Math.Min(existing.Length, state.Length));
                state[0] = (byte)firmwareMode;
                state[1] = (byte)speed;
                state[2] = (byte)brightness;
                if (firmwareMode == 0) state[3] = (byte)colorId;
                else if (firmwareMode == 4) state[4] = (byte)colorId;
                // Ensure both color fields are valid even when switching from an older block.
                if (state[3] is < 1 or > 7) state[3] = (byte)colorId;
                if (state[4] is < 1 or > 7) state[4] = (byte)colorId;

                var packets = new List<byte[]>
                {
                    new byte[] { 1, (byte)speed },
                    new byte[] { (byte)(firmwareMode + 5) },
                };
                if (firmwareMode is 0 or 4) packets.Add(new byte[] { 3, (byte)colorId });
                packets.Add(new byte[] { 2, (byte)(brightness + 1) });

                bool sent = true;
                foreach (var packet in packets)
                {
                    if (!Send(packet))
                    {
                        sent = false;
                        AppEnvironment.Log($"Light bar command failed: mode={firmwareMode} packet={Convert.ToHexString(packet)}");
                        break;
                    }
                }
                if (!sent) return false;

                bool saved = DchuProtocol.WriteAppLinearBytes(AppLightBarStateAddress, state);
                if (saved)
                {
                    _lastSignature = signature;
                    _lastApplyTick = Environment.TickCount64;
                }
                if (!saved)
                    AppEnvironment.Log($"Light bar applied but state save failed: mode={firmwareMode} brightness={brightness} speed={speed} color={colorId}");
                return saved;
            }
            catch (Exception ex)
            {
                AppEnvironment.Log("Light bar apply failed", ex);
                return false;
            }
        }
    }

    private bool Send(byte[] payload)
    {
        if (_handle == InvalidHandle || _handle == IntPtr.Zero) return false;
        if (payload.Length + 2 > ReportLength) return false;
        var report = new byte[ReportLength];
        report[0] = ReportId;
        report[1] = Command;
        Array.Copy(payload, 0, report, 2, payload.Length);
        try
        {
            bool ok = HidD_SetFeature(_handle, report, (uint)report.Length);
            if (!ok) AppEnvironment.Log($"Light bar HID write failed: Win32={System.Runtime.InteropServices.Marshal.GetLastWin32Error()}");
            return ok;
        }
        catch { return false; }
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
            if (_handle != InvalidHandle && _handle != IntPtr.Zero)
            {
                try { CloseHandle(_handle); } catch { }
            }
            _handle = InvalidHandle;
            _initialized = false;
            _available = false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDD_ATTRIBUTES
    {
        public uint Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [DllImport("hid.dll")]
    private static extern void HidD_GetHidGuid(out Guid guid);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetPreparsedData(IntPtr hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll")]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr preparsedData, IntPtr capabilities);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetAttributes(IntPtr hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_SetFeature(IntPtr hidDeviceObject, byte[] reportBuffer, uint reportBufferLength);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData,
        ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr deviceInfoSet,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize, out uint requiredSize, IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
