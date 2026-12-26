// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Samples the Windows "GPU Engine" utilization counters per engine instance. A single PDH
/// wildcard query replaces hundreds of per-instance PerformanceCounter objects, keeping
/// polling cheap on systems with many GPU engine instances.
/// </summary>
internal sealed class GpuPerfCounterSampler : IDisposable
{
    private readonly object _gate = new();
    private readonly PdhCounterQuery _query = new("GPU Engine", "Utilization Percentage");
    // Keep all adapters in the same sample. Filters are read-only and run after collection.
    private readonly List<(string Name, double Value)> _sample = [];
    private long _nextSampleMs;
    private bool _disposed;

    /// <summary>
    /// Returns the GPU Engine instance names from a recent sample so callers can discover
    /// process IDs without enumerating the performance category a second time.
    /// </summary>
    public string[] GetCachedInstanceNames()
    {
        lock (_gate)
        {
            if (_disposed) return [];
            EnsureSampleLocked(out _);
            return _sample.Select(s => s.Name).ToArray();
        }
    }

    private void EnsureSampleLocked(out bool warmingUp)
    {
        warmingUp = false;
        if (Environment.TickCount64 < _nextSampleMs) return;
        _sample.Clear();
        bool ok = _query.Read((name, value) => _sample.Add((name, value)), out warmingUp);
        if (!ok) _sample.Clear();
        // PDH already guards the baseline interval. Don't turn a prime into a cached failure.
        _nextSampleMs = warmingUp ? 0 : Environment.TickCount64 +
            (ok ? TelemetryCadence.GpuCounterMs : TelemetryCadence.GpuCounterFailureMs);
    }

    /// <summary>
    /// Sums utilization per process across matching GPU Engine instances, clamped to 0..100.
    /// </summary>
    public IReadOnlyDictionary<int, double> SampleProcessUtilization(Func<string, bool> instanceFilter)
    {
        lock (_gate)
        {
            if (_disposed) return new Dictionary<int, double>();
            EnsureSampleLocked(out _);
            var result = new Dictionary<int, double>();
            foreach (var (name, value) in _sample)
            {
                if (!instanceFilter(name)) continue;
                int pid = GpuRulesNative.ParsePerfCounterPid(name);
                if (pid <= 4) continue;
                result[pid] = result.TryGetValue(pid, out var sum) ? sum + value : value;
            }
            foreach (int pid in result.Keys.ToList())
                result[pid] = GpuRulesNative.ClampPercent(result[pid]);
            return result;
        }
    }

    /// <summary>
    /// Returns the maximum utilization among matching GPU Engine instances, or null when no
    /// matching instance exists or the counters cannot be read. The value is clamped to 0..100.
    /// </summary>
    public double? SampleMaxUtilization(Func<string, bool> instanceFilter) => SampleMaxUtilization(instanceFilter, out _);

    internal double? SampleMaxUtilization(Func<string, bool> instanceFilter, out bool warmingUp)
    {
        lock (_gate)
        {
            warmingUp = false;
            if (_disposed) return null;
            EnsureSampleLocked(out warmingUp);
            var max = FindMaximum(_sample, instanceFilter);
            return max.HasValue ? GpuRulesNative.ClampPercent(max.Value) : null;
        }
    }

    internal static double? FindMaximum(List<(string Name, double Value)> sample, Func<string, bool> instanceFilter)
    {
        double? max = null;
        foreach (var (name, value) in sample)
        {
            if (instanceFilter(name) && (!max.HasValue || value > max.Value)) max = value;
        }
        return max;
    }

    internal void ExpireSample()
    {
        // Force a new collection on wake without destroying the rate baseline shared with the NPU.
        lock (_gate) _nextSampleMs = 0;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _sample.Clear();
            try { _query.Dispose(); } catch { }
        }
    }
}
