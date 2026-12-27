// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class CapabilityTests
{
    internal static void Run()
    {
        if (CapabilityRules.PhysicalSlots(false, 2, 3) != 0 || CapabilityRules.PhysicalSlots(true, 0, 0) != 0 ||
            CapabilityRules.PhysicalSlots(true, 4, 0) != 15 || CapabilityRules.PhysicalSlots(true, 2, 9) != 9 ||
            CapabilityRules.PhysicalSlots(true, 2, 255) != 0)
            throw new Exception("Only confirmed slots may be used for manual control");

        if (!CapabilityRules.AntiDustFan(true, 3, 0x80) || CapabilityRules.AntiDustFan(false, 3, 0x80) ||
            CapabilityRules.AntiDustFan(true, 0, 0x80) || CapabilityRules.AntiDustFan(true, 3, 0x40))
            throw new Exception("Anti-dust must require DCHU, a fan channel and WMI 96 bit 7");

        if (!CapabilityRules.AirplaneHotkeyCheck(true, 0x40) ||
            CapabilityRules.AirplaneHotkeyCheck(true, 0x3F) ||
            CapabilityRules.AirplaneHotkeyCheck(false, 0x40))
            throw new Exception("Airplane hotkey check must require DCHU and WMI 122 bit 6");

        if (CapabilityRules.PowerModes(true, 3, false, 1, null) != (3, true) ||
            CapabilityRules.PowerModes(true, 3, true, 0, 1) != (0, true) ||
            CapabilityRules.PowerModes(true, 3, true, null, 1) != (3, false) ||
            CapabilityRules.PowerModes(false, 3, true, 1, 1) != (0, false))
            throw new Exception("Stale mode bits overrode a live declaration or authorized migration");

        static byte[] Table(int offset)
        {
            var packet = new byte[256];
            packet[offset] = 128;
            packet[offset + 10] = 0x1F;
            packet[offset + 11] = 0x40;
            for (int i = 0; i < 10; i++) packet[offset + 32 + i] = (byte)(30 + 6 * i);
            return packet;
        }
        int attempts = 0;
        if (CapabilityRules.ReadTables(9, cmd => Table(cmd == 40 ? 0 : 128)) != (9, false) ||
            CapabilityRules.ReadTables(9, cmd => cmd == 42 ? Table(128) : null) != (8, true) ||
            CapabilityRules.ReadTables(9, _ => new byte[256]) != (0, false) ||
            CapabilityRules.ReadTables(1, _ => ++attempts == 1 ? null : Table(0)) != (1, false) ||
            CapabilityRules.ReadTables(1, _ => null) != (0, true) ||
            CapabilityRules.ReadTables(1, cmd => cmd == 40 ? Table(128) : throw new Exception()) != (0, false))
            throw new Exception("A failed read must not become an absent firmware table");
        if (CapabilityRules.HasTimer(KeyboardBackend.PerKey, [0, 0, 0, 0]) ||
            CapabilityRules.HasTimer(KeyboardBackend.WhiteOnly, [1, 0, 0, 30]) ||
            CapabilityRules.HasTimer(KeyboardBackend.MultiZone, [1, 0, 60, 0]) ||
            !CapabilityRules.HasTimer(KeyboardBackend.LegacySingleZone, [0, 0, 0, 30]))
            throw new Exception("Timer support must not come from an empty page or invalid duration");
        if (new HardwareCapabilities().HasCoolingControls ||
            !new HardwareCapabilities { HasFanControl = true }.HasCoolingControls ||
            !new HardwareCapabilities { HasNoiselessMode = true }.HasCoolingControls ||
            !new HardwareCapabilities { HasTurboFanSwitch = true }.HasCoolingControls ||
            !new HardwareCapabilities { HasFanOffsetControl = true }.HasCoolingControls ||
            !new HardwareCapabilities { HasAntiDustFan = true }.HasCoolingControls)
            throw new Exception("Cooling navigation must follow every capability that the Cooling page can render");
        var caps = new HardwareCapabilities { HasFanControl = true, FanChannelMask = 9 };
        if (new FanLayout(caps) is not { ManualMask: 9, FirmwareMask: 0, IsSoftwareOnly: true })
            throw new Exception("Manual cooling was lost when tables were missing");
        caps.HasLegacyFanTable = true;
        caps.FanCurvePointCount = FanCurve.LegacyPointCount;
        caps.FanCurveChannelMask = 1;
        if (new FanLayout(caps) is not { IsLegacy: true, CurveMask: 1, CanSchedule: false })
            throw new Exception("A classic CPU curve cannot drive an additional SYS slot");
        var previous = new AppSettings
        {
            LastHardwareModel = "Modern",
            LastHardwareBoard = "A",
            LastHardwareCapabilitySignature = "v2;fanPoints=10",
        };
        if (CapabilityRules.AcceptClassic(previous, true, " modern ", "A") ||
            CapabilityRules.AcceptClassic(previous, true, "", "") ||
            !CapabilityRules.AcceptClassic(previous, true, "Classic", "B"))
            throw new Exception("A complete classic reply requires new hardware evidence after a modern read failure");
        if (CapabilityRules.Keyboard(0, true, true, true) != KeyboardBackend.None ||
            CapabilityRules.Keyboard(3, true, true, false) != KeyboardBackend.None ||
            CapabilityRules.Keyboard(243, true, false, true) != KeyboardBackend.PerKey ||
            CapabilityRules.Keyboard(7, true, false, true) != KeyboardBackend.None ||
            CapabilityRules.Keyboard(23, true, true, false) != KeyboardBackend.MultiZone ||
            CapabilityRules.Keyboard(1, false, true, true) != KeyboardBackend.None ||
            CapabilityRules.Keyboard(1, true, true, true) != KeyboardBackend.WhiteOnly ||
            CapabilityRules.Keyboard(2, true, true, false) != KeyboardBackend.LegacyMultiZone ||
            CapabilityRules.Keyboard(6, true, true, true) != KeyboardBackend.LegacySingleZone ||
            CapabilityRules.BrightnessSteps(KeyboardBackend.WhiteOnly, 0) != 2 ||
            CapabilityRules.BrightnessSteps(KeyboardBackend.WhiteOnly, 0x4000) != 5)
            throw new Exception("Keyboard backend or brightness does not match its transport");
    }
}
