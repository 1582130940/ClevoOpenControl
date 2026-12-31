// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>One schedule, with independent filter, hysteresis and ramp state per physical EC slot.</summary>
internal sealed class FanSchedulerRules
{
    internal const int SampleLifetimeMs = 4000;
    private readonly Channel[] _channels;
    private long? _lastSampleMs;

    private sealed class Channel(int slot, FanCurve curve)
    {
        internal readonly int Slot = slot;
        private double? _smoothed;
        private double? _anchor;
        private double _slope;
        private double _target;
        private double _current;

        internal int Evaluate(double raw, double hottest, double dt)
        {
            bool first = !_smoothed.HasValue;
            double filtered = FanControlMathNative.UpdateTemperatureFilter(raw, dt, ref _smoothed, ref _slope);
            double control = FanControlMathNative.ApplyHysteresis(filtered, ref _anchor) +
                             FanControlMathNative.PredictionOffset(_slope);
            double duty = curve.Points.Count == FanCurve.LegacyPointCount
                ? curve.EvaluateLegacyLinear(control) : curve.Evaluate(control);
            duty = Guard(duty, hottest);
            _target = first ? duty : FanControlMathNative.TargetWithDeadband(_target, duty, hottest);
            _current = first ? duty : FanControlMathNative.SlewDuty(
                _current, _target, Math.Clamp(dt, 0.1, 1.5), _slope, 0, hottest);
            // A hard floor must survive both slew limiting and rounding, including on classic ECs.
            _current = Guard(_current, hottest);
            return (int)Math.Round(_current);
        }

        // A present GPU without a usable temperature must not keep a low duty. Bypass the
        // filter, curve and slew limit until a real reading returns.
        internal int ForceFull()
        {
            _smoothed = null;
            _anchor = null;
            _slope = 0;
            _target = _current = 100;
            return 100;
        }
    }

    private FanSchedulerRules(Channel[] channels)
    {
        _channels = channels;
    }

    internal static FanSchedulerRules? Create(FanLayout layout, IReadOnlyDictionary<int, FanCurve> curves,
        IReadOnlyDictionary<int, FanCurve>? liveLegacy)
    {
        if (!layout.CanSchedule || curves is null || curves.Count == 0) return null;

        var channels = new List<Channel>(4);
        foreach (int slot in FanLayout.Slots(layout.ManualMask))
        {
            if (!curves.TryGetValue(slot, out var saved) || saved is null) return null;
            bool hasTable = (layout.FirmwareMask & (1 << slot)) != 0;
            FanCurve? curve;
            if (layout.IsLegacy && hasTable)
            {
                if (liveLegacy is null || !liveLegacy.TryGetValue(slot, out var live) || live is null) return null;
                curve = saved?.WithLegacyEndpoints(live);
                if (curve is null) return null;
            }
            else
            {
                // A physical slot must have its own supplied curve. Never synthesize one
                // for a failed package read or substitute the neighboring GPU's profile.
                if (!AppSettings.UsableCurve(saved, false)) return null;
                curve = saved.Normalized();
            }
            channels.Add(new Channel(slot, curve));
        }
        return new FanSchedulerRules(channels.ToArray());
    }

    // Enumeration order does not identify an EC thermal channel. With conflicting
    // device states the scheduler cannot safely assign temperatures to individual GPUs.
    internal static bool TrySleepState(IEnumerable<GpuPowerState> states, out bool sleeping)
    {
        sleeping = false;
        bool awake = false, unknown = false;
        foreach (var state in states)
        {
            sleeping |= state is GpuPowerState.D3Sleep or GpuPowerState.Disabled;
            awake |= state == GpuPowerState.Active;
            unknown |= state == GpuPowerState.Unknown;
        }
        return !sleeping || (!awake && !unknown);
    }

    internal static bool IsFresh(long sampleMs, long nowMs) => nowMs - sampleMs is >= 0 and < SampleLifetimeMs;
    internal bool HasFreshSample(long nowMs) => _lastSampleMs is long last && IsFresh(last, nowMs);

    internal static double? Temperature(double? value) => value is >= 15 and <= 115 ? value : null;

    private static double Guard(double duty, double hottest) =>
        !double.IsFinite(duty) || hottest >= FanCurve.ThermalFullDutyC ? 100 :
            Math.Max(FanCurve.MinDutyPercent, FanControlMathNative.ThermalGuard(duty, hottest));

    /// <summary>Missing readings never become zero. The caller can hold, but not renew, the last good output.</summary>
    internal int[]? Evaluate(FanStatus status, bool gpuSleeping, long sampleMs, int softwareOffset = 0,
        bool guardMissingGpu = false, bool crossFanAssist = true)
    {
        double? cpu = Temperature(status.CpuTemperatureC);
        double? gpu = gpuSleeping ? null : Temperature(status.GpuTemperatureC);
        double? gpu2 = gpuSleeping ? null : Temperature(status.Gpu2TemperatureC);
        double? sys = Temperature(status.SysTemperatureC);
        double hottest = Math.Max(Math.Max(cpu ?? 0, gpu ?? 0), Math.Max(gpu2 ?? 0, sys ?? 0));
        // Only the selected sleeping dGPU may use the CPU reading. When both slots exist,
        // GPU2 is a separate sensor whose power state cannot be inferred from GPU1.
        Span<double?> sensors = [cpu, gpuSleeping ? cpu : gpu, gpuSleeping ? cpu : gpu2, sys];
        foreach (var channel in _channels)
        {
            if (sensors[channel.Slot].HasValue) continue;
            // An awake GPU with no usable reading is still cooled; only an absent or
            // intentionally sleeping GPU falls back to the CPU curve.
            if (guardMissingGpu && channel.Slot is 1 or 2) continue;
            // Never hold low duties during the grace period if another sensor is already hot.
            if (hottest >= 86) _lastSampleMs = null;
            return null;
        }

        double dt = _lastSampleMs is long last ? (sampleMs - last) / 1000.0 : 0;
        var duties = new int[_channels.Length];
        for (int i = 0; i < _channels.Length; i++)
        {
            var channel = _channels[i];
            bool unverifiedGpu = guardMissingGpu && channel.Slot is 1 or 2 && !sensors[channel.Slot].HasValue;
            int target = unverifiedGpu ? channel.ForceFull()
                : channel.Evaluate(sensors[channel.Slot]!.Value, hottest, dt);
            duties[i] = SettingRanges.FanCurveDuty.Clamp(target + SettingRanges.FanOffsetPercent.Clamp(softwareOffset));
        }
        if (crossFanAssist) ApplyCrossFanAssist(duties, hottest);
        _lastSampleMs = sampleMs;
        return duties;
    }

    internal static void ApplyCrossFanAssist(int[] duties, double hottest = 0)
    {
        if (duties.Length < 2) return;
        int peak = 0;
        for (int i = 0; i < duties.Length; i++)
            if (duties[i] > peak) peak = duties[i];
        if (peak <= 45) return;
        double t = Math.Clamp((peak - 45.0) / 55.0, 0.0, 1.0);
        double ratio = 0.65 + 0.25 * t;
        if (hottest >= 80) ratio = Math.Max(ratio, 0.85);
        else if (hottest >= 75) ratio = Math.Max(ratio, 0.75);
        int floor = (int)Math.Round(peak * ratio, MidpointRounding.ToEven);
        for (int i = 0; i < duties.Length; i++)
            duties[i] = Math.Clamp(Math.Max(duties[i], floor), FanCurve.MinDutyPercent, 100);
    }
}
