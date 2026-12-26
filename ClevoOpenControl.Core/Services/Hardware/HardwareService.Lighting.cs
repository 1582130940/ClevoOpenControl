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
        lock (_hardwareWriteGate)
        {
            if (AppEnvironment.IsSafeMode) return _mockKeyboard.Clone();
            var state = _settings.Read(s => s.Keyboard.Clone());
            ReadLightingState(state, includeMatrix: false);
            return state;
        }
    }

    /// <summary>One detached read for the page, including its two independent restore slots.</summary>
    public LightingHardwareSnapshot ReadLightingSnapshot()
    {
        lock (_hardwareWriteGate)
        {
            var snapshot = _settings.Read(s => new LightingHardwareSnapshot(s, AppEnvironment.IsSafeMode ? _mockKeyboard : null));
            if (!AppEnvironment.IsSafeMode) ReadLightingState(snapshot.Keyboard, includeMatrix: true);
            return snapshot;
        }
    }

    private void ReadLightingState(KeyboardState state, bool includeMatrix)
    {
        int? whiteLevel = TryReadWhiteKeyboardBrightness(out int level) ? level : null;
        ReadLightingPages(state, Capabilities, whiteLevel, includeMatrix, ReadLightingPage);
    }

    private bool LegacyKeyboardType38 => AppEnvironment.IsSafeMode
        ? false
        : Capabilities.LegacyRgbKeyboard && _legacyKbType == 38;
    private int _legacyKbType;

    private bool IsWhiteOnlyKeyboard => !AppEnvironment.IsSafeMode &&
        Capabilities.KeyboardBackend == KeyboardBackend.WhiteOnly;

    private int WhiteKeyboardBrightnessMax => SettingRanges.KeyboardBrightnessMax.Clamp(Capabilities.KeyboardBrightnessMax);

    /// <summary>
    /// Reads the white-only keyboard brightness through DCHU 0x3D or legacy CLEVO_GET
    /// GetWhiteLedKB (0..5). Firmware that does not expose the read command returns false so
    /// the caller keeps the app-saved brightness.
    /// </summary>
    private bool TryReadWhiteKeyboardBrightness(out int level)
    {
        level = 0;
        if (!IsWhiteOnlyKeyboard) return false;
        int max = WhiteKeyboardBrightnessMax;
        if (Capabilities.HasLegacyClevoWmi)
        {
            if (ClevoWmiService.TryReadLegacyWhiteBrightness(out var legacy) && legacy >= 0 && legacy <= max)
            {
                level = legacy;
                return true;
            }
            return false;
        }
        if (DchuProtocol.TryGetInteger(DchuConstants.Commands.WhiteKeyboardBrightness, out var raw) && raw >= 0 && raw <= max)
        {
            level = raw;
            return true;
        }
        return false;
    }

    private bool SendWhiteKeyboardBrightness(int level)
    {
        int clamped = Math.Clamp(level, SettingRanges.KeyboardBrightness.Min, WhiteKeyboardBrightnessMax);
        bool ok = Capabilities.HasLegacyClevoWmi
            ? ClevoWmiService.TrySetLegacyWhiteBrightness(clamped)
            : DchuProtocol.SetWhiteKeyboardBrightness(clamped);
        if (!ok) AppEnvironment.Log($"White keyboard brightness write failed (level={clamped})");
        return ok;
    }

    private bool ApplyWhite(LightingWrite write, int level)
    {
        if (!Capabilities.HasDchu && !Capabilities.HasLegacyClevoWmi) return false;
        int max = WhiteKeyboardBrightnessMax;
        level = Math.Clamp(level, SettingRanges.KeyboardBrightness.Min, max);
        int? ReadLevel() => write.Io.ReadWhite() is int value && value >= 0 && value <= max ? value : null;
        int? previous = ReadLevel();
        bool Restore()
        {
            int old = previous!.Value;
            bool sent = write.Io.SetWhite(old);
            bool confirmed = ReadLevel() == old;
            return sent && confirmed;
        }
        if (!write.Send("white brightness", () => write.Io.SetWhite(level), previous.HasValue ? Restore : null))
            return false;
        // Some white controllers support the setter only. A missing getter is not a
        // brightness of zero, and the user's saved preference is not a device sample.
        int? actual = ReadLevel();
        return actual == level || (previous is null && actual is null);
    }

    private readonly ILightingTransport? _lightingTransport;
    private readonly Func<Action<AppSettings>, bool>? _saveLighting;
    private bool PreviewLighting => AppEnvironment.IsSafeMode && _lightingTransport is null;

    internal HardwareService(SettingsService settings, ILightingTransport? transport,
        Func<Action<AppSettings>, bool>? saveLighting = null) : this(settings)
    {
        _lightingTransport = transport;
        _saveLighting = saveLighting;
    }

    // Called under _hardwareWriteGate. Update publishes only on success. The mock device
    // is a separate object and must also be restored if the settings commit is rejected.
    private bool EditLighting(Func<LightingWrite, bool> apply, Action<AppSettings>? save = null)
    {
        var preview = PreviewLighting ? _mockKeyboard.Clone() : null;
        var write = new LightingWrite(_lightingTransport ?? new DeviceLighting(this));
        try
        {
            if (apply(write) && write.Verify() &&
                (save is null || (_saveLighting is null ? _settings.Update(save) : _saveLighting(save))))
                return true;
        }
        catch (Exception ex) { LightingWrite.Report($"edit failed: {ex.Message}"); }
        if (preview is not null) _mockKeyboard = preview;
        else write.Rollback();
        return false;
    }

    private sealed class DeviceLighting(HardwareService owner) : ILightingTransport
    {
        public byte[]? ReadPage(int page) => ReadLightingPage(page);
        public bool WriteApp(int address, byte[] bytes) => DchuProtocol.TryWriteAppLinear(address, bytes);
        public bool SetTimer(uint command) => DchuProtocol.SetSubCommand(DchuConstants.Commands.FanControl, DchuConstants.SubCommands.KeyboardSleepTimer, command);
        public int? ReadWhite() => owner.TryReadWhiteKeyboardBrightness(out int level) ? level : null;
        public bool SetWhite(int level) => owner.SendWhiteKeyboardBrightness(level);
        public bool SetPerKey(KeyboardState state) => state.Effect == KeyboardEffect.Custom
            ? owner.SendStatic(state) : owner.TryApplyPerKeyEffect(state);
        public bool SetLevel(int brightness, int speedIndex, bool enabled) =>
            owner.TrySendPerKeyLevel(brightness, speedIndex, enabled);
        public bool SetZones(byte[] payload) => DchuProtocol.TryPackage(DchuConstants.Packages.RgbZones, payload, out _);
        public bool SetLegacyDchu(uint packet) => DchuProtocol.SetSubCommand(DchuConstants.Commands.LegacyLighting, (byte)(packet >> 24), packet & 0xFFFFFF);
        public bool SetLegacyWmi(uint packet) => ClevoWmiService.TrySendKbLed(packet);
        public bool SetBar(int mode, int brightness, int speed, int palette, bool restoring)
        {
            // A partial HID send doesn't update the service's 150 ms success signature.
            // Neither compensation nor the next retry may be mistaken for that old success.
            using var bar = new LightBarService();
            return bar.Apply(mode, brightness, speed, palette);
        }
    }

    // Startup replays and hotkeys also use the raw hardware methods below. Only explicit
    // page edits commit here, under the same gate as the write, once and only on success.
    public bool ApplyKeyboardAndSave(KeyboardState selection, KeyboardState? lastLit = null)
    {
        lock (_hardwareWriteGate)
        {
            if (!CanApplyKeyboard) return false;
            var state = selection.Clone();
            int max = Capabilities.KeyboardBackend == KeyboardBackend.WhiteOnly ? WhiteKeyboardBrightnessMax : 4;
            state.Brightness = Math.Clamp(state.Brightness, SettingRanges.KeyboardBrightness.Min, max);
            state.Enabled &= state.Brightness > 0;
            state.Speed = SettingRanges.KeyboardSpeed.Clamp(state.Speed);
            if (Capabilities.LegacyRgbKeyboard && !Capabilities.HasLegacyRgbEffects) state.Effect = KeyboardEffect.Custom;
            return EditLighting(write => ApplyKeyboardStateCore(write, state), s =>
            {
                CopyKeyboardSelection(state, s.Keyboard);
                if (!state.Enabled && lastLit is { Enabled: true, Brightness: > 0 }) s.LastLitKeyboard = lastLit.Clone();
            });
        }
    }

    private bool CanApplyKeyboard => Capabilities.IsClevoPlatform && Capabilities.HasKeyboardLed &&
        Capabilities.KeyboardBackend != KeyboardBackend.None &&
        (Capabilities.KeyboardBackend != KeyboardBackend.PerKey || Capabilities.HasPerKeyCustomColors);

    // A draft can predate a successful edit of another effect, the timer or the bar.
    // Only copy fields actually sent to this backend; never replace the shared Keyboard object.
    private void CopyKeyboardSelection(KeyboardState source, KeyboardState target)
    {
        target.Brightness = source.Brightness;
        target.Enabled = source.Enabled;
        var backend = Capabilities.KeyboardBackend;
        if (backend == KeyboardBackend.WhiteOnly) return;
        target.Effect = source.Effect;
        target.Speed = source.Speed;
        if (backend != KeyboardBackend.PerKey)
        {
            int count = backend switch
            {
                KeyboardBackend.LegacySingleZone => 1,
                KeyboardBackend.LegacyMultiZone => 3,
                _ => Math.Clamp(Capabilities.MultiZoneCount, 3, 6),
            };
            for (int i = 0; i < count; i++) target.ZoneColors[i] = source.ZoneColors.ElementAtOrDefault(i);
            return;
        }
        switch (source.Effect)
        {
            case KeyboardEffect.Custom:
                target.PerKeyColors = source.PerKeyColors.ToArray();
                break;
            case KeyboardEffect.Blink:
                target.BlinkCustom = source.BlinkCustom;
                target.BlinkColor = source.BlinkColor;
                if (source.BlinkCustom) target.PerKeyColors = source.PerKeyColors.ToArray();
                break;
            case KeyboardEffect.Breathe:
                target.BreatheCustom = source.BreatheCustom;
                target.BreatheColor = source.BreatheColor;
                break;
            case KeyboardEffect.Ripple:
                target.RippleCustom = source.RippleCustom;
                target.RippleColor = source.RippleColor;
                break;
            case KeyboardEffect.FadeInOut:
                target.FadeCustom = source.FadeCustom;
                target.FadeColor = source.FadeColor;
                break;
            case KeyboardEffect.Fn:
                target.FnColor = source.FnColor;
                break;
        }
    }

    public bool ApplyKeyboardSpeedAndSave(int speed)
    {
        lock (_hardwareWriteGate)
        {
            speed = SettingRanges.KeyboardSpeed.Clamp(speed);
            return EditLighting(write => SetKeyboardSpeedCore(write, speed), s => s.Keyboard.Speed = speed);
        }
    }

    public bool ApplyKeyboardSleepTimerAndSave(bool enabled, int seconds)
    {
        lock (_hardwareWriteGate)
        {
            if (seconds is < 5 or > 43200) return false;
            return EditLighting(write => SetKeyboardSleepTimerCore(write, enabled, seconds), s =>
            {
                s.Keyboard.SleepTimerEnabled = enabled;
                s.Keyboard.SleepTimerSeconds = seconds;
            });
        }
    }

    public bool ApplyLightBarAndSave(LightBarSnapshot selection, LightBarSnapshot? lastLit = null)
    {
        lock (_hardwareWriteGate)
        {
            int brightness = SettingRanges.LightBarBrightness.Clamp(selection.Brightness);
            int speed = SettingRanges.LightBarSpeed.Clamp(selection.Speed);
            var effect = selection.Effect;
            int color = selection.Color & 0xFFFFFF;
            return EditLighting(write => ApplyLightBarCore(write, effect, brightness, speed, color), s =>
            {
                StoreLightBar(s.Keyboard, effect, brightness, speed, color);
                if (brightness == 0 && lastLit is { Brightness: > 0 })
                    s.LastLitLightBar = new LightBarSnapshot
                    {
                        Effect = lastLit.Effect,
                        Brightness = lastLit.Brightness,
                        Speed = lastLit.Speed,
                        Color = lastLit.Color,
                    };
            });
        }
    }

    private static void StoreLightBar(KeyboardState target, LightBarEffect effect, int brightness, int speed, int color)
    {
        target.LightBarEffect = effect;
        target.LightBarBrightness = brightness;
        target.LightBarSpeed = speed;
        target.LightBarColor = color;
        target.LightBarColorsByEffect ??= KeyboardState.CreateDefaultLightBarColors();
        target.LightBarColorsByEffect[effect] = color;
    }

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

    /// <summary>Returns the applied defaults or null if any required keyboard operation failed.</summary>
    public KeyboardState? ResetKeyboardDefaults()
    {
        lock (_hardwareWriteGate)
        {
            if (!CanApplyKeyboard) return null;
            var defaults = CreateCcDefaultState();
            var backend = Capabilities.KeyboardBackend;
            if (backend is KeyboardBackend.LegacySingleZone or KeyboardBackend.LegacyMultiZone)
                defaults.Effect = KeyboardEffect.Custom;
            if (backend == KeyboardBackend.WhiteOnly)
            {
                defaults.Effect = KeyboardEffect.Custom;
                defaults.Speed = 1;
                defaults.SleepTimerEnabled = false;
                defaults.DefaultColor = 0xFFFFFF;
                defaults.Brightness = Math.Min(defaults.Brightness, WhiteKeyboardBrightnessMax);
            }
            bool resetTimer = Capabilities.HasKeyboardSleepTimer && backend != KeyboardBackend.WhiteOnly;
            bool ApplyDefaults(LightingWrite write)
            {
                if (PreviewLighting)
                {
                    ResetKeyboard(_mockKeyboard);
                    return true;
                }
                // Reset inactive variants without briefly turning on a static effect. The
                // final effect and the timer share this write's pre-reset page images.
                if (backend == KeyboardBackend.PerKey &&
                    (!WritePerKeyColorMatrix(write, defaults.PerKeyColors) ||
                     !write.Write(AppBreatheStatus, 0, 0, 0, 255) ||
                     !write.Write(AppBlinkStatus, 0, 0, 0, 255) ||
                     !write.Write(AppRippleStatus, 0, 0, 0, 255) ||
                     !write.Write(AppFadeStatus, 0, 0, 0, 255) ||
                     !write.Write(AppFnColor, RgbBytes(defaults.FnColor)))) return false;
                return ApplyKeyboardStateCore(write, defaults) &&
                    (!resetTimer || SetKeyboardSleepTimerCore(write, defaults.SleepTimerEnabled, defaults.SleepTimerSeconds));
            }

            void ResetKeyboard(KeyboardState target)
            {
                CopyKeyboardSelection(defaults, target);
                if (backend == KeyboardBackend.PerKey)
                {
                    target.PerKeyColors = defaults.PerKeyColors.ToArray();
                    target.BreatheCustom = target.BlinkCustom = target.RippleCustom = target.FadeCustom = false;
                    target.BreatheColor = defaults.BreatheColor;
                    target.BlinkColor = defaults.BlinkColor;
                    target.RippleColor = defaults.RippleColor;
                    target.FadeColor = defaults.FadeColor;
                    target.FnColor = defaults.FnColor;
                    target.DefaultColor = defaults.DefaultColor;
                }
                if (resetTimer)
                {
                    target.SleepTimerEnabled = defaults.SleepTimerEnabled;
                    target.SleepTimerSeconds = defaults.SleepTimerSeconds;
                }
            }

            if (!EditLighting(ApplyDefaults, s =>
            {
                ResetKeyboard(s.Keyboard);
                s.LastLitKeyboard = null;
            })) return null;
            return _settings.Read(s => s.Keyboard.Clone());
        }
    }

    /// <summary>Restores the light bar to the CC default static blue state.</summary>
    public bool ResetLightBarDefaults()
    {
        lock (_hardwareWriteGate)
        {
            var defaults = CreateCcDefaultState();
            return EditLighting(write => ApplyLightBarCore(write, defaults.LightBarEffect, defaults.LightBarBrightness,
                defaults.LightBarSpeed, defaults.LightBarColor), s =>
            {
                StoreLightBar(s.Keyboard, defaults.LightBarEffect, defaults.LightBarBrightness, defaults.LightBarSpeed, defaults.LightBarColor);
                s.LastLitLightBar = null;
            });
        }
    }

    private bool SetKeyboardBrightnessCore(int brightness) => EditLighting(write =>
    {
        if (!CanApplyKeyboard) return false;
        brightness = Math.Clamp(brightness, SettingRanges.KeyboardBrightness.Min,
            SettingRanges.KeyboardBrightnessMax.Clamp(Capabilities.KeyboardBrightnessMax));
        if (PreviewLighting)
        {
            _mockKeyboard.Brightness = brightness;
            _mockKeyboard.Enabled = brightness > 0;
            return true;
        }
        if (Capabilities.KeyboardBackend == KeyboardBackend.WhiteOnly) return ApplyWhite(write, brightness);
        var state = CurrentForEdit(write);
        state.Brightness = brightness;
        state.Enabled = brightness > 0;
        return Capabilities.KeyboardBackend == KeyboardBackend.PerKey
            ? ChangeLevel(write, state) : ApplyKeyboardStateCore(write, state);
    });

    private KeyboardState CurrentForEdit(LightingWrite write)
    {
        var state = _settings.Read(s => s.Keyboard.Clone());
        if (Capabilities.HasDchu) ReadLightingPages(state, Capabilities, null, false, write.Page);
        return state;
    }

    private bool ChangeLevel(LightingWrite write, KeyboardState state)
    {
        if (write.Page(2) is not { } page) return false;
        bool known = page[35] <= 4 && page[34] <= 2 && page[80] <= 1;
        return write.Write(AppKeySpeed, (byte)(state.Speed - 1), (byte)state.Brightness) &&
            write.Write(AppKeyEnabled, state.Enabled ? (byte)1 : (byte)0) &&
            write.Send("per-key level", () => write.Io.SetLevel(state.Brightness, state.Speed - 1, state.Enabled),
                known ? () => write.Io.SetLevel(page[35], page[34], page[80] == 1) : null);
    }

    private bool SetKeyboardSpeedCore(LightingWrite write, int speed)
    {
        if (!CanApplyKeyboard || Capabilities.KeyboardBackend == KeyboardBackend.WhiteOnly ||
            (Capabilities.LegacyRgbKeyboard && !Capabilities.HasLegacyRgbEffects)) return false;
        if (PreviewLighting) { _mockKeyboard.Speed = speed; return true; }
        var state = CurrentForEdit(write);
        state.Speed = speed;
        return Capabilities.KeyboardBackend == KeyboardBackend.PerKey &&
            state.Effect is not (KeyboardEffect.Blink or KeyboardEffect.Ripple or KeyboardEffect.FadeInOut)
            ? ChangeLevel(write, state) : ApplyKeyboardStateCore(write, state);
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
        byte level = enabled ? PerKeyBrightnessRaw(SettingRanges.LightBarBrightness.Clamp(brightness)) : (byte)0;
        byte speed = enabled ? (byte)SettingRanges.KeyboardSpeedIndex.Clamp(speedIndex) : (byte)0;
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

    /// <summary>Copies the hardware blink frame into the preview buffer without allocating.</summary>
    public bool TryCopyPerKeyBlinkFrame(int[] destination, out bool on)
    {
        PerKeyEffectEngine? engine;
        lock (_perKeyEngineGate) engine = _perKeyEngine;
        if (engine is null)
        {
            on = false;
            return false;
        }
        return engine.TryCopyBlinkFrame(destination, out on);
    }

    private static bool WritePerKeyColorMatrix(LightingWrite write, int[] colors)
    {
        if (colors.Length != 120 || write.Page(3) is null) return false;
        var matrix = LightingRulesNative.BuildPerKeyMatrix(colors);
        return write.Write(AppPerKeyMatrixAddress, matrix[..128]) && write.Write(768, matrix[128..]);
    }

    /// <summary>
    /// Applies the per-key dynamic effect. MCU-native effects are sent directly as before.
    /// Blink is driven on the host with per-LED frames (matrix colors or random per-LED colors),
    /// and Ripple / FadeInOut are event-driven: a low-level keyboard hook forwards key presses to
    /// MCU commands 7/8 so the firmware animates the ripple/fade.
    /// </summary>
    private bool TryApplyPerKeyEffect(KeyboardState state)
    {
        if (!Capabilities.HasPerKeyCustomColors) return false;
        EnsureKeyboardAwake();
        StopPerKeyEffect();
        int brightness = SettingRanges.LightBarBrightness.Clamp(state.Brightness);
        int speedIndex = SettingRanges.KeyboardSpeedIndex.Clamp(state.Speed - 1);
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
        ok &= hid.TrySend(9, PerKeyBrightnessRaw(brightness), (byte)speedIndex, 0, 0);
        if (!ok) AppEnvironment.Log($"Per-key effect command failed: effect={state.Effect} brightness={brightness} speed={state.Speed}");
        return ok;
    }

    public bool SetKeyboardSleepTimer(bool enabled, int seconds)
    {
        lock (_hardwareWriteGate) { return EditLighting(write => SetKeyboardSleepTimerCore(write, enabled, seconds)); }
    }

    // The live command has no getter. Only a valid cached H:M:S tuple can supply a
    // previous timeout; the disabled command is known from the switch alone.
    private static uint TimerCommand(bool enabled, int seconds) => enabled ? ((uint)seconds << 8) | 255u : 0u;

    private static uint? PreviousTimer(byte[] page)
    {
        byte enabled = page[AppKeySleepEnabled - LightingPageBase];
        if (enabled == 0) return 0u;
        int offset = AppKeySleepTime - LightingPageBase;
        int seconds = (page[offset] * 60 + page[offset + 1]) * 60 + page[offset + 2];
        if (enabled != 1 || page[offset + 1] >= 60 || page[offset + 2] >= 60 || seconds is < 5 or > 43200)
            return null;
        return TimerCommand(true, seconds);
    }

    private bool SetKeyboardSleepTimerCore(LightingWrite write, bool enabled, int seconds)
    {
        if (!CanApplyKeyboard || !Capabilities.HasKeyboardSleepTimer || Capabilities.KeyboardBackend == KeyboardBackend.WhiteOnly) return false;
        seconds = SettingRanges.KeyboardSleepSeconds.Clamp(seconds);
        if (PreviewLighting) { _mockKeyboard.SleepTimerEnabled = enabled; _mockKeyboard.SleepTimerSeconds = seconds; return true; }
        if (!Capabilities.HasDchu || write.Page(2) is not { } page) return false;
        uint? previous = PreviousTimer(page);
        return write.Write(AppKeySleepEnabled, enabled ? (byte)1 : (byte)0) &&
               write.Write(AppKeySleepTime, (byte)(seconds / 3600), (byte)(seconds / 60 % 60), (byte)(seconds % 60)) &&
               write.Send("idle timer", () => write.Io.SetTimer(TimerCommand(enabled, seconds)),
                   previous is uint old ? () => write.Io.SetTimer(old) : null);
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
        int seconds = SettingRanges.KeyboardSleepSeconds.Clamp(kb.SleepTimerSeconds);
        uint command = kb.SleepTimerEnabled ? (uint)((seconds << 8) + 255) : 0u;
        return DchuProtocol.SetSubCommand(DchuConstants.Commands.FanControl, DchuConstants.SubCommands.KeyboardSleepTimer, command);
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
    private const int AppPerKeyMatrixAddress = DchuConstants.Addresses.PerKeyMatrix; // page 2 offset 128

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
        if (!DchuProtocol.TryReadApp(DchuConstants.Pages.KeyboardMatrixFirst, 128, 128, out var first) ||
            !DchuProtocol.TryReadApp(DchuConstants.Pages.KeyboardMatrixSecond, 0, DchuConstants.PacketSize, out var second))
            return false;
        colors = DecodePerKeyColors(first, second);
        return true;
    }

    private static int[] DecodePerKeyColors(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
    {
        // The split is exactly at row 2. Each 64-byte row includes the MCU's padding.
        var colors = new int[120];
        for (int i = 0; i < colors.Length; i++)
        {
            int offset = PerKeyMatrixOffset(i);
            colors[i] = offset < first.Length ? Rgb(first, offset) : Rgb(second, offset - first.Length);
        }
        return colors;
    }

    private bool SendStatic(KeyboardState state)
    {
        EnsureKeyboardAwake();
        StopPerKeyEffect();
        using var hid = PerKeyHidService.TryOpen(out var error);
        if (hid is null) { AppEnvironment.Log("Per-key HID open failed: " + error); return false; }
        return hid.ApplyStatic(state.PerKeyColors, state.Brightness, state.Speed - 1, state.Enabled);
    }

    public bool ApplyKeyboardState(KeyboardState state)
    {
        lock (_hardwareWriteGate) return EditLighting(write => ApplyKeyboardStateCore(write, state));
    }

    private KeyboardState? PriorKeyboard(LightingWrite write)
    {
        if (!Capabilities.HasDchu || write.Page(2) is not { } page || page[80] > 1 || page[35] > 4 ||
            page[34] > 3 || page.AsSpan(32, 4).IndexOfAnyExcept((byte)0) < 0) return null;
        // Display fallbacks are not a preimage. Reject unknown effects and unset
        // legacy zones; preserve actual zero RGB values rather than UI defaults.
        var backend = Capabilities.KeyboardBackend;
        if (backend == KeyboardBackend.PerKey ? page[34] > 2 : page[34] == 0) return null;
        if (Capabilities.LegacyRgbKeyboard)
        {
            if (MapLegacyEffectToByte(MapLegacyEffectFromByte(page[32])) != page[32]) return null;
        }
        else if (!Enum.IsDefined((KeyboardEffect)page[32])) return null;
        var state = new KeyboardState();
        ReadLightingPages(state, Capabilities, null, false, write.Page);
        if (Capabilities.LegacyRgbKeyboard && state.Enabled && state.Brightness > 0 &&
            (!Capabilities.HasLegacyRgbEffects || state.Effect is KeyboardEffect.Custom or KeyboardEffect.Breathe))
        {
            int count = backend == KeyboardBackend.LegacySingleZone ? 1 : 3;
            for (int i = 0; i < count; ++i)
                if (page[84 + 4 * i] != 1) return null;
        }
        if (backend != KeyboardBackend.PerKey) return state;
        int status = state.Effect switch
        {
            KeyboardEffect.Breathe => AppBreatheStatus,
            KeyboardEffect.Blink => AppBlinkStatus,
            KeyboardEffect.Ripple => AppRippleStatus,
            KeyboardEffect.FadeInOut => AppFadeStatus,
            _ => 0,
        };
        if (status != 0 && page[status - LightingPageBase] > 1) return null;
        state.FnColor = Rgb(page, AppFnColor - LightingPageBase);
        state.BreatheColor = Rgb(page, AppBreatheColor - LightingPageBase);
        state.BlinkColor = Rgb(page, AppBlinkColor - LightingPageBase);
        state.RippleColor = Rgb(page, AppRippleColor - LightingPageBase);
        state.FadeColor = Rgb(page, AppFadeColor - LightingPageBase);
        if (state.Effect == KeyboardEffect.Custom || (state.Effect == KeyboardEffect.Blink && state.BlinkCustom))
        {
            if (write.Page(3) is not { } second) return null;
            state.PerKeyColors = DecodePerKeyColors(page.AsSpan(128), second);
        }
        return state;
    }

    private bool ApplyKeyboardStateCore(LightingWrite write, KeyboardState state)
    {
        if (!CanApplyKeyboard || !Enum.IsDefined(state.Effect)) return false;
        if (PreviewLighting) { CopyKeyboardSelection(state, _mockKeyboard); return true; }
        if (Capabilities.KeyboardBackend == KeyboardBackend.WhiteOnly)
            return ApplyWhite(write, state.Enabled ? state.Brightness : 0);
        var before = PriorKeyboard(write);
        if (Capabilities.LegacyRgbKeyboard) return ApplyClassic(write, state, before);
        if (write.Page(2) is null) return false;
        if (Capabilities.KeyboardBackend == KeyboardBackend.MultiZone)
            return ApplyZones(write, state, before);
        if (Capabilities.KeyboardBackend != KeyboardBackend.PerKey) return false;
        bool custom = state.Effect == KeyboardEffect.Custom;
        if (!write.Write(AppKeyMode, (byte)state.Effect, custom ? (byte)1 : (byte)0,
            (byte)(state.Speed - 1), (byte)state.Brightness) ||
            !write.Write(AppKeyEnabled, state.Enabled && state.Brightness > 0 ? (byte)1 : (byte)0)) return false;
        bool Variant(int address, bool selected, int rgb) => write.Write(address,
            [selected ? (byte)1 : (byte)0, .. RgbBytes(rgb)]);
        bool saved = state.Effect switch
        {
            KeyboardEffect.Custom => WritePerKeyColorMatrix(write, state.PerKeyColors),
            KeyboardEffect.Breathe => Variant(AppBreatheStatus, state.BreatheCustom, state.BreatheColor),
            KeyboardEffect.Blink => Variant(AppBlinkStatus, state.BlinkCustom, state.BlinkColor) &&
                (!state.BlinkCustom || WritePerKeyColorMatrix(write, state.PerKeyColors)),
            KeyboardEffect.Ripple => Variant(AppRippleStatus, state.RippleCustom, state.RippleColor),
            KeyboardEffect.FadeInOut => Variant(AppFadeStatus, state.FadeCustom, state.FadeColor),
            KeyboardEffect.Fn => write.Write(AppFnColor, RgbBytes(state.FnColor)),
            _ => true,
        };
        return saved && write.Send("per-key effect", () => write.Io.SetPerKey(state),
            before is null ? null : () => write.Io.SetPerKey(before));
    }

    private static KeyboardEffect MapLegacyEffectFromByte(byte value) =>
        LightingRulesNative.LegacyEffectFromByte(value);

    private static byte MapLegacyEffectToByte(KeyboardEffect effect) =>
        LightingRulesNative.LegacyEffectToByte(effect);

    private int[] GetLegacyZoneColors(KeyboardState state) =>
        Capabilities.KeyboardBackend == KeyboardBackend.LegacySingleZone
            ? [state.ZoneColors.ElementAtOrDefault(0)]
            : [state.ZoneColors.ElementAtOrDefault(0), state.ZoneColors.ElementAtOrDefault(1), state.ZoneColors.ElementAtOrDefault(2)];

    private bool ApplyClassic(LightingWrite write, KeyboardState state, KeyboardState? previous)
    {
        if (!Capabilities.LegacyRgbKeyboard || (!Capabilities.HasDchu && !Capabilities.HasClevoWmi)) return false;
        if (state.Effect != KeyboardEffect.Custom && MapLegacyEffectToByte(state.Effect) == 0) return false;
        if (Capabilities.HasDchu)
        {
            bool on = state.Enabled && state.Brightness > 0;
            if (!write.Write(AppKeyEnabled, on ? (byte)1 : (byte)0)) return false;
            if (!on)
            {
                if (!write.Write(AppKeyBrightness, 0)) return false;
            }
            else
            {
                var colors = GetLegacyZoneColors(state);
                if (!write.Write(AppKeyMode, MapLegacyEffectToByte(state.Effect)) ||
                    !write.Write(AppKeySpeed, (byte)state.Speed, (byte)state.Brightness) ||
                    !write.Write(593, RgbBytes(colors[0]))) return false;
                for (int i = 0; i < colors.Length; i++)
                    if (!write.Write(596 + i * 4, [1, .. RgbBytes(colors[i])])) return false;
            }
        }
        // Use the same validated command set for the previous effect. Never invent a WMI-only snapshot.
        bool Send(uint word) => (Capabilities.HasDchu && write.Io.SetLegacyDchu(word)) ||
            (Capabilities.HasClevoWmi && write.Io.SetLegacyWmi(word));
        bool Apply(KeyboardState kb)
        {
            if (!kb.Enabled || kb.Brightness == 0) return Send(0xF4000000u) && Send(0xE0000007u);
            byte level = LightingRulesNative.LegacyBrightnessLevel(kb.Brightness, LegacyKeyboardType38);
            if (!Send(0xF4000000u | level)) return false;
            bool effect = Capabilities.HasLegacyRgbEffects && kb.Effect != KeyboardEffect.Custom;
            if (!effect || kb.Effect == KeyboardEffect.Breathe)
            {
                var colors = GetLegacyZoneColors(kb);
                for (int i = 0; i < colors.Length; i++)
                    if (!Send(LightingRulesNative.LegacyZonePacket((byte)(0xF0 + i), colors[i] & 0xFFFFFF,
                        _legacyKbType is 6 or 22))) return false;
            }
            if (effect && !Send(LightingRulesNative.LegacyEffectPacket(kb.Effect, kb.Speed))) return false;
            return Send(0xE007B007u);
        }
        return write.Send("classic keyboard", () => Apply(state), previous is null ? null : () => Apply(previous));
    }

    private bool ApplyZones(LightingWrite write, KeyboardState state, KeyboardState? previous)
    {
        bool Build(KeyboardState value, out byte[] bytes) => LightingRulesNative.TryBuildMultizonePayload(
            value.Effect, value.Speed, value.Brightness, value.Enabled, Capabilities.MultiZoneCount,
            Enumerable.Range(0, 6).Select(i => value.ZoneColors.ElementAtOrDefault(i)).ToArray(), out bytes);
        if (!Capabilities.HasPackageChannel || !Build(state, out var payload)) return false;
        Func<bool>? restore = previous is not null && Build(previous, out var original)
            ? () => write.Io.SetZones(original) : null;
        return write.Send("multi-zone keyboard", () => write.Io.SetZones(payload), restore);
    }

    private static int MapMultiZoneEffect(KeyboardEffect effect) => LightingRulesNative.MultizoneEffect(effect);

    /// <summary>Applies light bar settings through the OEM HID light bar device.</summary>
    public bool ApplyLightBar(LightBarEffect effect, int brightness, int speed, int color)
    {
        lock (_hardwareWriteGate) { return EditLighting(write => ApplyLightBarCore(write, effect, brightness, speed, color)); }
    }

    private bool ApplyLightBarCore(LightingWrite write, LightBarEffect effect, int brightness, int speed, int color)
    {
        if (!Enum.IsDefined(effect) || !Capabilities.IsClevoPlatform || !Capabilities.HasLightBar) return false;
        brightness = SettingRanges.LightBarBrightness.Clamp(brightness);
        speed = SettingRanges.LightBarSpeed.Clamp(speed);
        if (PreviewLighting)
        {
            StoreLightBar(_mockKeyboard, effect, brightness, speed, color);
            return true;
        }
        const int address = LightBarService.AppLightBarStateAddress;
        if (!Capabilities.HasDchu || write.Page(2) is not { } page) return false;
        var original = page.AsSpan(address - LightingPageBase, 19).ToArray();
        int mode = MapLightBarEffect(effect);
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

    public static int MapLightBarEffect(LightBarEffect effect) => LightingRulesNative.LightBarEffectMode(effect);

    private static int Rgb(ReadOnlySpan<byte> data, int offset) =>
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

    public static LockKeyStates GetLockKeyStates()
    {
        if (AppEnvironment.IsSafeMode) return new LockKeyStates(false, false, false);
        bool caps = (GetKeyState(LockKeyStates.CapsLockKey) & 0x0001) != 0;
        bool num = (GetKeyState(LockKeyStates.NumLockKey) & 0x0001) != 0;
        bool scroll = (GetKeyState(LockKeyStates.ScrollLockKey) & 0x0001) != 0;
        return new LockKeyStates(caps, num, scroll);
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
        try { StopAntiDustForDispose(); } catch { }
        // Never leave a manual C1 override behind for the next process or after exiting, except
        // during an installer handoff where the next instance re-adopts the current fan duty.
        if (restoreFanAuto && _manualFanOverride)
        {
            try { RestoreFirmwareFanAuto(); } catch { }
        }
        try { LegacyEc.Dispose(); } catch { }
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
