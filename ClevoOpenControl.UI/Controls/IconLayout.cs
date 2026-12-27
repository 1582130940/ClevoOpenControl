// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using Microsoft.UI.Xaml;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Shared icon alignment for rows with text. Inline and title icons use no vertical offset
/// (OpticalText lifts text ink to the line-box centre); top-aligned status icons derive their
/// offset from the active font's first-line ink centre.
/// </summary>
public static class IconLayout
{
    /// <summary>Top margin that centres an inline 15–16 px icon on the text ink centre.</summary>
    public const double InlineTopMargin = 0;

    /// <summary>Top margin for card and sub-section heading icons (style margin matches this).</summary>
    public const double TitleTopMargin = 0;

    public static Thickness InlineIconMargin(double right = 6) => new(0, InlineTopMargin, right, 0);

    public static Thickness TitleIconMargin => new(0, TitleTopMargin, 8, 0);

    /// <summary>Top-aligned 16 px status icon beside 13 px text.</summary>
    public static Thickness TopAlignedIconMargin => TopAlignedIconMarginFor(16, 13);

    /// <summary>Top margin that centres an icon on the first text line, derived from font metrics.</summary>
    public static Thickness TopAlignedIconMarginFor(double iconSize, double fontSize) =>
        new(0, Math.Max(0, UiFontService.TextInkCenterFromLineTop(fontSize) - iconSize / 2), 8, 0);
}
