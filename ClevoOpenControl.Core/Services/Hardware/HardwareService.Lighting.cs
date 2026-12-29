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

    private int _legacyKbType;

    private bool IsWhiteOnlyKeyboard => !AppEnvironment.IsSafeMode &&
        Capabilities.KeyboardBackend == KeyboardBackend.WhiteOnly;

    private int WhiteKeyboardBrightnessMax => SettingRanges.KeyboardBrightnessMax.Clamp(Capabilities.KeyboardBrightnessMax);

    private WhiteKeyboardBackend WhiteBackend => new(Capabilities.HasLegacyClevoWmi, WhiteKeyboardBrightnessMax);

    /// <summary>
    /// Reads the white-only keyboard brightness through DCHU 0x3D or legacy CLEVO_GET
    /// GetWhiteLedKB (0..5). Firmware that does not expose the read command returns false so
    /// the caller keeps the app-saved brightness.
    /// </summary>
    private bool TryReadWhiteKeyboardBrightness(out int level)
    {
        level = 0;
        if (!IsWhiteOnlyKeyboard) return false;
        return WhiteBackend.TryRead(out level);
    }

    private bool SendWhiteKeyboardBrightness(int level)
    {
        int clamped = Math.Clamp(level, SettingRanges.KeyboardBrightness.Min, WhiteKeyboardBrightnessMax);
        if (!Capabilities.HasDchu && !Capabilities.HasLegacyClevoWmi)
        {
            AppEnvironment.Log($"White keyboard brightness write failed (level={clamped})");
            return false;
        }
        return WhiteBackend.Send(clamped);
    }

    private bool ApplyWhite(LightingWrite write, int level)
    {
        if (!Capabilities.HasDchu && !Capabilities.HasLegacyClevoWmi) return false;
        return WhiteBackend.Apply(write, level);
    }

    private readonly ILightingTransport? _lightingTransport;
    private readonly PerKeyHidBackend _perKeyBackend;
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
        public bool SetBootLight(bool enabled) => !owner.Capabilities.HasDchu && owner.Capabilities.HasLegacyClevoWmi
            ? ClevoWmiService.TrySendKbLed(0xF7000000u | (enabled ? 1u : 0u))
            : owner.Capabilities.LegacyRgbKeyboard
                ? DchuProtocol.SetSubCommand(DchuConstants.Commands.LegacyLighting, DchuConstants.SubCommands.LegacyKeyboardBootLight, enabled ? 1u : 0u)
                : DchuProtocol.SetSubCommand(DchuConstants.Commands.FanControl, DchuConstants.SubCommands.KeyboardBootLight, enabled ? 1u : 0u);
        public int? ReadWhite() => owner.TryReadWhiteKeyboardBrightness(out int level) ? level : null;
        public bool SetWhite(int level) => owner.SendWhiteKeyboardBrightness(level);
        public bool SetPerKey(KeyboardState state) => state.Effect == KeyboardEffect.Custom
            ? owner._perKeyBackend.SendStatic(state)
            : owner._perKeyBackend.TryApplyEffect(state, owner.Capabilities.HasPerKeyCustomColors);
        public bool SetLevel(int brightness, int speedIndex, bool enabled) =>
            owner._perKeyBackend.TrySendLevel(owner.Capabilities.HasPerKeyCustomColors, brightness, speedIndex, enabled);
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

    public bool ApplyKeyboardBootLightAndSave(bool enabled)
    {
        lock (_hardwareWriteGate)
        {
            if (!CanApplyKeyboard || !Capabilities.HasKeyboardBootLight) return false;
            return EditLighting(write => SetKeyboardBootLightCore(write, enabled), s => s.Keyboard.BootLightEnabled = enabled);
        }
    }

    private bool SetKeyboardBootLightCore(LightingWrite write, bool enabled)
    {
        if (!CanApplyKeyboard || !Capabilities.HasKeyboardBootLight) return false;
        if (PreviewLighting) { _mockKeyboard.BootLightEnabled = enabled; return true; }
        if (!Capabilities.HasDchu && !Capabilities.HasLegacyClevoWmi) return false;
        bool previous = _settings.Current.Keyboard.BootLightEnabled;
        // Firmware has no stable getter and AppSettings mirror offsets differ between builds;
        // send only the command and replay the previous value if the save or operation fails.
        return write.Send("boot light", () => write.Io.SetBootLight(enabled), () => write.Io.SetBootLight(previous));
    }

    public bool ApplyLightBarAndSave(LightBarSnapshot selection, LightBarSnapshot? lastLit = null)
    {
        lock (_hardwareWriteGate)
        {
            int brightness = SettingRanges.LightBarBrightness.Clamp(selection.Brightness);
            int speed = SettingRanges.LightBarSpeed.Clamp(selection.Speed);
            var effect = Capabilities.HasDchuLightBar ? LightBarEffect.Static : selection.Effect;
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

    /// <summary>Exposes the host-driven blink frame to the lighting preview for frame-accurate sync.</summary>
    public bool TryGetPerKeyBlinkFrame(out bool on, out int[] colors) =>
        _perKeyBackend.TryGetBlinkFrame(out on, out colors);

    /// <summary>Copies the hardware blink frame into the preview buffer without allocating.</summary>
    public bool TryCopyPerKeyBlinkFrame(int[] destination, out bool on) =>
        _perKeyBackend.TryCopyBlinkFrame(destination, out on);

    private static bool WritePerKeyColorMatrix(LightingWrite write, int[] colors) =>
        PerKeyHidBackend.WriteColorMatrix(write, colors);

    public bool SetKeyboardSleepTimer(bool enabled, int seconds)
    {
        lock (_hardwareWriteGate) { return EditLighting(write => SetKeyboardSleepTimerCore(write, enabled, seconds)); }
    }

    // The live command has no getter. Only a valid cached H:M:S tuple can supply a
    // previous timeout; the disabled command is known from the switch alone.
    private static uint TimerCommand(bool enabled, int seconds) => X58xWNxKeyboardWakeQuirk.TimerCommand(enabled, seconds);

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
    /// alone are ignored while the MCU is asleep (observed on X58xWNx: keyboard stays dark until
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
        return X58xWNxKeyboardWakeQuirk.Reapply(kb.SleepTimerEnabled, seconds,
            (command, sub, value) => DchuProtocol.SetSubCommand(command, sub, value));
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
        return PerKeyHidBackend.TryReadColors(out colors);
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
            state.PerKeyColors = PerKeyHidBackend.DecodeColors(page.AsSpan(128), second);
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
        Legacy103KeyboardBackend.MapEffectFromByte(value);

    private static byte MapLegacyEffectToByte(KeyboardEffect effect) =>
        Legacy103KeyboardBackend.MapEffectToByte(effect);

    private bool ApplyClassic(LightingWrite write, KeyboardState state, KeyboardState? previous) =>
        Legacy103KeyboardBackend.Apply(write, state, previous, Capabilities.LegacyRgbKeyboard,
            Capabilities.HasDchu, Capabilities.HasClevoWmi, Capabilities.HasLegacyRgbEffects,
            _legacyKbType, Capabilities.KeyboardBackend);

    private bool ApplyZones(LightingWrite write, KeyboardState state, KeyboardState? previous) =>
        MultiZone44KeyboardBackend.Apply(write, state, previous, Capabilities.HasPackageChannel,
            Capabilities.MultiZoneCount);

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
        return LightBarBackend.Apply(write, effect, brightness, speed, color,
            Capabilities.HasDchu, Capabilities.IsClevoPlatform, Capabilities.HasLightBar,
            Capabilities.HasDchuLightBar, _settings.Current.Keyboard.LightBarBrightness);
    }

    public static int MapLightBarEffect(LightBarEffect effect) => LightBarBackend.MapEffect(effect);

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
        try { _perKeyBackend.Dispose(); } catch { }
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
