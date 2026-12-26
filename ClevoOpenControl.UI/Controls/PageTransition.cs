// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Manages the single active WinUI-style page entrance (short fade + horizontal slide).
/// Honours reduced motion and resets cleanly when navigation happens before the previous
/// storyboard finishes. Only one transition is ever running, so callers share this runner
/// instead of building storyboards per page.
/// </summary>
public sealed class PageTransition
{
    private Storyboard? _storyboard;
    private FrameworkElement? _target;

    public void Play(FrameworkElement page, int direction)
    {
        if (_target is not null && !ReferenceEquals(_target, page)) Motion.Reset(_target);
        _storyboard?.Stop();
        _storyboard = null;
        _target = page;
        if (!Motion.Enabled)
        {
            _target = null;
            Motion.Reset(page);
            return;
        }
        var translate = page.RenderTransform as TranslateTransform;
        if (translate is null)
        {
            translate = new TranslateTransform();
            page.RenderTransform = translate;
        }
        double offset = direction * MotionTokens.PageTransitionOffsetDip;
        translate.X = offset;
        page.Opacity = 0;
        var duration = Motion.PageTransitionDuration;
        var ease = Motion.EaseOut();
        var storyboard = new Storyboard();
        var fade = new DoubleAnimation { From = 0, To = 1, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(fade, page);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var slide = new DoubleAnimation { From = offset, To = 0, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(slide, translate);
        Storyboard.SetTargetProperty(slide, "X");
        storyboard.Children.Add(fade);
        storyboard.Children.Add(slide);
        storyboard.Completed += (_, _) =>
        {
            if (!ReferenceEquals(_storyboard, storyboard)) return;
            _storyboard = null;
            _target = null;
            Motion.Reset(page);
        };
        _storyboard = storyboard;
        storyboard.Begin();
    }

    public void Reset(FrameworkElement page)
    {
        _storyboard?.Stop();
        _storyboard = null;
        _target = null;
        Motion.Reset(page);
    }
}
