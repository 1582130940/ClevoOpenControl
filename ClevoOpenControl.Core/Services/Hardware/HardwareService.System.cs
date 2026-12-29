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
    // System toggles (DCHU keyboard locks, touchpad, camera, airplane)
    // ---------------------------------------------------------------------
    public (bool WinKeyLock, bool SwapWinFn, bool FnKeyLock) ReadKeyboardSettings()
    {
        if (AppEnvironment.IsSafeMode) return (_mockWinLock, false, _mockFnLock);
        return DchuSystemBackend.TryReadKeyboardSettings(out bool winLock, out bool swapWinFn, out bool fnLock)
            ? (winLock, swapWinFn, fnLock) : (false, false, false);
    }

    public bool WriteKeyboardSettings(bool winLock, bool swapWinFn, bool fnLock)
    {
        lock (_hardwareWriteGate) { return WriteKeyboardSettingsCore(winLock, swapWinFn, fnLock); }
    }

    private bool WriteKeyboardSettingsCore(bool winLock, bool swapWinFn, bool fnLock)
    {
        if (AppEnvironment.IsSafeMode) { _mockWinLock = winLock; _mockFnLock = fnLock; return true; }
        if (!Capabilities.HasKeyboardSettings) return false;
        return DchuSystemBackend.WriteKeyboardSettings(winLock, swapWinFn, fnLock);
    }

    private static bool ReadTouchpadRegistry(out bool enabled)
    {
        enabled = false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\PrecisionTouchPad\Status");
            if (key?.GetValue("Enabled") is int value && value is 0 or 1)
            {
                enabled = value == 1;
                return true;
            }
        }
        catch { }
        return false;
    }

    public bool ReadTouchpad()
    {
        if (AppEnvironment.IsSafeMode) return _mockTouchpad;
        return TryReadTouchpad(out bool enabled) && enabled;
    }

    private bool TryReadTouchpad(out bool enabled)
    {
        if (Capabilities.HasLegacyClevoWmi && ClevoWmiService.TryReadLegacyTouchpad(out enabled)) return true;
        if (ReadTouchpadRegistry(out enabled)) return true;
        return DchuSystemBackend.TryReadTouchpad(out enabled);
    }

    public bool SetTouchpad(bool enabled)
    {
        lock (_hardwareWriteGate) { return SetTouchpadCore(enabled); }
    }

    private bool SetTouchpadCore(bool enabled)
    {
        if (AppEnvironment.IsSafeMode) { _mockTouchpad = enabled; return true; }
        if (!Capabilities.HasTouchpadControl) return false;
        if (Capabilities.HasLegacyClevoWmi && ClevoWmiService.HasMethod("SetTP"))
            return ClevoWmiService.TrySetLegacyTouchpad(enabled);
        // The Windows shortcut toggles, so only send it when the current state differs.
        if (!TryReadTouchpad(out bool currentTouchpad) || currentTouchpad != enabled)
        {
            if (!SendTouchpadToggle()) return false;
            bool verified = false;
            bool registryAvailable = false;
            for (int i = 0; i < 40; i++)
            {
                if (ReadTouchpadRegistry(out var current))
                {
                    registryAvailable = true;
                    if (current == enabled) { verified = true; break; }
                }
                else if (i >= 3)
                {
                    // Without the PrecisionTouchPad status key there is nothing to read back; the
                    // system hotkey was accepted, so treat the toggle as applied instead of leaving
                    // the UI and OSD without feedback.
                    break;
                }
                Thread.Sleep(50);
            }
            if (registryAvailable && !verified) return false;
        }
        // Persist the Clevo preference byte; the Windows registry is only read, never written.
        DchuSystemBackend.SaveTouchpadPreference(enabled);
        return true;
    }

    public bool ToggleTouchpad(out bool enabled)
    {
        lock (_hardwareWriteGate) { return ToggleTouchpadCore(out enabled); }
    }

    private bool ToggleTouchpadCore(out bool enabled)
    {
        enabled = !ReadTouchpad();
        bool ok = SetTouchpad(enabled);
        if (!ok) enabled = !enabled;
        else if (Capabilities.HasLegacyClevoWmi && ClevoWmiService.HasMethod("SetTP"))
        {
            if (ClevoWmiService.TryReadLegacyTouchpad(out var legacyCurrent)) enabled = legacyCurrent;
        }
        else if (ReadTouchpadRegistry(out var current)) enabled = current;
        return ok;
    }

    private static bool SendTouchpadToggle()
    {
        // Windows Precision Touchpad toggle: Ctrl+Win+F24. Refuse when modifiers or F24 are already held.
        foreach (int vk in new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C, 0x87 })
            if ((GetAsyncKeyState(vk) & 0x8000) != 0) return false;
        var inputs = new INPUT[6];
        void Add(int i, ushort vk, bool up) => inputs[i] = new INPUT
        {
            type = 1,
            ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? 0x0002u : 0u },
        };
        Add(0, 0x11, false);
        Add(1, 0x5B, false);
        Add(2, 0x87, false);
        Add(3, 0x11, true);
        Add(4, 0x5B, true);
        Add(5, 0x87, true);
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent == inputs.Length) return true;
        // Release any keys that went down when the input was partial.
        var held = new List<INPUT>();
        for (int i = 0; i < sent && i < 3; i++) held.Add(new INPUT { type = 1, ki = new KEYBDINPUT { wVk = inputs[i].ki.wVk, dwFlags = 0x0002u } });
        if (held.Count > 0) SendInput((uint)held.Count, held.ToArray(), Marshal.SizeOf<INPUT>());
        return false;
    }

    public bool ReadCamera()
    {
        if (AppEnvironment.IsSafeMode) return _mockCamera;
        if (Capabilities.HasLegacyClevoWmi && ClevoWmiService.TryReadLegacyCamera(out var legacy)) return legacy;
        return DchuSystemBackend.TryReadCamera(out var enabled) ? enabled : true;
    }

    public bool SetCamera(bool enabled)
    {
        lock (_hardwareWriteGate) { return SetCameraCore(enabled); }
    }

    private bool SetCameraCore(bool enabled)
    {
        if (AppEnvironment.IsSafeMode) { _mockCamera = enabled; return true; }
        if (!Capabilities.HasCameraControl) return false;
        if (Capabilities.HasLegacyClevoWmi && ClevoWmiService.HasMethod("SetCamera"))
            return ClevoWmiService.TrySetLegacyCamera(enabled);
        return DchuSystemBackend.SetCamera(enabled);
    }

    public bool ToggleCamera(out bool enabled)
    {
        lock (_hardwareWriteGate) { return ToggleCameraCore(out enabled); }
    }

    private bool ToggleCameraCore(out bool enabled)
    {
        enabled = !ReadCamera();
        bool ok = SetCamera(enabled);
        if (!ok) enabled = !enabled;
        return ok;
    }

    public bool ReadAirplaneMode()
    {
        if (AppEnvironment.IsSafeMode) return _mockAirplane;
        return RadioManagementService.TryGetAirplaneMode(out var enabled) && enabled;
    }

    public bool SetAirplaneMode(bool enabled)
    {
        lock (_hardwareWriteGate) { return SetAirplaneModeCore(enabled); }
    }

    private bool SetAirplaneModeCore(bool enabled)
    {
        if (Capabilities.AirplaneHotkeyDisabled) return false;
        if (AppEnvironment.IsSafeMode) { _mockAirplane = enabled; return true; }
        return RadioManagementService.SetAirplaneMode(enabled);
    }

    /// <summary>
    /// Matches Control Center 3.0 on platforms declaring WMI 122 bit 6: firmware airplane
    /// hotkey/OSD is enabled only while a WLAN interface exists. Older platforms without
    /// this flag keep their firmware behavior but still block the app hotkey and toggle.
    /// </summary>
    public bool ApplyAirplaneHotkeySetting()
    {
        lock (_hardwareWriteGate)
        {
            if (!Capabilities.HasDchu || !Capabilities.HasAirplaneHotkeyCheck) return false;
            bool enabled = Capabilities.HasWirelessAdapter;
            if (AppEnvironment.IsSafeMode) return true;
            if (DchuSystemBackend.SetAirplaneHotkey(enabled)) return true;
            AppEnvironment.Log($"DCHU airplane hotkey: could not set enable={enabled}");
            return false;
        }
    }

    public bool ToggleAirplaneMode(out bool enabled)
    {
        lock (_hardwareWriteGate) { return ToggleAirplaneModeCore(out enabled); }
    }

    private bool ToggleAirplaneModeCore(out bool enabled)
    {
        if (Capabilities.AirplaneHotkeyDisabled)
        {
            enabled = ReadAirplaneMode();
            return false;
        }
        enabled = !ReadAirplaneMode();
        bool ok = SetAirplaneMode(enabled);
        if (!ok) enabled = !enabled;
        return ok;
    }

    public bool ToggleMicrophone(out bool muted)
    {
        muted = false;
        if (AppEnvironment.IsSafeMode) { muted = true; return true; }
        return Os.TryToggleMicrophoneMute(out muted);
    }

    /// <summary>UI order is independent of FnKey cycling and the EC mode byte.</summary>
    public IReadOnlyList<PowerMode> GetAvailablePowerModes()
    {
        var caps = Capabilities;
        return caps.CanSwitchPowerMode ? DisplayPowerModes(caps.PowerModeMask) : [];
    }

    internal static PowerMode[] DisplayPowerModes(int mask) => PowerRulesNative.AvailablePowerModes(mask)
        .Select(value => (PowerMode)value).Order().ToArray();

    /// <summary>Cycles the EC power mode in FnKey order (Quiet, Performance, Entertainment, Power Saving).</summary>
    public bool CyclePowerMode(out PowerMode mode)
    {
        lock (_hardwareWriteGate) { return CyclePowerModeCore(out mode); }
    }

    private bool CyclePowerModeCore(out PowerMode mode)
    {
        mode = default;
        if (!Capabilities.CanSwitchPowerMode || !TryGetPowerMode(out var current)) return false;
        mode = (PowerMode)PowerRulesNative.CyclePowerMode((int)current, Capabilities.PowerModeMask);
        return SetPowerModeWithLinkedFan(mode, out _);
    }

    /// <summary>Adjusts screen brightness by a delta (used by F1/F2 hotkey events).</summary>
    public bool TryAdjustBrightness(int delta, out int brightness)
    {
        brightness = 0;
        if (AppEnvironment.IsSafeMode) { brightness = 50; return true; }
        if (!Os.TryGetBrightness(out var current)) return false;
        brightness = SettingRanges.Brightness.Clamp(current + delta);
        return Os.TrySetBrightness(brightness);
    }

    /// <summary>Adjusts keyboard backlight brightness by a delta using the lighting backend.</summary>
    public bool TryAdjustKeyboardBrightness(int delta, out int brightness) =>
        TryAdjustKeyboardBrightness(delta, out brightness, out _);

    /// <summary>When only persistence fails, brightness is the level already applied to the keyboard.</summary>
    public bool TryAdjustKeyboardBrightness(int delta, out int brightness, out bool preferenceNotSaved)
    {
        lock (_hardwareWriteGate) { return TryAdjustKeyboardBrightnessCore(delta, out brightness, out preferenceNotSaved); }
    }

    private bool TryAdjustKeyboardBrightnessCore(int delta, out int brightness, out bool preferenceNotSaved)
    {
        preferenceNotSaved = false;
        brightness = 0;
        if (!Capabilities.HasKeyboardLed) return false;
        int max = SettingRanges.KeyboardBrightnessMax.Clamp(Capabilities.KeyboardBrightnessMax);
        if (AppEnvironment.IsSafeMode) { brightness = Math.Clamp(_mockKeyboard.Brightness + delta, 0, max); _mockKeyboard.Brightness = brightness; return true; }
        var state = ReadKeyboardState();
        brightness = Math.Clamp(state.Brightness + delta, 0, max);
        if (state.Brightness == brightness && state.Enabled == (brightness > 0)) return true;
        return ApplyFnBrightness(brightness, SetKeyboardBrightnessCore, _settings.Update, out preferenceNotSaved);
    }

    /// <summary>Toggles the keyboard backlight between off and its last or maximum level.</summary>
    public bool TryToggleKeyboardBrightness(out int brightness, out bool preferenceNotSaved)
    {
        lock (_hardwareWriteGate) { return TryToggleKeyboardBrightnessCore(out brightness, out preferenceNotSaved); }
    }

    private bool TryToggleKeyboardBrightnessCore(out int brightness, out bool preferenceNotSaved)
    {
        preferenceNotSaved = false;
        brightness = 0;
        if (!Capabilities.HasKeyboardLed) return false;
        int max = SettingRanges.KeyboardBrightnessMax.Clamp(Capabilities.KeyboardBrightnessMax);
        if (AppEnvironment.IsSafeMode)
        {
            _mockKeyboard.Enabled = !_mockKeyboard.Enabled;
            _mockKeyboard.Brightness = _mockKeyboard.Enabled ? Math.Max(1, _mockKeyboard.Brightness) : 0;
            brightness = _mockKeyboard.Brightness;
            return true;
        }
        var state = ReadKeyboardState();
        bool turningOff = state.Enabled && state.Brightness > 0;
        brightness = turningOff ? 0 : Math.Clamp(_settings.Current.LastLitKeyboard?.Brightness ?? max, 1, max);
        return ApplyFnBrightness(brightness, SetKeyboardBrightnessCore, _settings.Update, out preferenceNotSaved);
    }

    /// <summary>Reads back a firmware-driven keyboard brightness change without writing again.</summary>
    public bool SyncKeyboardBrightness(out int brightness, out bool preferenceNotSaved)
    {
        lock (_hardwareWriteGate) { return SyncKeyboardBrightnessCore(out brightness, out preferenceNotSaved); }
    }

    private bool SyncKeyboardBrightnessCore(out int brightness, out bool preferenceNotSaved)
    {
        preferenceNotSaved = false;
        brightness = 0;
        if (!Capabilities.HasKeyboardLed) return false;
        if (AppEnvironment.IsSafeMode) { brightness = _mockKeyboard.Brightness; return true; }
        var state = ReadKeyboardState();
        int level = state.Brightness;
        brightness = level;
        bool enabled = state.Enabled && level > 0;
        var saved = _settings.Current.Keyboard;
        if (saved.Brightness == level && saved.Enabled == enabled) return true;
        preferenceNotSaved = !_settings.Update(s =>
        {
            s.Keyboard.Brightness = level;
            s.Keyboard.Enabled = enabled;
        });
        return true;
    }

    internal static bool ApplyFnBrightness(int value, Func<int, bool> write, Func<Action<AppSettings>, bool> update,
        out bool preferenceNotSaved)
    {
        preferenceNotSaved = false;
        if (!write(value)) return false;
        preferenceNotSaved = !update(s =>
        {
            s.Keyboard.Brightness = value;
            s.Keyboard.Enabled = value > 0;
        });
        return !preferenceNotSaved;
    }

    // Touchpad toggle input structures (WH_KEYBOARD_LL style SendInput).
    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public KEYBDINPUT ki;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    /// <summary>
    /// Sends a media key (for example VK_VOLUME_MUTE) through the system input queue so Windows
    /// performs the action and shows its own native OSD instead of a duplicated custom overlay.
    /// </summary>
    public bool SendMediaKey(ushort virtualKey)
    {
        if (AppEnvironment.IsSafeMode) return true;
        var inputs = new INPUT[2];
        inputs[0] = new INPUT { type = 1, ki = new KEYBDINPUT { wVk = virtualKey } };
        inputs[1] = new INPUT { type = 1, ki = new KEYBDINPUT { wVk = virtualKey, dwFlags = 0x0002u } };
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == inputs.Length;
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    // ---------------------------------------------------------------------
    // Battery charge protection. Only the startup probe chooses a protocol.
    // ---------------------------------------------------------------------
    private ChargeChannel _chargeChannel;

    internal static ChargeChannel ProbeChargeChannel(out ChargeModeInfo? info)
    {
        info = null;
        return AppEnvironment.IsSafeMode ? ChargeChannel.Unknown : DchuChargeBackend.Probe(out info);
    }

    public bool HasReadOnlyChargeThresholds => _chargeChannel == ChargeChannel.Legacy17;

    public ChargeModeInfo? GetChargeModeInfo()
    {
        lock (_hardwareWriteGate)
        {
            if (AppEnvironment.IsSafeMode) return BatteryChargeProtocol.MockSnapshot(_mockCharge);
            return _chargeChannel == ChargeChannel.LegacyWmi
                ? LegacyWmiChargeBackend.Read(_chargeChannel)
                : DchuChargeBackend.Read(_chargeChannel);
        }
    }

    public ChargeApplyResult ApplyChargeMode(BatteryChargeMode mode, int start, int stop,
        ChargeModeInfo? current, CancellationToken cancellationToken)
    {
        lock (_hardwareWriteGate)
        {
            if (cancellationToken.IsCancellationRequested) return new(false, null);
            if (AppEnvironment.IsSafeMode)
                return BatteryChargeProtocol.ApplyMock(_mockCharge, mode, start, stop, current);
            var caps = Capabilities;
            bool legacyChannel = _chargeChannel is ChargeChannel.Legacy119 or ChargeChannel.LegacyWmi;
            if (!caps.HasBatteryChargeMode || caps.BatteryChargeModeIsLegacy != legacyChannel)
                return new(false, null);

            var result = _chargeChannel == ChargeChannel.LegacyWmi
                ? LegacyWmiChargeBackend.Apply(_chargeChannel, mode, start, stop, current, cancellationToken)
                : DchuChargeBackend.Apply(_chargeChannel, mode, start, stop, current, cancellationToken);
            if (!result.Success)
                AppEnvironment.Log($"Charge mode rejected or unverified ({_chargeChannel}); rollback: {result.Rollback}");
            // Commit under the write gate, never from a delayed UI continuation.
            return SaveChargePreference(result, mode, _settings.Update);
        }
    }

    internal static ChargeApplyResult SaveChargePreference(ChargeApplyResult result, BatteryChargeMode mode,
        Func<Action<AppSettings>, bool> update)
    {
        if (!result.Success) return result;
        bool saved = update(s =>
        {
            s.BatteryChargeMode = mode;
            if (mode == BatteryChargeMode.Custom)
            {
                s.BatteryCustomStart = result.Current!.StartPercent;
                s.BatteryCustomStop = result.Current.StopPercent;
            }
        });
        // A settings failure does not undo a verified hardware change.
        return saved ? result : result with { Success = false, PreferenceNotSaved = true };
    }
}
