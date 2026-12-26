// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Shared optical offsets for icons placed next to text. Segoe UI text ink sits about 1 px
/// below its line-box centre by about 0.75–1 DIP, so 15–16 px icons use a small optical
/// offset instead of being pushed down by a full margin.
/// </summary>
public static class IconLayout
{
    /// <summary>Top margin that centres an inline 15–16 px icon on the text ink centre.</summary>
    public const double InlineTopMargin = 1.5;

    /// <summary>Top margin for card and sub-section heading icons (style margin matches this).</summary>
    public const double TitleTopMargin = 1;

    /// <summary>Top margin for a 16 px status icon aligned with the first line of wrapped text.</summary>
    public const double TopAlignedTopMargin = 1.5;

    public static Thickness InlineIconMargin(double right = 6) => new(0, InlineTopMargin, right, 0);

    public static Thickness TitleIconMargin => new(0, TitleTopMargin, 8, 0);

    public static Thickness TopAlignedIconMargin => new(0, TopAlignedTopMargin, 8, 0);
}
