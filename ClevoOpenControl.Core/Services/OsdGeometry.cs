// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Drawing;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services;

/// <summary>OSD card metrics shared by the overlay window and placement math.</summary>
public static class OsdLayout
{
    public const double MinWidthDip = 108;
    public const double MaxWidthDip = 420;
    public const double InitialWidthDip = 160;
    public const double MinHeightDip = 60;
    public const double MaxHeightDip = 160;
    public const double CardHeightDip = 60;
    public const double CardPaddingHorizontal = 14;
    public const double CardPaddingVertical = 9;
    public const double CardCornerRadius = 8;
    /// <summary>Visible glyph ink size in the OSD badge; all OSD icons and lock letters share it.</summary>
    public const double IconSizeDip = 20;
    public const double IconBadgeSizeDip = 34;
    public const double IconBadgeCornerRadius = 4;
    public const double IconBadgeGap = 12;
    public const double DisabledSlashSizeDip = IconSizeDip;
    public const double TextMaxWidthDip = 338;
    public const double FadeInMs = MotionTokens.OsdFadeMs;
    public const double FadeOutMs = MotionTokens.OsdFadeMs;
}

/// <summary>Pure OSD placement and opacity math shared with offline regression tests.</summary>
public static class OsdGeometry
{
    public const double BottomMarginDip = 68;

    /// <summary>Maps the configured OSD opacity percent to a layered-window alpha.</summary>
    public static byte WindowAlpha(int opacityPercent) =>
        (byte)Math.Clamp((int)Math.Round(255 * SettingRanges.Percent.Clamp(opacityPercent) / 100.0), 0, 255);

    /// <summary>
    /// Computes the bottom-center rectangle in physical pixels for the target monitor. The card
    /// size and the bottom margin are both scaled with the target monitor DPI, not the DPI of the
    /// monitor the OSD window happened to be on before the move.
    /// </summary>
    public static (int X, int Y, int Width, int Height) BottomCenter(
        Rectangle work, double widthDip, double heightDip, double scale)
    {
        if (scale <= 0) scale = 1.0;
        int width = Math.Max(1, (int)Math.Ceiling(widthDip * scale));
        int height = Math.Max(1, (int)Math.Ceiling(heightDip * scale));
        int margin = (int)Math.Round(BottomMarginDip * scale);
        int x = work.Left + (work.Width - width) / 2;
        int y = work.Bottom - height - margin;
        x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - width));
        y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - height));
        return (x, y, width, height);
    }

    public static (double Width, double Height) ClampCardSize(double widthDip, double heightDip) =>
        (Math.Clamp(Math.Ceiling(widthDip), OsdLayout.MinWidthDip, OsdLayout.MaxWidthDip),
            Math.Clamp(Math.Ceiling(heightDip), OsdLayout.MinHeightDip, OsdLayout.MaxHeightDip));
}
