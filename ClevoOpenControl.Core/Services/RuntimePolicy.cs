// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace ClevoOpenControl.Services;

/// <summary>Inputs for the application runtime policy: visibility, efficiency mode, cooling work and idle state.</summary>
public readonly record struct RuntimePolicyInput(
    bool WindowVisible,
    bool EfficiencyEnabled,
    bool FanWorkActive,
    bool TelemetryIdle,
    bool AppForeground,
    bool SafeMode,
    bool StartupComplete,
    TimeSpan IdleTime,
    TimeSpan SinceLastTrim);

/// <summary>Decisions derived from one runtime policy evaluation.</summary>
public readonly record struct RuntimePolicyPlan(
    bool BackgroundThrottle,
    bool PauseTelemetry,
    bool TrimAfterBackground,
    bool TrimIdle);

/// <summary>
/// Single decision point for background operation, Efficiency Mode throttling and memory
/// trimming. All methods are pure so callers keep their own independent state machines and
/// can evaluate any number of independent assignments/lifecycle transitions.
/// </summary>
public static class RuntimePolicy
{
    public static readonly TimeSpan IdleTrimDelay = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan IdleTrimInterval = TimeSpan.FromMinutes(5);

    /// <summary>Throttle only when hidden/minimized, efficiency mode is enabled and no cooling work needs normal scheduling.</summary>
    public static bool ShouldThrottle(bool windowVisible, bool efficiencyEnabled, bool fanWorkActive, bool safeMode) =>
        efficiencyEnabled && !safeMode && !windowVisible && !fanWorkActive;

    /// <summary>
    /// Trim once after entering background when idle. Active cooling keeps normal scheduling
    /// (no EcoQoS throttle) but must not pin the destroyed window's pages in memory.
    /// </summary>
    public static bool ShouldTrimAfterBackground(bool windowVisible, bool efficiencyEnabled, bool fanWorkActive,
        bool telemetryIdle, bool safeMode) =>
        efficiencyEnabled && !safeMode && !windowVisible && telemetryIdle;

    /// <summary>Periodic idle trim honouring the idle delay, trim interval, visibility and telemetry state.</summary>
    public static bool ShouldTrimIdle(bool efficiencyEnabled, bool safeMode, bool startupComplete, bool fanWorkActive,
        bool telemetryIdle, bool appInactive, TimeSpan idleTime, TimeSpan sinceLastTrim) =>
        efficiencyEnabled && !safeMode && startupComplete && telemetryIdle && appInactive &&
        idleTime >= IdleTrimDelay && sinceLastTrim >= IdleTrimInterval;

    public static RuntimePolicyPlan Evaluate(RuntimePolicyInput input)
    {
        bool background = ShouldThrottle(input.WindowVisible, input.EfficiencyEnabled, input.FanWorkActive, input.SafeMode);
        bool trimAfterBackground = ShouldTrimAfterBackground(input.WindowVisible, input.EfficiencyEnabled,
            input.FanWorkActive, input.TelemetryIdle, input.SafeMode);
        bool appInactive = !input.WindowVisible || !input.AppForeground;
        bool trimIdle = ShouldTrimIdle(input.EfficiencyEnabled, input.SafeMode, input.StartupComplete,
            input.FanWorkActive, input.TelemetryIdle, appInactive, input.IdleTime, input.SinceLastTrim);
        return new RuntimePolicyPlan(
            BackgroundThrottle: background,
            PauseTelemetry: !input.WindowVisible,
            TrimAfterBackground: trimAfterBackground,
            TrimIdle: trimIdle);
    }
}
