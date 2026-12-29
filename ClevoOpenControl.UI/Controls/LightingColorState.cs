// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;

namespace ClevoOpenControl.Controls;

/// <summary>Color editors for the current drafts. A default state hides them between visits.</summary>
public readonly struct LightingColorState
{
    // Null means there is no variant selector; false selects random colors and disables the keyboard picker.
    public bool? CustomVariant { get; }
    public bool Painting { get; }
    public bool Zones { get; }
    public bool ZoneSelector { get; }
    public bool KeyboardColor { get; }
    public bool BarColor { get; }

    public LightingColorState(HardwareCapabilities caps, KeyboardState keyboard, LightBarEffect barEffect)
    {
        // Scan still has a firmware color slot, but only Static (and static-only DCHU light bar) exposes manual swatch selection.
        BarColor = caps.HasLightBar && (caps.HasDchuLightBar || barEffect == LightBarEffect.Static);
        if (!caps.HasKeyboardLed) return;

        var effect = keyboard.Effect;
        if (caps.KeyboardBackend == KeyboardBackend.PerKey && caps.HasPerKeyCustomColors)
        {
            CustomVariant = effect switch
            {
                KeyboardEffect.Breathe => keyboard.BreatheCustom,
                KeyboardEffect.Blink => keyboard.BlinkCustom,
                KeyboardEffect.Ripple => keyboard.RippleCustom,
                KeyboardEffect.FadeInOut => keyboard.FadeCustom,
                _ => null,
            };
            Painting = effect == KeyboardEffect.Custom || (effect == KeyboardEffect.Blink && keyboard.BlinkCustom);
            KeyboardColor = Painting || effect == KeyboardEffect.Fn || CustomVariant == true;
            return;
        }

        Zones = caps.KeyboardBackend switch
        {
            KeyboardBackend.LegacySingleZone or KeyboardBackend.LegacyMultiZone =>
                effect is KeyboardEffect.Custom or KeyboardEffect.Breathe,
            KeyboardBackend.MultiZone => effect is KeyboardEffect.Wave or KeyboardEffect.Breathe or KeyboardEffect.Scan or
                KeyboardEffect.Ripple or KeyboardEffect.Snake or KeyboardEffect.Custom,
            _ => false,
        };
        // A single static zone uses the picker directly; there is no other zone to select or fill.
        ZoneSelector = Zones && caps.KeyboardBackend != KeyboardBackend.LegacySingleZone;
        KeyboardColor = Zones;
    }
}
