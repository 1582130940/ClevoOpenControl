// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Active fan scheduler for Custom fan mode.
/// Polls temperatures once per second, smooths readings and evaluates the PCHIP fan curves
/// with a deadband and slew-limited duty target so relay-style fan speed oscillation and
/// high-pitched ramping noise are avoided while staying responsive to sustained load.
/// </summary>
public sealed class FanController : IDisposable
{
    private readonly HardwareService _hardware;
    private readonly SettingsService _settings;
    private readonly System.Threading.Timer _timer;
    private readonly object _curveLock = new();
    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly DgpuPowerService _dgpu = new();

    private const int SampleIntervalMs = 1000;
    private FanCurve _cpuCurve = new();
    private FanCurve _gpuCurve = new();
    private bool _legacyCurves;
    private volatile bool _active;
    private volatile bool _stopRequested;
    private bool _deactivatePending;
    private int _disposed;
    private int _inTick;
    private int _deactivateRetryPending;

    private double _currentDuty = -1;
    private double _lastWrittenDuty = -1;
    private double[] _currentDuties = [];
    private double[] _targetDuties = [];
    private double[] _lastWrittenDuties = [];
    private DateTime _lastTickUtc = DateTime.UtcNow;
    private DateTime _lastGpuPollUtc = DateTime.MinValue;
    private DateTime _lastModeCheckUtc = DateTime.MinValue;
    private double? _cachedGpuTemp;
    private double? _cpuSmoothedTemp;
    private double? _gpuSmoothedTemp;
    private double _cpuTempSlope;
    private double _gpuTempSlope;
    private DateTime _lastCpuSampleUtc = DateTime.MinValue;
    private DateTime _lastGpuSampleUtc = DateTime.MinValue;
    private double? _cpuHysteresisTemp;
    private double? _gpuHysteresisTemp;
    private bool _gpuAwake;
    private int _missedCpuReads;
    private int _consecutiveWriteFailures;

    public double CurrentDuty => _currentDuty;
    public double? LastCpuTemperatureC { get; private set; }
    public double? LastGpuTemperatureC => _cachedGpuTemp;
    public bool IsActive => _active;

    public FanController(HardwareService hardware, SettingsService settings)
    {
        _hardware = hardware;
        _settings = settings;
        _timer = new System.Threading.Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>Updates the curve pair used when the scheduler is active.</summary>
    public void SetCurves(IReadOnlyDictionary<int, FanCurve> curves)
    {
        lock (_curveLock)
        {
            bool legacy = _hardware.Capabilities.HasLegacyFanTable;
            FanCurve Normalize(FanCurve? curve)
            {
                if (legacy)
                {
                    var candidate = curve?.Clone() ?? new FanCurve { Points = FanCurve.CreateLegacyDefaultPoints() };
                    return candidate.NormalizeLegacy() ?? new FanCurve { Points = FanCurve.CreateLegacyDefaultPoints() };
                }
                return (curve ?? new FanCurve()).Normalized();
            }
            var cpu = Normalize(curves.TryGetValue(0, out var cpuCurve) ? cpuCurve : null);
            var gpu = curves.TryGetValue(1, out var gpuCurve) && gpuCurve is not null
                ? Normalize(gpuCurve)
                : cpu.Clone();
            _legacyCurves = legacy;
            _cpuCurve = cpu;
            _gpuCurve = gpu;
        }
    }

    /// <summary>Starts active scheduling with the supplied curves.</summary>
    public void Activate(IReadOnlyDictionary<int, FanCurve> curves)
    {
        if (AppEnvironment.IsSafeMode || Volatile.Read(ref _disposed) != 0) return;
        if (!_hardware.Capabilities.HasFanControl) return;
        SetCurves(curves);
        bool locked = false;
        try { locked = _gate.Wait(3000); } catch { }
        if (!locked) return;
        try
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            lock (_stateLock)
            {
                _currentDuty = -1;
                _lastWrittenDuty = -1;
                _missedCpuReads = 0;
                _gpuAwake = false;
                _cpuHysteresisTemp = null;
                _gpuHysteresisTemp = null;
                _cpuSmoothedTemp = null;
                _gpuSmoothedTemp = null;
                _cpuTempSlope = 0;
                _gpuTempSlope = 0;
                _lastCpuSampleUtc = DateTime.MinValue;
                _lastGpuSampleUtc = DateTime.MinValue;
                _consecutiveWriteFailures = 0;
                _lastTickUtc = DateTime.UtcNow;
                _lastModeCheckUtc = DateTime.MinValue;
                _stopRequested = false;
                _deactivatePending = false;
                _active = true;
                try { _timer.Change(TimeSpan.FromMilliseconds(150), TimeSpan.FromMilliseconds(SampleIntervalMs)); } catch { }
            }
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Stops the scheduler, waits for any in-flight tick to finish, then returns the fan
    /// channels to firmware auto control. Serializing with <see cref="_gate"/> prevents a late
    /// C1 manual duty write from overriding the EC fan mode after the user leaves Custom mode.
    /// </summary>
    public void Deactivate()
    {
        lock (_stateLock)
        {
            if (!_active && !_stopRequested && !_deactivatePending) return;
            _deactivatePending = true;
            _stopRequested = true;
            try { _timer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
        }
        if (TryDeactivateOnce()) return;
        ScheduleDeactivateRetry();
    }

    private void ScheduleDeactivateRetry()
    {
        if (Interlocked.Exchange(ref _deactivateRetryPending, 1) != 0) return;
        _ = Task.Run(() =>
        {
            try
            {
                for (int i = 0; i < 40; i++)
                {
                    Thread.Sleep(250);
                    if (Volatile.Read(ref _disposed) != 0) return;
                    bool pending;
                    lock (_stateLock) pending = _deactivatePending;
                    if (!pending) return;
                    if (TryDeactivateOnce()) return;
                }
            }
            finally
            {
                Volatile.Write(ref _deactivateRetryPending, 0);
                bool stillPending;
                lock (_stateLock) stillPending = _deactivatePending;
                if (stillPending && Volatile.Read(ref _disposed) == 0)
                    ScheduleDeactivateRetry();
            }
        });
    }

    private bool TryDeactivateOnce()
    {
        bool pending;
        lock (_stateLock) pending = _deactivatePending;
        if (!pending) return true;
        bool locked = false;
        try { locked = _gate.Wait(1500); } catch { }
        if (!locked) return false;
        try
        {
            lock (_stateLock)
            {
                if (!_deactivatePending) return true; // a new Activate superseded this request
            }
            DeactivateLocked();
            return true;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Must be called while holding <see cref="_gate"/>.</summary>
    private void DeactivateLocked(bool restoreFirmwareAuto = true)
    {
        bool shouldRestore;
        lock (_stateLock)
        {
            shouldRestore = _active || _stopRequested;
            _active = false;
            _stopRequested = false;
            _deactivatePending = false;
            _currentDuty = -1;
            _lastWrittenDuty = -1;
            _currentDuties = [];
            _targetDuties = [];
            _lastWrittenDuties = [];
            _consecutiveWriteFailures = 0;
            try { _timer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
        }
        if (!shouldRestore || !restoreFirmwareAuto) return;
        bool restored = false;
        try { restored = _hardware.RestoreFirmwareFanAutoIfCustom(); } catch { }
        if (!restored)
            AppEnvironment.Log("Active fan scheduler stopped; fan auto restore failed");
    }

    private void Tick()
    {
        bool run;
        lock (_stateLock) run = _active && !_stopRequested;
        if (!run || AppEnvironment.IsSafeMode) return;
        if (Interlocked.Exchange(ref _inTick, 1) != 0) return;
        try
        {
            if (!_gate.Wait(500)) return;
            try
            {
                lock (_stateLock) run = _active && !_stopRequested;
                if (run) TickCore();
            }
            finally { _gate.Release(); }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Fan scheduler tick failed", ex);
        }
        finally
        {
            Volatile.Write(ref _inTick, 0);
        }
    }

    private void TickCore()
    {
        if (!_active || _stopRequested) return;
        if (!_settings.Current.ActiveFanControl) { DeactivateLocked(); return; }
        if (!_hardware.Capabilities.HasFanControl) { DeactivateLocked(); return; }

        var now = DateTime.UtcNow;
        // Verify the EC is still in Custom mode every 3 seconds (handles tray/Fn-key changes).
        if ((now - _lastModeCheckUtc).TotalMilliseconds >= 3000)
        {
            _lastModeCheckUtc = now;
            if (_hardware.GetFanMode() != FanMode.Custom)
            {
                DeactivateLocked();
                return;
            }
        }

        var caps = _hardware.Capabilities;
        // PawnIO IntelMSR first; never poll the EC telemetry package from the 1 s scheduler.
        double? cpuTemp = _hardware.TryReadCpuTemperature(out var msrCpuTemp) ? msrCpuTemp : null;
        if (cpuTemp is null) cpuTemp = _hardware.Os.GetThermalZoneTemperatureC();
        if (cpuTemp is null || cpuTemp < 15 || cpuTemp > 115) cpuTemp = null;

        // GPU temperature is a slow-moving signal; polling every 4 s halves nvidia-smi spawns
        // during background fan control without affecting the 1 s CPU-temperature loop.
        if ((now - _lastGpuPollUtc).TotalMilliseconds >= 4000)
        {
            _lastGpuPollUtc = now;
            var gpuState = caps.HasDiscreteGpu ? _dgpu.GetState() : GpuPowerState.Unknown;
            bool gpuAsleep = caps.HasDiscreteGpu &&
                             gpuState is GpuPowerState.D3Sleep or GpuPowerState.Disabled;
            // Treat an unknown dGPU state as awake: if its temperature cannot be read, the GPU
            // fan must fail towards cooling rather than assuming the GPU is asleep.
            _gpuAwake = caps.HasDiscreteGpu && !gpuAsleep;
            if (gpuAsleep || !caps.HasDiscreteGpu)
            {
                // Never wake a sleeping hybrid dGPU just to read its temperature.
                _cachedGpuTemp = null;
                _gpuSmoothedTemp = null;
                _gpuTempSlope = 0;
                _lastGpuSampleUtc = DateTime.MinValue;
                _gpuHysteresisTemp = null;
            }
            else if (caps.HasNvidiaGpu &&
                     _hardware.Os.TryGetNvidiaTelemetry(out _, out _, out var gpuTemp, out _, out _, out _, out _, out _) &&
                     gpuTemp is >= 15 and <= 115)
            {
                _cachedGpuTemp = gpuTemp;
                double sampleDt = _lastGpuSampleUtc == DateTime.MinValue
                    ? 0
                    : (now - _lastGpuSampleUtc).TotalSeconds;
                _lastGpuSampleUtc = now;
                _gpuSmoothedTemp = UpdateTemperatureFilter(gpuTemp.Value, sampleDt, ref _gpuSmoothedTemp, ref _gpuTempSlope);
            }
            else
            {
                _cachedGpuTemp = null;
                _gpuSmoothedTemp = null;
                _gpuTempSlope = 0;
                _lastGpuSampleUtc = DateTime.MinValue;
            }
        }

        // Without a trustworthy CPU reading the curve must not drive any fan from a guessed
        // value; keep the last output for a short grace period, then hand control back to EC.
        if (cpuTemp is null)
        {
            _missedCpuReads++;
            if (_missedCpuReads >= 4)
            {
                AppEnvironment.Log("Fan scheduler stopped: CPU temperature unavailable");
                DeactivateLocked();
            }
            return;
        }
        _missedCpuReads = 0;
        LastCpuTemperatureC = cpuTemp;
        double cpuSampleDt = _lastCpuSampleUtc == DateTime.MinValue
            ? 0
            : (now - _lastCpuSampleUtc).TotalSeconds;
        _lastCpuSampleUtc = now;
        double cpuSmoothed = UpdateTemperatureFilter(cpuTemp.Value, cpuSampleDt, ref _cpuSmoothedTemp, ref _cpuTempSlope);

        // Asymmetric filtering reacts to rising temperatures faster than falling ones while
        // damping sensor jitter. A trend prediction is only added when the smoothed slope is
        // sustained; 4 °C hysteresis stops duty chatter when temperature hovers near a point.
        // The hard thermal guard below still uses the raw temperature reading.
        double cpuControlTemp = ApplyHysteresis(cpuSmoothed, ref _cpuHysteresisTemp);
        double cpuPrediction = FanControlMathNative.PredictionOffset(_cpuTempSlope);
        double cpuEvalTemp = cpuControlTemp + cpuPrediction;
        double? gpuEvalTemp = null;
        if (_cachedGpuTemp.HasValue)
        {
            double gpuSmoothed = _gpuSmoothedTemp ?? _cachedGpuTemp.Value;
            double gpuControlTemp = ApplyHysteresis(gpuSmoothed, ref _gpuHysteresisTemp);
            double gpuPrediction = FanControlMathNative.PredictionOffset(_gpuTempSlope);
            gpuEvalTemp = gpuControlTemp + gpuPrediction;
        }
        double cpuDuty;
        double gpuDuty;
        lock (_curveLock)
        {
            bool legacy = _legacyCurves;
            cpuDuty = legacy ? _cpuCurve.EvaluateLegacyLinear(cpuEvalTemp) : _cpuCurve.Evaluate(cpuEvalTemp);
            gpuDuty = gpuEvalTemp.HasValue
                ? (legacy ? _gpuCurve.EvaluateLegacyLinear(gpuEvalTemp.Value) : _gpuCurve.Evaluate(gpuEvalTemp.Value))
                : 0;
        }
        // An awake dGPU whose temperature cannot be read must not receive a low duty.
        if (caps.HasGpuFan && _gpuAwake && !_cachedGpuTemp.HasValue) gpuDuty = 100;
        double target = Math.Max(cpuDuty, gpuDuty);

        // Hard thermal guard in case a user curve is too low.
        double maxTemp = Math.Max(cpuTemp.Value, _cachedGpuTemp ?? 0);
        if (maxTemp >= 92) target = 100;
        else if (maxTemp >= 86) target = Math.Max(target, 80);

        double dt = Math.Clamp((now - _lastTickUtc).TotalSeconds, 0.1, 1.5);
        _lastTickUtc = now;
        int count = Math.Clamp(caps.FanCount, 1, 4);
        double[] targets = new double[count];
        for (int i = 0; i < count; i++) targets[i] = target;
        if (count >= 1 && caps.HasCpuFan) targets[0] = MathGuard(cpuDuty, maxTemp);
        if (count >= 2 && caps.HasGpuFan) targets[1] = MathGuard(gpuDuty, maxTemp);
        if (_currentDuties.Length != count || _targetDuties.Length != count)
        {
            _currentDuties = (double[])targets.Clone(); // immediate initial response, no startup lag
            _targetDuties = (double[])targets.Clone();
            _lastWrittenDuties = new double[count];
            for (int i = 0; i < count; i++) _lastWrittenDuties[i] = -1;
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                // A small deadband keeps the target steady when temperature hovers around a
                // curve knee; thermal guard steps bypass it.
                _targetDuties[i] = FanControlMathNative.TargetWithDeadband(_targetDuties[i], targets[i], maxTemp);
            }
            for (int i = 0; i < count; i++)
            {
                _currentDuties[i] = FanControlMathNative.SlewDuty(
                    _currentDuties[i], _targetDuties[i], dt, _cpuTempSlope, _gpuTempSlope, maxTemp);
            }
        }
        int[] rounded = new int[count];
        bool changed = false;
        int minDuty = _legacyCurves ? 0 : FanCurve.MinDutyPercent;
        for (int i = 0; i < count; i++)
        {
            double value = _currentDuties[i];
            if (!double.IsFinite(value)) value = 100;
            rounded[i] = Math.Clamp((int)Math.Round(value), minDuty, 100);
            if (Math.Abs(rounded[i] - _lastWrittenDuties[i]) >= 2.0) changed = true;
        }
        _currentDuty = _currentDuties.Length > 0 ? _currentDuties.Max() : 0;
        if (!_active || _stopRequested) return;
        if (changed)
        {
            if (_hardware.ApplyManualFanDuties(rounded, fromCustomScheduler: true))
            {
                _consecutiveWriteFailures = 0;
                for (int i = 0; i < count; i++) _lastWrittenDuties[i] = rounded[i];
                _lastWrittenDuty = rounded.Max();
            }
            else
            {
                _consecutiveWriteFailures++;
                if (_consecutiveWriteFailures == 1 || _consecutiveWriteFailures % 4 == 0)
                    AppEnvironment.Log($"Fan scheduler write failed ({_consecutiveWriteFailures} consecutive)");
                if (_consecutiveWriteFailures >= 4)
                {
                    AppEnvironment.Log("Fan scheduler stopped: repeated fan duty write failures");
                    DeactivateLocked();
                }
            }
        }
    }

    private static double UpdateTemperatureFilter(double rawC, double dtSeconds, ref double? smoothed, ref double slope) =>
        FanControlMathNative.UpdateTemperatureFilter(rawC, dtSeconds, ref smoothed, ref slope);

    private static double ApplyHysteresis(double temperatureC, ref double? anchorC) =>
        FanControlMathNative.ApplyHysteresis(temperatureC, ref anchorC);

    private static double MathGuard(double curveDuty, double maxTemp) =>
        FanControlMathNative.ThermalGuard(curveDuty, maxTemp);

    public void Dispose() => Dispose(restoreFirmwareAuto: true);

    /// <summary>
    /// Stops the scheduler. <paramref name="restoreFirmwareAuto"/> is false only for an
    /// installer handoff, where the next instance re-adopts the manual duty and a fallback
    /// task restores firmware auto if the app does not come back.
    /// </summary>
    public void Dispose(bool restoreFirmwareAuto)
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (restoreFirmwareAuto)
        {
            // Give the fan channels back to firmware before the process goes away; otherwise a
            // leftover C1 manual duty would keep overriding Auto/Max after COC exits.
            bool needed;
            lock (_stateLock)
            {
                needed = _active || _stopRequested || _deactivatePending;
                if (needed)
                {
                    _deactivatePending = true;
                    _stopRequested = true;
                    try { _timer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
                }
            }
            if (needed && !TryDeactivateOnce())
            {
                // A tick may still be holding the hardware write gate; stop it via the flag and
                // perform one direct best-effort restore before process exit.
                try { _hardware.RestoreFirmwareFanAuto(); } catch { }
            }
        }
        else
        {
            lock (_stateLock)
            {
                _deactivatePending = false;
                _stopRequested = true;
                try { _timer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
            }
            bool locked = false;
            try { locked = _gate.Wait(1500); } catch { }
            if (locked)
            {
                try { DeactivateLocked(restoreFirmwareAuto: false); }
                finally { _gate.Release(); }
            }
            else
            {
                lock (_stateLock) { _active = false; _stopRequested = false; }
            }
        }
        try { _timer.Dispose(); } catch { }
        try { _dgpu.Dispose(); } catch { }
        // Keep _gate alive; a timer callback may still be unwinding during application exit.
    }
}
