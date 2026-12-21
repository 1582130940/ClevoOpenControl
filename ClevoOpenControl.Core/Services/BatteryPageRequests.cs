// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services;

/// <summary>Owned by the battery page's dispatcher. Keep one operation and at most one follow-up read.</summary>
public sealed class BatteryPageRequests
{
    private CancellationTokenSource? _active;
    private bool _writing;
    private bool _refreshPending;

    public bool IsBusy => _active is not null;

    public bool CanPublish(CancellationToken owner) =>
        _active?.Token == owner && !owner.IsCancellationRequested;

    public CancellationToken? RequestRefresh()
    {
        if (_active is null) return Begin(writing: false);
        _refreshPending = true;
        // A newer read supersedes an older one, but must not interrupt an in-page write.
        if (!_writing) _active.Cancel();
        return null;
    }

    public CancellationToken? TryBeginWrite() => IsBusy ? null : Begin(writing: true);

    public void Unload()
    {
        _refreshPending = false;
        _active?.Cancel();
    }

    /// <summary>Only the owner can release its slot and take the queued refresh.</summary>
    public CancellationToken? Finish(CancellationToken owner)
    {
        if (_active is null || _active.Token != owner) return null;
        _active.Dispose();
        _active = null;
        return _refreshPending ? Begin(writing: false) : null;
    }

    private CancellationToken Begin(bool writing)
    {
        _writing = writing;
        _refreshPending = false;
        _active = new CancellationTokenSource();
        return _active.Token;
    }
}
