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
        if (!DchuProtocol.TryPackage(24, null, out var packet)) return false;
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
        bool ok = DchuProtocol.TryPackage(25, request, out _);
        if (ok && TryReadLiveKeyboard(out var verify))
            ok = verify.Take(3).SequenceEqual(target);
        bool saved = DchuProtocol.TryWriteAppLinear(292, target);
        if (saved && DchuProtocol.TryReadAppLinear(292, 3, out var savedBack))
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
        if (ReadTouchpadRegistry(out var enabled)) return enabled;
        if (DchuProtocol.TryReadAppLinear(266, 1, out var d)) return d[0] == 1;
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
        if (DchuProtocol.TryReadAppLinear(262, 1, out var d)) return d[0] == 1;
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
        bool saved = DchuProtocol.WriteAppLinearByte(262, value);
        // DCHU command 34 (SetCCD): 4-byte little-endian 0/1 via SetDCHU_Data.
        bool command = DchuProtocol.SetSubCommand(34, 0, value);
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
        if (AppEnvironment.IsSafeMode) { _mockAirplane = enabled; return true; }
        return RadioManagementService.SetAirplaneMode(enabled);
    }

    public bool ToggleAirplaneMode(out bool enabled)
    {
        lock (_hardwareWriteGate) { return ToggleAirplaneModeCore(out enabled); }
    }

    private bool ToggleAirplaneModeCore(out bool enabled)
    {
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

    /// <summary>Modes the firmware declares in the live capability packet, in FnKey cycle order.</summary>
    public IReadOnlyList<PowerMode> GetAvailablePowerModes()
    {
        // FnKey cycles Quiet -> Performance -> Entertainment -> Power Saving and skips modes the
        // firmware does not declare in the capability mask; the Rust core owns the ordering.
        int[] modes = PowerRulesNative.AvailablePowerModes(Capabilities.PowerModeMask);
        var available = new List<PowerMode>(modes.Length);
        foreach (int mode in modes) available.Add((PowerMode)mode);
        return available;
    }

    /// <summary>Cycles the EC power mode in FnKey order (Quiet, Performance, Entertainment, Power Saving).</summary>
    public bool CyclePowerMode(out PowerMode mode)
    {
        lock (_hardwareWriteGate) { return CyclePowerModeCore(out mode); }
    }

    private bool CyclePowerModeCore(out PowerMode mode)
    {
        var current = GetPowerMode();
        mode = (PowerMode)PowerRulesNative.CyclePowerMode((int)current, Capabilities.PowerModeMask);
        return SetPowerModeWithLinkedFan(mode, out _);
    }

    /// <summary>Adjusts screen brightness by a delta (used by F1/F2 hotkey events).</summary>
    public bool TryAdjustBrightness(int delta, out int brightness)
    {
        brightness = 0;
        if (AppEnvironment.IsSafeMode) { brightness = 50; return true; }
        if (!Os.TryGetBrightness(out var current)) return false;
        brightness = Math.Clamp(current + delta, 0, 100);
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
        int max = Math.Clamp(Capabilities.KeyboardBrightnessMax, 1, 5);
        if (AppEnvironment.IsSafeMode) { brightness = Math.Clamp(_mockKeyboard.Brightness + delta, 0, max); _mockKeyboard.Brightness = brightness; return true; }
        var state = ReadKeyboardState();
        brightness = Math.Clamp(state.Brightness + delta, 0, max);
        if (state.Brightness == brightness && state.Enabled == (brightness > 0)) return true;
        return ApplyFnBrightness(brightness, SetKeyboardBrightnessCore, _settings.Update, out preferenceNotSaved);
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
    // Battery charge protection (package 30 read / 31 write)
    // Compatibility fallback for Control Center 3.x firmware: DCHU integer 119
    // read (or package 17 bytes 208/209) and DCHU 118 sub-commands 5/6 write.
    // ---------------------------------------------------------------------
    private static readonly int[] LegacyChargeStarts = [40, 50, 60, 70, 80, 90, 95];
    private static readonly int[] LegacyChargeStops = [50, 60, 70, 80, 90, 100];

    public ChargeModeInfo? GetChargeModeInfo()
    {
        lock (_hardwareWriteGate) { return GetChargeModeInfoCore(); }
    }

    private ChargeModeInfo? GetChargeModeInfoCore()
    {
        if (AppEnvironment.IsSafeMode) return _mockCharge;
        // Prefer the modern FlexiCharger package 30/31 channel.
        if (DchuProtocol.TryPackage(30, null, out var o) &&
            BatteryRulesNative.TryDecodeChargeMode(o, out var info))
            return info;
        // Compatibility fallback: Control Center 3.x EnergySave charge thresholds.
        return TryGetLegacyChargeMode(out var legacy) ? legacy : null;
    }

    private static bool TryGetLegacyChargeMode(out ChargeModeInfo info)
    {
        info = null!;
        bool enabled = false;
        int start = 0, stop = 0;
        bool found = false;
        if (DchuProtocol.TryGetInteger(119, out var packed))
        {
            int rawEnabled = packed & 0xFF;
            int rawStart = (packed >> 8) & 0xFF;
            int rawStop = (packed >> 16) & 0xFF;
            bool highByteZero = (packed & unchecked((int)0xFF000000)) == 0;
            if (highByteZero && rawEnabled is 0 or 1)
            {
                bool valid;
                if (rawEnabled == 1)
                {
                    valid = rawStart >= 1 && rawStop <= 100 && rawStart < rawStop;
                }
                else
                {
                    valid = rawStart >= 1 && rawStart <= 99 && rawStop >= 2 && rawStop <= 100 && rawStart < rawStop;
                    if (!valid)
                    {
                        rawStart = 95;
                        rawStop = 100;
                        valid = true;
                    }
                }
                if (valid)
                {
                    enabled = rawEnabled == 1;
                    start = rawStart;
                    stop = rawStop;
                    found = true;
                }
            }
        }
        if (!found && DchuProtocol.TryGetBuffer(17, out var buf17))
        {
            // EnergySave reads StopChargeLimit at 0xD0 (208) and StopDischargeLimit at
            // 0xD1 (209); any zero falls back to the 100% / 95% defaults.
            int rawStop = buf17[208];
            int rawStart = buf17[209];
            if (rawStop == 0 || rawStart == 0)
            {
                rawStop = 100;
                rawStart = 95;
            }
            if (buf17.Any(b => b != 0) &&
                LegacyChargeStarts.Contains(rawStart) &&
                LegacyChargeStops.Contains(rawStop))
            {
                start = rawStart;
                stop = rawStop;
                enabled = stop < 100 || start < 95;
                found = true;
            }
        }
        if (!found) return false;

        var starts = LegacyChargeStarts.Append(start).Distinct().OrderBy(v => v).ToList();
        var stops = LegacyChargeStops.Append(stop).Distinct().OrderBy(v => v).ToList();
        info = new ChargeModeInfo
        {
            Enabled = enabled,
            StartPercent = start,
            StopPercent = stop,
            AllowedStarts = starts,
            AllowedStops = stops,
            IsLegacy = true,
        };
        return true;
    }

    public bool SetChargeMode(BatteryChargeMode mode, int start, int stop, ChargeModeInfo? current)
    {
        lock (_hardwareWriteGate) { return SetChargeModeCore(mode, start, stop, current); }
    }

    private bool SetChargeModeCore(BatteryChargeMode mode, int start, int stop, ChargeModeInfo? current)
    {
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasBatteryChargeMode || !Enum.IsDefined(typeof(BatteryChargeMode), mode)) return false;
        var info = current ?? GetChargeModeInfo();
        if (info is null) return false;
        var policy = BatteryRulesNative.SelectChargePolicy(mode, start, stop, info.AllowedStarts, info.AllowedStops);
        if (policy.Status == BatteryRulesNative.PolicyStartNotAllowed)
        {
            AppEnvironment.Log($"Charge mode rejected: start {policy.Start} is not a firmware candidate");
            return false;
        }
        if (policy.Status == BatteryRulesNative.PolicyStopNotAllowed)
        {
            AppEnvironment.Log($"Charge mode rejected: stop {policy.Stop} is not a firmware candidate");
            return false;
        }
        if (policy.Status != BatteryRulesNative.PolicyOk)
        {
            AppEnvironment.Log($"Charge mode rejected: start={policy.Start} stop={policy.Stop}");
            return false;
        }
        if (info.IsLegacy || Capabilities.BatteryChargeModeIsLegacy)
            return SetLegacyChargeModeCore(policy, info);
        byte enabled = (byte)policy.Enabled;
        byte s = (byte)policy.Start;
        byte e = (byte)policy.Stop;
        var payload = new byte[4];
        payload[1] = enabled; // payload[0] is replaced by package sub-command 31
        payload[2] = s;
        payload[3] = e;
        if (!DchuProtocol.TryPackage(31, payload, out _)) return false;
        // Verify the firmware accepted the policy (empty/unchanged packet is failure).
        var verify = GetChargeModeInfo();
        if (verify is null) return false;
        bool accepted = BatteryRulesNative.VerifyPolicy(enabled == 1, s, e,
            verify.Enabled, verify.StartPercent, verify.StopPercent);
        if (!accepted)
        {
            // Best-effort restore of the previously read policy when the firmware reported a mismatch.
            if (BatteryRulesNative.TryGetRestorePolicy(info, out var restoreEnabled, out var restoreStart, out var restoreStop))
            {
                var restore = new byte[4];
                restore[1] = restoreEnabled;
                restore[2] = restoreStart;
                restore[3] = restoreStop;
                DchuProtocol.TryPackage(31, restore, out _);
            }
            AppEnvironment.Log($"Charge mode verification failed: expected enabled={enabled} {s}-{e}, got enabled={(verify.Enabled ? 1 : 0)} {verify.StartPercent}-{verify.StopPercent}");
        }
        return accepted;
    }

    /// <summary>
    /// Compatibility fallback write for Control Center 3.x firmware. The legacy block stores
    /// only the enabled flag plus start/stop thresholds (DCHU 118 sub-commands 5 and 6).
    /// </summary>
    private bool SetLegacyChargeModeCore(ChargePolicyResult policy, ChargeModeInfo previous)
    {
        bool enable = policy.Enabled != 0;
        int start = policy.Start;
        int stop = policy.Stop;
        if (!WriteLegacyChargePolicy(enable, start, stop))
        {
            AppEnvironment.Log($"Legacy charge fallback write failed: enabled={(enable ? 1 : 0)} {start}-{stop}");
            return false;
        }
        bool accepted = false;
        ChargeModeInfo? verify = null;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            verify = TryGetLegacyChargeMode(out var current) ? current : null;
            if (verify is not null &&
                (!enable || (verify.Enabled && verify.StartPercent == start && verify.StopPercent == stop)))
            {
                accepted = true;
                break;
            }
            Thread.Sleep(30);
        }
        if (!accepted)
        {
            RestoreLegacyChargePolicy(previous);
            AppEnvironment.Log($"Legacy charge fallback verification failed: expected enabled={(enable ? 1 : 0)} {start}-{stop}, got enabled={(verify?.Enabled == true ? 1 : 0)} {verify?.StartPercent ?? 0}-{verify?.StopPercent ?? 0}; previous policy restored");
        }
        return accepted;
    }

    private static bool WriteLegacyChargePolicy(bool enabled, int start, int stop)
    {
        if (!enabled)
            return DchuProtocol.SetSubCommand(118, 5, 0);
        // Thresholds are written before the enable flag, matching Control Center 3.x.
        if (!DchuProtocol.SetSubCommand(118, 6, (uint)(start | (stop << 8)))) return false;
        return DchuProtocol.SetSubCommand(118, 5, 1);
    }

    private static void RestoreLegacyChargePolicy(ChargeModeInfo previous)
    {
        if (previous.Enabled)
            WriteLegacyChargePolicy(true, previous.StartPercent, previous.StopPercent);
        else
            WriteLegacyChargePolicy(false, 0, 0);
    }
}
