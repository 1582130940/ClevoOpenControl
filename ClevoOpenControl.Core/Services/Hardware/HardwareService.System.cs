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
        return (live[1] == 2, live[2] == 1, live[0] == 1);
    }

    private static bool TryReadLiveKeyboard(out byte[] live)
    {
        live = new byte[5];
        if (AppEnvironment.IsSafeMode) return false;
        if (!DchuProtocol.TryPackage(24, null, out var packet)) return false;
        // Package 24 uses 0 to mark an unsupported lock feature and 1/2 for its two states.
        // Require all three lock features to be declared supported before exposing the card.
        if (packet[0] is not (1 or 2) || packet[1] is not (1 or 2) || packet[2] is not (1 or 2)) return false;
        Array.Copy(packet, live, 5);
        return true;
    }

    public bool WriteKeyboardSettings(bool winLock, bool swapWinFn, bool fnLock)
    {
        if (AppEnvironment.IsSafeMode) { _mockWinLock = winLock; _mockFnLock = fnLock; return true; }
        if (!Capabilities.HasKeyboardSettings) return false;
        if (!TryReadLiveKeyboard(out var live)) return false;
        byte[] target = [(byte)(fnLock ? 1 : 2), (byte)(winLock ? 2 : 1), (byte)(swapWinFn ? 1 : 2)];
        // Package 25 carries five live bytes; preserve the two trailing firmware states from the snapshot.
        var request = new byte[256];
        request[1] = target[0];
        request[2] = target[1];
        request[3] = target[2];
        request[4] = live[3];
        request[5] = live[4];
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
        if (AppEnvironment.IsSafeMode) { _mockAirplane = enabled; return true; }
        return RadioManagementService.SetAirplaneMode(enabled);
    }

    public bool ToggleAirplaneMode(out bool enabled)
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
        // firmware does not declare in capability page 7 offset 17 low nibble (codes 0/1/2/3).
        PowerMode[] order = [PowerMode.Quiet, PowerMode.Performance, PowerMode.Entertainment, PowerMode.PowerSaving];
        int bits = Capabilities.PowerModeMask;
        var available = new List<PowerMode>();
        if (bits != 0)
        {
            foreach (var candidate in order)
            {
                // Quiet (hardware mode 0) is the base EC mode and is always offered; the
                // optional modes follow the firmware capability mask so unsupported profiles
                // (such as Power Saving on this generation) stay hidden.
                if (candidate == PowerMode.Quiet || (bits & (1 << candidate.ToHardware())) != 0)
                    available.Add(candidate);
            }
        }
        if (available.Count == 0)
        {
            // No explicit mask (older firmware / unavailable capability packet): fall back to all modes.
            foreach (var candidate in order) available.Add(candidate);
        }
        return available;
    }

    /// <summary>Cycles the EC power mode in FnKey order (Quiet, Performance, Entertainment, Power Saving).</summary>
    public bool CyclePowerMode(out PowerMode mode)
    {
        var current = GetPowerMode();
        var available = GetAvailablePowerModes();
        if (available.Count == 0) { mode = current; return false; }
        int index = -1;
        for (int i = 0; i < available.Count; i++)
            if (available[i] == current) { index = i; break; }
        mode = available[(index + 1) % available.Count];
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
    public bool TryAdjustKeyboardBrightness(int delta, out int brightness)
    {
        brightness = 0;
        if (!Capabilities.HasKeyboardLed) return false;
        if (AppEnvironment.IsSafeMode) { brightness = Math.Clamp(_mockKeyboard.Brightness + delta, 0, 4); _mockKeyboard.Brightness = brightness; return true; }
        var state = ReadKeyboardState();
        brightness = Math.Clamp(state.Brightness + delta, 0, 4);
        bool ok = SetKeyboardBrightness(brightness);
        if (ok)
        {
            var saved = _settings.Current.Keyboard;
            saved.Brightness = brightness;
            saved.Enabled = brightness > 0;
            _settings.Save();
        }
        return ok;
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
    // ---------------------------------------------------------------------
    public ChargeModeInfo? GetChargeModeInfo()
    {
        if (AppEnvironment.IsSafeMode) return _mockCharge;
        if (!DchuProtocol.TryPackage(30, null, out var o)) return null;
        // An all-zero packet means the firmware does not provide charging protection.
        if (o.Take(48).All(b => b == 0)) return null;
        if (o[0] > 1 || o[1] > 100 || o[2] > 100) return null;
        var starts = new List<int>();
        var stops = new List<int>();
        for (int i = 16; i < 32; i++)
            if (o[i] > 0)
            {
                if (o[i] > 100) return null;
                if (!starts.Contains(o[i])) starts.Add(o[i]);
            }
        for (int i = 32; i < 48; i++)
            if (o[i] > 0)
            {
                if (o[i] > 100) return null;
                if (!stops.Contains(o[i])) stops.Add(o[i]);
            }
        if (starts.Count == 0 || stops.Count == 0) return null;
        if (o[0] == 1 && o[1] > 0 && o[1] >= o[2]) return null;
        return new ChargeModeInfo
        {
            Enabled = o[0] == 1,
            StartPercent = o[1],
            StopPercent = o[2],
            AllowedStarts = starts,
            AllowedStops = stops,
        };
    }

    public bool SetChargeMode(BatteryChargeMode mode, int start, int stop, ChargeModeInfo? current)
    {
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasBatteryChargeMode || !Enum.IsDefined(typeof(BatteryChargeMode), mode)) return false;
        var info = current ?? GetChargeModeInfo();
        if (info is null) return false;
        byte enabled;
        byte s, e;
        switch (mode)
        {
            case BatteryChargeMode.Maximum:
                enabled = 0;
                s = (byte)(info.AllowedStarts.Count > 0 ? info.AllowedStarts[^1] : 100);
                if (s == 0) s = 100;
                e = 100;
                break;
            case BatteryChargeMode.Recommended:
                enabled = 1;
                s = NearestAllowed(info.AllowedStarts, 70);
                e = NearestAllowed(info.AllowedStops, 80);
                break;
            default:
                enabled = 1;
                s = (byte)Math.Clamp(start, 1, 99);
                e = (byte)Math.Clamp(stop, s + 1, 100);
                break;
        }
        if (s < 1 || e > 100 || s >= e)
        {
            AppEnvironment.Log($"Charge mode rejected: start={s} stop={e}");
            return false;
        }
        if (enabled == 1)
        {
            if (info.AllowedStarts.Count > 0 && !info.AllowedStarts.Contains(s))
            {
                AppEnvironment.Log($"Charge mode rejected: start {s} is not a firmware candidate");
                return false;
            }
            if (info.AllowedStops.Count > 0 && !info.AllowedStops.Contains(e))
            {
                AppEnvironment.Log($"Charge mode rejected: stop {e} is not a firmware candidate");
                return false;
            }
        }
        var payload = new byte[4];
        payload[1] = enabled; // payload[0] is replaced by package sub-command 31
        payload[2] = s;
        payload[3] = e;
        if (!DchuProtocol.TryPackage(31, payload, out _)) return false;
        // Verify the firmware accepted the policy (empty/unchanged packet is failure).
        var verify = GetChargeModeInfo();
        if (verify is null) return false;
        bool accepted = verify.Enabled == (enabled == 1) && verify.StartPercent == s && verify.StopPercent == e;
        if (!accepted)
        {
            // Best-effort restore of the previously read policy when the firmware reported a mismatch.
            if (info.StartPercent is >= 1 and <= 100 && info.StopPercent is >= 1 and <= 100 &&
                info.StartPercent < info.StopPercent)
            {
                var restore = new byte[4];
                restore[1] = info.Enabled ? (byte)1 : (byte)0;
                restore[2] = (byte)info.StartPercent;
                restore[3] = (byte)info.StopPercent;
                DchuProtocol.TryPackage(31, restore, out _);
            }
            AppEnvironment.Log($"Charge mode verification failed: expected enabled={enabled} {s}-{e}, got enabled={(verify.Enabled ? 1 : 0)} {verify.StartPercent}-{verify.StopPercent}");
        }
        return accepted;
    }

    private static byte NearestAllowed(IReadOnlyList<int>? allowed, int target)
    {
        if (allowed is null || allowed.Count == 0) return (byte)target;
        return (byte)allowed.OrderBy(v => Math.Abs(v - target)).First();
    }
}
