// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>Serializes Custom-mode sampling, scheduled C1 writes and firmware handoff.</summary>
public sealed class FanController : IDisposable
{
    // HardwareService already makes up to three transport attempts per release call.
    private const int MaxReleaseCalls = 3;
    private readonly HardwareService _hardware;
    private readonly SettingsService _settings;
    private readonly System.Threading.Timer _timer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private FanSchedulerRules? _rules;
    private FanLayout _layout;
    private int _generation;
    private PowerMode _power;
    private bool _software;
    private int _missedDutyChecks;
    private int[]? _lastWritten;
    private bool _releaseNeeded;
    private int _releaseCalls;
    private volatile bool _active;
    private volatile bool _enabling;
    private volatile bool _stopRequested;
    private int _disposed; // 1: restore firmware, 2: installer handoff

    public double CurrentDuty { get; private set; } = -1;
    public double? LastCpuTemperatureC { get; private set; }
    public double? LastGpuTemperatureC { get; private set; }
    public bool IsActive => _active;
    public bool IsIdle => _gate.CurrentCount != 0;

    /// <summary>Raised outside the scheduler gate on a transition, including a safety stop.</summary>
    public event EventHandler? ActiveChanged;

    public FanController(HardwareService hardware, SettingsService settings)
    {
        _hardware = hardware;
        _settings = settings;
        _timer = new System.Threading.Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    // Activation succeeds only after the complete first duty write and timer start.
    public bool TryActivate(IReadOnlyDictionary<int, FanCurve> curves, PowerMode power, bool software = false) =>
        _hardware.TakeControl(() => TryActivateCore(curves, power, software, false));

    // Start the saved software curve on launch, after a reboot or on resume. The hardware
    // revalidates the zero bitmap, saved selection and profile before the first duty write.
    internal bool TryResumeSoftwareCurve(PowerMode power,
        Func<IReadOnlyDictionary<int, FanCurve>?> readCurves) => _hardware.TakeControl(() =>
        readCurves() is { } curves && _hardware.RenewSoftwareCurve(power) &&
        TryActivateCore(curves, power, software: true, enabling: false));

    // The first tick can run before disk I/O finishes. Keep sampling while the
    // preference is pending; never hold the sampling gate across the save.
    public bool TryEnable(IReadOnlyDictionary<int, FanCurve> curves, PowerMode power, bool software = false) => _hardware.TakeControl(() =>
    {
        _enabling = true;
        try
        {
            return EnableAndSave(() => TryActivateCore(curves, power, software, true),
                () => _active && _settings.Update(s => s.ActiveFanControl = true) && _active, TryDeactivate);
        }
        finally { _enabling = false; }
    });

    internal static bool EnableAndSave(Func<bool> activate, Func<bool> save, Func<bool> release)
    {
        if (!activate()) return false;
        bool saved = false;
        try { return saved = save(); }
        finally
        {
            if (!saved && !release()) AppEnvironment.Log("Fan release pending after preference save failed");
        }
    }

    private bool TryActivateCore(IReadOnlyDictionary<int, FanCurve> curves, PowerMode power, bool software, bool enabling)
    {
        if (AppEnvironment.IsSafeMode || Volatile.Read(ref _disposed) != 0 || !_gate.Wait(3000)) return false;
        bool wasActive = _active;
        try
        {
            if (!CanRun(enabling)) return StopWithError("active control disabled, stopped or invalidated");
            _generation = _hardware.FanControlGeneration;
            _layout = _hardware.FanLayout;
            _power = power;
            _software = software;
            _missedDutyChecks = 0;
            if (!_layout.CanSchedule || !_hardware.ScheduleStillSelected(power, _generation, software))
                return StopWithError("no complete layout or valid Custom session");
            var live = _layout.IsLegacy ? _hardware.ReadFanCurves() : null;
            _rules = FanSchedulerRules.Create(_layout, curves, live);
            if (_rules is null) return StopWithError("invalid curves or missing EC endpoints");

            _lastWritten = null; // even a reactivation must confirm the first complete write
            if (!SampleAndApplyLocked(initial: true, enabling: enabling)) return false;
            if (!CanRun(enabling) || !ScheduleMatchesHardware() || !_timer.Change(TelemetryCadence.FanSchedulerIntervalMs, TelemetryCadence.FanSchedulerIntervalMs))
                return StopWithError("activation superseded or timer unavailable");
            _active = true;
            return true;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Fan scheduler activation failed", ex);
            StopLocked();
            return false;
        }
        finally { ReleaseAndNotify(wasActive); }
    }

    private bool CanRun(bool enabling = false) => !_stopRequested && Volatile.Read(ref _disposed) == 0 &&
        !AppEnvironment.IsSafeMode && (enabling || _enabling || _settings.Current.ActiveFanControl) && !_hardware.FanAutoRestorePending;

    private bool ScheduleMatchesHardware() => _generation == _hardware.FanControlGeneration &&
        _layout == _hardware.FanLayout;

    private void Tick()
    {
        // Never queue late ticks behind a sensor read or activation.
        if (Volatile.Read(ref _disposed) != 0 || !_gate.Wait(0)) return;
        bool wasActive = _active;
        try
        {
            if (!_active || !CanRun() || !ScheduleMatchesHardware())
            {
                StopLocked();
                return;
            }
            SampleAndApplyLocked(initial: false);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Fan scheduler tick failed", ex);
            StopLocked();
        }
        finally { ReleaseAndNotify(wasActive); }
    }

    private bool SampleAndApplyLocked(bool initial, bool enabling = false)
    {
        var rules = _rules!;
        long started = Environment.TickCount64;
        if (!initial && !rules.HasFreshSample(started)) return StopWithError("previous sample expired");
        if (!_hardware.TryGetFanStatus(out var status, allowWmi: !_software)) return MissingSampleLocked(rules);

        // Keep the hotter CPU reading when a direct processor sensor is available. EC package 12
        // supplies all four temperatures, including GPU2 and SYS, without waking a sleeping GPU.
        var caps = _hardware.Capabilities;
        double? cpu = FanSchedulerRules.Temperature(status.CpuTemperatureC);
        if ((caps.HasPawnIo || cpu is null) && _hardware.TryReadCpuTemperature(out var direct) &&
            FanSchedulerRules.Temperature(direct) is double valid)
            cpu = Math.Max(cpu ?? 0, valid);
        status.CpuTemperatureC = cpu;
        bool sleeping = false;
        bool singleActive = false;
        bool guardMissingGpu = false;
        if (caps.HasDiscreteGpu && (_layout.ManualMask & 6) != 0)
        {
            var states = _hardware.DiscreteGpu.CoolingStates().ToArray();
            if (!FanSchedulerRules.TrySleepState(states, out sleeping))
                return StopWithError("ambiguous GPU power states");
            singleActive = states is [GpuPowerState.Active];
            guardMissingGpu = !sleeping;
        }
        if (singleActive && caps.HasNvidiaGpu && (_layout.ManualMask & 2) != 0 &&
            FanSchedulerRules.Temperature(status.GpuTemperatureC) is null &&
            _hardware.Os.TryGetNvidiaTelemetry(out _, out _, out var gpu, out _, out _, out _, out _, out _))
            status.GpuTemperatureC = FanSchedulerRules.Temperature(gpu);

        // Check the mode even when the rounded duties have not changed (tray / Fn keys).
        if (!_hardware.ScheduleStillSelected(_power, _generation, _software) ||
            !CanRun(initial && enabling) || !ScheduleMatchesHardware())
            return StopWithError("mode, layout or ownership changed");
        long now = Environment.TickCount64;
        if (!FanSchedulerRules.IsFresh(started, now) || (!initial && !rules.HasFreshSample(now)))
            return StopWithError("sensor read expired");
        // Only the C1-only compatibility path applies the local offset. A confirmed
        // firmware curve already has its own independent 121/14 offset.
        var settings = _settings.Current;
        int offset = _software && caps.HasFanOffsetControl && settings.FanOffsetEnabled ? settings.FanOffsetPercent : 0;
        var duties = rules.Evaluate(status, sleeping, started, offset, guardMissingGpu);
        if (duties is null) return MissingSampleLocked(rules);
        LastCpuTemperatureC = cpu;
        LastGpuTemperatureC = sleeping ? null : FanSchedulerRules.Temperature(
            (_layout.ManualMask & 6) == 4 ? status.Gpu2TemperatureC : status.GpuTemperatureC);

        if (_software && _lastWritten is not null)
        {
            // A stale target must not keep a lost C1 override alive indefinitely.
            _missedDutyChecks = FanDutyFeedback.Matches(_layout.ManualMask, _lastWritten, status) ? 0 : _missedDutyChecks + 1;
            if (_missedDutyChecks >= 2) return StopWithError("software fan duty no longer matches feedback");
        }
        if (_lastWritten is not null && duties.AsSpan().SequenceEqual(_lastWritten)) return true;
        if (!CanRun(initial && enabling) || !FanSchedulerRules.IsFresh(started, Environment.TickCount64))
            return StopWithError("write cancelled or sample expired");
        _releaseNeeded = true;
        _releaseCalls = 0;
        if (!_hardware.ApplyScheduledFanDuties(duties, _layout.ManualMask, _generation, _power, _software, initial))
            return StopWithError("scheduled duty write or feedback rejected");
        if (!CanRun(initial && enabling) || !ScheduleMatchesHardware() || !rules.HasFreshSample(Environment.TickCount64))
            return StopWithError("write superseded or sample expired");
        _lastWritten = duties;
        CurrentDuty = duties.Max();
        return true;
    }

    private bool MissingSampleLocked(FanSchedulerRules rules)
    {
        // Do not issue a new C1 packet from old temperatures. Only a complete valid sample
        // renews the grace period, so repeated read failures cannot hold the override forever.
        if (rules.HasFreshSample(Environment.TickCount64)) return false;
        return StopWithError("fan mode or temperature unavailable");
    }

    private bool StopWithError(string reason)
    {
        AppEnvironment.Log($"Fan scheduler stopped: {reason}");
        StopLocked();
        return false;
    }

    public void Deactivate()
    {
        if (!TryDeactivate()) AppEnvironment.Log("Fan scheduler stop or firmware release pending");
    }

    /// <summary>False on timeout or an unconfirmed firmware release. A late tick cannot resume writing.</summary>
    public bool TryDeactivate()
    {
        _stopRequested = true;
        if (!_gate.Wait(1500)) return false;
        bool wasActive = _active;
        try { return StopLocked(); }
        finally { ReleaseAndNotify(wasActive); }
    }

    private bool StopLocked()
    {
        _active = false;
        _stopRequested = false;
        _rules = null;
        _lastWritten = null;
        CurrentDuty = -1;
        LastCpuTemperatureC = LastGpuTemperatureC = null;
        int disposed = Volatile.Read(ref _disposed);
        if (disposed == 2) _releaseNeeded = false;
        if (_releaseNeeded)
        {
            try
            {
                // An intervening mode change has already released our override. Do not clear a
                // newer Max/MaxQ fallback. A failed partial write may still require a release.
                if (!_hardware.FanAutoRestorePending &&
                    (_generation != _hardware.FanControlGeneration || !_hardware.HasManualFanOverride))
                    _releaseNeeded = false;
                else if (_releaseCalls < MaxReleaseCalls)
                {
                    // One budget per attempted duty set, shared by stop, timer retry and disposal.
                    _releaseCalls++;
                    _releaseNeeded = !_hardware.RestoreFirmwareFanAutoIfCustom();
                    if (_releaseNeeded && _releaseCalls == MaxReleaseCalls)
                        AppEnvironment.Log("Fan automatic control restore still pending; scheduler retries exhausted");
                }
            }
            catch (Exception ex) { AppEnvironment.Log("Fan automatic control restore failed", ex); }
        }
        if (Volatile.Read(ref _disposed) == 0)
        {
            // Retry only the release, never the failed duty packet. HardwareService also exposes
            // the pending state to callers while firmware control cannot be confirmed.
            int delay = _releaseNeeded && _releaseCalls < MaxReleaseCalls ? TelemetryCadence.FanSchedulerIntervalMs : Timeout.Infinite;
            try { _timer.Change(delay, delay); }
            catch (ObjectDisposedException) when (Volatile.Read(ref _disposed) != 0) { }
        }
        return !_releaseNeeded && !_hardware.FanAutoRestorePending;
    }

    private void ReleaseAndNotify(bool wasActive)
    {
        // A stop can time out waiting for this operation. Honor it before dropping the gate.
        if (_stopRequested || (_active && Volatile.Read(ref _disposed) != 0)) StopLocked();
        bool changed = wasActive != _active;
        _gate.Release();
        if (!changed) return;
        try { ActiveChanged?.Invoke(this, EventArgs.Empty); }
        catch (Exception ex) { AppEnvironment.Log("Fan scheduler state notification failed", ex); }
    }

    public void Dispose() => Dispose(restoreFirmwareAuto: true);

    /// <summary>Only an installer handoff leaves the manual duties in place for the next instance.</summary>
    public void Dispose(bool restoreFirmwareAuto)
    {
        if (Interlocked.CompareExchange(ref _disposed, restoreFirmwareAuto ? 1 : 2, 0) != 0) return;
        if (!TryDeactivate()) AppEnvironment.Log("Fan scheduler disposal: stop or firmware release pending");
        _timer.Dispose();
        // A slow in-flight callback still owns the gate and will observe the disposal request.
    }
}
