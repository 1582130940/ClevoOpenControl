// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services;

public sealed record DisplayModeOption(int Width, int Height, int RefreshRate);

public sealed class DisplayModeSnapshot
{
    public bool Available { get; init; }
    public string DeviceName { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public int Width { get; init; }
    public int Height { get; init; }
    public int RefreshRate { get; init; }
    public IReadOnlyList<DisplayModeOption> Modes { get; init; } = [];
}

/// <summary>
/// Reads and changes the active internal display mode through documented Windows display APIs
/// (QueryDisplayConfig + EnumDisplaySettingsEx + ChangeDisplaySettingsEx). The internal panel
/// is identified by the active display path's internal/embedded output technology or the
/// IS_INTERNAL target flag. When no active internal path exists (panel off, lid closed, or
/// projection to an external screen only), <see cref="GetSnapshot"/> reports Available=false
/// so the dashboard control is disabled instead of leaking a mode change to another display.
/// </summary>
public static class DisplayModeService
{
    private const uint QdcOnlyActivePaths = 0x00000002;
    private const int DisplayConfigModeInfoSize = 64;
    private const int ErrorInsufficientBuffer = 122;
    private const uint DisplayConfigDeviceInfoGetSourceName = 1;
    private const uint DisplayConfigDeviceInfoGetTargetName = 2;
    private const uint TargetFlagIsInternal = 0x00000002;
    private const uint OutputTechnologyInternal = 0x80000000;
    private const uint OutputTechnologyDisplayPortEmbedded = 0x0000000B;
    private const uint OutputTechnologyUdiEmbedded = 0x0000000D;
    private const uint OutputTechnologyLvds = 6;
    private const int EnumCurrentSettings = -1;
    private const uint DmPelsWidth = 0x00080000;
    private const uint DmPelsHeight = 0x00100000;
    private const uint DmDisplayFrequency = 0x00400000;
    private const uint CdsUpdaterRegistry = 0x00000001;
    private const uint CdsTest = 0x00000002;
    private const int DispChangeSuccessful = 0;

    private sealed record InternalDisplay(string GdiDeviceName, string FriendlyName);

    /// <summary>Returns the active internal panel and its supported resolution/refresh combinations.</summary>
    public static DisplayModeSnapshot GetSnapshot()
    {
        if (AppEnvironment.IsSafeMode) return CreateSafeModeSnapshot();
        try
        {
            var display = FindInternalDisplay();
            if (display is null) return new DisplayModeSnapshot { Available = false };
            var modes = EnumerateModes(display.GdiDeviceName);
            if (modes.Count == 0) return new DisplayModeSnapshot { Available = false };
            var current = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
            bool hasCurrent = EnumDisplaySettingsExW(display.GdiDeviceName, EnumCurrentSettings, ref current, 0);
            int width = hasCurrent ? (int)current.dmPelsWidth : modes[0].Width;
            int height = hasCurrent ? (int)current.dmPelsHeight : modes[0].Height;
            int refresh = hasCurrent ? (int)current.dmDisplayFrequency : modes[0].RefreshRate;
            var list = modes.ToList();
            if (!list.Any(m => m.Width == width && m.Height == height && m.RefreshRate == refresh))
                list.Insert(0, new DisplayModeOption(width, height, refresh));
            return new DisplayModeSnapshot
            {
                Available = true,
                DeviceName = display.GdiDeviceName,
                DisplayName = display.FriendlyName,
                Width = width,
                Height = height,
                RefreshRate = refresh,
                Modes = list,
            };
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Internal display mode probe failed", ex);
            return new DisplayModeSnapshot { Available = false };
        }
    }

    /// <summary>
    /// Applies a resolution and refresh rate that was enumerated for the active internal panel.
    /// The mode is validated with CDS_TEST before being committed with CDS_UPDATEREGISTRY.
    /// </summary>
    public static bool TryApply(int width, int height, int refreshRate, out string error)
    {
        error = string.Empty;
        if (width <= 0 || height <= 0 || refreshRate <= 0)
        {
            error = "invalid mode";
            return false;
        }
        if (AppEnvironment.IsSafeMode) return true;
        try
        {
            var display = FindInternalDisplay();
            if (display is null)
            {
                error = "internal display unavailable";
                return false;
            }
            var modes = EnumerateModes(display.GdiDeviceName);
            if (!modes.Any(m => m.Width == width && m.Height == height && m.RefreshRate == refreshRate))
            {
                error = "mode not supported by the internal display";
                return false;
            }
            var mode = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
            if (!EnumDisplaySettingsExW(display.GdiDeviceName, EnumCurrentSettings, ref mode, 0))
            {
                error = "current mode unavailable";
                return false;
            }
            if ((int)mode.dmPelsWidth == width && (int)mode.dmPelsHeight == height &&
                (int)mode.dmDisplayFrequency == refreshRate)
                return true;
            mode.dmPelsWidth = (uint)width;
            mode.dmPelsHeight = (uint)height;
            mode.dmDisplayFrequency = (uint)refreshRate;
            mode.dmFields = DmPelsWidth | DmPelsHeight | DmDisplayFrequency;
            int test = ChangeDisplaySettingsExW(display.GdiDeviceName, ref mode, IntPtr.Zero, CdsTest, IntPtr.Zero);
            if (test != DispChangeSuccessful)
            {
                error = $"mode test rejected ({test})";
                return false;
            }
            int result = ChangeDisplaySettingsExW(display.GdiDeviceName, ref mode, IntPtr.Zero, CdsUpdaterRegistry, IntPtr.Zero);
            if (result != DispChangeSuccessful)
            {
                error = $"mode change rejected ({result})";
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            AppEnvironment.Log("Internal display mode change failed", ex);
            return false;
        }
    }

    private static InternalDisplay? FindInternalDisplay()
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out uint pathCount, out uint modeCount) != 0)
                return null;
            if (pathCount == 0 || pathCount > 256 || modeCount > 4096) return null;
            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            IntPtr modes = modeCount > 0
                ? Marshal.AllocHGlobal((int)modeCount * DisplayConfigModeInfoSize)
                : IntPtr.Zero;
            try
            {
                uint returnedPaths = pathCount;
                uint returnedModes = modeCount;
                int result = QueryDisplayConfig(QdcOnlyActivePaths, ref returnedPaths, paths,
                    ref returnedModes, modes, IntPtr.Zero);
                if (result == ErrorInsufficientBuffer) continue;
                if (result != 0) return null;
                for (int i = 0; i < returnedPaths; i++)
                {
                    var path = paths[i];
                    var target = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
                    target.header.type = DisplayConfigDeviceInfoGetTargetName;
                    target.header.size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>();
                    target.header.adapterId = path.targetInfo.adapterId;
                    target.header.id = path.targetInfo.id;
                    if (DisplayConfigGetTargetName(ref target) != 0) continue;
                    if (!IsInternalTarget(path.targetInfo.outputTechnology, target.flags)) continue;
                    var source = new DISPLAYCONFIG_SOURCE_DEVICE_NAME();
                    source.header.type = DisplayConfigDeviceInfoGetSourceName;
                    source.header.size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>();
                    source.header.adapterId = path.sourceInfo.adapterId;
                    source.header.id = path.sourceInfo.id;
                    if (DisplayConfigGetSourceName(ref source) != 0) continue;
                    string gdiName = (source.viewGdiDeviceName ?? string.Empty).Trim('\0', ' ');
                    if (string.IsNullOrWhiteSpace(gdiName)) continue;
                    string friendly = (target.monitorFriendlyDeviceName ?? string.Empty).Trim('\0', ' ');
                    return new InternalDisplay(gdiName, friendly);
                }
                return null;
            }
            finally
            {
                if (modes != IntPtr.Zero) Marshal.FreeHGlobal(modes);
            }
        }
        return null;
    }

    private static bool IsInternalTarget(uint outputTechnology, uint flags)
    {
        if ((flags & TargetFlagIsInternal) != 0) return true;
        return outputTechnology is OutputTechnologyInternal or OutputTechnologyDisplayPortEmbedded
            or OutputTechnologyUdiEmbedded or OutputTechnologyLvds;
    }

    private static List<DisplayModeOption> EnumerateModes(string deviceName)
    {
        var modes = new List<DisplayModeOption>();
        var seen = new HashSet<(int, int, int)>();
        var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
        for (int i = 0; i < 2000; i++)
        {
            dm.dmSize = (ushort)Marshal.SizeOf<DEVMODEW>();
            if (!EnumDisplaySettingsExW(deviceName, i, ref dm, 0)) break;
            int width = (int)dm.dmPelsWidth;
            int height = (int)dm.dmPelsHeight;
            int refresh = (int)dm.dmDisplayFrequency;
            if (width < 640 || height < 480 || refresh < 1 || refresh > 1000) continue;
            if (dm.dmBitsPerPel != 32) continue;
            if (!seen.Add((width, height, refresh))) continue;
            modes.Add(new DisplayModeOption(width, height, refresh));
        }
        return modes
            .OrderByDescending(m => m.Width * m.Height)
            .ThenByDescending(m => m.Width)
            .ThenByDescending(m => m.RefreshRate)
            .ToList();
    }

    private static DisplayModeSnapshot CreateSafeModeSnapshot()
    {
        var modes = new List<DisplayModeOption>();
        (int Width, int Height, int[] Rates)[] safeModes =
        [
            (2560, 1600, [240, 165, 120, 60]),
            (1920, 1200, [165, 120, 60]),
            (1920, 1080, [144, 120, 60]),
            (1600, 1200, [60]),
        ];
        foreach (var (w, h, rates) in safeModes)
            foreach (int rate in rates)
                modes.Add(new DisplayModeOption(w, h, rate));
        return new DisplayModeSnapshot
        {
            Available = true,
            DeviceName = @"\\.\DISPLAY1",
            DisplayName = SafeModeData.DisplayPanelName,
            Width = 2560,
            Height = 1600,
            RefreshRate = 165,
            Modes = modes,
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public uint refreshRateNumerator;
        public uint refreshRateDenominator;
        public uint scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public uint type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags;
        public uint outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string monitorDevicePath;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public short dmOrientation;
        public short dmPaperSize;
        public short dmPaperLength;
        public short dmPaperWidth;
        public short dmScale;
        public short dmCopies;
        public short dmDefaultSource;
        public short dmPrintQuality;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements,
        out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements,
        [Out] DISPLAYCONFIG_PATH_INFO[] pathInfoArray, ref uint numModeInfoArrayElements,
        IntPtr modeInfoArray, IntPtr currentTopologyId);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    private static extern int DisplayConfigGetTargetName(ref DISPLAYCONFIG_TARGET_DEVICE_NAME deviceName);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    private static extern int DisplayConfigGetSourceName(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME deviceName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsExW(string? lpszDeviceName, int iModeNum,
        ref DEVMODEW lpDevMode, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsExW(string? lpszDeviceName, ref DEVMODEW lpDevMode,
        IntPtr hwnd, uint dwflags, IntPtr lParam);
}
