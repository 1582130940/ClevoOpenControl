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
    private static TelemetryService? _telemetry;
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
    public static FanController FanController { get; set; } = null!;
    public static OsdService Osd { get; set; } = null!;
    public static FnHotkeyService FnHotkeys { get; } = new();
    public static CcCompatibilityService CcCompatibility { get; } = new();
    public static CcCleanupService CcCleanup { get; } = new();
    public static CcShieldGuard CcGuard { get; } = new(CcCleanup, Settings);
    public static UpdateService Updates { get; } = new();
    public static UpdateCheckScheduler UpdateScheduler { get; } = new(Updates, Settings);
    public static TrayService? Tray { get; set; }
    public static TrayStatusService? TrayStatus { get; set; }
    public static IShellWindow? Shell { get; set; }

    /// <summary>Detached settings snapshot keyed by physical EC slot. No I/O under Settings.Read.</summary>
    public static Dictionary<int, FanCurve> GetFanCurvesForMode(AppSettings settings, PowerMode powerMode) =>
        settings.SnapshotFanCurves(powerMode, Hardware.FanLayout);

    public static bool CanUseFanProfile(PowerMode mode)
    {
        var layout = Hardware.FanLayout;
        return layout.CurveMask != 0 && Settings.Read(s => s.MissingFanCurves(mode, layout) == 0);
    }

    /// <summary>Legacy T1/D1 and T4/D4 always belong to this EC, never to a saved profile.</summary>
    public static bool TryGetFanCurvesForMode(PowerMode mode, out Dictionary<int, FanCurve> curves)
    {
        var layout = Hardware.FanLayout;
        curves = Settings.Read(s => GetFanCurvesForMode(s, mode));
        if (curves.Count == 0) return false;
        if (!layout.IsLegacy) return true;

        var live = Hardware.ReadFanCurves();
        foreach (int slot in FanLayout.Slots(layout.FirmwareMask))
        {
            if (live is null || !live.TryGetValue(slot, out var current) || !curves.TryGetValue(slot, out var saved))
            {
                curves.Clear();
                return false;
            }
            // A template from another EC may not fit the current temperature bounds.
            curves[slot] = saved.WithLegacyEndpoints(current) ?? current;
        }
        return true;
    }

    public static bool TryChangeFanMode(PowerMode expectedPower, FanMode requested, FanMode? expectedFan = null)
    {
        var hw = Hardware;
        if (!hw.TryGetPowerMode(out var power) || power != expectedPower ||
            !hw.TryGetFanMode(out var previous) || (expectedFan.HasValue && previous != expectedFan) ||
            !HardwareService.IsFanModeAllowed(power, requested)) return false;
        if (requested == FanMode.Custom && !CanUseFanProfile(power)) return false;
        if (FanController is { IsActive: true } controller && !controller.TryDeactivate()) return false;
        if (!hw.ClearFanEnhancements() || !hw.SetFanModeForPowerMode(power, requested)) return false;
        if (requested != FanMode.Custom) return true;
        if (ApplyCustomFanCurvesForMode(power) && TrySyncFanController(requested)) return true;
        if (hw.TryGetPowerMode(out var current) && current == power && hw.TryReadLiveFanMode(out var live) &&
            live == FanMode.Custom && !hw.SetFanModeForPowerMode(power, previous))
            AppEnvironment.Log("Fan mode rollback failed after Custom mode setup failed");
        return false;
    }

    public static void SyncFanController(FanMode fanMode)
    {
        if (!TrySyncFanController(fanMode)) AppEnvironment.Log($"Fan controller sync failed for {fanMode}");
    }

    public static bool TrySyncFanController(FanMode fanMode)
    {
        if (AppEnvironment.IsSafeMode) return true;
        var controller = FanController;
        if (fanMode != FanMode.Custom || !Hardware.FanLayout.CanSchedule || !Settings.Current.ActiveFanControl)
            return controller?.TryDeactivate() != false;
        if (controller is null) return false;
        if (Hardware.TryGetPowerMode(out var power) && Hardware.TryReadLiveFanMode(out var liveMode) &&
            liveMode == FanMode.Custom && TryGetFanCurvesForMode(power, out var curves))
            return controller.TryActivate(curves);

        if (!controller.TryDeactivate()) AppEnvironment.Log("Failed to release fan control after an unreadable mode or curve");
        return false;
    }

    /// <summary>Restore the selected profile. Software-only curves have no EC table to restore.</summary>
    public static bool ApplyCustomFanCurvesForMode(PowerMode mode)
    {
        if (!Hardware.TryGetPowerMode(out var power) || power != mode ||
            !Hardware.TryReadLiveFanMode(out var fanMode) || fanMode != FanMode.Custom) return false;
        if (!CanUseFanProfile(mode)) return false;
        if (Hardware.FanLayout.IsSoftwareOnly) return true;
        if (TryGetFanCurvesForMode(mode, out var curves) && Hardware.TryWriteFanCurves(curves, out _, mode))
            return true;
        AppEnvironment.Log($"Fan curve apply failed for power mode {mode}");
        return false;
    }
}
