// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services;

public sealed record DisplayModeOption(int Width, int Height, int RefreshRate);

public sealed class DisplayModeSnapshot
{
    // Available is the active-mode contract used by the existing probe, not a
    // prerequisite for displaying the panel identity or partial readings.
    public bool Available { get; init; }
    public string DeviceName { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public int Width { get; init; }
    public int Height { get; init; }
    public int RefreshRate { get; init; }
    public DisplayModeOption? PreferredMode { get; init; }
    public IReadOnlyList<DisplayModeOption> Modes { get; init; } = [];
    public bool HasResolution => Width > 0 && Height > 0;
    public bool HasRefreshRate => RefreshRate is > 1 and <= 1000;
    public bool CanApply => Available && !string.IsNullOrWhiteSpace(DeviceName) &&
        HasResolution && HasRefreshRate && Modes.Contains(new DisplayModeOption(Width, Height, RefreshRate));
}

/// <summary>
/// Only an exclusive active internal source can provide editable GDI modes. An inactive
/// path is a possible routing, not an assignment: even its source name can belong to an
/// external monitor. Read identity and preferred timing by target ID only in that case.
/// </summary>
public static class DisplayModeService
{
    private const uint QdcAllPaths = 0x00000001;
    private const uint QdcOnlyActivePaths = 0x00000002;
    private const uint DisplayConfigPathActive = 1;
    private const uint DisplayConfigModeInfoTypeTarget = 2;
    private const int ErrorInsufficientBuffer = 122;
    private const uint DisplayConfigDeviceInfoGetSourceName = 1;
    private const uint DisplayConfigDeviceInfoGetTargetName = 2;
    private const uint DisplayConfigDeviceInfoGetTargetPreferredMode = 3;
    private const uint FriendlyNameForced = 2;
    private const int EnumCurrentSettings = -1;
    private const uint DmPelsWidth = 0x00080000;
    private const uint DmPelsHeight = 0x00100000;
    private const uint DmDisplayFrequency = 0x00400000;
    private const uint CdsUpdaterRegistry = 0x00000001;
    private const uint CdsTest = 0x00000002;
    private const int DispChangeSuccessful = 0;

    internal readonly record struct DisplayId(LUID Adapter, uint Id);
    internal sealed record DisplayPath(DisplayId Target, DisplayId? Source, bool Active, bool Present,
        bool Embedded, DisplayModeOption? Signal = null);
    internal sealed record InternalDisplay(string GdiDeviceName, string FriendlyName,
        DisplayModeOption? Signal = null, DisplayModeOption? PreferredMode = null, string DevicePath = "");

    public static DisplayModeSnapshot GetSnapshot()
    {
        if (AppEnvironment.IsSafeMode) return CreateSafeModeSnapshot();
        try
        {
            var display = FindInternalDisplay(activeOnly: true) ?? FindInternalDisplay(activeOnly: false);
            return display is null ? new() : ReadSnapshot(display, ReadCurrentMode, EnumerateModes);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Internal display mode probe failed", ex);
            return new();
        }
    }

    internal static DisplayModeSnapshot ReadSnapshot(InternalDisplay display,
        Func<string, DisplayModeOption?> readCurrent, Func<string, IReadOnlyList<DisplayModeOption>> enumerate)
    {
        string device = display.GdiDeviceName;
        var current = string.IsNullOrWhiteSpace(device) ? null : readCurrent(device);
        // A target signal can fill a missing reading but can never authorize a write.
        var size = current is { Width: > 0, Height: > 0 } ? current : display.Signal;
        int rate = current is { RefreshRate: > 1 and <= 1000 } ? current.RefreshRate : display.Signal?.RefreshRate ?? 0;
        IReadOnlyList<DisplayModeOption> modes = current is { Width: > 0, Height: > 0, RefreshRate: > 1 and <= 1000 }
            ? enumerate(device) : [];
        bool available = current is not null && modes.Contains(current);
        return new DisplayModeSnapshot
        {
            Available = available,
            DeviceName = available ? device : string.Empty,
            DisplayName = display.FriendlyName,
            Width = size?.Width ?? 0,
            Height = size?.Height ?? 0,
            RefreshRate = rate,
            PreferredMode = display.PreferredMode,
            Modes = available ? modes : [],
        };
    }

    private static DisplayModeOption? ReadCurrentMode(string device)
    {
        var mode = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
        return EnumDisplaySettingsExW(device, EnumCurrentSettings, ref mode, 0) ? CurrentValues(mode) : null;
    }

    // DEVMODE frequencies 0 and 1 mean driver defaults, not actual refresh rates.
    private static DisplayModeOption CurrentValues(DEVMODEW mode) => new(
        (mode.dmFields & DmPelsWidth) != 0 ? (int)mode.dmPelsWidth : 0,
        (mode.dmFields & DmPelsHeight) != 0 ? (int)mode.dmPelsHeight : 0,
        (mode.dmFields & DmDisplayFrequency) != 0 && mode.dmDisplayFrequency is > 1 and <= 1000
            ? (int)mode.dmDisplayFrequency : 0);

    /// <summary>
    /// Applies a resolution and refresh rate that was enumerated for the active internal panel.
    /// The mode is validated with CDS_TEST before being committed with CDS_UPDATEREGISTRY.
    /// </summary>
    public static bool TryApply(int width, int height, int refreshRate, out string error)
    {
        error = string.Empty;
        if (width <= 0 || height <= 0 || refreshRate is <= 1 or > 1000)
        {
            error = "invalid mode";
            return false;
        }
        if (AppEnvironment.IsSafeMode) return true;
        try
        {
            var display = FindInternalDisplay(activeOnly: true);
            if (display is null || string.IsNullOrWhiteSpace(display.GdiDeviceName))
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
            if (!EnumDisplaySettingsExW(display.GdiDeviceName, EnumCurrentSettings, ref mode, 0) ||
                !modes.Contains(CurrentValues(mode)))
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

    internal static DisplayModeSnapshot ReadSnapshotFor(InternalDisplay display) =>
        ReadSnapshot(display, ReadCurrentMode, EnumerateModes);

    /// <summary>Returns every active display target (internal and external) with its device path and live mode.</summary>
    internal static List<InternalDisplay> FindAllActiveDisplays()
    {
        var results = new List<InternalDisplay>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out uint pathCount, out uint modeCount) != 0 ||
                pathCount == 0 || pathCount > 256 || modeCount > 4096) return results;
            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            int result = QueryDisplayConfig(QdcOnlyActivePaths, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            if (result == ErrorInsufficientBuffer) continue;
            if (result != 0 || pathCount > paths.Length || modeCount > modes.Length) return results;
            for (int i = 0; i < pathCount; i++)
            {
                var path = paths[i];
                if ((path.flags & DisplayConfigPathActive) == 0) continue;
                var target = new DisplayId(path.targetInfo.adapterId, path.targetInfo.id);
                var name = new DISPLAYCONFIG_TARGET_DEVICE_NAME
                {
                    header = Header<DISPLAYCONFIG_TARGET_DEVICE_NAME>(DisplayConfigDeviceInfoGetTargetName, target),
                };
                string friendly = string.Empty, devicePath = string.Empty;
                if (DisplayConfigGetTargetName(ref name) == 0)
                {
                    friendly = name.monitorFriendlyDeviceName?.Trim() ?? string.Empty;
                    devicePath = name.monitorDevicePath?.Trim() ?? string.Empty;
                }
                string key = devicePath.Length > 0 ? devicePath : $"{target.Adapter.HighPart}:{target.Adapter.LowPart}:{target.Id}";
                if (!seen.Add(key)) continue;
                var signal = ReadSignal(path.targetInfo, modes, modeCount);
                var preferred = ReadPreferredMode(target);
                results.Add(new InternalDisplay(string.Empty, PanelName(friendly, devicePath), signal, preferred, devicePath));
            }
            return results;
        }
        return results;
    }

    internal static InternalDisplay? FindInternalDisplay(bool activeOnly)
    {
        uint flags = activeOnly ? QdcOnlyActivePaths : QdcAllPaths;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (GetDisplayConfigBufferSizes(flags, out uint pathCount, out uint modeCount) != 0 ||
                pathCount == 0 || pathCount > 256 || modeCount > 4096) return null;
            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            int result = QueryDisplayConfig(flags, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            if (result == ErrorInsufficientBuffer) continue;
            if (result != 0 || pathCount > paths.Length || modeCount > modes.Length) return null;
            var candidates = new List<DisplayPath>();
            for (int i = 0; i < pathCount; i++)
            {
                var path = paths[i];
                var target = path.targetInfo;
                bool active = (path.flags & DisplayConfigPathActive) != 0;
                candidates.Add(new DisplayPath(new(target.adapterId, target.id),
                    new DisplayId(path.sourceInfo.adapterId, path.sourceInfo.id), active, target.targetAvailable != 0,
                    DisplayRulesNative.IsInternalTarget(target.outputTechnology, 0),
                    activeOnly && active ? ReadSignal(target, modes, modeCount) : null));
            }
            var panel = SelectPanel(candidates, activeOnly);
            if (panel is null) return null;
            var name = new DISPLAYCONFIG_TARGET_DEVICE_NAME
            {
                header = Header<DISPLAYCONFIG_TARGET_DEVICE_NAME>(DisplayConfigDeviceInfoGetTargetName, panel.Target),
            };
            // TARGET_DEVICE_NAME.flags describes EDID/name provenance. In particular bit 1
            // means friendlyNameForced, NOT "internal". Never pass these bits as target flags.
            if (DisplayConfigGetTargetName(ref name) != 0)
            {
                // The path already identifies an embedded connector. Keep its own
                // readings, but do not resolve a GDI source without name validation.
                return activeOnly ? new(string.Empty, string.Empty, panel.Signal)
                    : new(string.Empty, string.Empty, PreferredMode: ReadPreferredMode(panel.Target));
            }
            if ((name.flags & FriendlyNameForced) != 0 || !DisplayRulesNative.IsInternalTarget(name.outputTechnology, 0))
                return null;
            string friendly = PanelName(name.monitorFriendlyDeviceName, name.monitorDevicePath);
            string monitorPath = name.monitorDevicePath?.Trim('\0', ' ') ?? string.Empty;
            if (!activeOnly) return new(string.Empty, friendly, PreferredMode: ReadPreferredMode(panel.Target), DevicePath: monitorPath);

            string device = string.Empty;
            if (panel.Source is { } sourceId)
            {
                var source = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
                {
                    header = Header<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(DisplayConfigDeviceInfoGetSourceName, sourceId),
                };
                if (DisplayConfigGetSourceName(ref source) == 0)
                    device = (source.viewGdiDeviceName ?? string.Empty).Trim('\0', ' ');
            }
            return new(device, friendly, panel.Signal, DevicePath: monitorPath);
        }
        return null;
    }

    internal static DisplayPath? SelectPanel(IReadOnlyList<DisplayPath> paths, bool activeOnly)
    {
        // QDC_ALL_PATHS can repeat a target once per possible source. An active target
        // in that pass means the topology changed or the active query was inconclusive.
        if (!activeOnly && paths.Any(p => p.Embedded && p.Active)) return null;
        var panels = paths.Where(p => p.Embedded && p.Present && p.Active == activeOnly)
            .DistinctBy(p => p.Target).ToArray();
        if (panels.Length != 1) return null;
        var panel = panels[0];
        if (!activeOnly) return panel with { Source = null, Signal = null };
        if (paths.Count(p => p.Active && p.Target == panel.Target) != 1) return null;
        // Clones share a desktop source. Only the panel's own target signal is safe to show.
        return paths.Count(p => p.Active && p.Source == panel.Source) == 1
            ? panel : panel with { Source = null };
    }

    internal static string PanelName(string? friendly, string? devicePath)
    {
        string name = (friendly ?? string.Empty).Trim('\0', ' ');
        if (name.Length > 0) return name;
        // When Windows omits the label, show only the monitor's PnP product code,
        // never an instance identifier or the full device interface path.
        const string prefix = @"\\?\DISPLAY#";
        if (devicePath is null || !devicePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return string.Empty;
        int end = devicePath.IndexOf('#', prefix.Length);
        if (end != prefix.Length + 7) return string.Empty;
        string code = devicePath[prefix.Length..end];
        return code[..3].All(char.IsAsciiLetter) && code[3..].All(char.IsAsciiHexDigit) ? code : string.Empty;
    }

    private static DISPLAYCONFIG_DEVICE_INFO_HEADER Header<T>(uint type, DisplayId endpoint) where T : struct => new()
    {
        type = type,
        size = (uint)Marshal.SizeOf<T>(),
        adapterId = endpoint.Adapter,
        id = endpoint.Id,
    };

    private static DisplayModeOption ReadSignal(DISPLAYCONFIG_PATH_TARGET_INFO target,
        DISPLAYCONFIG_MODE_INFO[] modes, uint count)
    {
        int rate = RefreshHz(target.refreshRateNumerator, target.refreshRateDenominator);
        if (target.modeInfoIdx < count)
        {
            var mode = modes[target.modeInfoIdx];
            if (mode.infoType == DisplayConfigModeInfoTypeTarget && mode.id == target.id &&
                mode.adapterId.Equals(target.adapterId))
            {
                var signal = mode.targetVideoSignalInfo;
                if (rate == 0) rate = RefreshHz(signal.vSyncNumerator, signal.vSyncDenominator);
                return new((int)signal.activeWidth, (int)signal.activeHeight, rate);
            }
        }
        return new(0, 0, rate);
    }

    private static DisplayModeOption? ReadPreferredMode(DisplayId target)
    {
        var preferred = new DISPLAYCONFIG_TARGET_PREFERRED_MODE
        {
            header = Header<DISPLAYCONFIG_TARGET_PREFERRED_MODE>(DisplayConfigDeviceInfoGetTargetPreferredMode, target),
        };
        if (DisplayConfigGetTargetPreferredMode(ref preferred) != 0) return null;
        var signal = preferred.targetVideoSignalInfo;
        int rate = RefreshHz(signal.vSyncNumerator, signal.vSyncDenominator);
        return new((int)preferred.width, (int)preferred.height, rate);
    }

    internal static int RefreshHz(uint numerator, uint denominator)
    {
        if (denominator == 0) return 0;
        double rate = Math.Round((double)numerator / denominator);
        return rate is > 1 and <= 1000 ? (int)rate : 0;
    }

    private static List<DisplayModeOption> EnumerateModes(string deviceName)
    {
        var candidates = new List<DisplayRulesNative.ModeCandidate>();
        var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
        for (int i = 0; i < 2000; i++)
        {
            dm.dmSize = (ushort)Marshal.SizeOf<DEVMODEW>();
            if (!EnumDisplaySettingsExW(deviceName, i, ref dm, 0)) break;
            if (dm.dmDisplayFrequency <= 1) continue;
            candidates.Add(new DisplayRulesNative.ModeCandidate
            {
                Width = (int)dm.dmPelsWidth,
                Height = (int)dm.dmPelsHeight,
                RefreshRate = (int)dm.dmDisplayFrequency,
                BitsPerPel = dm.dmBitsPerPel,
            });
        }
        return [.. DisplayRulesNative.SelectModes(candidates)];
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
    internal struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_VIDEO_SIGNAL_INFO
    {
        public ulong pixelRate;
        public uint hSyncNumerator, hSyncDenominator;
        public uint vSyncNumerator, vSyncDenominator;
        public uint activeWidth, activeHeight;
        public uint totalWidth, totalHeight;
        public uint videoStandard, scanLineOrdering;
    }

    // The 48-byte target mode is the largest member of DISPLAYCONFIG_MODE_INFO's
    // union. Only interpret it after verifying the type, adapter LUID and target ID.
    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_MODE_INFO
    {
        public uint infoType;
        public uint id;
        public LUID adapterId;
        public DISPLAYCONFIG_VIDEO_SIGNAL_INFO targetVideoSignalInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_TARGET_PREFERRED_MODE
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint width, height;
        public DISPLAYCONFIG_VIDEO_SIGNAL_INFO targetVideoSignalInfo;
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
        [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray, IntPtr currentTopologyId);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    private static extern int DisplayConfigGetTargetPreferredMode(ref DISPLAYCONFIG_TARGET_PREFERRED_MODE preferredMode);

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
