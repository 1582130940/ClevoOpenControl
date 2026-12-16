// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services;

/// <summary>
/// Lightweight guard that keeps Control Center processes terminated while the CC shield is
/// enabled. The startup shield already stops CC and disables its launch hooks; this guard
/// covers packages or launchers that re-spawn a CC process during the current session.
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
        try { _timer.Change(TimeSpan.FromMilliseconds(1200), TimeSpan.FromSeconds(2)); } catch { }
    }

    public void Stop()
    {
        _wanted = false;
        try { _timer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
    }

    private void Tick()
    {
        if (!_wanted || AppEnvironment.IsSafeMode) return;
        try
        {
            if (!_settings.Current.CcShieldEnabled) { Stop(); return; }
            int tick = Interlocked.Increment(ref _ticks);
            // Windows may start packaged CC components after the initial shield step when this
            // app launches early at logon, so repeat the hook/startup cleanup shortly after start.
            if (tick is 1 or 3 or 10 || tick % 150 == 0)
            {
                var result = _cleanup.ApplyShield();
                if (tick == 1)
                    AppEnvironment.Log("CC guard re-applied startup shield: " + string.Join("; ", result.Actions));
                if (result.Errors.Count > 0)
                    AppEnvironment.Log("CC guard shield errors: " + string.Join("; ", result.Errors));
            }
            int stopped = _cleanup.StopProcessesOnly();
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
