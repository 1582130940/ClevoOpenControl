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

    private static int _pendingCustom = -1;
    public static PowerMode? PendingCustomMode => Volatile.Read(ref _pendingCustom) is >= 0 and var mode
        ? (PowerMode)mode : null;

    public static string? FanSelectionNotice(PowerMode? power, FanMode? mode, bool savedOnly, bool hasOverlay,
        bool handedBack = false)
    {
        if (!power.HasValue || !mode.HasValue) return Loc["Common.Unknown"];
        if (Hardware.FanAutoRestorePending) return Loc["Fan.RestoreFailed"];
        if (mode is FanMode.Max or FanMode.MaxQ && Hardware.FullDutyUnverified) return Loc["Fan.Mode.FullDutyPending"];
        if (savedOnly && !(mode == FanMode.Auto && handedBack)) return Loc["Fan.Mode.SavedOnly"];
        if (mode == FanMode.Custom && PendingCustomMode == power) return Loc["Fan.Mode.CurvePending"];
        return hasOverlay ? Loc["Fan.Mode.AutoClearsExtras"] : null;
    }

    public static bool FanSelectionPending(PowerMode? power, FanMode? mode, bool savedOnly, bool handedBack) =>
        power.HasValue && mode.HasValue && (Hardware.FanAutoRestorePending ||
            (savedOnly && !(mode == FanMode.Auto && handedBack)) ||
            (mode == FanMode.Custom && PendingCustomMode == power));

    public static FanModeResult ChangeFanMode(PowerMode expectedPower, FanMode requested, FanMode? expectedFan = null,
        bool enableActive = false)
    {
        var hw = Hardware;
        FanModeResult Change()
        {
            if (!hw.TryGetPowerMode(out var power) || power != expectedPower ||
                !hw.TryGetFanMode(out var previous, out bool savedOnly) || (expectedFan.HasValue && previous != expectedFan))
                return FanModeResult.ProfileChanged;
            if (!HardwareService.IsFanModeAllowed(power, requested)) return FanModeResult.Rejected;
            if (requested == FanMode.Custom && !CanUseFanProfile(power)) return FanModeResult.CurveFailed;
            if (FanController is { IsActive: true } controller && !controller.TryDeactivate()) return FanModeResult.RestorePending;
            if (!hw.ClearFanEnhancements()) return FanModeResult.Rejected;
            var result = hw.ChangeFanMode(power, requested);
            if (result is not (FanModeResult.Applied or FanModeResult.HandedBack or FanModeResult.Unconfirmed)) return result;
            ClearPendingCustom();
            if (requested != FanMode.Custom) return result;
            // The EC may have caught up while the preference was being saved.
            var setup = FinishCustomMode(power, enableActive, out bool software);
            var custom = software ? setup : CompleteCustomChange(setup, previous, savedOnly,
                () => hw.ChangeFanMode(power, previous, restoringCustom: true));
            if (custom is FanModeResult.Unconfirmed or FanModeResult.CurveFailed or FanModeResult.RollbackFailed)
                MarkCustomPending(power);
            return custom;
        }

        var outcome = Change();
        if (hw.FanAutoRestorePending) outcome = FanModeResult.RestorePending;
        AppEnvironment.Log($"Fan change: power={expectedPower}, requested={requested}, result={outcome}, active={FanController?.IsActive == true}, manual={hw.HasManualFanOverride}");
        return outcome;
    }

    public static void MarkCustomPending(PowerMode power) => Volatile.Write(ref _pendingCustom, (int)power);

    public static void ClearPendingCustom() => Volatile.Write(ref _pendingCustom, -1);

    internal static FanModeResult CompleteCustomChange(FanModeResult result, FanMode previous, bool savedOnly,
        Func<FanModeResult> restore)
    {
        if (savedOnly || previous == FanMode.Custom ||
            result is not (FanModeResult.CurveFailed or FanModeResult.ActivationFailed)) return result;
        var rollback = restore();
        AppEnvironment.Log($"Custom fan setup: {result}; restore {previous}: {rollback}");
        return rollback switch
        {
            FanModeResult.Applied or FanModeResult.HandedBack => result == FanModeResult.CurveFailed
                ? FanModeResult.CurveFailedRestored : FanModeResult.ActivationFailedRestored,
            FanModeResult.ProfileChanged or FanModeResult.RestorePending => rollback,
            _ => FanModeResult.RollbackFailed,
        };
    }

    private static FanModeResult FinishCustomMode(PowerMode power, bool enableActive, out bool software)
    {
        software = false;
        var hw = Hardware;
        if (!hw.TryGetPowerMode(out var actual) || actual != power) return FanModeResult.ProfileChanged;
        if (hw.FanAutoRestorePending) return FanModeResult.RestorePending;
        if (hw.HasManualFanOverride) return FanModeResult.ProfileChanged;
        var layout = hw.FanLayout;
        software = !hw.TryReadLiveFanMode(out var mode);
        if (!software)
        {
            hw.CancelSoftwareCurve();
            if (mode != FanMode.Custom) return FanModeResult.ProfileChanged;
        }
        bool active = layout.CanSchedule && (enableActive || Settings.Current.ActiveFanControl);
        if (software && (!active || !hw.CanStartSoftwareCurve(power)))
        {
            hw.CancelSoftwareCurve();
            return FanModeResult.Unconfirmed;
        }
        if (!TryGetFanCurvesForMode(power, out var curves)) return FanModeResult.CurveFailed;
        if (AppEnvironment.IsSafeMode && enableActive && !Settings.Update(s => s.ActiveFanControl = true))
            return FanModeResult.PreferenceNotSaved;
        bool SameProfile() => hw.TryGetPowerMode(out var current) && current == power && hw.FanLayout == layout;
        return ApplyCustomOutput(software, !layout.IsSoftwareOnly, !AppEnvironment.IsSafeMode && active, SameProfile,
            () => hw.TryWriteFanCurves(curves, out var applied, power) && applied.Count == curves.Count,
            fallback => enableActive ? FanController?.TryEnable(curves, power, fallback) == true
                : FanController?.TryActivate(curves, power, fallback) == true);
    }

    // No table writes on the zero-bitmap path. Check the selected profile again after
    // any firmware I/O and before handing the schedule to another thread.
    internal static FanModeResult ApplyCustomOutput(bool software, bool hasTable, bool active,
        Func<bool> sameProfile, Func<bool> writeTable, Func<bool, bool> activate)
    {
        if (!sameProfile()) return FanModeResult.ProfileChanged;
        if (!software && hasTable && !writeTable()) return FanModeResult.CurveFailed;
        if (!active) return software ? FanModeResult.Unconfirmed : FanModeResult.Applied;
        if (!sameProfile()) return FanModeResult.ProfileChanged;
        if (!activate(software)) return FanModeResult.ActivationFailed;
        return software ? FanModeResult.SoftwareControl : FanModeResult.Applied;
    }

    public static string FanChangeMessage(FanModeResult result) => Loc[result switch
    {
        FanModeResult.RestorePending => "Fan.RestoreFailed",
        FanModeResult.Unconfirmed => "Fan.Mode.SavedOnly",
        FanModeResult.DutyUnconfirmed => "Fan.Mode.DutyFailed",
        FanModeResult.ModeNotSaved or FanModeResult.SlotNotSaved => "Fan.Mode.NotSaved",
        FanModeResult.PreferenceNotSaved => "Fan.Mode.PreferenceNotSaved",
        FanModeResult.ProfileChanged => "Fan.Mode.Changed",
        FanModeResult.CurveFailed => "Fan.Mode.CurveFailed",
        FanModeResult.ActivationFailed => "Fan.Mode.ActivationFailed",
        FanModeResult.CurveFailedRestored => "Fan.Mode.CurveFailedRestored",
        FanModeResult.ActivationFailedRestored => "Fan.Mode.ActivationFailedRestored",
        FanModeResult.RollbackFailed => "Fan.Mode.RollbackFailed",
        _ => "Fan.Mode.Rejected",
    }];

    public static void SyncFanController(FanMode fanMode)
    {
        if (!TrySyncFanController(fanMode)) AppEnvironment.Log($"Fan controller sync failed for {fanMode}");
    }

    public static bool TrySyncFanController(FanMode fanMode)
    {
        if (fanMode != FanMode.Custom) ClearPendingCustom();
        if (AppEnvironment.IsSafeMode) return true;
        var controller = FanController;
        if (fanMode != FanMode.Custom || !Hardware.FanLayout.CanSchedule || !Settings.Current.ActiveFanControl)
            return controller?.TryDeactivate() != false;
        if (controller is null) return false;
        if (Hardware.TryGetPowerMode(out var power) && Hardware.TryReadLiveFanMode(out var liveMode) &&
            liveMode == FanMode.Custom && TryGetFanCurvesForMode(power, out var curves))
            return controller.TryActivate(curves, power);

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
        {
            Interlocked.CompareExchange(ref _pendingCustom, -1, (int)mode);
            return true;
        }
        MarkCustomPending(mode);
        AppEnvironment.Log($"Fan curve apply failed for power mode {mode}");
        return false;
    }
}
