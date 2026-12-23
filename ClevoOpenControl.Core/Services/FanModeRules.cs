// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Services;

/// <summary>Pure fan-mode selection rules shared by the UI and offline tests.</summary>
public static class FanModeRules
{
    public static bool SelectionPending(PowerMode? power, FanMode? mode, bool savedOnly, bool handedBack,
        bool restorePending, PowerMode? pendingCustom) =>
        power.HasValue && mode.HasValue && (restorePending ||
            (savedOnly && !(mode == FanMode.Auto && handedBack)) ||
            (mode == FanMode.Custom && pendingCustom == power));

    public static FanModeResult CompleteCustomChange(FanModeResult result, FanMode previous, bool savedOnly,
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

    // No table writes on the zero-bitmap path. Check the selected profile again after
    // any firmware I/O and before handing the schedule to another thread.
    public static FanModeResult ApplyCustomOutput(bool software, bool hasTable, bool active,
        Func<bool> sameProfile, Func<bool> writeTable, Func<bool, bool> activate)
    {
        if (!sameProfile()) return FanModeResult.ProfileChanged;
        if (!software && hasTable && !writeTable()) return FanModeResult.CurveFailed;
        if (!active) return software ? FanModeResult.Unconfirmed : FanModeResult.Applied;
        if (!sameProfile()) return FanModeResult.ProfileChanged;
        if (!activate(software)) return FanModeResult.ActivationFailed;
        return software ? FanModeResult.SoftwareControl : FanModeResult.Applied;
    }
}
