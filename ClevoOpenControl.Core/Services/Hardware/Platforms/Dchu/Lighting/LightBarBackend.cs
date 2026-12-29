// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Light bar apply backend. Supports both the HID 048D:8911 controller (X58xWNx/X170,
/// persisted 19-byte state block) and the legacy DCHU ACPI light bar (WMI 122 bit 12,
/// command 103 sub-commands 0xF6/0xE0 with AppSettings page 2 offsets 104..107).
/// </summary>
internal static class LightBarBackend
{
    internal static int MapEffect(LightBarEffect effect) => LightingRulesNative.LightBarEffectMode(effect);

    internal static bool Apply(LightingWrite write, LightBarEffect effect, int brightness, int speed, int color,
        bool hasDchu, bool isClevoPlatform, bool hasLightBar, bool isDchuLightBar = false, int previousBrightness = 4)
    {
        if (!Enum.IsDefined(effect) || !isClevoPlatform || !hasLightBar) return false;
        brightness = SettingRanges.LightBarBrightness.Clamp(brightness);
        speed = SettingRanges.LightBarSpeed.Clamp(speed);
        if (!hasDchu || write.Page(2) is not { } page) return false;
        if (isDchuLightBar) return ApplyDchu(write, page, brightness, color, previousBrightness);

        const int address = X58xWNxLightBarProfile.StateAddress;
        var original = page.AsSpan(address % DchuConstants.PacketSize, X58xWNxLightBarProfile.StateLength).ToArray();
        int mode = MapEffect(effect);
        int palette = LightBarService.ColorToPaletteId(color);
        var plan = LightingRulesNative.BuildLightBarPlan(mode, brightness, speed, palette, original);
        if (!write.Expect(address, plan.State)) return false;
        // Only static and scan send a color packet. For other modes the palette argument
        // is ignored by the HID plan. Restore the raw block afterwards, including both slots.
        bool Restore() => write.Io.SetBar(original[0], original[2], original[1],
            original[0] == 4 ? original[4] : original[3], restoring: true);
        return write.Send("light bar", () => write.Io.SetBar(mode, brightness, speed, palette, restoring: false),
            LightingRulesNative.LightBarStateValid(original) ? Restore : null);
    }

    internal static uint BuildDchuPacket(int brightness, int color)
    {
        if (brightness <= 0) return 0xF6000000u;
        int scaled = ScaleRgb(color & 0xFFFFFF, Math.Clamp(brightness, 1, 4));
        return LightingRulesNative.LegacyZonePacket(0xF6, scaled, fullBlueRange: false);
    }

    /// <summary>
    /// Builds the DCHU 103/0xE0 master enable mask preserving keyboard backlight bits while
    /// toggling bit 15 (light bar) and bit 12 (global LED enable).
    /// </summary>
    internal static uint BuildDchuEnablePacket(bool barEnabled, bool keyboardEnabled)
    {
        uint mask = 0xE0000007u;
        if (keyboardEnabled) mask |= 0x00073000u;
        if (barEnabled) mask |= 0x00009000u;
        return mask;
    }

    private static int ScaleRgb(int rgb, int brightness)
    {
        int r = (((rgb >> 16) & 0xFF) * brightness + 2) / 4;
        int g = (((rgb >> 8) & 0xFF) * brightness + 2) / 4;
        int b = ((rgb & 0xFF) * brightness + 2) / 4;
        return (Math.Clamp(r, 0, 255) << 16) | (Math.Clamp(g, 0, 255) << 8) | Math.Clamp(b, 0, 255);
    }

    private static bool ApplyDchu(LightingWrite write, byte[] page, int brightness, int color, int previousBrightness)
    {
        int rgb = color & 0xFFFFFF;
        bool enabled = brightness > 0;
        byte[] rgbBytes = [(byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF)];
        if (!write.Write(LightingAppSettings.LegacyLightBarEnabled, enabled ? (byte)1 : (byte)0) ||
            !write.Write(LightingAppSettings.LegacyLightBarColor, rgbBytes))
            return false;

        int enableOffset = LightingAppSettings.LegacyLightBarEnabled - LightingAppSettings.PageBase;
        int colorOffset = LightingAppSettings.LegacyLightBarColor - LightingAppSettings.PageBase;
        int kbOffset = LightingAppSettings.Enabled - LightingAppSettings.PageBase;
        bool kbEnabled = page[kbOffset] == 1;
        bool hadValidPrev = page[enableOffset] <= 1;
        bool prevEnabled = page[enableOffset] == 1;
        int prevLevel = prevEnabled ? Math.Clamp(previousBrightness, 1, 4) : 0;
        int prevRgb = (page[colorOffset] << 16) | (page[colorOffset + 1] << 8) | page[colorOffset + 2];

        bool SendPair(bool on, int level, int targetRgb) =>
            write.Io.SetLegacyDchu(BuildDchuPacket(on ? level : 0, targetRgb)) &&
            write.Io.SetLegacyDchu(BuildDchuEnablePacket(on, kbEnabled));

        Func<bool>? restore = hadValidPrev ? () => SendPair(prevEnabled, prevLevel, prevRgb) : null;
        return write.Send("DCHU light bar", () => SendPair(enabled, brightness, rgb), restore);
    }
}
