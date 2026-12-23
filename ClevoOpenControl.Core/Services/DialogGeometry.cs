// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Drawing;

namespace ClevoOpenControl.Services;

/// <summary>Pure pixel geometry shared by dialog placement and offline regression tests.</summary>
public static class DialogGeometry
{
    private const double WorkAreaInset = 20;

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
