// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using Microsoft.UI.Xaml;

namespace ClevoOpenControl.Services;

/// <summary>
/// Shared UI-thread repeating timer. Every page poll, watch and animation clock uses this
/// wrapper instead of constructing a DispatcherTimer with its own start/stop boilerplate.
/// </summary>
public sealed class UiPeriodicTimer
{
    private readonly DispatcherTimer _timer;
    private readonly Action _tick;

    public UiPeriodicTimer(TimeSpan interval, Action tick)
    {
        _tick = tick ?? throw new ArgumentNullException(nameof(tick));
        _timer = new DispatcherTimer { Interval = interval };
        _timer.Tick += (_, _) => _tick();
    }

    public TimeSpan Interval
    {
        get => _timer.Interval;
        set => _timer.Interval = value;
    }

    public bool IsRunning => _timer.IsEnabled;

    public void Start()
    {
        if (!_timer.IsEnabled) _timer.Start();
    }

    public void Stop() => _timer.Stop();
}

/// <summary>Shared UI-thread one-shot timer; Start restarts the countdown.</summary>
public sealed class UiOneShot
{
    private readonly DispatcherTimer _timer;
    private readonly Action _action;

    public UiOneShot(TimeSpan delay, Action action)
    {
        _action = action ?? throw new ArgumentNullException(nameof(action));
        _timer = new DispatcherTimer { Interval = delay };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            _action();
        };
    }

    public TimeSpan Interval
    {
        get => _timer.Interval;
        set => _timer.Interval = value;
    }

    public void Start()
    {
        _timer.Stop();
        _timer.Start();
    }

    public void Stop() => _timer.Stop();
}

/// <summary>Shared UI-thread debounce timer; Trigger resets the delay, Cancel drops it.</summary>
public sealed class UiDebounce
{
    private readonly DispatcherTimer _timer;
    private readonly Action _action;

    public UiDebounce(TimeSpan delay, Action action)
    {
        _action = action ?? throw new ArgumentNullException(nameof(action));
        _timer = new DispatcherTimer { Interval = delay };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            _action();
        };
    }

    public TimeSpan Interval
    {
        get => _timer.Interval;
        set => _timer.Interval = value;
    }

    public bool IsPending => _timer.IsEnabled;

    public void Trigger()
    {
        _timer.Stop();
        _timer.Start();
    }

    public void Cancel() => _timer.Stop();
}
