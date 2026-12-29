// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Threading;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Services;

/// <summary>
/// Shared fan-mode, custom-curve and software-scheduler policy used by the UI. Hardware I/O
/// and the hosted scheduler stay behind HardwareService/FanController, which route through
/// the core service when active.
/// </summary>
public sealed class FanModeService
{
    private readonly HardwareService _hardware;
    private readonly SettingsService _settings;
    private readonly FanController? _controller;
    private int _pendingCustom = -1;

    public FanModeService(HardwareService hardware, SettingsService settings, FanController? controller)
    {
        _hardware = hardware;
        _settings = settings;
        _controller = controller;
    }

    public PowerMode? PendingCustomMode => Volatile.Read(ref _pendingCustom) is >= 0 and var mode
        ? (PowerMode)mode : null;

    public Dictionary<int, FanCurve> GetFanCurvesForMode(AppSettings settings, PowerMode powerMode) =>
        settings.SnapshotFanCurves(powerMode, _hardware.FanLayout);

    public bool CanUseFanProfile(PowerMode mode)
    {
        var layout = _hardware.FanLayout;
        return layout.CurveMask != 0 && _settings.Read(s => s.MissingFanCurves(mode, layout) == 0);
    }

    /// <summary>Legacy T1/D1 and T4/D4 always belong to this EC, never to a saved profile.</summary>
    public bool TryGetFanCurvesForMode(PowerMode mode, out Dictionary<int, FanCurve> curves)
    {
        var layout = _hardware.FanLayout;
        curves = _settings.Read(s => GetFanCurvesForMode(s, mode));
        if (curves.Count == 0) return false;
        if (!layout.IsLegacy) return true;
        var live = _hardware.ReadFanCurves();
        foreach (int slot in FanLayout.Slots(layout.FirmwareMask))
        {
            if (live is null || !live.TryGetValue(slot, out var current) || !curves.TryGetValue(slot, out var saved))
            {
                curves.Clear();
                return false;
            }
            curves[slot] = saved.WithLegacyEndpoints(current) ?? current;
        }
        return true;
    }

    public string? FanSelectionNotice(PowerMode? power, FanMode? mode, bool savedOnly, bool hasOverlay,
        bool handedBack = false)
    {
        var loc = LocalizationService.Instance;
        if (!power.HasValue || !mode.HasValue) return loc["Common.Unknown"];
        if (_hardware.FanAutoRestorePending) return loc["Fan.RestoreFailed"];
        if (mode is FanMode.Max or FanMode.MaxQ && _hardware.FullDutyUnverified) return loc["Fan.Mode.FullDutyPending"];
        if (savedOnly && !(mode == FanMode.Auto && handedBack)) return loc["Fan.Mode.SavedOnly"];
        if (mode == FanMode.Custom && PendingCustomMode == power) return loc["Fan.Mode.CurvePending"];
        return hasOverlay ? loc["Fan.Mode.AutoClearsExtras"] : null;
    }

    public bool FanSelectionPending(PowerMode? power, FanMode? mode, bool savedOnly, bool handedBack) =>
        FanModeRules.SelectionPending(power, mode, savedOnly, handedBack,
            _hardware.FanAutoRestorePending, PendingCustomMode);

    public FanModeResult ChangeFanMode(PowerMode expectedPower, FanMode requested, FanMode? expectedFan = null,
        bool enableActive = false)
    {
        var hw = _hardware;
        FanModeResult Change()
        {
            if (!hw.TryGetPowerMode(out var power) || power != expectedPower ||
                !hw.TryGetFanMode(out var previous, out bool savedOnly) || (expectedFan.HasValue && previous != expectedFan))
                return FanModeResult.ProfileChanged;
            if (!HardwareService.IsFanModeAllowed(power, requested)) return FanModeResult.Rejected;
            if (requested == FanMode.Custom && !CanUseFanProfile(power)) return FanModeResult.CurveFailed;
            if (_controller is { IsActive: true } controller && !controller.TryDeactivate()) return FanModeResult.RestorePending;
            if (!hw.ClearFanEnhancements()) return FanModeResult.Rejected;
            var result = hw.ChangeFanMode(power, requested);
            if (result is not (FanModeResult.Applied or FanModeResult.HandedBack or FanModeResult.Unconfirmed)) return result;
            ClearPendingCustom();
            if (requested != FanMode.Custom) return result;
            var setup = FinishCustomMode(power, enableActive, out bool software);
            var custom = software ? setup : CompleteCustomChange(setup, previous, savedOnly,
                () => hw.ChangeFanMode(power, previous, restoringCustom: true));
            if (custom is FanModeResult.Unconfirmed or FanModeResult.CurveFailed or FanModeResult.RollbackFailed)
                MarkCustomPending(power);
            return custom;
        }

        var outcome = Change();
        if (hw.FanAutoRestorePending) outcome = FanModeResult.RestorePending;
        AppEnvironment.Log($"Fan change: power={expectedPower}, requested={requested}, result={outcome}, active={_controller?.IsActive == true}, manual={hw.HasManualFanOverride}");
        return outcome;
    }

    public void MarkCustomPending(PowerMode power) => Volatile.Write(ref _pendingCustom, (int)power);

    public void ClearPendingCustom() => Volatile.Write(ref _pendingCustom, -1);

    internal static FanModeResult CompleteCustomChange(FanModeResult result, FanMode previous, bool savedOnly,
        Func<FanModeResult> restore) =>
        FanModeRules.CompleteCustomChange(result, previous, savedOnly, restore);

    private FanModeResult FinishCustomMode(PowerMode power, bool enableActive, out bool software)
    {
        software = false;
        var hw = _hardware;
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
        bool active = layout.CanSchedule && (enableActive || _settings.Current.ActiveFanControl);
        if (software && (!active || !hw.CanStartSoftwareCurve(power)))
        {
            hw.CancelSoftwareCurve();
            return FanModeResult.Unconfirmed;
        }
        if (!TryGetFanCurvesForMode(power, out var curves)) return FanModeResult.CurveFailed;
        if (AppEnvironment.IsSafeMode && enableActive && !_settings.Update(s => s.ActiveFanControl = true))
            return FanModeResult.PreferenceNotSaved;
        bool SameProfile() => hw.TryGetPowerMode(out var current) && current == power && hw.FanLayout == layout;
        return ApplyCustomOutput(software, !layout.IsSoftwareOnly, !AppEnvironment.IsSafeMode && active, SameProfile,
            () => hw.TryWriteFanCurves(curves, out var applied, power) && applied.Count == curves.Count,
            fallback => enableActive ? _controller?.TryEnable(curves, power, fallback) == true
                : _controller?.TryActivate(curves, power, fallback) == true);
    }

    // No table writes on the zero-bitmap path. Check the selected profile again after
    // any firmware I/O and before handing the schedule to another thread.
    internal static FanModeResult ApplyCustomOutput(bool software, bool hasTable, bool active,
        Func<bool> sameProfile, Func<bool> writeTable, Func<bool, bool> activate) =>
        FanModeRules.ApplyCustomOutput(software, hasTable, active, sameProfile, writeTable, activate);

    public string FanChangeMessage(FanModeResult result) => LocalizationService.Instance[result switch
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

    public bool TryDeactivate() => _controller?.TryDeactivate() != false;

    public bool TrySyncFanController(FanMode fanMode)
    {
        if (fanMode != FanMode.Custom) ClearPendingCustom();
        if (AppEnvironment.IsSafeMode) return true;
        var controller = _controller;
        if (fanMode != FanMode.Custom || !_hardware.FanLayout.CanSchedule || !_settings.Current.ActiveFanControl)
            return controller?.TryDeactivate() != false;
        if (controller is null) return false;
        if (_hardware.Capabilities.HasLegacyDchuIntegerFan)
        {
            if (_hardware.TryGetPowerMode(out var integerPower) &&
                TryGetFanCurvesForMode(integerPower, out var integerCurves))
                return controller.TryActivate(integerCurves, integerPower, software: true);
            return false;
        }
        if (_hardware.TryGetPowerMode(out var power) && _hardware.TryReadLiveFanMode(out var liveMode) &&
            liveMode == FanMode.Custom && TryGetFanCurvesForMode(power, out var curves))
            return controller.TryActivate(curves, power);
        if (!controller.TryDeactivate()) AppEnvironment.Log("Failed to release fan control after an unreadable mode or curve");
        return false;
    }

    /// <summary>Restore the selected profile. Software-only curves have no EC table to restore.</summary>
    public bool ApplyCustomFanCurvesForMode(PowerMode mode)
    {
        if (!_hardware.TryGetPowerMode(out var power) || power != mode ||
            !_hardware.TryReadLiveFanMode(out var fanMode) || fanMode != FanMode.Custom) return false;
        if (!CanUseFanProfile(mode)) return false;
        if (_hardware.FanLayout.IsSoftwareOnly) return true;
        if (TryGetFanCurvesForMode(mode, out var curves) && _hardware.TryWriteFanCurves(curves, out _, mode))
        {
            Interlocked.CompareExchange(ref _pendingCustom, -1, (int)mode);
            return true;
        }
        MarkCustomPending(mode);
        AppEnvironment.Log($"Fan curve apply failed for power mode {mode}");
        return false;
    }

    /// <summary>Max/MaxQ C1 full-duty fallback can be re-applied after an automatic handoff.</summary>
    internal static bool CanResumeFullDutyOverride(FanMode saved, HardwareCapabilities caps, FanLayout layout) =>
        layout.ManualMask != 0 && caps.HasFanControl &&
        (saved == FanMode.Max || (saved == FanMode.MaxQ && caps.HasFanTurbo));

    /// <summary>
    /// Launch/resume fan control after startup or resume. The caller supplies the
    /// hardware-takeover confirmation wrapper.
    /// </summary>
    public bool TryStartCooling(bool initializeFans, bool sameHardware, Func<Func<bool>, bool> confirmCooling,
        bool resumeHandoffOverride = false)
    {
        var hw = _hardware;
        // A schedule already adopted from the core service is active; do not stop or re-arm it.
        if (!initializeFans && _controller is { IsActive: true } && hw.HasManualFanOverride && !hw.FanAutoRestorePending)
            return true;
        if (initializeFans)
        {
            return confirmCooling(() =>
            {
                if (!hw.TryGetPowerMode(out var profile) || !hw.ClearFanEnhancements()) return false;
                var result = hw.ChangeFanMode(profile, FanMode.Auto);
                AppEnvironment.Log($"Initial fan mode: power={profile}, requested=Auto, result={result}");
                return result is (FanModeResult.Applied or FanModeResult.HandedBack) &&
                    !hw.HasManualFanOverride && !hw.FanAutoRestorePending;
            });
        }
        if (!hw.TryReadLiveFanMode(out var mode))
        {
            if (!sameHardware || !AppEnvironment.IsInstalledCopy || !hw.TryGetPowerMode(out var current)) return false;
            var layout = hw.FanLayout;
            if (layout.CanSchedule && hw.CanResumeSoftwareCurve(current))
                return _controller?.TryResumeSoftwareCurve(current,
                    () => TryGetFanCurvesForMode(current, out var curves) ? curves : null) == true &&
                    hw.HasManualFanOverride && !hw.FanAutoRestorePending;
            // The Max/MaxQ C1 fallback is raised by the client process rather than the core
            // scheduler, so adopt it again after a restart to keep ownership and exit release.
            var saved = _settings.Current.FanModeByPowerMode.Get(current);
            if (resumeHandoffOverride && !AppEnvironment.IsSafeMode &&
                CanResumeFullDutyOverride(saved, hw.Capabilities, layout) &&
                HardwareService.IsFanModeAllowed(current, saved))
                return confirmCooling(() => hw.SetFanMode(saved) &&
                    hw.HasManualFanOverride && !hw.FanAutoRestorePending);
            return false;
        }
        if (mode != FanMode.Custom) return confirmCooling(() => hw.SetFanMode(mode) && !hw.FanAutoRestorePending);
        if (hw.FanLayout.IsIncomplete || !hw.TryGetPowerMode(out var power) ||
            !ApplyCustomFanCurvesForMode(power)) return false;
        if (!hw.FanLayout.CanSchedule || !_settings.Current.ActiveFanControl)
            return confirmCooling(hw.RestoreFirmwareFanAuto);
        return TrySyncFanController(mode) && hw.HasManualFanOverride && !hw.FanAutoRestorePending;
    }
}
