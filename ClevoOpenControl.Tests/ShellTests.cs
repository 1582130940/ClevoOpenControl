// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Tests;

internal static class ShellTests
{
    internal static void Run()
    {
        OsdRenderContract();
        GlyphCoverage();
        TrayStatusContract();
        WindowStateStore();
        NativeImportsResolve();
    }

    private static void NativeImportsResolve()
    {
        foreach (var method in typeof(ShellNative).GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
        {
            var import = method.GetCustomAttribute<DllImportAttribute>();
            if (import is null) continue;
            string entry = string.IsNullOrEmpty(import.EntryPoint) ? method.Name : import.EntryPoint;
            IntPtr handle = NativeLibrary.Load(import.Value);
            try
            {
                Check(NativeLibrary.TryGetExport(handle, entry, out _),
                    $"Shell native import {import.Value}!{entry} does not resolve");
            }
            finally
            {
                NativeLibrary.Free(handle);
            }
        }
    }

    private static void OsdRenderContract()
    {
        using var osd = new ShellOsd(createWindow: false);
        if (!osd.RenderCard("大寫鎖定", "開啟", ShellOsdGlyph.OsdCaps, false, 1.5,
                out int width, out int height, out byte[] pixels))
            throw new Exception("OSD card render failed");

        Check(width >= 162 && width <= 630 && height == 90,
            $"Expected a 60 DIP tall card at 150% within the 108..420 DIP width range, got {width}x{height}");
        Check(pixels.Length == width * height * 4, "OSD pixel buffer has the wrong length");
        Check(Alpha(pixels, width, 0, 0) == 0 && Alpha(pixels, width, width - 1, 0) == 0,
            "OSD rounded corners must be fully transparent");
        // Interior card pixel: premultiplied BGRA for #1A1E27 at full alpha.
        int center = 2 * width * 4 + width / 2 * 4;
        Check(pixels[center + 3] == 255 && pixels[center + 2] == 0x1A && pixels[center + 1] == 0x1E && pixels[center] == 0x27,
            "OSD card interior must use the opaque card colour");
        int partial = 0, opaque = 0;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            byte a = Alpha(pixels, width, x, y);
            if (a is > 0 and < 255) partial++;
            else if (a == 255) opaque++;
        }
        Check(partial > 40 && opaque > width * height / 2,
            $"OSD card must have anti-aliased rounded edges and an opaque body (partial={partial}, opaque={opaque})");

        if (!osd.RenderCard("觸控板", "關閉", ShellOsdGlyph.Touchpad, true, 1.5,
                out int disabledWidth, out int disabledHeight, out byte[] disabledPixels))
            throw new Exception("Disabled OSD card render failed");
        Check(disabledWidth >= 162 && disabledWidth <= 630 && disabledHeight == height &&
              disabledPixels.Length == disabledWidth * disabledHeight * 4,
            "Disabled OSD card must keep the fixed height and stay within the width limits");
    }

    private static void GlyphCoverage()
    {
        using var osd = new ShellOsd(createWindow: false);
        foreach (ShellOsdGlyph glyph in Enum.GetValues<ShellOsdGlyph>())
        {
            if (glyph == ShellOsdGlyph.None) continue;
            if (!osd.RenderCard("A", "", glyph, disabled: glyph == ShellOsdGlyph.Slash, 1.0,
                    out int width, out int height, out byte[] pixels))
                throw new Exception($"OSD glyph {glyph} failed to render");
            bool white = false;
            int badgeX = 14, badgeY = (60 - 34) / 2;
            for (int y = badgeY; y < badgeY + 34 && !white; y++)
            for (int x = badgeX; x < badgeX + 34 && !white; x++)
            {
                int i = (y * width + x) * 4;
                if (pixels[i + 3] > 200 && pixels[i] > 180 && pixels[i + 1] > 180 && pixels[i + 2] > 180) white = true;
            }
            Check(white, $"OSD glyph {glyph} did not paint white ink inside the badge");
        }
    }

    private static void TrayStatusContract()
    {
        var snapshot = new TelemetrySnapshot
        {
            CpuTemperatureC = 62,
            CpuPowerW = 35.5,
            GpuPowerState = GpuPowerState.D3Sleep,
            CpuFanRpm = 2400,
            GpuFanRpm = 0,
            SystemFanRpm = 1800,
        };
        var loc = LocalizationService.Instance;
        string status = TrayStatusFormatter.BuildStatus(PowerMode.Performance, FanMode.Auto, snapshot);
        Check(status.Contains(loc["Mode.Performance"], StringComparison.Ordinal) &&
              status.Contains(loc["FanMode.Auto"], StringComparison.Ordinal) &&
              status.Contains("CPU 62°C 35.5W", StringComparison.Ordinal) &&
              !status.Contains("GPU", StringComparison.Ordinal) &&
              status.Contains("2400 / 1800", StringComparison.Ordinal),
            $"Unexpected shell tray status: {status}");

        // A two-fan machine has only CPU and GPU1 slots; the absent chassis slot is not shown as 0 RPM.
        var twoFan = new TelemetrySnapshot { GpuPowerState = GpuPowerState.Active };
        var twoFanCaps = new HardwareCapabilities
        {
            HasFanControl = true, FanChannelMask = 3, HasCpuFan = true, HasGpuFan = true, HasSystemFan = false,
        };
        CoreTrayStatus.ApplyFanReadings(twoFanCaps, twoFan, 4038, 3935, 0, 0);
        string twoFanStatus = TrayStatusFormatter.BuildStatus(PowerMode.Performance, FanMode.Custom, twoFan);
        Check(twoFan.CpuFanRpm == 4038 && twoFan.GpuFanRpm == 3935 &&
              twoFan.GpuFan2Rpm is null && twoFan.SystemFanRpm is null &&
              twoFanStatus.Contains("4038 / 3935", StringComparison.Ordinal) &&
              !twoFanStatus.Contains("0 RPM", StringComparison.Ordinal) && !twoFanStatus.Contains("/ 0", StringComparison.Ordinal),
            $"The tray must only list detected fans, got: {twoFanStatus}");

        // Four present channels map CPU / GPU1 / GPU2 / SYS in slot order.
        var fourFan = new TelemetrySnapshot { GpuPowerState = GpuPowerState.Active };
        var fourFanCaps = new HardwareCapabilities
        {
            HasFanControl = true, FanChannelMask = 0x0F, HasCpuFan = true, HasGpuFan = true, HasSystemFan = true,
        };
        CoreTrayStatus.ApplyFanReadings(fourFanCaps, fourFan, 1000, 2000, 3000, 4000);
        string fourFanStatus = TrayStatusFormatter.BuildStatus(PowerMode.Performance, FanMode.Custom, fourFan);
        Check(fourFanStatus.Contains("1000 / 2000 / 3000 / 4000", StringComparison.Ordinal),
            $"All detected fan channels must appear in the tray tooltip, got: {fourFanStatus}");

        // Sparse mask 0x0D exposes CPU, GPU2 (slot 2) and SYS (slot 3): GPU2 takes the GPU row.
        var sparse = new TelemetrySnapshot { GpuPowerState = GpuPowerState.Active };
        var sparseCaps = new HardwareCapabilities
        {
            HasFanControl = true, FanChannelMask = 0x0D, HasCpuFan = true, HasGpuFan = true, HasSystemFan = true,
        };
        CoreTrayStatus.ApplyFanReadings(sparseCaps, sparse, 1000, 0, 3000, 4000);
        string sparseStatus = TrayStatusFormatter.BuildStatus(PowerMode.Performance, FanMode.Custom, sparse);
        Check(sparse.GpuFanRpm == 3000 && sparse.GpuFan2Rpm is null && sparse.SystemFanRpm == 4000 &&
              sparseStatus.Contains("1000 / 3000 / 4000", StringComparison.Ordinal),
            $"Sparse GPU2 slot mapping changed, got: {sparseStatus}");

        // Sleeping discrete GPUs omit their fans from the tooltip while CPU/SYS stay visible.
        var sleeping = new TelemetrySnapshot { GpuPowerState = GpuPowerState.D3Sleep };
        CoreTrayStatus.ApplyFanReadings(fourFanCaps, sleeping, 1000, 2000, 3000, 4000);
        string sleepingStatus = TrayStatusFormatter.BuildStatus(PowerMode.Performance, FanMode.Custom, sleeping);
        Check(sleeping.CpuFanRpm == 1000 && sleeping.GpuFanRpm is null && sleeping.GpuFan2Rpm is null &&
              sleeping.SystemFanRpm == 4000 &&
              sleepingStatus.Contains("1000 / 4000", StringComparison.Ordinal) &&
              !sleepingStatus.Contains("2000", StringComparison.Ordinal),
            $"Sleeping GPU fans must be omitted, got: {sleepingStatus}");
    }

    private static void WindowStateStore()
    {
        var saved = new SavedShellWindowState("cooling", true, 100, 200, 1123, 720);
        ShellProcess.SaveWindowState(saved);
        try
        {
            var loaded = ShellProcess.LoadWindowState();
            Check(loaded == saved, "Saved shell window state must survive a round trip");
        }
        finally
        {
            ShellProcess.DeleteWindowState();
        }
        Check(ShellProcess.LoadWindowState() is null, "Deleted shell window state must not load");
    }

    private static byte Alpha(byte[] pixels, int width, int x, int y) => pixels[(y * width + x) * 4 + 3];

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
