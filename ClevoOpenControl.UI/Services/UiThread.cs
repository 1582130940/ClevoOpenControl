// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using Microsoft.UI.Dispatching;

namespace ClevoOpenControl.Services;

/// <summary>Captures the WinUI UI-thread dispatcher for services called from worker threads.</summary>
public static class UiThread
{
    private static DispatcherQueue? _dispatcher;

    public static DispatcherQueue? Dispatcher
    {
        get
        {
            if (_dispatcher is null) _dispatcher = DispatcherQueue.GetForCurrentThread();
            return _dispatcher;
        }
    }

    public static void Initialize() => _dispatcher ??= DispatcherQueue.GetForCurrentThread();

    public static bool HasAccess => Dispatcher?.HasThreadAccess ?? false;

    public static void Post(Action action)
    {
        var dispatcher = Dispatcher;
        if (dispatcher is null) return;
        if (dispatcher.HasThreadAccess)
        {
            action();
            return;
        }
        dispatcher.TryEnqueue(() => action());
    }

    public static bool TryPost(Action action)
    {
        var dispatcher = Dispatcher;
        if (dispatcher is null) return false;
        if (dispatcher.HasThreadAccess) { action(); return true; }
        return dispatcher.TryEnqueue(() => action());
    }

    /// <summary>Always queues work for a later UI turn, even when called on the UI thread.</summary>
    public static bool Enqueue(Action action)
    {
        var dispatcher = Dispatcher;
        return dispatcher is not null && dispatcher.TryEnqueue(() => action());
    }
}
