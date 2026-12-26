// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Models;

/// <summary>
/// Shared timing and geometry tokens for UI motion and rendered effects. XAML theme
/// transitions mirror the navigation/toggle values; code-created animations read these
/// tokens through <c>Motion</c> and <c>PageTransition</c>.
/// </summary>
public static class MotionTokens
{
    /// <summary>Page switch fade/slide duration and horizontal offset.</summary>
    public const int PageTransitionMs = 180;
    public const double PageTransitionOffsetDip = 16;

    /// <summary>OSD fade-in/fade-out duration.</summary>
    public const int OsdFadeMs = 150;

    /// <summary>WinUI template transition durations kept in sync with SharedResources/AppResources.</summary>
    public const int NavTransitionMs = 120;
    public const int ToggleTransitionMs = 150;

    /// <summary>How many preview frames elapse between idle/motion/window checks.</summary>
    public const int PreviewStateCheckFrames = 15;

    /// <summary>Preview animation speed curve multiplier: base + per-level increment × speed step.</summary>
    public const double PreviewSpeedBase = 0.65;
    public const double PreviewSpeedPerStep = 0.35;
}

/// <summary>Shared XAML layout dimensions mirrored by code-behind calculations.</summary>
public static class UiLayout
{
    public const double WindowHeaderHeight = 48;
    public const double TrendChartHeight = 200;
    public const double CardGap = 12;
    public const double MetricRowHeight = 22;
    public const double CardHeaderHeight = 24;
}
