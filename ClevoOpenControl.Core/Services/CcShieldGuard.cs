// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Services;

/// <summary>Recheck verified user processes every two seconds and launch hooks less often.</summary>
public sealed class CcShieldGuard : IDisposable
{
    private readonly CcCleanupService _cleanup;
    private readonly SettingsService _settings;
    private readonly System.Threading.Timer _timer;
    private readonly object _gate = new();
    private bool _wanted;
    private bool _disposed;
    private int _generation;
    private int _ticks;
    private int _busy;
    private CcCleanupService.CleanupResult? _lastResult;

    public CcCleanupService.CleanupResult? LastResult => Volatile.Read(ref _lastResult);

    public CcShieldGuard(CcCleanupService cleanup, SettingsService settings)
    {
        _cleanup = cleanup;
        _settings = settings;
        _timer = new System.Threading.Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public bool IsRunning { get { lock (_gate) return _wanted; } }

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || AppEnvironment.IsSafeMode || !_settings.Current.CcShieldEnabled || _wanted) return;
            _generation++;
            _ticks = 0;
            _wanted = _timer.Change(TimeSpan.FromMilliseconds(TelemetryCadence.CcShieldInitialDelayMs), TimeSpan.FromMilliseconds(TelemetryCadence.CcShieldIntervalMs));
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (_disposed || !_wanted) return;
            _wanted = false;
            _generation++;
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    private bool StillWanted(int generation)
    {
        lock (_gate)
            return _wanted && _generation == generation && !AppEnvironment.IsSafeMode && _settings.Current.CcShieldEnabled;
    }

    private void Tick()
    {
        if (Interlocked.Exchange(ref _busy, 1) != 0) return;
        try
        {
            int generation, tick;
            lock (_gate)
            {
                if (!_wanted || _disposed || AppEnvironment.IsSafeMode) return;
                if (!_settings.Current.CcShieldEnabled) { Stop(); return; }
                generation = _generation;
                tick = ++_ticks;
            }
            // No guard lock while waiting for or doing cleanup. The service checks the
            // generation *inside* its operation gate, so an old tick cannot undo a restore.
            var result = _cleanup.GuardPass(tick == 10 || tick % 150 == 0, () => StillWanted(generation));
            Volatile.Write(ref _lastResult, result);
            if (result.Errors.Count > 0) AppEnvironment.Log("CC guard: " + string.Join("; ", result.Errors));
            if (result.StoppedProcesses > 0) AppEnvironment.Log($"CC guard stopped {result.StoppedProcesses} respawned process(es)");
        }
        catch (Exception ex)
        {
            var result = new CcCleanupService.CleanupResult();
            result.Errors.Add("CC guard tick failed: " + ex.Message);
            Volatile.Write(ref _lastResult, result);
            AppEnvironment.Log("CC guard tick failed", ex);
        }
        finally { Volatile.Write(ref _busy, 0); }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _wanted = false;
            _generation++;
            _timer.Dispose();
        }
    }
}
