// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Services;

/// <summary>
/// Owns the application runtime state machine: foreground/background telemetry activity,
/// Efficiency Mode throttling and working-set trimming. All timer creation and policy
/// evaluation goes through <see cref="UiPeriodicTimer"/>, <see cref="UiOneShot"/>,
/// <see cref="CoreServiceClient"/> and the local <see cref="RuntimePolicy"/> fallback so
/// App.xaml.cs only wires window events.
/// </summary>
public sealed class AppRuntimeController : IDisposable
{
    private readonly Func<bool> _isWindowVisible;
    private readonly Func<bool> _isFanWorkActive;
    private readonly Func<bool> _isStartupComplete;
    private readonly Func<bool> _isExiting;
    private readonly UiPeriodicTimer _efficiencyTimer;
    private readonly UiOneShot _startupTrimTimer;
    private readonly UiOneShot _backgroundTrimTimer;
    private bool? _lastVisible;
    private bool? _lastBackgroundMode;
    private DateTime _lastIdleTrimUtc = DateTime.MinValue;
    private int _trimBusy;
    private int _remoteEvalVersion;
    private bool _disposed;

    public bool IsBackground { get; private set; }

    public AppRuntimeController(Func<bool> isWindowVisible, Func<bool> isFanWorkActive,
        Func<bool> isStartupComplete, Func<bool> isExiting)
    {
        _isWindowVisible = isWindowVisible;
        _isFanWorkActive = isFanWorkActive;
        _isStartupComplete = isStartupComplete;
        _isExiting = isExiting;
        _efficiencyTimer = new UiPeriodicTimer(TimeSpan.FromMilliseconds(TelemetryCadence.EfficiencyTickMs), Tick);
        _startupTrimTimer = new UiOneShot(TimeSpan.FromMilliseconds(TelemetryCadence.StartupTrimDelayMs),
            ScheduleWorkingSetTrim);
        _backgroundTrimTimer = new UiOneShot(TimeSpan.FromMilliseconds(TelemetryCadence.WorkingSetTrimDelayMs),
            TrimAfterBackground);
    }

    public void Start()
    {
        if (_disposed) return;
        _efficiencyTimer.Start();
        _startupTrimTimer.Start();
    }

    /// <summary>Immediately restores normal scheduling before a window is painted or shown.</summary>
    public void RestoreForeground()
    {
        if (_disposed) return;
        _lastBackgroundMode = false;
        IsBackground = false;
        ProcessPowerService.SetBackgroundMode(false);
        // Unpause and kick off a fresh telemetry poll in parallel with window reconstruction
        // so live readings arrive without waiting for ShowFromTray to finish.
        if (AppServices.Telemetry is { Paused: true } telemetry)
        {
            telemetry.Paused = false;
            _ = System.Threading.Tasks.Task.Run(() => telemetry.PollOnceAsync());
        }
    }

    /// <summary>Called when fan control or a pending fan handoff needs normal scheduling; may run off the UI thread.</summary>
    public void NotifyFanWorkChanged()
    {
        if (_disposed) return;
        if (_isFanWorkActive()) RestoreForeground();
        UiThread.Post(UpdateActivity);
    }

    public void UpdateActivity() => Evaluate();

    /// <summary>Releases unused memory once COC has settled in the background.</summary>
    public void ScheduleWorkingSetTrim()
    {
        if (_disposed) return;
        if (_backgroundTrimTimer is not null) _backgroundTrimTimer.Start();
    }

    /// <summary>
    /// Trims immediately after the main window is destroyed. Active cooling keeps normal
    /// scheduling, so this deliberately does not wait for cooling work to stop: fan scheduler
    /// pages fault back in on demand while the released window pages stay out of memory.
    /// </summary>
    public void TrimBackgroundNow()
    {
        if (_disposed || _isExiting() || AppEnvironment.IsSafeMode) return;
        if (!AppServices.Settings.Current.EfficiencyMode) return;
        TrimWorkingSetAsync();
    }

    private void Tick()
    {
        if (Evaluate().TrimIdle) TrimWorkingSetAsync();
    }

    private RuntimePolicyPlan Evaluate()
    {
        if (_disposed || _isExiting() || AppServices.Telemetry is null) return default;
        bool visible = _isWindowVisible();
        var settings = AppServices.Settings.Current;
        var input = new RuntimePolicyInput(
            WindowVisible: visible,
            EfficiencyEnabled: settings.EfficiencyMode,
            FanWorkActive: _isFanWorkActive(),
            TelemetryIdle: AppServices.Telemetry.IsIdle,
            AppForeground: WindowHelper.IsAppForeground(),
            SafeMode: AppEnvironment.IsSafeMode,
            StartupComplete: _isStartupComplete(),
            IdleTime: LightingIdleState.GetIdleTime(),
            SinceLastTrim: DateTime.UtcNow - _lastIdleTrimUtc);
        bool visibilityChanged = _lastVisible != visible;
        var plan = RuntimePolicy.Evaluate(input);
        ApplyPlan(plan, visible);
        if (visibilityChanged && CoreServiceClient.IsActive)
        {
            int version = Interlocked.Increment(ref _remoteEvalVersion);
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                if (!CoreServiceClient.TryEvaluateRuntime(input, out var remotePlan) || remotePlan == plan) return;
                UiThread.Post(() =>
                {
                    if (_disposed || _isExiting() || version != Volatile.Read(ref _remoteEvalVersion)) return;
                    ApplyPlan(remotePlan, visible);
                });
            });
        }
        return plan;
    }

    private void ApplyPlan(RuntimePolicyPlan plan, bool visible)
    {
        if (!AppEnvironment.IsSafeMode && _lastBackgroundMode != plan.BackgroundThrottle)
        {
            _lastBackgroundMode = plan.BackgroundThrottle;
            IsBackground = plan.BackgroundThrottle;
            ProcessPowerService.SetBackgroundMode(plan.BackgroundThrottle);
            if (plan.BackgroundThrottle) ScheduleWorkingSetTrim();
        }
        if (_lastVisible == visible) return;
        _lastVisible = visible;
        bool wasPaused = AppServices.Telemetry.Paused;
        AppServices.Telemetry.Paused = plan.PauseTelemetry;
        AppServices.TrayStatus?.SetForeground(visible);
        if (visible && wasPaused) _ = System.Threading.Tasks.Task.Run(() => AppServices.Telemetry.PollOnceAsync());
    }

    private void TrimAfterBackground()
    {
        if (_disposed || _isExiting()) return;
        if (Evaluate().TrimAfterBackground) TrimWorkingSetAsync();
    }

    private void TrimWorkingSetAsync()
    {
        if (Interlocked.Exchange(ref _trimBusy, 1) != 0) return;
        _lastIdleTrimUtc = DateTime.UtcNow;
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            try { ProcessPowerService.TrimWorkingSet(); }
            finally { Interlocked.Exchange(ref _trimBusy, 0); }
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _efficiencyTimer.Stop();
        _startupTrimTimer.Stop();
        _backgroundTrimTimer.Stop();
        if (!AppEnvironment.IsSafeMode) ProcessPowerService.SetBackgroundMode(false);
    }
}
