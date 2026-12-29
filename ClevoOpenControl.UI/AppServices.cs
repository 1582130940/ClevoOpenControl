// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl;

/// <summary>Simple composition root shared by pages (no DI container needed for this app size).</summary>
public static class AppServices
{
    public static LocalizationService Loc => LocalizationService.Instance;
    public static SettingsService Settings { get; } = new();
    public static HardwareService Hardware { get; } = new(Settings);
    public static HardwareFeatures Features { get; } = new(Hardware, Settings);
    private static TelemetryService? _telemetry;
    private static FanModeService? _fanModes;
    private static FanController? _fanController;
    public static TrendHistoryService Trends { get; } = new();
    public static TelemetryService Telemetry
    {
        get => _telemetry!;
        set
        {
            _telemetry = value;
            if (value is not null) Trends.Attach(value);
        }
    }
    public static FanController FanController
    {
        get => _fanController!;
        set
        {
            _fanController = value;
            _fanModes = null;
        }
    }
    public static FanModeService FanModes => _fanModes ??= new FanModeService(Hardware, Settings, _fanController);
    public static OsdService Osd { get; set; } = null!;
    public static FnHotkeyService FnHotkeys { get; } = new(() =>
        !AppEnvironment.IsSafeMode &&
        Hardware.Capabilities is { IsClevoPlatform: true, AcpiQueryFailed: false } caps &&
        (caps.HasDchu || caps.HasLegacyClevoWmi || caps.HasLegacyClevoEc || caps.HasLegacyDchuIntegerFan),
        () => !AppEnvironment.IsSafeMode &&
              Hardware.Capabilities is { IsClevoPlatform: true, AcpiQueryFailed: false, HasLegacyClevoWmi: true });
    public static CcCompatibilityService CcCompatibility { get; } = new();
    public static CcCleanupService CcCleanup { get; } = new();
    public static CcShieldGuard CcGuard { get; } = new(CcCleanup, Settings);
    public static UpdateService Updates { get; } = new();
    public static UpdateCheckScheduler UpdateScheduler { get; } = new(Updates, Settings);
    public static TrayService? Tray { get; set; }
    public static TrayStatusService? TrayStatus { get; set; }
    public static IShellWindow? Shell { get; set; }
    public static AppRuntimeController? Runtime { get; set; }

    /// <summary>Detached settings snapshot keyed by physical EC slot. No I/O under Settings.Read.</summary>
    public static Dictionary<int, FanCurve> GetFanCurvesForMode(AppSettings settings, PowerMode powerMode) =>
        FanModes.GetFanCurvesForMode(settings, powerMode);

    public static bool CanUseFanProfile(PowerMode mode) => FanModes.CanUseFanProfile(mode);

    /// <summary>Legacy T1/D1 and T4/D4 always belong to this EC, never to a saved profile.</summary>
    public static bool TryGetFanCurvesForMode(PowerMode mode, out Dictionary<int, FanCurve> curves) =>
        FanModes.TryGetFanCurvesForMode(mode, out curves);

    public static PowerMode? PendingCustomMode => FanModes.PendingCustomMode;

    public static string? FanSelectionNotice(PowerMode? power, FanMode? mode, bool savedOnly, bool hasOverlay,
        bool handedBack = false) =>
        FanModes.FanSelectionNotice(power, mode, savedOnly, hasOverlay, handedBack);

    public static bool FanSelectionPending(PowerMode? power, FanMode? mode, bool savedOnly, bool handedBack) =>
        FanModes.FanSelectionPending(power, mode, savedOnly, handedBack);

    public static FanModeResult ChangeFanMode(PowerMode expectedPower, FanMode requested, FanMode? expectedFan = null,
        bool enableActive = false) =>
        FanModes.ChangeFanMode(expectedPower, requested, expectedFan, enableActive);

    public static void MarkCustomPending(PowerMode power) => FanModes.MarkCustomPending(power);

    public static void ClearPendingCustom() => FanModes.ClearPendingCustom();

    internal static FanModeResult CompleteCustomChange(FanModeResult result, FanMode previous, bool savedOnly,
        Func<FanModeResult> restore) =>
        FanModeRules.CompleteCustomChange(result, previous, savedOnly, restore);

    public static string FanChangeMessage(FanModeResult result) => FanModes.FanChangeMessage(result);

    public static bool TrySyncFanController(FanMode fanMode) => FanModes.TrySyncFanController(fanMode);

    /// <summary>Restore the selected profile. Software-only curves have no EC table to restore.</summary>
    public static bool ApplyCustomFanCurvesForMode(PowerMode mode) => FanModes.ApplyCustomFanCurvesForMode(mode);
}
