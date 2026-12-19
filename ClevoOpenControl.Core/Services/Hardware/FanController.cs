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
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly DgpuPowerService _dgpu = new();

    private const int SampleIntervalMs = 1000;
    private const double HysteresisBandC = 4.0;
    private const double TempAttackAlpha = 0.45;
    private const double TempReleaseAlpha = 0.15;
    private const double MaxSlopeCPerSecond = 6.0;
    private const double PredictionSeconds = 0.5;
    private const double PredictionMinSlopeCPerSecond = 0.5;
    private const double TargetDutyDeadbandPercent = 2.5;
    private FanCurve _cpuCurve = new();
    private FanCurve _gpuCurve = new();
    private volatile bool _active;
    private volatile bool _stopRequested;
    private int _disposed;
    private int _inTick;
    private int _generation;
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
            var cpu = curves.TryGetValue(0, out var cpuCurve) && cpuCurve is not null
                ? cpuCurve.Normalized()
                : new FanCurve().Normalized();
            var gpu = curves.TryGetValue(1, out var gpuCurve) && gpuCurve is not null
                ? gpuCurve.Normalized()
                : cpu.Clone();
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
            _generation++;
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
            _active = true;
            try { _timer.Change(TimeSpan.FromMilliseconds(150), TimeSpan.FromMilliseconds(SampleIntervalMs)); } catch { }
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
        if (!_active && !_stopRequested) return;
        int generation = Volatile.Read(ref _generation);
        if (TryDeactivateOnce(generation)) return;
        if (Interlocked.Exchange(ref _deactivateRetryPending, 1) != 0) return;
        _ = Task.Run(() =>
        {
            try
            {
                for (int i = 0; i < 20; i++)
                {
                    Thread.Sleep(250);
                    if (Volatile.Read(ref _generation) != generation) return;
                    if (TryDeactivateOnce(generation)) return;
                }
            }
            finally { Volatile.Write(ref _deactivateRetryPending, 0); }
        });
    }

    private bool TryDeactivateOnce(int generation)
    {
        _stopRequested = true;
        try { _timer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
        bool locked = false;
        try { locked = _gate.Wait(1500); } catch { }
        if (!locked) return false;
        try
        {
            if (Volatile.Read(ref _generation) == generation) DeactivateLocked();
            _stopRequested = false;
            return true;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Must be called while holding <see cref="_gate"/>.</summary>
    private void DeactivateLocked(bool restoreFirmwareAuto = true)
    {
        if (!_active) return;
        _active = false;
        _currentDuty = -1;
        _lastWrittenDuty = -1;
        _currentDuties = [];
        _targetDuties = [];
        _lastWrittenDuties = [];
        _consecutiveWriteFailures = 0;
        if (!restoreFirmwareAuto) return;
        bool restored = false;
        try { restored = _hardware.RestoreFirmwareFanAuto(); } catch { }
        if (!restored)
            AppEnvironment.Log("Active fan scheduler stopped; fan auto restore failed");
    }

    private void Tick()
    {
        if (!_active || _stopRequested || AppEnvironment.IsSafeMode) return;
        if (Interlocked.Exchange(ref _inTick, 1) != 0) return;
        try
        {
            if (!_gate.Wait(500)) return;
            try
            {
                if (_active && !_stopRequested) TickCore();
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
        double cpuPrediction = _cpuTempSlope >= PredictionMinSlopeCPerSecond
            ? Math.Min(MaxSlopeCPerSecond, _cpuTempSlope) * PredictionSeconds
            : 0;
        double cpuEvalTemp = cpuControlTemp + cpuPrediction;
        double? gpuEvalTemp = null;
        if (_cachedGpuTemp.HasValue)
        {
            double gpuSmoothed = _gpuSmoothedTemp ?? _cachedGpuTemp.Value;
            double gpuControlTemp = ApplyHysteresis(gpuSmoothed, ref _gpuHysteresisTemp);
            double gpuPrediction = _gpuTempSlope >= PredictionMinSlopeCPerSecond
                ? Math.Min(MaxSlopeCPerSecond, _gpuTempSlope) * PredictionSeconds
                : 0;
            gpuEvalTemp = gpuControlTemp + gpuPrediction;
        }
        double cpuDuty;
        double gpuDuty;
        lock (_curveLock)
        {
            cpuDuty = _cpuCurve.Evaluate(cpuEvalTemp);
            gpuDuty = gpuEvalTemp.HasValue ? _gpuCurve.Evaluate(gpuEvalTemp.Value) : 0;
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
        double risingSlope = Math.Max(0, Math.Max(_cpuTempSlope, _gpuTempSlope));
        double upRate = 25.0 + Math.Min(20.0, risingSlope * 8.0);
        double downRate = maxTemp >= 80 ? 2.5 : 4.5;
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
            bool guardActive = maxTemp >= 86;
            for (int i = 0; i < count; i++)
            {
                // A small deadband keeps the target steady when temperature hovers around a
                // curve knee; thermal guard steps bypass it.
                if (guardActive || Math.Abs(targets[i] - _targetDuties[i]) >= TargetDutyDeadbandPercent)
                    _targetDuties[i] = targets[i];
            }
            for (int i = 0; i < count; i++)
            {
                double cur = _currentDuties[i];
                double diff = _targetDuties[i] - cur;
                double rate = diff > 0
                    ? (guardActive ? Math.Max(60.0, upRate) : upRate)
                    : downRate; // % per second: responsive rise, gentle fall
                double maxStep = rate * dt;
                _currentDuties[i] = Math.Clamp(cur + Math.Clamp(diff, -maxStep, maxStep), 0, 100);
            }
        }
        int[] rounded = new int[count];
        bool changed = false;
        for (int i = 0; i < count; i++)
        {
            double value = _currentDuties[i];
            if (!double.IsFinite(value)) value = 100;
            rounded[i] = Math.Clamp((int)Math.Round(value), FanCurve.MinDutyPercent, 100);
            if (Math.Abs(rounded[i] - _lastWrittenDuties[i]) >= 2.0) changed = true;
        }
        _currentDuty = _currentDuties.Length > 0 ? _currentDuties.Max() : 0;
        if (!_active || _stopRequested) return;
        if (changed)
        {
            if (_hardware.ApplyManualFanDuties(rounded))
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

    private static double UpdateTemperatureFilter(double rawC, double dtSeconds, ref double? smoothed, ref double slope)
    {
        if (smoothed is null)
        {
            smoothed = rawC;
            slope = 0;
            return rawC;
        }
        double previous = smoothed.Value;
        double alpha = rawC > previous ? TempAttackAlpha : TempReleaseAlpha;
        double next = previous + alpha * (rawC - previous);
        smoothed = next;
        if (dtSeconds > 0.05)
        {
            double instant = Math.Clamp((next - previous) / dtSeconds, -MaxSlopeCPerSecond, MaxSlopeCPerSecond);
            slope = slope * 0.6 + instant * 0.4;
            // Never keep a positive prediction while the reading is already falling.
            if (rawC <= previous && slope > 0) slope = 0;
        }
        return next;
    }

    private static double ApplyHysteresis(double temperatureC, ref double? anchorC)
    {
        if (anchorC is null || temperatureC > anchorC.Value) anchorC = temperatureC;
        else if (temperatureC <= anchorC.Value - HysteresisBandC) anchorC = temperatureC;
        return anchorC.Value;
    }

    private static double MathGuard(double curveDuty, double maxTemp)
    {
        double duty = curveDuty;
        if (maxTemp >= 92) duty = 100;
        else if (maxTemp >= 86) duty = Math.Max(duty, 80);
        return Math.Clamp(duty, 0, 100);
    }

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
            try { Deactivate(); } catch { }
        }
        else
        {
            _stopRequested = true;
            try { _timer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
            bool locked = false;
            try { locked = _gate.Wait(1500); } catch { }
            if (locked)
            {
                try { DeactivateLocked(restoreFirmwareAuto: false); }
                finally { _gate.Release(); }
            }
        }
        _active = false;
        try { _timer.Dispose(); } catch { }
        try { _dgpu.Dispose(); } catch { }
        // Keep _gate alive; a timer callback may still be unwinding during application exit.
    }
}
