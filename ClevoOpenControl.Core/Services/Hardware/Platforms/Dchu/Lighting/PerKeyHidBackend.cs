// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Per-key RGB backend (HID 048D:8910, report 0xCC, AppSettings page 2/3 matrix). MCU-native
/// effects are sent as feature report commands; Blink and Ripple/FadeInOut use the host-side
/// <see cref="PerKeyEffectEngine"/> because the controller cannot generate them alone.
/// </summary>
internal sealed class PerKeyHidBackend(Func<bool> isAsleep, Action ensureAwake)
{
    private readonly object _engineGate = new();
    private readonly Func<bool> _isAsleep = isAsleep;
    private readonly Action _ensureAwake = ensureAwake;
    private PerKeyEffectEngine? _engine;

    internal static int MatrixOffset(int ledIndex) => LightingRulesNative.PerKeyMatrixOffset(ledIndex);
    internal static byte BrightnessRaw(int brightness) => (byte)LightingRulesNative.PerKeyBrightnessRaw(brightness);

    /// <summary>Reads the saved 120-LED static color matrix (page2 128..255 + page3 0..255).</summary>
    internal static bool TryReadColors(out int[] colors)
    {
        colors = new int[120];
        if (!DchuProtocol.TryReadApp(DchuConstants.Pages.KeyboardMatrixFirst, 128, 128, out var first) ||
            !DchuProtocol.TryReadApp(DchuConstants.Pages.KeyboardMatrixSecond, 0, DchuConstants.PacketSize, out var second))
            return false;
        colors = DecodeColors(first, second);
        return true;
    }

    internal static int[] DecodeColors(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
    {
        // The split is exactly at row 2. Each 64-byte row includes the MCU's padding.
        var colors = new int[120];
        for (int i = 0; i < colors.Length; i++)
        {
            int offset = MatrixOffset(i);
            colors[i] = offset < first.Length ? Rgb(first, offset) : Rgb(second, offset - first.Length);
        }
        return colors;
    }

    internal static bool WriteColorMatrix(LightingWrite write, int[] colors)
    {
        if (colors.Length != 120 || write.Page(3) is null) return false;
        var matrix = LightingRulesNative.BuildPerKeyMatrix(colors);
        return write.Write(LightingAppSettings.PerKeyMatrix, matrix[..128]) &&
               write.Write(DchuConstants.PageOffset(DchuConstants.Pages.KeyboardMatrixSecond, 0), matrix[128..]);
    }

    /// <summary>Sends only the per-key brightness/speed command [9, level, speed, 0, 0].</summary>
    internal bool TrySendLevel(bool hasPerKeyCustomColors, int brightness, int speedIndex, bool enabled)
    {
        if (!hasPerKeyCustomColors) return false;
        _ensureAwake();
        using var hid = PerKeyHidService.TryOpen(out var error);
        if (hid is null)
        {
            AppEnvironment.Log("Per-key HID open failed: " + error);
            return false;
        }
        byte level = enabled ? BrightnessRaw(SettingRanges.LightBarBrightness.Clamp(brightness)) : (byte)0;
        byte speed = enabled ? (byte)SettingRanges.KeyboardSpeedIndex.Clamp(speedIndex) : (byte)0;
        bool ok = hid.TrySend(9, level, speed, 0, 0);
        if (!ok) AppEnvironment.Log($"Per-key level command failed (brightness={brightness}, speed={speedIndex}, enabled={enabled})");
        return ok;
    }

    internal bool SendStatic(KeyboardState state)
    {
        _ensureAwake();
        StopEffect();
        using var hid = PerKeyHidService.TryOpen(out var error);
        if (hid is null) { AppEnvironment.Log("Per-key HID open failed: " + error); return false; }
        return hid.ApplyStatic(state.PerKeyColors, state.Brightness, state.Speed - 1, state.Enabled);
    }

    private void StopEffect()
    {
        PerKeyEffectEngine? engine;
        lock (_engineGate) engine = _engine;
        try { engine?.Stop(); } catch (Exception ex) { AppEnvironment.Log("Per-key effect stop failed", ex); }
    }

    private PerKeyEffectEngine EnsureEngine()
    {
        lock (_engineGate)
        {
            _engine ??= new PerKeyEffectEngine(_isAsleep);
            return _engine;
        }
    }

    internal bool TryGetBlinkFrame(out bool on, out int[] colors)
    {
        PerKeyEffectEngine? engine;
        lock (_engineGate) engine = _engine;
        if (engine is null)
        {
            on = false;
            colors = [];
            return false;
        }
        return engine.TryGetBlinkFrame(out on, out colors);
    }

    internal bool TryCopyBlinkFrame(int[] destination, out bool on)
    {
        PerKeyEffectEngine? engine;
        lock (_engineGate) engine = _engine;
        if (engine is null)
        {
            on = false;
            return false;
        }
        return engine.TryCopyBlinkFrame(destination, out on);
    }

    /// <summary>
    /// Applies a per-key dynamic effect. MCU-native effects are sent directly; Blink is driven
    /// on the host with per-LED frames and Ripple/FadeInOut forward key presses to MCU commands 7/8.
    /// </summary>
    internal bool TryApplyEffect(KeyboardState state, bool hasPerKeyCustomColors)
    {
        if (!hasPerKeyCustomColors) return false;
        _ensureAwake();
        StopEffect();
        int brightness = SettingRanges.LightBarBrightness.Clamp(state.Brightness);
        int speedIndex = SettingRanges.KeyboardSpeedIndex.Clamp(state.Speed - 1);
        bool enabled = state.Enabled && brightness > 0;

        if (state.Effect == KeyboardEffect.Blink)
        {
            var engine = EnsureEngine();
            bool engineOk = engine.StartBlink(state.PerKeyColors, randomPerKey: !state.BlinkCustom, brightness, state.Speed, enabled);
            if (!engineOk)
                AppEnvironment.Log($"Per-key blink engine failed: random={!state.BlinkCustom} brightness={brightness} speed={state.Speed} enabled={enabled}");
            return engineOk;
        }

        if (state.Effect is KeyboardEffect.Ripple or KeyboardEffect.FadeInOut)
        {
            if (!enabled)
            {
                using var offHid = PerKeyHidService.TryOpen(out var offError);
                if (offHid is null)
                {
                    AppEnvironment.Log("Per-key HID open failed: " + offError);
                    return false;
                }
                return offHid.TrySend(9, 0, 0, 0, 0);
            }
            bool custom = state.Effect == KeyboardEffect.Ripple ? state.RippleCustom : state.FadeCustom;
            int color = state.Effect == KeyboardEffect.Ripple ? state.RippleColor : state.FadeColor;
            var engine = EnsureEngine();
            bool engineOk = engine.StartReactive(state.Effect, custom, color, brightness, state.Speed, enabled);
            if (!engineOk)
                AppEnvironment.Log($"Per-key {state.Effect} reactive engine failed: custom={custom} brightness={brightness} speed={state.Speed}");
            return engineOk;
        }

        using var hid = PerKeyHidService.TryOpen(out var error);
        if (hid is null)
        {
            AppEnvironment.Log("Per-key HID open failed: " + error);
            return false;
        }
        if (!enabled) return hid.TrySend(9, 0, 0, 0, 0);
        if (state.Effect == KeyboardEffect.Fn)
        {
            bool fnOk = hid.ApplyFnHighlight(state.FnColor, brightness, speedIndex, enabled: true);
            if (!fnOk) AppEnvironment.Log($"Per-key Fn highlight failed: brightness={brightness}, speed={state.Speed}");
            return fnOk;
        }

        bool ok = true;
        switch (state.Effect)
        {
            case KeyboardEffect.Wave:
                ok = hid.TrySend(0, 4, 0, 0, 0);
                break;
            case KeyboardEffect.Breathe:
                if (state.BreatheCustom)
                {
                    var c = RgbBytes(state.BreatheColor);
                    ok = hid.TrySend(10, 170, c[0], c[1], c[2]);
                }
                else ok = hid.TrySend(10, 0, 0, 0, 0);
                break;
            case KeyboardEffect.Random:
                ok = hid.TrySend(0, 9, 0, 0, 0);
                break;
            case KeyboardEffect.Scan:
                ok = hid.TrySend(0, 10, 0, 0, 0);
                break;
            case KeyboardEffect.Snake:
                ok = hid.TrySend(0, 11, 0, 0, 0);
                break;
            default:
                ok = hid.TrySend(0, 12, 0, 0, 0);
                break;
        }
        ok &= hid.TrySend(9, BrightnessRaw(brightness), (byte)speedIndex, 0, 0);
        if (!ok) AppEnvironment.Log($"Per-key effect command failed: effect={state.Effect} brightness={brightness} speed={state.Speed}");
        return ok;
    }

    internal void Dispose()
    {
        PerKeyEffectEngine? engine;
        lock (_engineGate)
        {
            engine = _engine;
            _engine = null;
        }
        try { engine?.Dispose(); } catch { }
        try { StopEffect(); } catch { }
    }

    private static int Rgb(ReadOnlySpan<byte> data, int offset) =>
        (data[offset] << 16) | (data[offset + 1] << 8) | data[offset + 2];

    private static byte[] RgbBytes(int rgb) =>
        [(byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF)];
}
