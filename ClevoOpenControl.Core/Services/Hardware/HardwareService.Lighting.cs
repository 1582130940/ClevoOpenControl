// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using ClevoOpenControl.Models;
using Microsoft.Win32;

namespace ClevoOpenControl.Services.Hardware;

public sealed partial class HardwareService
{
    // ---------------------------------------------------------------------
    // Keyboard / light bar (CC 4.0 protocol)
    // ---------------------------------------------------------------------
    public KeyboardState ReadKeyboardState()
    {
        lock (_hardwareWriteGate) { return ReadKeyboardStateCore(); }
    }

    private KeyboardState ReadKeyboardStateCore()
    {
        var state = new KeyboardState();
        if (AppEnvironment.IsSafeMode) return CloneState(_mockKeyboard);
        if (Capabilities.KeyboardBackend == KeyboardBackend.WhiteOnly)
        {
            // White-only keyboard: brightness is the only firmware control. Prefer the live
            // 0x3D read; when the command is unavailable, keep the app-saved brightness.
            state.Effect = KeyboardEffect.Custom;
            state.Speed = 1;
            state.DefaultColor = 0xFFFFFF;
            state.SleepTimerEnabled = false;
            if (TryReadWhiteKeyboardBrightness(out int whiteLevel))
            {
                state.Brightness = whiteLevel;
                state.Enabled = whiteLevel > 0;
            }
            else
            {
                var saved = _settings.Current.Keyboard;
                state.Brightness = Math.Clamp(saved.Brightness, 0, WhiteKeyboardBrightnessMax);
                state.Enabled = saved.Enabled && state.Brightness > 0;
            }
        }
        else if (Capabilities.KeyboardBackend != KeyboardBackend.None)
        {
            if (DchuProtocol.TryReadAppLinear(AppKeyMode, 1, out var mode))
                state.Effect = (KeyboardEffect)mode[0];
            if (DchuProtocol.TryReadAppLinear(AppKeySpeed, 1, out var speed))
            {
                // Per-key MCU stores speed as 0..2; other backends store 1..3.
                state.Speed = Capabilities.KeyboardBackend == KeyboardBackend.PerKey
                    ? Math.Clamp((int)speed[0] + 1, 1, 3)
                    : Math.Clamp((int)speed[0], 1, 3);
            }
            if (DchuProtocol.TryReadAppLinear(AppKeyBrightness, 1, out var bright) && bright[0] <= 4) state.Brightness = bright[0];
            if (DchuProtocol.TryReadAppLinear(AppKeyEnabled, 1, out var en)) state.Enabled = en[0] != 0;
            if (DchuProtocol.TryReadAppLinear(AppKeySleepEnabled, 1, out var st)) state.SleepTimerEnabled = st[0] != 0;
            if (DchuProtocol.TryReadAppLinear(AppKeySleepTime, 3, out var tm))
            {
                // AppSettings 549..551 stores hours, minutes, seconds (CC computes total seconds).
                int seconds = (tm[0] * 60 + tm[1]) * 60 + tm[2];
                state.SleepTimerSeconds = seconds >= 5 ? seconds : 30;
            }

            // 0 = random/multicolor (default), 1 = custom color; uninitialised values default to random.
            if (DchuProtocol.TryReadAppLinear(AppBreatheStatus, 1, out var bs)) state.BreatheCustom = bs[0] == 1;
            if (DchuProtocol.TryReadAppLinear(AppBreatheColor, 3, out var bc)) state.BreatheColor = Rgb(bc, 0);
            if (DchuProtocol.TryReadAppLinear(AppBlinkStatus, 1, out var bls)) state.BlinkCustom = bls[0] == 1;
            if (DchuProtocol.TryReadAppLinear(AppBlinkColor, 3, out var blc)) state.BlinkColor = Rgb(blc, 0);
            if (DchuProtocol.TryReadAppLinear(AppRippleStatus, 1, out var rs)) state.RippleCustom = rs[0] == 1;
            if (DchuProtocol.TryReadAppLinear(AppRippleColor, 3, out var rc)) state.RippleColor = Rgb(rc, 0);
            if (DchuProtocol.TryReadAppLinear(AppFadeStatus, 1, out var fs)) state.FadeCustom = fs[0] == 1;
            if (DchuProtocol.TryReadAppLinear(AppFadeColor, 3, out var fc)) state.FadeColor = Rgb(fc, 0);
            if (DchuProtocol.TryReadAppLinear(AppFnColor, 3, out var fnc)) state.FnColor = Rgb(fnc, 0);
            if (Capabilities.KeyboardBackend is KeyboardBackend.MultiZone or KeyboardBackend.LegacyMultiZone)
            {
                // CC 4.0 stores six zone colors: 1-4 at 597/601/605/522, zone 5 at 539, zone 6 at 525.
                int[] zoneRegs = [597, 601, 605, 522, 539, 525];
                for (int i = 0; i < zoneRegs.Length; i++)
                {
                    if (DchuProtocol.TryReadAppLinear(zoneRegs[i], 3, out var z)) state.ZoneColors[i] = Rgb(z, 0);
                }
            }
            if (Capabilities.KeyboardBackend is KeyboardBackend.LegacySingleZone or KeyboardBackend.LegacyMultiZone)
            {
                // Legacy 15-color page-2 layout (CC30): 32 effect, 35 brightness,
                // 36-39 sleep timer, 80 power, 81..83 all-color, 84+4*i zone [flag,R,G,B].
                if (DchuProtocol.TryReadApp(2, 80, 1, out var on)) state.Enabled = on[0] != 0;
                if (DchuProtocol.TryReadApp(2, 32, 1, out var modeByte))
                    state.Effect = MapLegacyEffectFromByte(modeByte[0]);
                if (DchuProtocol.TryReadApp(2, 35, 1, out var lvl) && lvl[0] <= 4) state.Brightness = lvl[0];
                if (DchuProtocol.TryReadApp(2, 36, 4, out var timer))
                {
                    int seconds = (timer[1] * 60 + timer[2]) * 60 + timer[3];
                    state.SleepTimerEnabled = timer[0] != 0;
                    if (seconds >= 5) state.SleepTimerSeconds = seconds;
                }
                if (DchuProtocol.TryReadApp(2, 81, 3, out var allRgb)) state.DefaultColor = Rgb(allRgb, 0);
                for (int i = 0; i < 3; i++)
                {
                    if (DchuProtocol.TryReadApp(2, 84 + 4 * i, 4, out var z) && z[0] != 0)
                        state.ZoneColors[i] = (z[1] << 16) | (z[2] << 8) | z[3];
                }
            }
        }

        // Light bar persisted state (X58): 19-byte block at AppSettings linear 620:
        // [0] effect 0..5, [1] speed 1..3, [2] brightness 0..4, [3] static color, [4] scan color.
        if (LightBar.TryReadPersistedState(out var lb))
        {
            state.LightBarEffect = lb[0] switch
            {
                0 => LightBarEffect.Static,
                1 => LightBarEffect.Breathe,
                2 => LightBarEffect.Wave,
                3 => LightBarEffect.Random,
                4 => LightBarEffect.Scan,
                5 => LightBarEffect.Color,
                _ => LightBarEffect.Static,
            };
            state.LightBarSpeed = Math.Clamp((int)lb[1], 1, 3);
            state.LightBarBrightness = Math.Clamp((int)lb[2], 0, 4);
            byte colorId = state.LightBarEffect == LightBarEffect.Scan ? lb[4] : lb[3];
            if (colorId is >= 1 and <= 7) state.LightBarColor = LightingRulesNative.LightBarPaletteRgb(colorId);
        }
        return state;
    }

    private bool LegacyKeyboardType38 => AppEnvironment.IsSafeMode
        ? false
        : Capabilities.LegacyRgbKeyboard && _legacyKbType == 38;
    private int _legacyKbType;

    private bool IsWhiteOnlyKeyboard => !AppEnvironment.IsSafeMode &&
        Capabilities.KeyboardBackend == KeyboardBackend.WhiteOnly;

    private int WhiteKeyboardBrightnessMax => Math.Clamp(Capabilities.KeyboardBrightnessMax, 1, 5);

    /// <summary>
    /// Reads the white-only keyboard brightness through DCHU 0x3D. Firmware that does not
    /// expose the read command returns false so the caller keeps the app-saved brightness.
    /// </summary>
    private bool TryReadWhiteKeyboardBrightness(out int level)
    {
        level = 0;
        if (!IsWhiteOnlyKeyboard) return false;
        int max = WhiteKeyboardBrightnessMax;
        if (DchuProtocol.TryGetInteger(61, out var raw) && raw >= 0 && raw <= max)
        {
            level = raw;
            return true;
        }
        return false;
    }

    private bool SendWhiteKeyboardBrightness(int level)
    {
        int clamped = Math.Clamp(level, 0, WhiteKeyboardBrightnessMax);
        bool ok = DchuProtocol.SetWhiteKeyboardBrightness(clamped);
        if (!ok) AppEnvironment.Log($"White keyboard brightness write failed (level={clamped})");
        return ok;
    }

    private static KeyboardState CloneState(KeyboardState s) => new()
    {
        Effect = s.Effect,
        Speed = s.Speed,
        Brightness = s.Brightness,
        Enabled = s.Enabled,
        SleepTimerEnabled = s.SleepTimerEnabled,
        SleepTimerSeconds = s.SleepTimerSeconds,
        PerKeyColors = s.PerKeyColors.ToArray(),
        BreatheCustom = s.BreatheCustom,
        BreatheColor = s.BreatheColor,
        BlinkCustom = s.BlinkCustom,
        BlinkColor = s.BlinkColor,
        RippleCustom = s.RippleCustom,
        RippleColor = s.RippleColor,
        FadeCustom = s.FadeCustom,
        FadeColor = s.FadeColor,
        FnColor = s.FnColor,
        DefaultColor = s.DefaultColor,
        ZoneColors = [.. s.ZoneColors],
        LightBarEffect = s.LightBarEffect,
        LightBarBrightness = s.LightBarBrightness,
        LightBarSpeed = s.LightBarSpeed,
        LightBarColor = s.LightBarColor,
        LightBarColorsByEffect = new Dictionary<LightBarEffect, int>(s.LightBarColorsByEffect ?? KeyboardState.CreateDefaultLightBarColors()),
    };

    /// <summary>
    /// Defaults: Wave effect, speed 2, brightness 2, sleep timer 30 s enabled, random multicolor
    /// for every effect that supports it, blue accent colors (Fn color red), light bar static
    /// blue at speed 2 brightness 2.
    /// </summary>
    public static KeyboardState CreateCcDefaultState() => new()
    {
        Effect = KeyboardEffect.Wave,
        Speed = 2,
        Brightness = 2,
        Enabled = true,
        SleepTimerEnabled = true,
        SleepTimerSeconds = 30,
        PerKeyColors = Enumerable.Repeat(0x0000FF, 120).ToArray(),
        BreatheCustom = false,
        BreatheColor = 0x0000FF,
        BlinkCustom = false,
        BlinkColor = 0x0000FF,
        RippleCustom = false,
        RippleColor = 0x0000FF,
        FadeCustom = false,
        FadeColor = 0x0000FF,
        FnColor = 0xFF0000,
        DefaultColor = 0x0000FF,
        ZoneColors = [0x0000FF, 0x0000FF, 0x0000FF, 0x0000FF, 0x000000, 0x000000],
        LightBarEffect = LightBarEffect.Static,
        LightBarBrightness = 2,
        LightBarSpeed = 2,
        LightBarColor = 0x0000FF,
        LightBarColorsByEffect = KeyboardState.CreateDefaultLightBarColors(),
    };

    /// <summary>Restores the keyboard to CC defaults, applies them, and persists the state.</summary>
    public KeyboardState ResetKeyboardDefaults()
    {
        lock (_hardwareWriteGate) { return ResetKeyboardDefaultsCore(); }
    }

    private KeyboardState ResetKeyboardDefaultsCore()
    {
        var defaults = CreateCcDefaultState();
        if (Capabilities.LegacyRgbKeyboard) defaults.Effect = KeyboardEffect.Custom;
        if (Capabilities.KeyboardBackend == KeyboardBackend.WhiteOnly)
        {
            defaults.Effect = KeyboardEffect.Custom;
            defaults.Speed = 1;
            defaults.SleepTimerEnabled = false;
            defaults.DefaultColor = 0xFFFFFF;
            defaults.Brightness = Math.Clamp(defaults.Brightness, 0, WhiteKeyboardBrightnessMax);
        }
        if (Capabilities.KeyboardBackend != KeyboardBackend.None)
        {
            if (Capabilities.KeyboardBackend == KeyboardBackend.PerKey && Capabilities.HasPerKeyCustomColors &&
                !AppEnvironment.IsSafeMode)
            {
                ApplyPerKeyCustom(defaults.PerKeyColors, defaults.Brightness, defaults.Speed, enabled: true);
            }
            ApplyKeyboardState(defaults);
            // Reset every random-capable effect back to its default random multicolor mode;
            // ApplyKeyboardState only writes the status byte of the active effect.
            if (Capabilities.KeyboardBackend == KeyboardBackend.PerKey)
            {
                DchuProtocol.WriteAppLinearByte(AppBreatheStatus, 0);
                DchuProtocol.WriteAppLinearByte(AppBlinkStatus, 0);
                DchuProtocol.WriteAppLinearByte(AppRippleStatus, 0);
                DchuProtocol.WriteAppLinearByte(AppFadeStatus, 0);
            }
        }
        _settings.Update(s => s.Keyboard = CloneState(defaults));
        return defaults;
    }

    /// <summary>Restores the light bar to the CC default static blue state.</summary>
    public bool ResetLightBarDefaults()
    {
        lock (_hardwareWriteGate) { return ResetLightBarDefaultsCore(); }
    }

    private bool ResetLightBarDefaultsCore()
    {
        var defaults = CreateCcDefaultState();
        if (Capabilities.HasLightBar &&
            !ApplyLightBar(defaults.LightBarEffect, defaults.LightBarBrightness, defaults.LightBarSpeed, defaults.LightBarColor))
            return false;
        _settings.Update(s =>
        {
            var saved = s.Keyboard;
            saved.LightBarEffect = defaults.LightBarEffect;
            saved.LightBarBrightness = defaults.LightBarBrightness;
            saved.LightBarSpeed = defaults.LightBarSpeed;
            saved.LightBarColor = defaults.LightBarColor;
        });
        return true;
    }

    public bool SetKeyboardBrightness(int brightness)
    {
        lock (_hardwareWriteGate) { return SetKeyboardBrightnessCore(brightness); }
    }

    private bool SetKeyboardBrightnessCore(int brightness)
    {
        int max = Capabilities.KeyboardBackend == KeyboardBackend.WhiteOnly
            ? WhiteKeyboardBrightnessMax
            : 4;
        brightness = Math.Clamp(brightness, 0, max);
        if (AppEnvironment.IsSafeMode) { _mockKeyboard.Brightness = brightness; _mockKeyboard.Enabled = brightness > 0; return true; }
        if (!Capabilities.HasKeyboardLed) return false;
        if (Capabilities.KeyboardBackend == KeyboardBackend.WhiteOnly)
            return SendWhiteKeyboardBrightness(brightness);
        EnsureKeyboardAwake();
        StopPerKeyEffect();
        bool ok = DchuProtocol.WriteAppLinearByte(AppKeyBrightness, (byte)brightness);
        ok &= DchuProtocol.WriteAppLinearByte(AppKeyEnabled, brightness > 0 ? (byte)1 : (byte)0);
        if (Capabilities.KeyboardBackend == KeyboardBackend.PerKey)
        {
            int speedIndex = 0;
            if (DchuProtocol.TryReadAppLinear(AppKeySpeed, 1, out var sp)) speedIndex = Math.Clamp((int)sp[0], 0, 2);
            bool hidOk = TrySendPerKeyLevel(brightness, speedIndex, brightness > 0);
            ok = ok && hidOk;
        }
        else if (Capabilities.KeyboardBackend == KeyboardBackend.MultiZone)
        {
            var state = ReadKeyboardState();
            state.Brightness = brightness;
            state.Enabled = brightness > 0;
            ok &= WriteMultiZone(state);
        }
        else if (Capabilities.KeyboardBackend is KeyboardBackend.LegacySingleZone or KeyboardBackend.LegacyMultiZone)
        {
            var saved = _settings.Current.Keyboard;
            int[] colors = [saved.ZoneColors.ElementAtOrDefault(0), saved.ZoneColors.ElementAtOrDefault(1), saved.ZoneColors.ElementAtOrDefault(2)];
            var currentEffect = saved.Effect;
            ok &= ApplyLegacyRgb(colors, brightness, brightness > 0, currentEffect, saved.Speed);
        }
        return ok;
    }

    public bool SetKeyboardSpeed(int speed)
    {
        lock (_hardwareWriteGate) { return SetKeyboardSpeedCore(speed); }
    }

    private bool SetKeyboardSpeedCore(int speed)
    {
        speed = Math.Clamp(speed, 1, 3);
        if (AppEnvironment.IsSafeMode) { _mockKeyboard.Speed = speed; return true; }
        if (!Capabilities.HasKeyboardLed) return false;
        if (Capabilities.KeyboardBackend == KeyboardBackend.WhiteOnly) return false;
        EnsureKeyboardAwake();
        StopPerKeyEffect();
        byte stored = Capabilities.KeyboardBackend == KeyboardBackend.PerKey ? (byte)(speed - 1) : (byte)speed;
        bool ok = DchuProtocol.WriteAppLinearByte(AppKeySpeed, stored);
        if (Capabilities.KeyboardBackend == KeyboardBackend.PerKey)
        {
            int brightness = 0; bool enabled = true;
            if (DchuProtocol.TryReadAppLinear(AppKeyBrightness, 1, out var br)) brightness = Math.Clamp((int)br[0], 0, 4);
            if (DchuProtocol.TryReadAppLinear(AppKeyEnabled, 1, out var en)) enabled = en[0] != 0;
            bool hidOk = TrySendPerKeyLevel(brightness, speed - 1, enabled);
            ok = ok && hidOk;
        }
        return ok;
    }

    private static byte PerKeyBrightnessRaw(int brightness) =>
        (byte)LightingRulesNative.PerKeyBrightnessRaw(brightness);

    /// <summary>Sends only the per-key brightness/speed command [9, level, speed, 0, 0].</summary>
    private bool TrySendPerKeyLevel(int brightness, int speedIndex, bool enabled)
    {
        if (!Capabilities.HasPerKeyCustomColors) return false;
        EnsureKeyboardAwake();
        using var hid = PerKeyHidService.TryOpen(out var error);
        if (hid is null)
        {
            AppEnvironment.Log("Per-key HID open failed: " + error);
            return false;
        }
        byte level = enabled ? PerKeyBrightnessRaw(Math.Clamp(brightness, 0, 4)) : (byte)0;
        byte speed = enabled ? (byte)Math.Clamp(speedIndex, 0, 2) : (byte)0;
        bool ok = hid.TrySend(9, level, speed, 0, 0);
        if (!ok) AppEnvironment.Log($"Per-key level command failed (brightness={brightness}, speed={speedIndex}, enabled={enabled})");
        return ok;
    }

    private void StopPerKeyEffect()
    {
        PerKeyEffectEngine? engine;
        lock (_perKeyEngineGate) engine = _perKeyEngine;
        try { engine?.Stop(); } catch (Exception ex) { AppEnvironment.Log("Per-key effect stop failed", ex); }
    }

    private PerKeyEffectEngine EnsurePerKeyEngine()
    {
        lock (_perKeyEngineGate)
        {
            _perKeyEngine ??= new PerKeyEffectEngine(() => IsLightingAsleep);
            return _perKeyEngine;
        }
    }

    /// <summary>Exposes the host-driven blink frame to the lighting preview for frame-accurate sync.</summary>
    public bool TryGetPerKeyBlinkFrame(out bool on, out int[] colors)
    {
        PerKeyEffectEngine? engine;
        lock (_perKeyEngineGate) engine = _perKeyEngine;
        if (engine is null)
        {
            on = false;
            colors = [];
            return false;
        }
        return engine.TryGetBlinkFrame(out on, out colors);
    }

    private bool WritePerKeyColorMatrix(int[]? colors)
    {
        if (colors is null) return false;
        var matrix = LightingRulesNative.BuildPerKeyMatrix(colors);
        bool ok = DchuProtocol.TryWriteApp(2, 128, matrix[..128]);
        ok &= DchuProtocol.TryWriteApp(3, 0, matrix[128..]);
        return ok;
    }

    /// <summary>
    /// Applies the per-key dynamic effect. MCU-native effects are sent directly as before.
    /// Blink is driven on the host with per-LED frames (matrix colours or random per-LED colours),
    /// and Ripple / FadeInOut are event-driven: a low-level keyboard hook forwards key presses to
    /// MCU commands 7/8 so the firmware animates the ripple/fade.
    /// </summary>
    private bool TryApplyPerKeyEffect(KeyboardState state)
    {
        if (!Capabilities.HasPerKeyCustomColors) return false;
        EnsureKeyboardAwake();
        StopPerKeyEffect();
        int brightness = Math.Clamp(state.Brightness, 0, 4);
        int speedIndex = Math.Clamp(state.Speed - 1, 0, 2);
        bool enabled = state.Enabled && brightness > 0;

        if (state.Effect == KeyboardEffect.Blink)
        {
            var engine = EnsurePerKeyEngine();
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
            var engine = EnsurePerKeyEngine();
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
            case KeyboardEffect.Fn:
                ok = hid.TrySend(0, 12, 0, 0, 0);
                break;
            default:
                ok = hid.TrySend(0, 12, 0, 0, 0);
                break;
        }
        ok &= hid.TrySend(9, PerKeyBrightnessRaw(brightness), (byte)speedIndex, 0, 0);
        if (!ok) AppEnvironment.Log($"Per-key effect command failed: effect={state.Effect} brightness={brightness} speed={state.Speed}");
        return ok;
    }

    public bool SetKeyboardSleepTimer(bool enabled, int seconds)
    {
        lock (_hardwareWriteGate) { return SetKeyboardSleepTimerCore(enabled, seconds); }
    }

    private bool SetKeyboardSleepTimerCore(bool enabled, int seconds)
    {
        seconds = Math.Clamp(seconds, 5, 43200);
        if (AppEnvironment.IsSafeMode) { _mockKeyboard.SleepTimerEnabled = enabled; _mockKeyboard.SleepTimerSeconds = seconds; return true; }
        if (!Capabilities.HasKeyboardSleepTimer) return false;
        if (!DchuProtocol.WriteAppLinearByte(AppKeySleepEnabled, enabled ? (byte)1 : (byte)0)) return false;
        if (!DchuProtocol.WriteAppLinearBytes(AppKeySleepTime,
                (byte)(seconds / 3600), (byte)((seconds / 60) % 60), (byte)(seconds % 60))) return false;
        // CC also sends the live timer command: cmd121/sub24 = (seconds << 8) | 0xFF, 0 disables.
        uint command = enabled ? (uint)((seconds << 8) + 255) : 0u;
        return DchuProtocol.SetSubCommand(121, 24, command);
    }

    /// <summary>
    /// Re-sends the saved keyboard idle-off timer command (cmd121/sub24). Besides programming
    /// the timer, this wakes the keyboard lighting MCU from its idle sleep; HID feature writes
    /// alone are ignored while the MCU is asleep (observed on X58: keyboard stays dark until
    /// this command is sent again). FnKey sends the same command at startup.
    /// </summary>
    public bool ReapplyKeyboardSleepTimer()
    {
        lock (_hardwareWriteGate) { return ReapplyKeyboardSleepTimerCore(); }
    }

    private bool ReapplyKeyboardSleepTimerCore()
    {
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasKeyboardLed || !Capabilities.HasKeyboardSleepTimer) return false;
        var kb = _settings.Current.Keyboard;
        int seconds = Math.Clamp(kb.SleepTimerSeconds, 5, 43200);
        uint command = kb.SleepTimerEnabled ? (uint)((seconds << 8) + 255) : 0u;
        return DchuProtocol.SetSubCommand(121, 24, command);
    }

    private void EnsureKeyboardAwake()
    {
        if (AppEnvironment.IsSafeMode) return;
        if (!Capabilities.HasKeyboardLed) return;
        try { ReapplyKeyboardSleepTimer(); } catch { }
    }

    // ---------------------------------------------------------------------
    // Per-key RGB (HID PID 8910 + AppSettings page 2/3 matrix)
    // ---------------------------------------------------------------------
    private const int AppPerKeyMatrixAddress = 640; // page 2 offset 128

    private static int PerKeyMatrixOffset(int ledIndex) => LightingRulesNative.PerKeyMatrixOffset(ledIndex);

    /// <summary>Reads the saved 120-LED static color matrix (page2 128..255 + page3 0..255).</summary>
    public bool TryReadPerKeyColors(out int[] colors)
    {
        lock (_hardwareWriteGate) { return TryReadPerKeyColorsCore(out colors); }
    }

    private bool TryReadPerKeyColorsCore(out int[] colors)
    {
        colors = new int[120];
        if (Capabilities.KeyboardBackend != KeyboardBackend.PerKey) return false;
        if (AppEnvironment.IsSafeMode)
        {
            colors = _mockKeyboard.PerKeyColors.ToArray();
            return true;
        }
        if (!DchuProtocol.TryReadApp(2, 128, 128, out var first) || !DchuProtocol.TryReadApp(3, 0, 256, out var second))
            return false;
        var matrix = new byte[384];
        Array.Copy(first, 0, matrix, 0, 128);
        Array.Copy(second, 0, matrix, 128, 256);
        for (int i = 0; i < 120; i++)
        {
            int offset = PerKeyMatrixOffset(i);
            colors[i] = (matrix[offset] << 16) | (matrix[offset + 1] << 8) | matrix[offset + 2];
        }
        return true;
    }

    /// <summary>
    /// Applies a per-key static color map through the HID MCU and persists the CC layout:
    /// page2[32..35] = [12 static mode, static flag, speed 0..2, brightness 0..4], page2[80] = enabled,
    /// matrix at absolute 640 with row padding row*64 + col*3 + col/5.
    /// </summary>
    public bool ApplyPerKeyCustom(int[]? colors, int brightness, int speed, bool enabled)
    {
        lock (_hardwareWriteGate) { return ApplyPerKeyCustomCore(colors, brightness, speed, enabled); }
    }

    private bool ApplyPerKeyCustomCore(int[]? colors, int brightness, int speed, bool enabled)
    {
        if (colors is null || colors.Length < 120) return false;
        if (!Capabilities.IsClevoPlatform) return false;
        brightness = Math.Clamp(brightness, 0, 4);
        int speedIndex = Math.Clamp(speed - 1, 0, 2);
        if (Capabilities.KeyboardBackend != KeyboardBackend.PerKey) return false;
        if (AppEnvironment.IsSafeMode)
        {
            _mockKeyboard.Effect = KeyboardEffect.Custom;
            _mockKeyboard.Brightness = brightness;
            _mockKeyboard.Speed = speed;
            _mockKeyboard.Enabled = enabled;
            _mockKeyboard.PerKeyColors = colors.Take(120).ToArray();
            return true;
        }
        if (!Capabilities.HasPerKeyCustomColors) return false;
        EnsureKeyboardAwake();
        StopPerKeyEffect();
        using var hid = PerKeyHidService.TryOpen(out var error);
        if (hid is null)
        {
            AppEnvironment.Log("Per-key HID open failed: " + error);
            return false;
        }
        bool hidOk = hid.ApplyStatic(colors, brightness, speedIndex, enabled);
        bool appOk = true;
        byte[] settings = [12, 1, (byte)speedIndex, (byte)brightness];
        appOk &= DchuProtocol.TryWriteApp(2, 32, settings);
        appOk &= DchuProtocol.TryWriteApp(2, 80, [enabled ? (byte)1 : (byte)0]);
        appOk &= WritePerKeyColorMatrix(colors);
        if (!hidOk || !appOk)
            AppEnvironment.Log($"Per-key custom apply incomplete: brightness={brightness} speedIndex={speedIndex} enabled={enabled} hid={hidOk} app={appOk}");
        return hidOk && appOk;
    }

    public bool ApplyKeyboardState(KeyboardState? state)
    {
        lock (_hardwareWriteGate) { return ApplyKeyboardStateCore(state); }
    }

    private bool ApplyKeyboardStateCore(KeyboardState? state)
    {
        if (state is null) return false;
        if (!Capabilities.IsClevoPlatform) return false;
        if (AppEnvironment.IsSafeMode) { _mockKeyboard = CloneState(state); return true; }
        if (!Enum.IsDefined(typeof(KeyboardEffect), state.Effect))
        {
            AppEnvironment.Log($"Keyboard effect {state.Effect} is not defined");
            return false;
        }
        if (Capabilities.KeyboardBackend == KeyboardBackend.None) return false;
        if (Capabilities.KeyboardBackend == KeyboardBackend.WhiteOnly)
        {
            // White-only firmware only exposes brightness (0 = off), never colour or effects.
            return SendWhiteKeyboardBrightness(state.Enabled ? state.Brightness : 0);
        }
        EnsureKeyboardAwake();
        StopPerKeyEffect();
        bool ok = false;
        int effect = (int)state.Effect;

        if (Capabilities.KeyboardBackend == KeyboardBackend.PerKey)
        {
            if (state.Effect == KeyboardEffect.Custom && Capabilities.HasPerKeyCustomColors)
                return ApplyPerKeyCustom(state.PerKeyColors, state.Brightness, state.Speed, state.Enabled);

            int speedIndex = Math.Clamp(state.Speed - 1, 0, 2);
            bool appOk = true;
            appOk &= DchuProtocol.WriteAppLinearByte(AppKeyMode, (byte)effect);
            appOk &= DchuProtocol.WriteAppLinearByte(545, 0); // clear per-key static flag (page2[33])
            appOk &= DchuProtocol.WriteAppLinearByte(AppKeySpeed, (byte)speedIndex);
            appOk &= DchuProtocol.WriteAppLinearByte(AppKeyBrightness, (byte)Math.Clamp(state.Brightness, 0, 4));
            appOk &= DchuProtocol.WriteAppLinearByte(AppKeyEnabled, state.Enabled && state.Brightness > 0 ? (byte)1 : (byte)0);
            switch (state.Effect)
            {
                case KeyboardEffect.Breathe:
                    appOk &= DchuProtocol.WriteAppLinearByte(AppBreatheStatus, state.BreatheCustom ? (byte)1 : (byte)0);
                    appOk &= DchuProtocol.WriteAppLinearBytes(AppBreatheColor, RgbBytes(state.BreatheColor));
                    break;
                case KeyboardEffect.Blink:
                    appOk &= DchuProtocol.WriteAppLinearByte(AppBlinkStatus, state.BlinkCustom ? (byte)1 : (byte)0);
                    appOk &= DchuProtocol.WriteAppLinearBytes(AppBlinkColor, RgbBytes(state.BlinkColor));
                    // Blink (custom variant) blinks the per-key matrix colours; persist it.
                    if (state.BlinkCustom) appOk &= WritePerKeyColorMatrix(state.PerKeyColors);
                    break;
                case KeyboardEffect.Ripple:
                    appOk &= DchuProtocol.WriteAppLinearByte(AppRippleStatus, state.RippleCustom ? (byte)1 : (byte)0);
                    appOk &= DchuProtocol.WriteAppLinearBytes(AppRippleColor, RgbBytes(state.RippleColor));
                    break;
                case KeyboardEffect.FadeInOut:
                    appOk &= DchuProtocol.WriteAppLinearByte(AppFadeStatus, state.FadeCustom ? (byte)1 : (byte)0);
                    appOk &= DchuProtocol.WriteAppLinearBytes(AppFadeColor, RgbBytes(state.FadeColor));
                    break;
                case KeyboardEffect.Fn:
                    appOk &= DchuProtocol.WriteAppLinearBytes(AppFnColor, RgbBytes(state.FnColor));
                    break;
                case KeyboardEffect.Custom:
                    appOk &= DchuProtocol.WriteAppLinearBytes(593, RgbBytes(state.DefaultColor));
                    break;
            }
            bool hidOk = TryApplyPerKeyEffect(state);
            ok = appOk && hidOk;
            if (!appOk || !hidOk)
                AppEnvironment.Log($"Keyboard apply incomplete: effect={state.Effect} brightness={state.Brightness} speed={state.Speed} enabled={state.Enabled} app={appOk} hid={hidOk}");
        }
        else if (Capabilities.KeyboardBackend == KeyboardBackend.MultiZone)
        {
            ok = WriteMultiZone(state);
        }
        else if (Capabilities.KeyboardBackend is KeyboardBackend.LegacySingleZone or KeyboardBackend.LegacyMultiZone)
        {
            ok = ApplyLegacyRgb(GetLegacyZoneColors(state), state.Brightness, state.Enabled, state.Effect, state.Speed);
        }
        return ok;
    }

    private static KeyboardEffect MapLegacyEffectFromByte(byte value) =>
        LightingRulesNative.LegacyEffectFromByte(value);

    private static byte MapLegacyEffectToByte(KeyboardEffect effect) =>
        LightingRulesNative.LegacyEffectToByte(effect);

    private int[] GetLegacyZoneColors(KeyboardState state) =>
        Capabilities.KeyboardBackend == KeyboardBackend.LegacySingleZone
            ? [state.ZoneColors.ElementAtOrDefault(0)]
            : [state.ZoneColors.ElementAtOrDefault(0), state.ZoneColors.ElementAtOrDefault(1), state.ZoneColors.ElementAtOrDefault(2)];

    private bool SendLegacyKbPacket(uint rawPacket)
    {
        // Raw 4-byte little-endian SetDCHU_Data(103) packet. RawPacket low 3 bytes are the
        // payload and the top byte is the subcommand selector (0xF0/0xF1/0xF2/0xF4/0xE0/...).
        uint value = rawPacket & 0x00FFFFFF;
        byte sub = (byte)((rawPacket >> 24) & 0xFF);
        bool ok = DchuProtocol.SetSubCommand(103, sub, value);
        if (!ok && Capabilities.IsClevoPlatform && Capabilities.HasClevoWmi)
            ok = ClevoWmiService.TrySendKbLed(rawPacket);
        return ok;
    }

    /// <summary>
    /// Applies legacy Clevo RGB/15-color values through DCHU command 103 (0x67):
    /// 0xF0/0xF1/0xF2 zone colors, 0xF4 brightness, 0xE0 master power and effect packets.
    /// Encoding follows CC 4.0: KB type 6 uses half-range channels; other types scale blue by
    /// 200/255. Protocol cross-checked with CC 4.0, CppKeyboardColour, ClevoControlPanel and
    /// legacy 15-color keyboard protocol.
    /// </summary>
    public bool ApplyLegacyRgb(int[]? colors, int brightness, bool enabled, KeyboardEffect effect = KeyboardEffect.Custom, int speed = 1)
    {
        lock (_hardwareWriteGate) { return ApplyLegacyRgbCore(colors, brightness, enabled, effect, speed); }
    }

    private bool ApplyLegacyRgbCore(int[]? colors, int brightness, bool enabled, KeyboardEffect effect, int speed)
    {
        if (colors is null) return false;
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.IsClevoPlatform || !Capabilities.LegacyRgbKeyboard) return false;
        if (Capabilities.KeyboardBackend == KeyboardBackend.None) return false;
        if (!Enum.IsDefined(typeof(KeyboardEffect), effect)) return false;
        if (!Capabilities.HasLegacyRgbEffects)
            effect = KeyboardEffect.Custom;
        else if (effect != KeyboardEffect.Custom && MapLegacyEffectToByte(effect) == 0)
        {
            AppEnvironment.Log($"Legacy keyboard effect {effect} is not supported by this firmware");
            return false;
        }
        brightness = Math.Clamp(brightness, 0, 4);
        speed = Math.Clamp(speed, 1, 3);
        bool ok = true;
        if (!enabled || brightness == 0)
        {
            ok &= SendLegacyKbPacket(0xF4000000u); // brightness 0 first (CC order)
            ok &= SendLegacyKbPacket(0xE0000007u); // master off
            _settings.Update(s => { s.Keyboard.Brightness = brightness; s.Keyboard.Enabled = false; });
            return ok;
        }
        byte level = LightingRulesNative.LegacyBrightnessLevel(brightness, LegacyKeyboardType38);
        ok &= SendLegacyKbPacket(0xF4000000u | level);
        bool effectMode = Capabilities.HasLegacyRgbEffects && effect != KeyboardEffect.Custom;
        if (effectMode)
        {
            // Breathe uses the current zone colors plus the EC breathe packet.
            if (effect == KeyboardEffect.Breathe) ok &= WriteLegacyZones(colors);
            uint effectPacket = LightingRulesNative.LegacyEffectPacket(effect, speed);
            ok &= SendLegacyKbPacket(effectPacket);
        }
        else
        {
            ok &= WriteLegacyZones(colors);
        }
        // Master power word: enable controller, logo, light bar and left/mid/right zones.
        ok &= SendLegacyKbPacket(0xE007B007u);
        PersistLegacyKeyboard(colors, brightness, enabled, effect);
        return ok;
    }

    private bool WriteLegacyZones(int[]? colors)
    {
        if (colors is null) return false;
        bool ok = true;
        int[] subs = Capabilities.KeyboardBackend == KeyboardBackend.LegacySingleZone ? [0xF0] : [0xF0, 0xF1, 0xF2];
        bool fullBlueRange = _legacyKbType is 6 or 22;
        for (int i = 0; i < subs.Length; i++)
        {
            int rgb = colors.ElementAtOrDefault(i) & 0xFFFFFF;
            ok &= SendLegacyKbPacket(LightingRulesNative.LegacyZonePacket((byte)subs[i], rgb, fullBlueRange));
        }
        return ok;
    }

    private void PersistLegacyKeyboard(int[] colors, int brightness, bool enabled, KeyboardEffect effect)
    {
        if (colors is null) return;
        DchuProtocol.WriteAppByte(2, 80, enabled ? (byte)1 : (byte)0);
        DchuProtocol.WriteAppByte(2, 32, MapLegacyEffectToByte(effect));
        DchuProtocol.WriteAppByte(2, 35, (byte)brightness);
        int[] padded = [0, 0, 0, 0, 0, 0];
        for (int i = 0; i < colors.Length && i < 6; i++) padded[i] = colors[i] & 0xFFFFFF;
        DchuProtocol.TryWriteApp(2, 81, RgbBytes(padded[0]));
        for (int i = 0; i < 3; i++)
            DchuProtocol.TryWriteApp(2, 84 + 4 * i, [1, (byte)((padded[i] >> 16) & 0xFF), (byte)((padded[i] >> 8) & 0xFF), (byte)(padded[i] & 0xFF)]);
    }

    private bool WriteMultiZone(KeyboardState state)
    {
        // CC 4.0 multizone command: package 44, 37 bytes. Zones 1-4 are at 17..28, zone 5 at
        // 29..31 with brightness 32, zone 6 at 33..35 with brightness 36.
        int effect = MapMultiZoneEffect(state.Effect);
        if (effect is < 1 or > 7)
        {
            AppEnvironment.Log($"Multi-zone keyboard effect {state.Effect} is not supported");
            return false;
        }
        var zoneColors = new int[6];
        for (int i = 0; i < zoneColors.Length; i++) zoneColors[i] = state.ZoneColors.ElementAtOrDefault(i);
        if (!LightingRulesNative.TryBuildMultizonePayload(state.Effect, state.Speed, state.Brightness,
                state.Enabled, Capabilities.MultiZoneCount, zoneColors, out var buf))
        {
            AppEnvironment.Log($"Multi-zone keyboard effect {state.Effect} is not supported");
            return false;
        }
        return DchuProtocol.TryPackage(44, buf, out _);
    }

    private static int MapMultiZoneEffect(KeyboardEffect effect) => LightingRulesNative.MultizoneEffect(effect);

    /// <summary>Applies light bar settings through the OEM HID light bar device.</summary>
    public bool ApplyLightBar(LightBarEffect effect, int brightness, int speed, int color)
    {
        brightness = Math.Clamp(brightness, 0, 4);
        speed = Math.Clamp(speed, 1, 3);
        if (!Enum.IsDefined(typeof(LightBarEffect), effect)) return false;
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.IsClevoPlatform || !Capabilities.HasLightBar) return false;
        int firmwareMode = MapLightBarEffect(effect);
        int colorId = LightBarService.ColorToPaletteId(color);
        lock (_hardwareWriteGate)
        {
            return LightBar.Apply(firmwareMode, brightness, speed, colorId);
        }
    }

    public static int MapLightBarEffect(LightBarEffect effect) => LightingRulesNative.LightBarEffectMode(effect);

    private static int Rgb(byte[] data, int offset) =>
        (data[offset] << 16) | (data[offset + 1] << 8) | data[offset + 2];

    private static byte[] RgbBytes(int rgb) =>
        [(byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF)];

    // ---------------------------------------------------------------------
    // Lock keys (synthetic key press + read-back state)
    // ---------------------------------------------------------------------
    [DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    private const uint KeyEventKeyUp = 0x0002;

    /// <summary>Sends a synthetic tap for Caps/Num/Scroll Lock so the switch toggles the OS lock state.</summary>
    public static void ToggleLockKey(byte virtualKey)
    {
        if (AppEnvironment.IsSafeMode) return;
        try
        {
            keybd_event(virtualKey, 0, 0, UIntPtr.Zero);
            keybd_event(virtualKey, 0, KeyEventKeyUp, UIntPtr.Zero);
        }
        catch (Exception ex) { AppEnvironment.Log($"Toggle lock key 0x{virtualKey:X2} failed", ex); }
    }

    public static (bool Caps, bool Num, bool Scroll) GetLockKeyStates()
    {
        if (AppEnvironment.IsSafeMode) return (false, false, false);
        bool caps = (GetKeyState(0x14) & 0x0001) != 0;
        bool num = (GetKeyState(0x90) & 0x0001) != 0;
        bool scroll = (GetKeyState(0x91) & 0x0001) != 0;
        return (caps, num, scroll);
    }

    public void Dispose() => Dispose(restoreFanAuto: true);

    public void Dispose(bool restoreFanAuto)
    {
        PerKeyEffectEngine? perKeyEngine;
        lock (_perKeyEngineGate)
        {
            perKeyEngine = _perKeyEngine;
            _perKeyEngine = null;
        }
        try { perKeyEngine?.Dispose(); } catch { }
        try { StopPerKeyEffect(); } catch { }
        // Never leave a manual C1 override behind for the next process or after exiting, except
        // during an installer handoff where the next instance re-adopts the current fan duty.
        if (restoreFanAuto && _manualFanOverride)
        {
            try { RestoreFirmwareFanAuto(); } catch { }
        }
        try { Pch.Dispose(); } catch { }
        try { PmtPch.Dispose(); } catch { }
        try { Msr.Dispose(); } catch { }
        try { AmdCpu.Dispose(); } catch { }
        try { MemoryTemp.Dispose(); } catch { }
        try { LightBar.Dispose(); } catch { }
        try { Os.Dispose(); } catch { }
        try { DiscreteGpu.Dispose(); } catch { }
    }
}
