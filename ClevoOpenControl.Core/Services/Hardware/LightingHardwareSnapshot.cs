// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>Detached lighting state and restore slots for a single page load.</summary>
public sealed class LightingHardwareSnapshot
{
    internal LightingHardwareSnapshot(AppSettings settings, KeyboardState? simulated = null)
    {
        Keyboard = (simulated ?? settings.Keyboard).Clone();
        LastLitKeyboard = settings.LastLitKeyboard?.Clone();
        if (settings.LastLitLightBar is { } bar)
            LastLitLightBar = new LightBarSnapshot
            {
                Effect = bar.Effect,
                Brightness = bar.Brightness,
                Speed = bar.Speed,
                Color = bar.Color,
            };
    }

    public KeyboardState Keyboard { get; }
    public KeyboardState? LastLitKeyboard { get; }
    public LightBarSnapshot? LastLitLightBar { get; }
}

public sealed partial class HardwareService
{
    private const int LightingPageSize = LightingAppSettings.PageSize;
    private const int LightingPageBase = LightingAppSettings.PageBase;

    private static byte[]? ReadLightingPage(int page) =>
        DchuProtocol.TryReadApp(page, 0, LightingPageSize, out var data) ? data : null;

    // Overlay a single coherent read on a detached copy of the last saved settings. In
    // particular a failed page-2 read must not trigger a second attempt for the matrix or bar.
    internal static void ReadLightingPages(KeyboardState state, HardwareCapabilities caps, int? whiteLevel,
        bool includeMatrix, Func<int, byte[]?> readPage)
    {
        var backend = caps.KeyboardBackend;
        bool rgb = backend is KeyboardBackend.MultiZone or KeyboardBackend.LegacySingleZone or KeyboardBackend.LegacyMultiZone ||
                   (backend == KeyboardBackend.PerKey && caps.HasPerKeyCustomColors);
        if (backend == KeyboardBackend.WhiteOnly)
        {
            int max = SettingRanges.KeyboardBrightnessMax.Clamp(caps.KeyboardBrightnessMax);
            bool live = whiteLevel is >= 0 && whiteLevel <= max;
            state.Effect = KeyboardEffect.Custom;
            state.Speed = 1;
            state.DefaultColor = 0xFFFFFF;
            state.SleepTimerEnabled = false;
            state.Brightness = live ? whiteLevel.GetValueOrDefault() : Math.Clamp(state.Brightness, 0, max);
            state.Enabled = state.Brightness > 0 && (live || state.Enabled);
        }
        if (!rgb && !caps.HasLightBar) return;
        if (readPage(2) is not { Length: LightingPageSize } page) return;

        if (rgb)
        {
            bool legacy = backend is KeyboardBackend.LegacySingleZone or KeyboardBackend.LegacyMultiZone;
            byte mode = page[AppKeyMode - LightingPageBase];
            var effect = legacy ? MapLegacyEffectFromByte(mode) : (KeyboardEffect)mode;
            if (Enum.IsDefined(effect)) state.Effect = effect;
            int speed = page[AppKeySpeed - LightingPageBase];
            state.Speed = SettingRanges.KeyboardSpeed.Clamp(backend == KeyboardBackend.PerKey ? speed + 1 : speed);
            byte brightness = page[AppKeyBrightness - LightingPageBase];
            if (brightness <= 4) state.Brightness = brightness;
            state.Enabled = page[AppKeyEnabled - LightingPageBase] != 0;
            if (caps.HasKeyboardSleepTimer)
            {
                state.SleepTimerEnabled = page[AppKeySleepEnabled - LightingPageBase] != 0;
                int timer = AppKeySleepTime - LightingPageBase;
                int seconds = (page[timer] * 60 + page[timer + 1]) * 60 + page[timer + 2];
                state.SleepTimerSeconds = SettingRanges.KeyboardSleepSeconds.Contains(seconds) ? seconds : SettingRanges.KeyboardSleepSeconds.Default;
            }

            // Zero in an uninitialized color slot retains the application-side fallback.
            int Color(int address, int fallback) => Rgb(page, address - LightingPageBase) is > 0 and var rgbValue ? rgbValue : fallback;
            state.DefaultColor = Color(593, state.DefaultColor);
            if (backend == KeyboardBackend.PerKey)
            {
                state.BreatheCustom = page[AppBreatheStatus - LightingPageBase] == 1;
                state.BreatheColor = Color(AppBreatheColor, state.BreatheColor);
                state.BlinkCustom = page[AppBlinkStatus - LightingPageBase] == 1;
                state.BlinkColor = Color(AppBlinkColor, state.BlinkColor);
                state.RippleCustom = page[AppRippleStatus - LightingPageBase] == 1;
                state.RippleColor = Color(AppRippleColor, state.RippleColor);
                state.FadeCustom = page[AppFadeStatus - LightingPageBase] == 1;
                state.FadeColor = Color(AppFadeColor, state.FadeColor);
                state.FnColor = Color(AppFnColor, state.FnColor);
                // Startup also needs the actual matrix before rearming a host-driven custom blink.
                bool needMatrix = includeMatrix || (state.Effect == KeyboardEffect.Blink && state.BlinkCustom && state.Enabled);
                if (needMatrix && readPage(3) is { Length: LightingPageSize } second)
                {
                    var colors = PerKeyHidBackend.DecodeColors(
                        page.AsSpan(LightingAppSettings.PerKeyMatrix - LightingPageBase), second);
                    if (colors.Any(c => c != 0)) state.PerKeyColors = colors;
                }
            }
            else if (legacy)
            {
                // Legacy CC30: [flag, R, G, B] starting at offset 84; no modern zone overlay.
                int count = backend == KeyboardBackend.LegacySingleZone ? 1 : 3;
                for (int i = 0; i < count; i++)
                {
                    int offset = 84 + i * 4;
                    if (page[offset] != 0) state.ZoneColors[i] = Rgb(page, offset + 1);
                }
            }
            else
            {
                ReadOnlySpan<int> addresses = [597, 601, 605, 522, 539, 525];
                for (int i = 0; i < addresses.Length; i++)
                    state.ZoneColors[i] = Rgb(page, addresses[i] - LightingPageBase);
            }
        }

        if (!caps.HasLightBar) return;
        if (caps.HasDchuLightBar)
        {
            int enableOffset = LightingAppSettings.LegacyLightBarEnabled - LightingPageBase;
            int colorOffset = LightingAppSettings.LegacyLightBarColor - LightingPageBase;
            if (page[enableOffset] > 1) return;
            state.LightBarEffect = LightBarEffect.Static;
            state.LightBarBrightness = page[enableOffset] != 0 ? Math.Max(1, state.LightBarBrightness) : 0;
            int dchuColor = Rgb(page, colorOffset);
            if (dchuColor != 0)
            {
                state.LightBarColor = dchuColor;
                state.LightBarColorsByEffect[LightBarEffect.Static] = dchuColor;
            }
            return;
        }
        var bar = page.AsSpan(X58xWNxLightBarProfile.StateAddress - LightingPageBase, X58xWNxLightBarProfile.StateLength).ToArray();
        if (!X58xWNxLightBarProfile.IsStateValid(bar)) return;
        state.LightBarEffect = bar[0] == 5 ? LightBarEffect.Color : (LightBarEffect)bar[0];
        state.LightBarSpeed = bar[1];
        state.LightBarBrightness = bar[2];
        // Only static and scan have firmware color slots. Leave all other app memories intact.
        if (bar[3] is >= 1 and <= 7) state.LightBarColorsByEffect[LightBarEffect.Static] = LightingRulesNative.LightBarPaletteRgb(bar[3]);
        if (bar[4] is >= 1 and <= 7) state.LightBarColorsByEffect[LightBarEffect.Scan] = LightingRulesNative.LightBarPaletteRgb(bar[4]);
        if (state.LightBarColorsByEffect.TryGetValue(state.LightBarEffect, out int color) && color != 0)
            state.LightBarColor = color;
    }
}
