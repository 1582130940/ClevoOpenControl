// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services;

/// <summary>
/// Lightweight guard that keeps Control Center processes terminated while the CC shield is
/// enabled. The startup shield already stops CC and disables its launch hooks; this guard
/// covers packages or launchers that re-spawn a CC process during the current session.
/// Process checks are cheap and run every 2 seconds; startup hook cleanup is re-applied only
/// occasionally so logon startup and fan control activation are never blocked by it.
/// </summary>
public sealed class CcShieldGuard : IDisposable
{
    private readonly CcCleanupService _cleanup;
    private readonly SettingsService _settings;
    private readonly System.Threading.Timer _timer;
    private volatile bool _wanted;
    private int _disposed;
    private int _ticks;

    public CcShieldGuard(CcCleanupService cleanup, SettingsService settings)
    {
        _cleanup = cleanup;
        _settings = settings;
        _timer = new System.Threading.Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public bool IsRunning => _wanted;

    public void Start()
    {
        if (AppEnvironment.IsSafeMode || Volatile.Read(ref _disposed) != 0) return;
        _wanted = true;
        _ticks = 0;
        try { _timer.Change(TimeSpan.FromMilliseconds(1500), TimeSpan.FromSeconds(2)); } catch { }
    }

    public void Stop()
    {
        _wanted = false;
        try { _timer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
    }

    private void Tick()
    {
        if (!_wanted || Volatile.Read(ref _disposed) != 0 || AppEnvironment.IsSafeMode) return;
        try
        {
            if (!_settings.Current.CcShieldEnabled) { Stop(); return; }
            int tick = Interlocked.Increment(ref _ticks);

            // Repeat only the hook/task cleanup after Explorer and logon items have settled
            // (about 20 seconds after start) and then every 5 minutes.
            if (tick == 10 || tick % 150 == 0)
            {
                var result = _cleanup.ApplyShieldHooks();
                if (result.Errors.Count > 0)
                    AppEnvironment.Log("CC guard shield errors: " + string.Join("; ", result.Errors));
            }

            // Cheap name scan every tick; full path scan only every ~30 s so renamed helpers
            // are still caught without opening every process module every 2 seconds.
            bool fullScan = tick == 10 || tick % 15 == 0;
            int stopped = _cleanup.StopProcessesOnly(includePathScan: fullScan);
            if (stopped > 0) AppEnvironment.Log($"CC guard stopped {stopped} respawned process(es)");
        }
        catch (Exception ex) { AppEnvironment.Log("CC guard tick failed", ex); }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _wanted = false;
        try { _timer.Dispose(); } catch { }
    }
}
