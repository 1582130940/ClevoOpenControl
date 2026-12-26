// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Services;

using Rectangle = System.Drawing.Rectangle;

namespace ClevoOpenControl.Tests;

// Pixel geometry only: no window handles, screen queries or application initialization.
internal static class DialogPlacementTests
{
    internal static void Run()
    {
        var work = new Rectangle(-1920, -160, 1920, 1040);
        var owner = new Rectangle(-1690, -80, 1100, 780);
        var dialog = new Rectangle(0, 0, 600, 180);
        var initial = DialogGeometry.Center(work, owner, dialog);
        Check(initial == (-1440, 220), "The dialog must center on its owner, not the monitor");

        dialog = new Rectangle(initial.X, initial.Y, 600, 460);
        Check(DialogGeometry.Center(work, owner, dialog) == (-1440, 80), "Growth moved the dialog center down");
        Check(DialogGeometry.Center(work, new Rectangle(-1100, 300, 220, 110), dialog) == (-1290, 125),
            "A dialog larger than its owner still fits around the owner center");
        Check(DialogGeometry.Center(work, null, dialog) == (-1260, 130), "Ownerless work area center");
        Check(DialogGeometry.Center(work, new Rectangle(256, 20, 450, 420), dialog) == (-1260, 130),
            "An off-screen owner should not pin the dialog to an edge");
        Check(DialogGeometry.Center(work, new Rectangle(-2410, -500, 800, 600), dialog) == (-1920, -160),
            "Clamp to negative left/top");
        Check(DialogGeometry.Center(work, new Rectangle(-330, 710, 800, 620), dialog) == (-600, 420),
            "Clamp to the right/bottom of the work area");
        Check(DialogGeometry.Center(work, owner, new Rectangle(0, 0, 2400, 1200)) == (-1920, -160),
            "A transient oversized measurement must keep the title bar reachable");

        var scaled = DialogGeometry.WorkAreaLimit(work, 1.5, 1.5, double.PositiveInfinity, double.PositiveInfinity);
        Check(scaled == (1240, 653), "Apply the work area limit in DIPs at 150% scaling");
        var other = new Rectangle(1920, 64, 2560, 1360);
        var capped = DialogGeometry.WorkAreaLimit(other, 1.25, 1.25, 2200, 760);
        Check(capped == (2008, 760), "Respect the dialog's own maximum after a monitor change");
        Check(DialogGeometry.Center(other, null, new Rectangle(0, 0, 750, 500)) == (2825, 494),
            "Do not scale the virtual desktop origin or the measured window twice");

        // Exact pixel fit: frame pixels are added after the client height is ceiled to the
        // next physical pixel, with no fixed slack; min/max bounds apply to the outer window.
        Check(DialogGeometry.FitHeightPixels(291.4, 3, 240, 541, 1.5) == 441,
            "Ceil only the client height to a physical pixel and add the measured frame pixels");
        Check(DialogGeometry.FitHeightPixels(292.33, 0, 240, 541, 1.5) == 439,
            "A fractional client height must round up to the pixel that contains it");
        Check(DialogGeometry.FitHeightPixels(800, 3, 240, 541, 1.5) == 811,
            "Long dialogs clamp to the maximum outer height in pixels");
        Check(DialogGeometry.FitHeightPixels(100, 3, 240, 541, 1.25) == 300,
            "Short dialogs respect the minimum outer height in pixels");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
