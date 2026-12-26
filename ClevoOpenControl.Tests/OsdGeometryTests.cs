// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Drawing;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Tests;

internal static class OsdGeometryTests
{
    internal static void Run()
    {
        Check(OsdGeometry.WindowAlpha(0) == 0, "0% must be fully transparent");
        Check(OsdGeometry.WindowAlpha(50) == 128, "50% must be half alpha");
        Check(OsdGeometry.WindowAlpha(100) == 255, "100% must be opaque");
        Check(OsdGeometry.WindowAlpha(-1) == 0 && OsdGeometry.WindowAlpha(101) == 255, "Clamp opacity percent");

        var primary = new Rectangle(0, 0, 1920, 1040);
        Check(OsdGeometry.BottomCenter(primary, 200, 68, 1.0) == (860, 904, 200, 68),
            "100% scale bottom-centre placement");

        var leftMonitor = new Rectangle(-1920, -160, 1920, 1040);
        Check(OsdGeometry.BottomCenter(leftMonitor, 200, 68, 1.5) == (-1110, 676, 300, 102),
            "150% target DPI must size the card and the 68 DIP margin in target pixels");

        var rightMonitor = new Rectangle(1920, 0, 2560, 1400);
        Check(OsdGeometry.BottomCenter(rightMonitor, 400, 68, 1.25) == (2950, 1230, 500, 85),
            "125% target DPI on a right-hand monitor");

        var tiny = new Rectangle(0, 0, 100, 50);
        Check(OsdGeometry.BottomCenter(tiny, 200, 68, 1.0) == (0, 0, 200, 68),
            "An oversized card clamps to the work area top-left");

        Check(OsdGeometry.ClampCardSize(100, 40) == (108, 60), "Minimum card size");
        Check(OsdGeometry.ClampCardSize(500, 300) == (420, 160), "Maximum card size");
        Check(OsdLayout.DisabledSlashSizeDip == OsdLayout.IconSizeDip && OsdLayout.IconSizeDip == 20,
            "The prohibited overlay must use the same size as the OSD icon");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
