// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading;
using System.Threading.Tasks;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Services;

/// <summary>OSD glyph categories emitted by Fn hotkey actions.</summary>
public enum FnNotificationGlyph
{
    None = 0,
    Power,
    Fan,
    Lighting,
    Lock,
    CapsLock,
    NumLock,
    ScrollLock,
    Touchpad,
    Camera,
    Brightness,
    Info,
}

/// <summary>
/// Fn hotkey action policy used by the UI. The caller supplies notification and window
/// callbacks so the hardware sequence, debounce rules and localization stay in one place.
/// </summary>
public sealed class FnHotkeyActionService
{
    private readonly HardwareService _hardware;
    private readonly FanModeService _fan;
    private readonly SettingsService _settings;
    private readonly Action<string, string, FnNotificationGlyph, bool> _notify;
    private readonly Action _refreshSystemState;
    private readonly Action<PowerMode> _powerModeChanged;
    private readonly Action _openWindow;
    private readonly Func<bool> _isSuspended;
    private DateTime _lastModeCycleUtc = DateTime.MinValue;
    private DateTime _lastTouchpadUtc = DateTime.MinValue;
    private DateTime _lastFanHotkeyUtc = DateTime.MinValue;
    private bool? _lastAirplaneState;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public FnHotkeyActionService(HardwareService hardware, FanModeService fan, SettingsService settings,
        Action<string, string, FnNotificationGlyph, bool> notify,
        Action refreshSystemState,
        Action<PowerMode> powerModeChanged,
        Action openWindow,
        Func<bool> isSuspended)
    {
        _hardware = hardware;
        _fan = fan;
        _settings = settings;
        _notify = notify;
        _refreshSystemState = refreshSystemState;
        _powerModeChanged = powerModeChanged;
        _openWindow = openWindow;
        _isSuspended = isSuspended;
    }

    private void Show(string title, string subtitle, FnNotificationGlyph glyph, bool disabled = false) =>
        _notify(title, subtitle, glyph, disabled);

    public async Task HandleAsync(FnHotkeyEventArgs e)
    {
        await _gate.WaitAsync();
        try { await HandleCoreAsync(e); }
        finally { _gate.Release(); }
    }

    private async Task HandleCoreAsync(FnHotkeyEventArgs e)
    {
        if (_isSuspended()) return;
        var loc = LocalizationService.Instance;
        try
        {
            switch (e.Code)
            {
                case 89: // F3: cycle performance mode
                    {
                        if ((DateTime.UtcNow - _lastModeCycleUtc).TotalSeconds < 3.0) return;
                        _lastModeCycleUtc = DateTime.UtcNow;
                        PowerMode mode = default;
                        bool ok = await Task.Run(() =>
                        {
                            if (!_hardware.Capabilities.CanSwitchPowerMode || !_fan.TryDeactivate()) return false;
                            if (!_hardware.CyclePowerMode(out mode)) return false;
                            return _hardware.TryGetPowerMode(out var actual) && actual == mode;
                        });
                        if (!ok)
                        {
                            AppEnvironment.Log("Fn F3: power mode change was not confirmed");
                            return;
                        }
                        _fan.ClearPendingCustom();
                        bool saved = _settings.Update(s => s.LastPowerMode = mode);
                        Show(loc["Controls.PowerMode"], loc[saved ? $"Mode.{mode}" : "Common.PreferenceNotSaved"],
                            FnNotificationGlyph.Power);
                        _powerModeChanged(mode);
                        break;
                    }
                case 133:
                case 134: // F11: airplane mode (0x85/0x86 rfkill events)
                    {
                        if (_hardware.Capabilities.AirplaneHotkeyDisabled) break;
                        // Firmware may also deliver the airplane key to Windows, which toggles the radio
                        // state and shows the native system OSD. Wait briefly and only toggle ourselves
                        // when the state did not change; feedback stays on the Windows system OSD.
                        bool before = _lastAirplaneState ?? _hardware.ReadAirplaneMode();
                        await Task.Delay(TelemetryCadence.HotkeyAirplaneSettleMs);
                        bool enabled;
                        bool current = _hardware.ReadAirplaneMode();
                        if (current != before)
                        {
                            enabled = current;
                        }
                        else
                        {
                            bool toggled = false;
                            bool ok = await Task.Run(() => _hardware.ToggleAirplaneMode(out toggled));
                            if (!ok) break;
                            enabled = toggled;
                        }
                        _lastAirplaneState = enabled;
                        _refreshSystemState();
                        break;
                    }
                case 93: // F9: touchpad toggle (0x5D on newer ECs)
                    {
                        if ((DateTime.UtcNow - _lastTouchpadUtc).TotalMilliseconds < 350) return;
                        _lastTouchpadUtc = DateTime.UtcNow;
                        bool enabled = false;
                        bool ok = await Task.Run(() => _hardware.ToggleTouchpad(out enabled));
                        if (!ok) AppEnvironment.Log($"Fn F9: touchpad toggle failed (enabled={enabled})");
                        if (ok)
                        {
                            Show(loc["Osd.Touchpad"], loc[enabled ? "Osd.TouchpadOn" : "Osd.TouchpadOff"],
                                FnNotificationGlyph.Touchpad, !enabled);
                            _refreshSystemState();
                        }
                        break;
                    }
                case 252:
                case 253: // F9: explicit touchpad off/on (0xFC/0xFD on older ECs)
                    {
                        if ((DateTime.UtcNow - _lastTouchpadUtc).TotalMilliseconds < 350) return;
                        _lastTouchpadUtc = DateTime.UtcNow;
                        bool enabled = e.Code == 253;
                        bool ok = await Task.Run(() => _hardware.SetTouchpad(enabled));
                        if (!ok) AppEnvironment.Log($"Fn F9: touchpad set failed (enabled={enabled})");
                        if (ok)
                        {
                            Show(loc["Osd.Touchpad"], loc[enabled ? "Osd.TouchpadOn" : "Osd.TouchpadOff"],
                                FnNotificationGlyph.Touchpad, !enabled);
                            _refreshSystemState();
                        }
                        break;
                    }
                case 246:
                case 247: // camera off/on
                    {
                        if (!_hardware.Capabilities.HasCameraControl)
                        {
                            AppEnvironment.LogOnce($"fn-unhandled-{e.Raw}", $"Fn hotkey: unhandled Arg001^{e.Raw} (logged once)");
                            break;
                        }
                        bool enabled = e.Code == 247;
                        bool ok = await Task.Run(() => _hardware.SetCamera(enabled));
                        if (!ok)
                        {
                            AppEnvironment.Log($"Fn camera {e.Code}: set failed");
                            break;
                        }
                        Show(loc["Osd.Camera"], loc[enabled ? "Osd.CameraOn" : "Osd.CameraOff"],
                            FnNotificationGlyph.Camera, !enabled);
                        _refreshSystemState();
                        break;
                    }
                case 143:
                case 112:
                case 106: // fan maximum / automatic / legacy MaxQ
                    {
                        if (!_hardware.Capabilities.HasFanControl)
                        {
                            AppEnvironment.LogOnce($"fn-unhandled-{e.Raw}", $"Fn hotkey: unhandled Arg001^{e.Raw} (logged once)");
                            break;
                        }
                        FanMode target = e.Code == 143 ? FanMode.Max : e.Code == 106 ? FanMode.MaxQ : FanMode.Auto;
                        if (target == FanMode.MaxQ && !_hardware.Capabilities.HasFanTurbo)
                        {
                            AppEnvironment.LogOnce($"fn-unhandled-{e.Raw}", $"Fn hotkey: unhandled Arg001^{e.Raw} (logged once)");
                            break;
                        }
                        if (_isSuspended()) return;
                        if ((DateTime.UtcNow - _lastFanHotkeyUtc).TotalMilliseconds < 1500) return;
                        _lastFanHotkeyUtc = DateTime.UtcNow;
                        FanModeResult result = FanModeResult.Rejected;
                        bool ok = await Task.Run(() =>
                        {
                            if (!_hardware.TryGetPowerMode(out var power)) return false;
                            result = _fan.ChangeFanMode(power, target);
                            return result is FanModeResult.Applied or FanModeResult.HandedBack or
                                FanModeResult.SoftwareControl or FanModeResult.Unconfirmed;
                        });
                        if (!ok)
                        {
                            AppEnvironment.Log($"Fn fan key {e.Code}: {result}");
                            break;
                        }
                        if (result is FanModeResult.Applied or FanModeResult.HandedBack or FanModeResult.SoftwareControl)
                            Show(loc["Controls.FanMode"], loc[$"FanMode.{target}"], FnNotificationGlyph.Fan);
                        _refreshSystemState();
                        break;
                    }
                case 38: // F6: system mute; send the media key so Windows shows its own OSD
                    _hardware.SendMediaKey(0xAD);
                    break;
                case 37: // Fn lock toggle
                    {
                        var (winLock, swap, fnLock) = _hardware.ReadKeyboardSettings();
                        bool target = !fnLock;
                        bool ok = await Task.Run(() => _hardware.WriteKeyboardSettings(winLock, swap, target));
                        if (ok)
                        {
                            Show(loc["Osd.FnLock"], loc[target ? "Osd.Locked" : "Osd.Unlocked"],
                                FnNotificationGlyph.Lock, !target);
                            _refreshSystemState();
                        }
                        break;
                    }
                case 32:
                case 129: // keyboard backlight down
                case 33:
                case 130: // keyboard backlight up
                    {
                        int delta = e.Code is 32 or 129 ? -1 : 1;
                        int level = 0;
                        bool notSaved = false;
                        bool ok = await Task.Run(() => _hardware.TryAdjustKeyboardBrightness(delta, out level, out notSaved));
                        if (notSaved) Show(loc["Osd.KeyboardLight"], loc["Common.PreferenceNotSaved"], FnNotificationGlyph.Lighting);
                        if (ok) Show(loc["Osd.KeyboardLight"], $"{level}", FnNotificationGlyph.Lighting);
                        break;
                    }
                case 63:
                case 159: // keyboard backlight toggle
                    {
                        int level = 0;
                        bool notSaved = false;
                        bool ok = await Task.Run(() => _hardware.TryToggleKeyboardBrightness(out level, out notSaved));
                        if (notSaved) Show(loc["Osd.KeyboardLight"], loc["Common.PreferenceNotSaved"], FnNotificationGlyph.Lighting);
                        if (ok) Show(loc["Osd.KeyboardLight"], $"{level}", FnNotificationGlyph.Lighting);
                        break;
                    }
                case 138: // keyboard backlight brightness cycle (firmware already updated the level)
                    {
                        int level = 0;
                        bool notSaved = false;
                        bool ok = await Task.Run(() => _hardware.SyncKeyboardBrightness(out level, out notSaved));
                        if (notSaved) Show(loc["Osd.KeyboardLight"], loc["Common.PreferenceNotSaved"], FnNotificationGlyph.Lighting);
                        if (ok) Show(loc["Osd.KeyboardLight"], $"{level}", FnNotificationGlyph.Lighting);
                        break;
                    }
                case 78: // F1: brightness down
                case 79: // F2: brightness up
                    // Windows already applies the brightness and shows its own OSD; just mirror the value.
                    _refreshSystemState();
                    break;
                case 131: // light key opens the control panel
                case 149: // open main window
                    _openWindow();
                    break;
                case 148: // legacy display switch key
                    try
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppEnvironment.SystemTool("DisplaySwitch.exe"))
                        {
                            UseShellExecute = false,
                        });
                    }
                    catch (Exception ex) { AppEnvironment.Log("Fn display switch failed", ex); }
                    break;
                case 199: // Num Lock off
                    Show(loc["Osd.NumLock"], loc["Osd.Off"], FnNotificationGlyph.NumLock);
                    break;
                case 200: // Num Lock on
                    Show(loc["Osd.NumLock"], loc["Osd.On"], FnNotificationGlyph.NumLock);
                    break;
                case 201: // Caps Lock off
                    Show(loc["Osd.CapsLock"], loc["Osd.Off"], FnNotificationGlyph.CapsLock);
                    break;
                case 202: // Caps Lock on
                    Show(loc["Osd.CapsLock"], loc["Osd.On"], FnNotificationGlyph.CapsLock);
                    break;
                case 203: // Scroll Lock off
                    Show(loc["Osd.ScrollLock"], loc["Osd.Off"], FnNotificationGlyph.ScrollLock);
                    break;
                case 204: // Scroll Lock on
                    Show(loc["Osd.ScrollLock"], loc["Osd.On"], FnNotificationGlyph.ScrollLock);
                    break;
                case 215:
                case 250:
                case 251: // driver noise without an action
                    break;
                default:
                    AppEnvironment.LogOnce($"fn-unhandled-{e.Raw}", $"Fn hotkey: unhandled Arg001^{e.Raw} (logged once)");
                    break;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"Fn hotkey {e.Code} failed", ex);
        }
    }
}
