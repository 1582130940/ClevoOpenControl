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
        if (!TryReadLiveKeyboard(out var live)) return (false, false, false);
        // live[0] Fn lock (1 = on), live[1] Win lock (2 = on), live[2] Fn/Win swap (1 = on)
        if (!HardwareRulesNative.TryDecodeKeyboardSettings(live, out bool fnLock, out bool winLock, out bool swapWinFn))
            return (false, false, false);
        return (winLock, swapWinFn, fnLock);
    }

    private static bool TryReadLiveKeyboard(out byte[] live)
    {
        live = new byte[5];
        if (AppEnvironment.IsSafeMode) return false;
        if (!DchuProtocol.TryPackage(DchuConstants.Packages.KeyboardSettingsRead, null, out var packet)) return false;
        // Package 24 uses 0 to mark an unsupported lock feature and 1/2 for its two states.
        // Require all three lock features to be declared supported before exposing the card.
        if (!HardwareRulesNative.TryDecodeKeyboardSettings(packet, out _, out _, out _)) return false;
        Array.Copy(packet, live, 5);
        return true;
    }

    public bool WriteKeyboardSettings(bool winLock, bool swapWinFn, bool fnLock)
    {
        lock (_hardwareWriteGate) { return WriteKeyboardSettingsCore(winLock, swapWinFn, fnLock); }
    }

    private bool WriteKeyboardSettingsCore(bool winLock, bool swapWinFn, bool fnLock)
    {
        if (AppEnvironment.IsSafeMode) { _mockWinLock = winLock; _mockFnLock = fnLock; return true; }
        if (!Capabilities.HasKeyboardSettings) return false;
        if (!TryReadLiveKeyboard(out var live)) return false;
        if (!HardwareRulesNative.BuildKeyboardRequest(winLock, swapWinFn, fnLock, live[3], live[4],
                out var target, out var requestPrefix))
            return false;
        // Package 25 carries five live bytes; preserve the two trailing firmware states from the snapshot.
        var request = new byte[256];
        Array.Copy(requestPrefix, request, requestPrefix.Length);
        bool ok = DchuProtocol.TryPackage(DchuConstants.Packages.KeyboardSettingsWrite, request, out _);
        if (ok && TryReadLiveKeyboard(out var verify))
            ok = verify.Take(3).SequenceEqual(target);
        bool saved = DchuProtocol.TryWriteAppLinear(DchuConstants.Addresses.KeyboardSettingsLinear, target);
        if (saved && DchuProtocol.TryReadAppLinear(DchuConstants.Addresses.KeyboardSettingsLinear, 3, out var savedBack))
            saved = savedBack.Take(3).SequenceEqual(target);
        return ok && saved;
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

    private static bool TryReadTouchpad(out bool enabled)
    {
        if (ReadTouchpadRegistry(out enabled)) return true;
        if (DchuProtocol.TryReadAppLinear(DchuConstants.Addresses.TouchpadLinear, 1, out var d)) { enabled = d[0] == 1; return true; }
        enabled = false;
        return false;
    }

    public bool SetTouchpad(bool enabled)
    {
        lock (_hardwareWriteGate) { return SetTouchpadCore(enabled); }
    }

    private bool SetTouchpadCore(bool enabled)
    {
        if (AppEnvironment.IsSafeMode) { _mockTouchpad = enabled; return true; }
        if (!Capabilities.HasTouchpadControl) return false;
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
        DchuProtocol.WriteAppLinearByte(266, enabled ? (byte)1 : (byte)0);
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
        if (DchuProtocol.TryReadAppLinear(DchuConstants.Addresses.CameraLinear, 1, out var d)) return d[0] == 1;
        return true;
    }

    public bool SetCamera(bool enabled)
    {
        lock (_hardwareWriteGate) { return SetCameraCore(enabled); }
    }

    private bool SetCameraCore(bool enabled)
    {
        if (AppEnvironment.IsSafeMode) { _mockCamera = enabled; return true; }
        if (!Capabilities.HasCameraControl) return false;
        byte value = enabled ? (byte)1 : (byte)0;
        bool saved = DchuProtocol.WriteAppLinearByte(DchuConstants.Addresses.CameraLinear, value);
        // DCHU command 34 (SetCCD): 4-byte little-endian 0/1 via SetDCHU_Data.
        bool command = DchuProtocol.SetSubCommand(DchuConstants.Commands.Camera, 0, value);
        if (!command) AppEnvironment.Log($"Camera command 34 failed (saved={saved})");
        return command;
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
            if (DchuProtocol.SetAirplaneHotkey(enabled)) return true;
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
    private static readonly BatteryChargeProtocol ChargeProtocol = new(
        hasPackageChannel: () => DchuProtocol.HasPackageChannel,
        read30: () => DchuProtocol.TryPackage(DchuConstants.Packages.ChargeRead, null, out var packet) ? packet : null,
        read119: () => DchuProtocol.TryGetInteger(DchuConstants.Commands.ChargeLegacy, out var packed) ? packed : null,
        read17: () => DchuProtocol.TryGetBuffer(17, out var buffer) ? buffer : null,
        write31: payload => DchuProtocol.TryPackage(DchuConstants.Packages.ChargeWrite, payload, out _),
        write118: (sub, value) => DchuProtocol.SetSubCommand(DchuConstants.Commands.ChargeLegacyWrite, sub, value),
        waitForUpdate: () => Thread.Sleep(30));

    internal static ChargeChannel ProbeChargeChannel(out ChargeModeInfo? info)
    {
        info = null;
        return AppEnvironment.IsSafeMode ? ChargeChannel.Unknown : ChargeProtocol.Probe(out info);
    }

    public bool HasReadOnlyChargeThresholds => _chargeChannel == ChargeChannel.Legacy17;

    public ChargeModeInfo? GetChargeModeInfo()
    {
        lock (_hardwareWriteGate)
        {
            if (AppEnvironment.IsSafeMode) return BatteryChargeProtocol.MockSnapshot(_mockCharge);
            return ChargeProtocol.Read(_chargeChannel);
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
            if (!caps.HasBatteryChargeMode || caps.BatteryChargeModeIsLegacy != (_chargeChannel == ChargeChannel.Legacy119))
                return new(false, null);

            var result = ChargeProtocol.Apply(_chargeChannel, mode, start, stop, current, cancellationToken);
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
