// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Linq;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Legacy RGB keyboard backend: single-zone types 6/22/38 and three-zone type 2. Uses
/// DCHU command 103 (or CLEVO_GET SetKBLED on legacy WMI) with the CC30 AppSettings slots.
/// Type 38 has its own brightness levels; types 6/22 use the full blue channel range.
/// </summary>
internal static class Legacy103KeyboardBackend
{
    internal static KeyboardEffect MapEffectFromByte(byte value) => LightingRulesNative.LegacyEffectFromByte(value);
    internal static byte MapEffectToByte(KeyboardEffect effect) => LightingRulesNative.LegacyEffectToByte(effect);

    internal static bool Apply(LightingWrite write, KeyboardState state, KeyboardState? previous,
        bool legacyRgb, bool hasDchu, bool hasClevoWmi, bool hasLegacyEffects, int legacyKbType,
        KeyboardBackend keyboardBackend)
    {
        if (!legacyRgb || (!hasDchu && !hasClevoWmi)) return false;
        if (state.Effect != KeyboardEffect.Custom && MapEffectToByte(state.Effect) == 0) return false;
        if (hasDchu)
        {
            bool on = state.Enabled && state.Brightness > 0;
            if (!write.Write(LightingAppSettings.Enabled, on ? (byte)1 : (byte)0)) return false;
            if (!on)
            {
                if (!write.Write(LightingAppSettings.Brightness, 0)) return false;
            }
            else
            {
                var colors = ZoneColors(state, keyboardBackend);
                if (!write.Write(LightingAppSettings.Mode, MapEffectToByte(state.Effect)) ||
                    !write.Write(LightingAppSettings.Speed, (byte)state.Speed, (byte)state.Brightness) ||
                    !write.Write(LightingAppSettings.DefaultColor, RgbBytes(colors[0]))) return false;
                for (int i = 0; i < colors.Length; i++)
                    if (!write.Write(LightingAppSettings.LegacyZoneSlotBase + i * 4, [1, .. RgbBytes(colors[i])])) return false;
            }
        }
        bool barOn = hasDchu && write.Page(2) is { Length: >= LightingAppSettings.PageSize } p2 &&
            p2[LightingAppSettings.LegacyLightBarEnabled - LightingAppSettings.PageBase] == 1;
        // Use the same validated command set for the previous effect. Never invent a WMI-only snapshot.
        bool Send(uint word) => (hasDchu && write.Io.SetLegacyDchu(word)) ||
            (hasClevoWmi && write.Io.SetLegacyWmi(word));
        bool ApplyState(KeyboardState kb)
        {
            if (!kb.Enabled || kb.Brightness == 0)
                return Send(0xF4000000u) && Send(LightBarBackend.BuildDchuEnablePacket(barOn, keyboardEnabled: false));
            byte level = LightingRulesNative.LegacyBrightnessLevel(kb.Brightness, legacyKbType == 38);
            if (!Send(0xF4000000u | level)) return false;
            bool effect = hasLegacyEffects && kb.Effect != KeyboardEffect.Custom;
            if (!effect || kb.Effect == KeyboardEffect.Breathe)
            {
                var colors = ZoneColors(kb, keyboardBackend);
                for (int i = 0; i < colors.Length; i++)
                    if (!Send(LightingRulesNative.LegacyZonePacket((byte)(0xF0 + i), colors[i] & 0xFFFFFF,
                        legacyKbType is 6 or 22))) return false;
            }
            if (effect && !Send(LightingRulesNative.LegacyEffectPacket(kb.Effect, kb.Speed))) return false;
            return Send(LightBarBackend.BuildDchuEnablePacket(barOn, keyboardEnabled: true));
        }
        return write.Send("classic keyboard", () => ApplyState(state), previous is null ? null : () => ApplyState(previous));
    }

    internal static int[] ZoneColors(KeyboardState state, KeyboardBackend keyboardBackend) =>
        keyboardBackend == KeyboardBackend.LegacySingleZone
            ? [state.ZoneColors.ElementAtOrDefault(0)]
            : [state.ZoneColors.ElementAtOrDefault(0), state.ZoneColors.ElementAtOrDefault(1), state.ZoneColors.ElementAtOrDefault(2)];

    private static byte[] RgbBytes(int rgb) =>
        [(byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF)];
}
