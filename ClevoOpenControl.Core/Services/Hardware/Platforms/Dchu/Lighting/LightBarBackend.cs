// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Light bar apply backend. Reads the persisted 19-byte X58xWNx state block as the preimage,
/// builds the firmware command plan, verifies AppSettings writes and restores the raw
/// block through the HID controller when a command fails.
/// </summary>
internal static class LightBarBackend
{
    internal static int MapEffect(LightBarEffect effect) => LightingRulesNative.LightBarEffectMode(effect);

    internal static bool Apply(LightingWrite write, LightBarEffect effect, int brightness, int speed, int color,
        bool hasDchu, bool isClevoPlatform, bool hasLightBar)
    {
        if (!Enum.IsDefined(effect) || !isClevoPlatform || !hasLightBar) return false;
        brightness = SettingRanges.LightBarBrightness.Clamp(brightness);
        speed = SettingRanges.LightBarSpeed.Clamp(speed);
        const int address = X58xWNxLightBarProfile.StateAddress;
        if (!hasDchu || write.Page(2) is not { } page) return false;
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
}
