// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Per-key keyboard MCU channel (HID VID 048D / PID 8910, usage page FF89 / usage CC,
/// 64-byte feature report starting with report ID 0xCC).
/// Implements the same 5-byte command protocol as the OEM perkey API: [0,12] clears to
/// static mode, [1, (row&lt;&lt;5)|col, r,g,b] sets one of the 120 LEDs,
/// [9, levelRaw, speed, 0, 0] applies brightness 0/2/4/6/10 and speed 0..2.
/// The MCU accepts the full 64-byte report even when the HID descriptor advertises a
/// shorter feature length (this machine reports 7); the OEM HID_Device.dll always sends 64.
/// </summary>
public sealed class PerKeyHidService : IDisposable
{
    private const byte ReportId = 0xCC;
    private const int ReportLength = 64;
    private const int ErrorNoMoreItems = 259;
    private const uint DigcfPresent = 0x00000002;
    private const uint DigcfDeviceInterface = 0x00000010;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;
    private const int InvalidHandleValue = -1;
    private static readonly IntPtr InvalidHandle = new(InvalidHandleValue);

    // OpenRGB ClevoKeyboardController (ITE 829x) Fn Highlight key set, in (row << 5) | col LED IDs.
    private static readonly int[] FnHighlightCellIds =
        [0x01, 0x02, 0x03, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C,
         0x21, 0x23, 0x31, 0x32, 0x33, 0x53, 0x73, 0xA2];
    private static readonly HashSet<int> FnHighlightIndices = FnHighlightCellIds
        .Select(cell => (cell >> 5) * 20 + (cell & 0x1F)).ToHashSet();

    internal static IReadOnlyList<int> FnHighlightCells => FnHighlightCellIds;

    /// <summary>True when a row-major 120-LED matrix index belongs to the 829x Fn Highlight set.</summary>
    public static bool IsFnHighlightLed(int ledIndex) => FnHighlightIndices.Contains(ledIndex);

    private IntPtr _handle;

    private PerKeyHidService(IntPtr handle)
    {
        _handle = handle;
    }

    /// <summary>Read-only presence check: true when a unique matching per-key HID collection exists.</summary>
    public static bool IsPresent()
    {
        if (AppEnvironment.IsSafeMode) return false;
        var device = TryOpen(out _);
        if (device is null) return false;
        device.Dispose();
        return true;
    }

    /// <summary>Opens the unique per-key HID collection; fails when none or multiple match.</summary>
    public static PerKeyHidService? TryOpen(out string error)
    {
        error = string.Empty;
        if (AppEnvironment.IsSafeMode) { error = "safe mode"; return null; }
        Guid hidGuid;
        HidD_GetHidGuid(out hidGuid);
        IntPtr set = SetupDiGetClassDevsW(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (set == InvalidHandle || set == IntPtr.Zero)
        {
            error = "SetupDiGetClassDevs failed";
            return null;
        }
        PerKeyHidService? found = null;
        int matches = 0;
        try
        {
            for (uint index = 0; index < 256; index++)
            {
                var interfaceData = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, index, ref interfaceData))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == ErrorNoMoreItems) break;
                    continue;
                }
                SetupDiGetDeviceInterfaceDetailW(set, ref interfaceData, IntPtr.Zero, 0, out uint needed, IntPtr.Zero);
                if (needed < 8 || needed > 65536) continue;
                IntPtr detail = Marshal.AllocHGlobal((int)needed);
                try
                {
                    // cbSize is 8 on x64 and 6 on x86 for the Unicode detail structure.
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetailW(set, ref interfaceData, detail, needed, out _, IntPtr.Zero)) continue;
                    string path = Marshal.PtrToStringUni(detail + 4) ?? string.Empty;
                    if (path.Length == 0) continue;
                    // Narrow to the known Clevo keyboard MCU collection before opening the handle.
                    if (!path.Contains("vid_048d&pid_8910", StringComparison.OrdinalIgnoreCase)) continue;
                    IntPtr handle = CreateFileW(path, GenericRead | GenericWrite, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
                    if (handle == InvalidHandle || handle == IntPtr.Zero) continue;
                    bool matchesDevice = false;
                    try
                    {
                        if (HidD_GetPreparsedData(handle, out IntPtr preparsed))
                        {
                            try
                            {
                                IntPtr caps = Marshal.AllocHGlobal(256);
                                try
                                {
                                    if (HidP_GetCaps(preparsed, caps) == 0x00110000) // HIDP_STATUS_SUCCESS
                                    {
                                        ushort usage = (ushort)Marshal.ReadInt16(caps, 0);
                                        ushort usagePage = (ushort)Marshal.ReadInt16(caps, 2);
                                        ushort featureLength = (ushort)Marshal.ReadInt16(caps, 8);
                                        var attrs = new HIDD_ATTRIBUTES { Size = (uint)Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                                        if (usage == 0xCC && usagePage == 0xFF89 && featureLength is >= 6 and <= 64 &&
                                            HidD_GetAttributes(handle, ref attrs) &&
                                            attrs.VendorID == 0x048D && attrs.ProductID == 0x8910)
                                        {
                                            matchesDevice = true;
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
                        if (!matchesDevice) CloseHandle(handle);
                    }
                    if (matchesDevice)
                    {
                        matches++;
                        if (matches == 1) found = new PerKeyHidService(handle);
                        else CloseHandle(handle);
                    }
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
        if (matches != 1)
        {
            found?.Dispose();
            error = matches == 0 ? "per-key HID not found" : $"multiple per-key HID devices ({matches})";
            return null;
        }
        return found;
    }

    /// <summary>Sends a 5-byte command as a 64-byte feature report prefixed with 0xCC.</summary>
    public bool TrySend(byte command, byte d0, byte d1, byte d2, byte d3)
    {
        if (_handle == IntPtr.Zero || _handle == InvalidHandle) return false;
        // Always send the full OEM 64-byte feature report; the MCU ignores shorter buffers.
        var report = new byte[ReportLength];
        report[0] = ReportId;
        report[1] = command;
        report[2] = d0;
        report[3] = d1;
        report[4] = d2;
        report[5] = d3;
        try
        {
            bool ok = HidD_SetFeature(_handle, report, (uint)report.Length);
            if (!ok) AppEnvironment.Log($"Per-key HID write failed: Win32={Marshal.GetLastWin32Error()}");
            return ok;
        }
        catch { return false; }
    }

    /// <summary>Applies a full 120-LED static color map and brightness/speed state.</summary>
    public bool ApplyStatic(IReadOnlyList<int>? colors, int brightness, int speedIndex, bool enabled)
    {
        if (colors is null || colors.Count < 120) return false;
        brightness = SettingRanges.KeyboardBrightnessIndex.Clamp(brightness);
        speedIndex = SettingRanges.KeyboardSpeedIndex.Clamp(speedIndex);
        if (enabled)
        {
            if (!TrySend(0, 12, 0, 0, 0)) return false;
            Thread.Sleep(100);
            for (int i = 0; i < 120; i++)
            {
                int rgb = colors[i] & 0xFFFFFF;
                byte row = (byte)(i / 20);
                byte col = (byte)(i % 20);
                byte cell = (byte)((row << 5) | col);
                if (!TrySend(1, cell, (byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF)))
                    return false;
            }
        }
        byte level = enabled ? (byte)LightingRulesNative.PerKeyBrightnessRaw(brightness) : (byte)0;
        return TrySend(9, level, enabled ? (byte)speedIndex : (byte)0, 0, 0);
    }

    /// <summary>
    /// Applies the 829x Fn Highlight: clear the current effect, light only the Fn key set
    /// in the selected color, then set brightness and speed.
    /// </summary>
    public bool ApplyFnHighlight(int rgb, int brightness, int speedIndex, bool enabled)
    {
        brightness = SettingRanges.KeyboardBrightnessIndex.Clamp(brightness);
        speedIndex = SettingRanges.KeyboardSpeedIndex.Clamp(speedIndex);
        if (enabled)
        {
            if (!TrySend(0, 12, 0, 0, 0)) return false;
            Thread.Sleep(100);
            byte r = (byte)((rgb >> 16) & 0xFF);
            byte g = (byte)((rgb >> 8) & 0xFF);
            byte b = (byte)(rgb & 0xFF);
            foreach (int cell in FnHighlightCellIds)
                if (!TrySend(1, (byte)cell, r, g, b)) return false;
        }
        byte level = enabled ? (byte)LightingRulesNative.PerKeyBrightnessRaw(brightness) : (byte)0;
        return TrySend(9, level, enabled ? (byte)speedIndex : (byte)0, 0, 0);
    }

    public void Dispose()
    {
        if (_handle != IntPtr.Zero && _handle != InvalidHandle)
        {
            try { CloseHandle(_handle); } catch { }
        }
        _handle = InvalidHandle;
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
