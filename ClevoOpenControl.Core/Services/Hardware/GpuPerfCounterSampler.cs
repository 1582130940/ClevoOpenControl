// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Samples the Windows "GPU Engine" utilization counters per engine instance while keeping
/// each PerformanceCounter alive between polls. A rate counter needs two reads before it
/// returns a percentage; creating a new counter and calling NextValue once always returns 0.
/// The same counter instances serve GPU usage and neural engine (NPU) usage.
/// </summary>
internal sealed class GpuPerfCounterSampler : IDisposable
{
    private const string CategoryName = "GPU Engine";
    private const string CounterName = "Utilization Percentage";
    private static readonly TimeSpan InstanceCacheLifetime = TimeSpan.FromSeconds(4);
    private readonly object _gate = new();
    private readonly Dictionary<string, PerformanceCounter> _counters = new(StringComparer.OrdinalIgnoreCase);
    private string[] _instances = [];
    private DateTime _instancesAtUtc = DateTime.MinValue;
    private bool _disposed;

    /// <summary>
    /// Returns the cached GPU Engine instance names (refreshed at most every 4 s) so callers
    /// can discover process IDs without enumerating the performance category a second time.
    /// </summary>
    public string[] GetCachedInstanceNames()
    {
        lock (_gate)
        {
            if (_disposed) return [];
            EnsureInstancesLocked();
            return _instances;
        }
    }

    private void EnsureInstancesLocked()
    {
        if (_instances.Length != 0 && DateTime.UtcNow - _instancesAtUtc < InstanceCacheLifetime) return;
        try
        {
            _instances = new PerformanceCounterCategory(CategoryName).GetInstanceNames();
            _instancesAtUtc = DateTime.UtcNow;
        }
        catch { }
    }

    /// <summary>
    /// Sums utilization per process across matching GPU Engine instances. Newly created rate
    /// counters are primed and given a short sampling window so the first call still returns
    /// a usable reading. The returned values are clamped to 0..100 per process.
    /// </summary>
    public IReadOnlyDictionary<int, double> SampleProcessUtilization(Func<string, bool> instanceFilter)
    {
        lock (_gate)
        {
            if (_disposed) return new Dictionary<int, double>();
            EnsureInstancesLocked();
            if (_instances.Length == 0) return new Dictionary<int, double>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var matching = new List<PerformanceCounter>();
            bool primed = false;
            foreach (string instance in _instances)
            {
                if (!instanceFilter(instance)) continue;
                seen.Add(instance);
                if (_counters.TryGetValue(instance, out var existing))
                {
                    matching.Add(existing);
                    continue;
                }
                try
                {
                    var counter = new PerformanceCounter(CategoryName, CounterName, instance, readOnly: true);
                    _ = counter.NextValue();
                    _counters[instance] = counter;
                    matching.Add(counter);
                    primed = true;
                }
                catch { }
            }
            if (primed && matching.Count > 0) Thread.Sleep(220);
            if (_counters.Count > 0)
            {
                foreach (string stale in _counters.Keys.Where(k => !seen.Contains(k)).ToList())
                    RemoveLocked(stale);
            }
            var result = new Dictionary<int, double>();
            foreach (var counter in matching)
            {
                try
                {
                    double value = counter.NextValue();
                    if (!double.IsFinite(value) || value <= 0) continue;
                    int pid = ParsePid(counter.InstanceName);
                    if (pid <= 4) continue;
                    result[pid] = result.TryGetValue(pid, out var sum) ? sum + value : value;
                }
                catch { }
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
    /// matching instance exists or the counters cannot be read. A newly seen instance is primed
    /// and reports 0 until the next sample; the returned value is always clamped to 0..100.
    /// </summary>
    public double? SampleMaxUtilization(Func<string, bool> instanceFilter)
    {
        lock (_gate)
        {
            if (_disposed) return null;
            EnsureInstancesLocked();
            if (_instances.Length == 0) return null;
            string[] instances = _instances;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            double max = 0;
            bool accessible = false;
            foreach (string instance in instances)
            {
                if (!instanceFilter(instance)) continue;
                seen.Add(instance);
                if (_counters.TryGetValue(instance, out var existing))
                {
                    try
                    {
                        double value = existing.NextValue();
                        if (double.IsFinite(value) && value >= 0)
                        {
                            max = Math.Max(max, value);
                            accessible = true;
                        }
                    }
                    catch
                    {
                        RemoveLocked(instance);
                    }
                    continue;
                }

                try
                {
                    // Prime the rate counter; the next poll returns the real percentage.
                    var counter = new PerformanceCounter(CategoryName, CounterName, instance, readOnly: true);
                    _ = counter.NextValue();
                    _counters[instance] = counter;
                    accessible = true;
                }
                catch { }
            }

            if (_counters.Count > 0)
            {
                foreach (string stale in _counters.Keys.Where(k => !seen.Contains(k)).ToList())
                    RemoveLocked(stale);
            }
            return accessible ? Math.Clamp(max, 0, 100) : null;
        }
    }

    private void RemoveLocked(string instance)
    {
        if (!_counters.Remove(instance, out var counter)) return;
        try { counter.Dispose(); } catch { }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var counter in _counters.Values)
            {
                try { counter.Dispose(); } catch { }
            }
            _counters.Clear();
        }
    }
}
