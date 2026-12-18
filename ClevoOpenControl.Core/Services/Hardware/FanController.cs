// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Low-latency active fan scheduler for Custom fan mode.
/// Polls temperatures every 500 ms, evaluates the smooth PCHIP fan curves and applies a
/// slew-limited duty target. This avoids the 1–2 second lag of the original Control Center
/// polling loop while keeping fan speed transitions smooth (fast rise, gentle fall).
/// </summary>
public sealed class FanController : IDisposable
{
    private readonly HardwareService _hardware;
    private readonly SettingsService _settings;
    private readonly System.Threading.Timer _timer;
    private readonly object _curveLock = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly DgpuPowerService _dgpu = new();

    private const double HysteresisBandC = 3.0;
    private FanCurve _cpuCurve = new();
    private FanCurve _gpuCurve = new();
    private volatile bool _active;
    private volatile bool _stopRequested;
    private int _disposed;
    private int _inTick;

    private double _currentDuty = -1;
    private double _lastWrittenDuty = -1;
    private double[] _currentDuties = [];
    private double[] _lastWrittenDuties = [];
    private DateTime _lastTickUtc = DateTime.UtcNow;
    private DateTime _lastGpuPollUtc = DateTime.MinValue;
    private DateTime _lastModeCheckUtc = DateTime.MinValue;
    private double? _cachedGpuTemp;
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
        _currentDuty = -1;
        _lastWrittenDuty = -1;
        _missedCpuReads = 0;
        _gpuAwake = false;
        _cpuHysteresisTemp = null;
        _gpuHysteresisTemp = null;
        _consecutiveWriteFailures = 0;
        _lastTickUtc = DateTime.UtcNow;
        _lastModeCheckUtc = DateTime.MinValue;
        _stopRequested = false;
        _active = true;
        try { _timer.Change(TimeSpan.FromMilliseconds(120), TimeSpan.FromMilliseconds(500)); } catch { }
    }

    /// <summary>
    /// Stops the scheduler, waits for any in-flight tick to finish, then returns the fan
    /// channels to firmware auto control. Serializing with <see cref="_gate"/> prevents a late
    /// C1 manual duty write from overriding the EC fan mode after the user leaves Custom mode.
    /// </summary>
    public void Deactivate()
    {
        if (!_active && !_stopRequested) return;
        _stopRequested = true;
        try { _timer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
        bool locked = false;
        try
        {
            try { locked = _gate.Wait(1500); } catch { locked = false; }
            DeactivateLocked();
        }
        finally
        {
            if (locked) _gate.Release();
            _stopRequested = false;
        }
    }

    /// <summary>Must be called while holding <see cref="_gate"/>.</summary>
    private void DeactivateLocked()
    {
        if (!_active) return;
        _active = false;
        _currentDuty = -1;
        _lastWrittenDuty = -1;
        _currentDuties = [];
        _lastWrittenDuties = [];
        _consecutiveWriteFailures = 0;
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
        // PawnIO IntelMSR first; never poll the EC telemetry package from the 500 ms scheduler.
        double? cpuTemp = _hardware.TryReadCpuTemperature(out var msrCpuTemp) ? msrCpuTemp : null;
        if (cpuTemp is null) cpuTemp = _hardware.Os.GetThermalZoneTemperatureC();
        if (cpuTemp is null || cpuTemp < 15 || cpuTemp > 115) cpuTemp = null;

        if ((now - _lastGpuPollUtc).TotalMilliseconds >= 2000)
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
                _gpuHysteresisTemp = null;
            }
            else if (caps.HasNvidiaGpu &&
                     _hardware.Os.TryGetNvidiaTelemetry(out _, out _, out var gpuTemp, out _, out _, out _, out _, out _) &&
                     gpuTemp is >= 15 and <= 115)
            {
                _cachedGpuTemp = gpuTemp;
            }
            else
            {
                _cachedGpuTemp = null;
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

        // Runtime hysteresis: rising temperatures act immediately, while a small cool-down
        // must cross a 3 °C band before the curve target drops. This prevents duty chatter from
        // sensor noise around a breakpoint; the thermal guard below still uses the real temps.
        double cpuControlTemp = ApplyHysteresis(cpuTemp.Value, ref _cpuHysteresisTemp);
        double? gpuControlTemp = _cachedGpuTemp.HasValue
            ? ApplyHysteresis(_cachedGpuTemp.Value, ref _gpuHysteresisTemp)
            : null;
        double cpuDuty;
        double gpuDuty;
        lock (_curveLock)
        {
            cpuDuty = _cpuCurve.Evaluate(cpuControlTemp);
            gpuDuty = gpuControlTemp.HasValue ? _gpuCurve.Evaluate(gpuControlTemp.Value) : 0;
        }
        // An awake dGPU whose temperature cannot be read must not receive a low duty.
        if (caps.HasGpuFan && _gpuAwake && !_cachedGpuTemp.HasValue) gpuDuty = 100;
        double target = Math.Max(cpuDuty, gpuDuty);

        // Hard thermal guard in case a user curve is too low.
        double maxTemp = Math.Max(cpuTemp ?? 0, _cachedGpuTemp ?? 0);
        if (maxTemp >= 92) target = 100;
        else if (maxTemp >= 86) target = Math.Max(target, 80);

        double dt = Math.Clamp((now - _lastTickUtc).TotalSeconds, 0.1, 1.5);
        _lastTickUtc = now;
        int count = Math.Clamp(caps.FanCount, 1, 4);
        double[] targets = new double[count];
        for (int i = 0; i < count; i++) targets[i] = target;
        if (count >= 1 && caps.HasCpuFan) targets[0] = mathGuard(cpuDuty, maxTemp);
        if (count >= 2 && caps.HasGpuFan) targets[1] = mathGuard(gpuDuty, maxTemp);
        if (_currentDuties.Length != count)
        {
            _currentDuties = (double[])targets.Clone(); // immediate initial response, no startup lag
            _lastWrittenDuties = new double[count];
            for (int i = 0; i < count; i++) _lastWrittenDuties[i] = -1;
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                double cur = _currentDuties[i];
                double diff = targets[i] - cur;
                double rate = diff > 0 ? 85.0 : 12.0; // % per second: fast rise, gentle fall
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
            if (Math.Abs(rounded[i] - _lastWrittenDuties[i]) >= 1.0) changed = true;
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

    private static double ApplyHysteresis(double temperatureC, ref double? anchorC)
    {
        if (anchorC is null || temperatureC > anchorC.Value) anchorC = temperatureC;
        else if (temperatureC <= anchorC.Value - HysteresisBandC) anchorC = temperatureC;
        return anchorC.Value;
    }

    private static double mathGuard(double curveDuty, double maxTemp)
    {
        double duty = curveDuty;
        if (maxTemp >= 92) duty = 100;
        else if (maxTemp >= 86) duty = Math.Max(duty, 80);
        return Math.Clamp(duty, 0, 100);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        // Give the fan channels back to firmware before the process goes away; otherwise a
        // leftover C1 manual duty would keep overriding Auto/Max after COC exits.
        try { Deactivate(); } catch { }
        _active = false;
        try { _timer.Dispose(); } catch { }
        // Keep _gate alive; a timer callback may still be unwinding during application exit.
    }
}
