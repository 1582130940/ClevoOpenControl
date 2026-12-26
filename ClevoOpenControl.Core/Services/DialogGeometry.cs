// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Drawing;

namespace ClevoOpenControl.Services;

/// <summary>Pure pixel geometry shared by dialog placement and offline regression tests.</summary>
public static class DialogGeometry
{
    private const double WorkAreaInset = 20;

    /// <summary>
    /// Outer window height in physical pixels for content that needs
    /// <paramref name="clientHeightDip"/> of client area. The non-client frame is supplied in
    /// physical pixels and the client height is rounded up to the next pixel, so content can
    /// never overflow its viewport because of subpixel rounding. Minimum and maximum bounds
    /// apply to the outer window height; no fixed padding or slack is added.
    /// </summary>
    public static int FitHeightPixels(double clientHeightDip, int framePixels, double minHeightDip,
        double maxHeightDip, double scale)
    {
        double ratio = Math.Max(0.01, scale);
        int frame = Math.Max(0, framePixels);
        long target = frame + (long)Math.Ceiling(Math.Max(0, clientHeightDip) * ratio);
        long lower = (long)Math.Ceiling(Math.Max(0, minHeightDip) * ratio);
        long upper = maxHeightDip > 0 ? (long)Math.Floor(maxHeightDip * ratio) : long.MaxValue;
        if (upper < lower) upper = lower;
        return (int)Math.Max(1, Math.Clamp(target, lower, upper));
    }

    public static (double Width, double Height) WorkAreaLimit(Rectangle work, double scaleX, double scaleY, double maxWidth, double maxHeight) => (
        Math.Min(maxWidth, Math.Max(1, Math.Floor(work.Width / scaleX) - 2 * WorkAreaInset)),
        Math.Min(maxHeight, Math.Max(1, Math.Floor(work.Height / scaleY) - 2 * WorkAreaInset)));

    public static (int X, int Y) Center(Rectangle work, Rectangle? owner, Rectangle dialog)
    {
        var anchor = owner is { Width: > 0, Height: > 0 } parent && parent.IntersectsWith(work) ? parent : work;
        int x = anchor.Left + (anchor.Width - dialog.Width) / 2;
        int y = anchor.Top + (anchor.Height - dialog.Height) / 2;
        return (Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - dialog.Width)),
                Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - dialog.Height)));
    }
}
