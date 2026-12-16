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
    private readonly System.Threading.Timer _timer;
    private volatile bool _wanted;
    private int _disposed;

    public CcShieldGuard()
    {
        _timer = new System.Threading.Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public bool IsRunning => _wanted;

    public void Start()
    {
        if (AppEnvironment.IsSafeMode || Volatile.Read(ref _disposed) != 0) return;
        _wanted = true;
        try { _timer.Change(TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(10)); } catch { }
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
            if (!AppServices.Settings.Current.CcShieldEnabled) { Stop(); return; }
            int stopped = AppServices.CcCleanup.StopProcessesOnly();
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
