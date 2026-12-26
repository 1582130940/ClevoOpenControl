// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Shared motion entry point. Every code-created animation checks <see cref="Enabled"/>
/// (Windows reduced-motion setting) and uses the timing tokens in <see cref="MotionTokens"/>.
/// </summary>
public static class Motion
{
    public static bool Enabled => ThemeResources.AnimationsEnabled;

    public static Duration PageTransitionDuration => new(TimeSpan.FromMilliseconds(MotionTokens.PageTransitionMs));

    public static Duration OsdFadeDuration => new(TimeSpan.FromMilliseconds(MotionTokens.OsdFadeMs));

    public static CubicEase EaseOut() => new() { EasingMode = EasingMode.EaseOut };

    public static void Reset(FrameworkElement page)
    {
        page.Opacity = 1;
        if (page.RenderTransform is TranslateTransform translate) translate.X = 0;
    }
}
