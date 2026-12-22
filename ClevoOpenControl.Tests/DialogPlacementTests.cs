// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using ClevoOpenControl.Controls;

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
        var initial = DialogPlacement.Center(work, owner, dialog);
        Check(initial == (-1440, 220), "The dialog must center on its owner, not the monitor");

        // The adapter and app rows arrive after the initial startup position was calculated.
        dialog = new Rectangle(initial.X, initial.Y, 600, 460);
        Check(DialogPlacement.Center(work, owner, dialog) == (-1440, 80), "Growth moved the dialog center down");
        Check(DialogPlacement.Center(work, new Rectangle(-1100, 300, 220, 110), dialog) == (-1290, 125),
            "A dialog larger than its owner still fits around the owner center");
        Check(DialogPlacement.Center(work, null, dialog) == (-1260, 130), "Ownerless work area center");
        Check(DialogPlacement.Center(work, new Rectangle(256, 20, 450, 420), dialog) == (-1260, 130),
            "An off-screen owner should not pin the dialog to an edge");
        Check(DialogPlacement.Center(work, new Rectangle(-2410, -500, 800, 600), dialog) == (-1920, -160),
            "Clamp to negative left/top");
        Check(DialogPlacement.Center(work, new Rectangle(-330, 710, 800, 620), dialog) == (-600, 420),
            "Clamp to the right/bottom of the work area");
        Check(DialogPlacement.Center(work, owner, new Rectangle(0, 0, 2400, 1200)) == (-1920, -160),
            "A transient oversized measurement must keep the title bar reachable");

        var unlimited = new Size(double.PositiveInfinity, double.PositiveInfinity);
        var scaled = DialogPlacement.WorkAreaLimit(work, new DpiScale(1.5, 1.5), unlimited);
        Check(scaled == new Size(1240, 653), "Apply the work area limit in DIPs at 150% scaling");
        var other = new Rectangle(1920, 64, 2560, 1360);
        var capped = DialogPlacement.WorkAreaLimit(other, new DpiScale(1.25, 1.25), new Size(2200, 760));
        Check(capped == new Size(2008, 760), "Respect the dialog's own maximum after a monitor change");
        Check(DialogPlacement.Center(other, null, new Rectangle(0, 0, 750, 500)) == (2825, 494),
            "Do not scale the virtual desktop origin or the measured window twice");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
