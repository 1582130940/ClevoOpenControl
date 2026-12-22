// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Xml.Linq;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Tests;

internal static class LightingColorTests
{
    internal static void Run()
    {
        EditorsStartCollapsed();
        var caps = new HardwareCapabilities
        {
            HasKeyboardLed = true,
            KeyboardBackend = KeyboardBackend.PerKey,
            HasPerKeyCustomColors = true,
        };
        var keyboard = new KeyboardState { BreatheColor = 0x123456, RippleColor = 0x654321 };
        keyboard.PerKeyColors[42] = 0xABCDEF;
        LightingColorState State(LightBarEffect bar = LightBarEffect.Static) => new(caps, keyboard, bar);

        foreach (var effect in new[] { KeyboardEffect.Breathe, KeyboardEffect.Blink, KeyboardEffect.Ripple, KeyboardEffect.FadeInOut })
        {
            keyboard.Effect = effect;
            foreach (bool custom in new[] { false, true, false, true })
            {
                switch (effect)
                {
                    case KeyboardEffect.Breathe: keyboard.BreatheCustom = custom; break;
                    case KeyboardEffect.Blink: keyboard.BlinkCustom = custom; break;
                    case KeyboardEffect.Ripple: keyboard.RippleCustom = custom; break;
                    case KeyboardEffect.FadeInOut: keyboard.FadeCustom = custom; break;
                }
                var state = State();
                Check(state.CustomVariant == custom && state.KeyboardColor == custom && !state.Zones &&
                      state.Painting == (custom && effect == KeyboardEffect.Blink), $"Wrong {effect} variant: custom={custom}");
            }
        }
        foreach (var effect in new[] { KeyboardEffect.Random, KeyboardEffect.Custom, KeyboardEffect.Random,
                                       KeyboardEffect.Wave, KeyboardEffect.Scan, KeyboardEffect.Snake, KeyboardEffect.Fn })
        {
            keyboard.Effect = effect;
            var state = State();
            Check(state.CustomVariant is null && !state.Zones && state.Painting == (effect == KeyboardEffect.Custom) &&
                  state.KeyboardColor == (effect is KeyboardEffect.Custom or KeyboardEffect.Fn), $"Wrong per-key editor for {effect}");
        }
        keyboard.Effect = KeyboardEffect.Breathe;
        Check(State().KeyboardColor && keyboard.BreatheColor == 0x123456 && keyboard.RippleColor == 0x654321 &&
              keyboard.PerKeyColors[42] == 0xABCDEF, "Effect changes lost custom colors");
        caps.HasPerKeyCustomColors = false;
        Check(State() is { CustomVariant: null, KeyboardColor: false, Painting: false }, "Missing per-key capability");

        keyboard.ZoneColors[0] = 0x112233;
        keyboard.Effect = KeyboardEffect.Custom;
        caps.KeyboardBackend = KeyboardBackend.LegacySingleZone;
        Check(State() is { Zones: true, KeyboardColor: true }, "A static-only keyboard must keep its color editor");
        foreach (var backend in new[] { KeyboardBackend.LegacySingleZone, KeyboardBackend.LegacyMultiZone, KeyboardBackend.MultiZone })
        {
            caps.KeyboardBackend = backend;
            caps.HasLegacyRgbEffects = backend != KeyboardBackend.MultiZone;
            foreach (var effect in Enum.GetValues<KeyboardEffect>())
            {
                keyboard.Effect = effect;
                bool zones = effect is KeyboardEffect.Custom or KeyboardEffect.Breathe || (backend == KeyboardBackend.MultiZone &&
                    effect is KeyboardEffect.Wave or KeyboardEffect.Scan or KeyboardEffect.Ripple or KeyboardEffect.Snake);
                var state = State();
                Check(state.Zones == zones && state.ZoneSelector == (zones && backend != KeyboardBackend.LegacySingleZone) &&
                      state.KeyboardColor == zones && !state.Painting && state.CustomVariant is null,
                    $"Wrong zone controls for {backend}/{effect}");
            }
        }
        keyboard.Effect = KeyboardEffect.Custom;
        Check(State().Zones && keyboard.ZoneColors[0] == 0x112233 && !State().BarColor, "Zone colors or absent light bar");
        caps.HasLightBar = true;
        Check(State(LightBarEffect.Random) is { Zones: true, BarColor: false }, "A random bar hid the keyboard editor");
        caps.HasKeyboardLed = false;
        foreach (var bar in Enum.GetValues<LightBarEffect>())
            Check(!State(bar).KeyboardColor && State(bar).BarColor == (bar is LightBarEffect.Static or LightBarEffect.Scan),
                $"Wrong bar-only palette for {bar}");
        caps.HasKeyboardLed = true;
        caps.KeyboardBackend = KeyboardBackend.WhiteOnly;
        Check(State() is { KeyboardColor: false, Zones: false, Painting: false, BarColor: true }, "White-only and bar must be independent");
        Check(default(LightingColorState) is { CustomVariant: null, KeyboardColor: false, Zones: false, ZoneSelector: false, Painting: false, BarColor: false },
            "Editors must collapse between visits");
    }

    // Inspect the embedded markup without constructing a page or starting a preview.
    private static void EditorsStartCollapsed()
    {
        using var stream = typeof(LightingColorTests).Assembly.GetManifestResourceStream("Preview.Lighting.xaml")
            ?? throw new InvalidOperationException("Missing lighting markup");
        var page = XDocument.Load(stream);
        XName name = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml") + "Name";
        XElement Named(string id) => page.Descendants().Single(e => (string?)e.Attribute(name) == id);
        foreach (string id in new[] { "KeyboardOffButton", "KeyboardRestoreButton", "LightBarOffButton", "LightBarRestoreButton" })
            Check((string?)Named(id).Attribute("IsEnabled") == "False", $"{id} must not be active before the snapshot");
        foreach (string id in new[] { "SpeedPanel", "EffectTitleHeader", "EffectPanel", "ColorEditorPanel", "ZoneEditPanel", "PerKeyPanel", "VariantPanel", "LightBarColorHeader", "LightBarPalettePanel" })
            Check((string?)Named(id).Attribute("Visibility") == "Collapsed", $"{id} must start collapsed");
        Check(Named("KeyboardColorPickerHost").Parent == Named("ColorEditorPanel") &&
              Named("VariantPanel").Parent == Named("ColorEditorPanel").Parent &&
              Named("LightBarColorHint").Parent == Named("LightBarColorHeader"), "Color controls must collapse with their headers, not the selector");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
