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
    private static readonly TimeSpan SampleReuseWindow = TimeSpan.FromSeconds(1.5);
    private readonly object _gate = new();
    private readonly PdhCounterQuery _query = new("GPU Engine", "Utilization Percentage");
    private (string Name, double Value)[] _sample = [];
    private DateTime _sampleAtUtc = DateTime.MinValue;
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
            EnsureSampleLocked();
            return _sample.Select(s => s.Name).ToArray();
        }
    }

    private void EnsureSampleLocked()
    {
        if (DateTime.UtcNow - _sampleAtUtc < SampleReuseWindow) return;
        var collected = new List<(string Name, double Value)>();
        if (_query.Read((name, value) => collected.Add((name, value))))
            _sample = collected.ToArray();
        else
            _sample = [];
        _sampleAtUtc = DateTime.UtcNow;
    }

    /// <summary>
    /// Sums utilization per process across matching GPU Engine instances, clamped to 0..100.
    /// </summary>
    public IReadOnlyDictionary<int, double> SampleProcessUtilization(Func<string, bool> instanceFilter)
    {
        lock (_gate)
        {
            if (_disposed) return new Dictionary<int, double>();
            EnsureSampleLocked();
            var result = new Dictionary<int, double>();
            foreach (var (name, value) in _sample)
            {
                if (value <= 0 || !instanceFilter(name)) continue;
                int pid = ParsePid(name);
                if (pid <= 4) continue;
                result[pid] = result.TryGetValue(pid, out var sum) ? sum + value : value;
            }
            foreach (int pid in result.Keys.ToList())
                result[pid] = Math.Clamp(result[pid], 0, 100);
            return result;
        }
    }

    private static int ParsePid(string instance)
    {
        if (!instance.StartsWith("pid_", StringComparison.OrdinalIgnoreCase)) return 0;
        int end = instance.IndexOf('_', 4);
        if (end <= 4) return 0;
        return int.TryParse(instance.AsSpan(4, end - 4), out int pid) ? pid : 0;
    }

    /// <summary>
    /// Returns the maximum utilization among matching GPU Engine instances, or null when no
    /// matching instance exists or the counters cannot be read. The value is clamped to 0..100.
    /// </summary>
    public double? SampleMaxUtilization(Func<string, bool> instanceFilter)
    {
        lock (_gate)
        {
            if (_disposed) return null;
            EnsureSampleLocked();
            double max = 0;
            bool accessible = false;
            foreach (var (name, value) in _sample)
            {
                if (!instanceFilter(name)) continue;
                accessible = true;
                if (value > max) max = value;
            }
            return accessible ? Math.Clamp(max, 0, 100) : null;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _sample = [];
            try { _query.Dispose(); } catch { }
        }
    }
}
