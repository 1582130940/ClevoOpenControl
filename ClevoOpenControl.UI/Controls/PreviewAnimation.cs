// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Shared animation clock for the lighting previews. It runs only while the owning page is
/// visible in an active, unminimized window, Windows animations are enabled and the keyboard
/// lighting is awake. Static effects, hidden pages and reduced motion leave every timer stopped.
/// Preview rendering is UI-only and never writes to hardware.
/// </summary>
internal sealed class PreviewAnimation
{
    private readonly FrameworkElement _owner;
    private readonly Func<bool> _isAnimated;
    private readonly Func<bool> _isAsleep;
    private readonly Func<double> _rate;
    private readonly Action<double> _render;
    private readonly UiPeriodicTimer _frameTimer;
    private readonly UiPeriodicTimer _pollTimer;
    private Window? _window;
    private bool _windowActive = true;
    private bool _motionEnabled = true;
    private int _ticks;
    private double _phase;
    private long _lastTick;

    internal double Phase => _phase;
    internal bool IsRunning => _frameTimer.IsRunning;

    /// <summary>Shared factory for keyboard/light-bar previews: same sleep predicate and speed curve.</summary>
    internal static PreviewAnimation ForLighting(FrameworkElement owner, Func<bool> isAnimated,
        Func<int> speed, Action<double> render) =>
        new(owner, isAnimated, () => AppServices.Hardware.IsLightingAsleep,
            () => MotionTokens.PreviewSpeedBase + MotionTokens.PreviewSpeedPerStep * speed(), render);

    internal PreviewAnimation(FrameworkElement owner, Func<bool> isAnimated, Func<bool> isAsleep,
        Func<double> rate, Action<double> render)
    {
        _owner = owner;
        _isAnimated = isAnimated;
        _isAsleep = isAsleep;
        _rate = rate;
        _render = render;
        _frameTimer = new UiPeriodicTimer(TimeSpan.FromMilliseconds(TelemetryCadence.PreviewFrameMs), OnFrameTick);
        _pollTimer = new UiPeriodicTimer(TimeSpan.FromMilliseconds(TelemetryCadence.PreviewIdlePollMs), Refresh);
        owner.Loaded += OnLoaded;
        owner.Unloaded += OnUnloaded;
        owner.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => Refresh());
    }

    /// <summary>Re-evaluates whether the animation clock should run; safe to call at any time.</summary>
    internal void Refresh()
    {
        if (!_owner.IsLoaded)
        {
            StopFrame();
            _pollTimer.Stop();
            return;
        }
        AttachWindow();
        _motionEnabled = Motion.Enabled;
        if (!IsEffectivelyVisible())
        {
            StopFrame();
            _pollTimer.Stop();
            _phase = 0;
            return;
        }
        bool animated = IsAnimatedNow();
        if (animated && IsWindowActive() && !SafeAsleep())
        {
            _pollTimer.Stop();
            StartFrame();
            return;
        }
        StopFrame();
        // A slow poll lets sleep, minimize and the system animation setting resume without
        // requiring a property change or a window event.
        if (animated) _pollTimer.Start();
        else _pollTimer.Stop();
    }

    private bool IsAnimatedNow() => _isAnimated() && _motionEnabled;

    private bool SafeAsleep()
    {
        try { return _isAsleep(); }
        catch { return false; }
    }

    private bool IsWindowActive() =>
        _window is null || (_windowActive && _window.Visible && !WindowHelper.IsMinimized(_window));

    private bool IsEffectivelyVisible()
    {
        if (!_owner.IsLoaded || _owner.Visibility != Visibility.Visible) return false;
        DependencyObject? current = VisualTreeHelper.GetParent(_owner);
        while (current is not null)
        {
            if (current is UIElement element && element.Visibility != Visibility.Visible) return false;
            current = VisualTreeHelper.GetParent(current);
        }
        return true;
    }

    private void StartFrame()
    {
        if (_frameTimer.IsRunning) return;
        _lastTick = Stopwatch.GetTimestamp();
        _frameTimer.Start();
    }

    private void StopFrame() => _frameTimer.Stop();

    private void OnFrameTick()
    {
        // Re-check sleep, window and system motion settings a few times per second instead of
        // querying WinRT and idle state on every rendered frame.
        if (++_ticks % MotionTokens.PreviewStateCheckFrames == 0)
        {
            if (_window is null) AttachWindow();
            _motionEnabled = Motion.Enabled;
            if (!IsAnimatedNow() || !IsWindowActive() || SafeAsleep() || !IsEffectivelyVisible())
            {
                Refresh();
                return;
            }
        }
        long now = Stopwatch.GetTimestamp();
        double dt = (now - _lastTick) / (double)Stopwatch.Frequency;
        _lastTick = now;
        if (dt > 0.2) dt = 0.2;
        _phase += dt * _rate();
        _render(_phase);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachWindow();
        Refresh();
        _render(_phase);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        DetachWindow();
        StopFrame();
        _pollTimer.Stop();
        _phase = 0;
        _ticks = 0;
    }

    private void AttachWindow()
    {
        if (_window is not null) return;
        var window = WindowHelper.FindWindow(_owner);
        if (window is null) return;
        _window = window;
        _windowActive = true;
        window.Activated += OnWindowActivated;
        window.VisibilityChanged += OnWindowVisibilityChanged;
    }

    private void DetachWindow()
    {
        if (_window is null) return;
        _window.Activated -= OnWindowActivated;
        _window.VisibilityChanged -= OnWindowVisibilityChanged;
        _window = null;
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        _windowActive = args.WindowActivationState != WindowActivationState.Deactivated;
        Refresh();
    }

    private void OnWindowVisibilityChanged(object sender, WindowVisibilityChangedEventArgs args) => Refresh();
}
