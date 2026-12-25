// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class AirplaneHotkeyTests
{
    internal static async Task Run()
    {
        Check(AppEnvironment.IsSafeMode, "Offline tests must use safe mode");
        var settings = new SettingsService();
        using var hardware = new HardwareService(settings);
        await hardware.InitializeAsync();
        var caps = hardware.Capabilities;
        Check(caps is { HasAirplaneControl: true, HasWirelessAdapter: true, HasAirplaneHotkeyCheck: true, AirplaneHotkeyDisabled: false, ShowAirplaneControl: true },
            "Safe mode must preview the WMI 122 bit 6 airplane hotkey check and an existing WLAN interface");
        Check(hardware.ApplyAirplaneHotkeySetting(), "Safe-mode airplane hotkey preview must not fail");
        Check(hardware.SetAirplaneMode(true) && hardware.ReadAirplaneMode(),
            "Airplane mode must remain writable while a wireless adapter is present");

        caps.HasWirelessAdapter = false;
        Check(caps is { AirplaneHotkeyDisabled: true, ShowAirplaneControl: true },
            "Missing WLAN must disable the airplane hotkey and show the disabled toggle");
        Check(!hardware.SetAirplaneMode(false) && hardware.ReadAirplaneMode() &&
              !hardware.ToggleAirplaneMode(out var enabled) && enabled && hardware.ReadAirplaneMode(),
            "Disabled airplane hotkey must not change radio state in either direction");
        Check(hardware.ApplyAirplaneHotkeySetting(), "Disabled state must still report a successful safe-mode preview");

        // Older platforms without WMI 122 bit 6: no firmware command is available, but the
        // app-side hotkey and disabled UI toggle still apply when no WLAN exists.
        caps.HasAirplaneHotkeyCheck = false;
        Check(caps is { AirplaneHotkeyDisabled: true, ShowAirplaneControl: true } &&
              !hardware.SetAirplaneMode(false) &&
              !hardware.ApplyAirplaneHotkeySetting(),
            "Legacy platforms must still block airplane action when no wireless adapter is present");
        caps.HasWirelessAdapter = true;
        Check(!caps.AirplaneHotkeyDisabled, "A wireless adapter restores existing airplane behavior");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
