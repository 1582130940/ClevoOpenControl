// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Pure protocol rules for the pre-DCHU Clevo CLEVO_GET WMI interface used by Control Center 2.0
/// era AMI/Insyde platforms. WMI transport stays in ClevoWmiService.
/// </summary>
internal static class LegacyWmiRules
{
    // Legacy CLEVO_GET fan modes differ from DCHU: Silent is 3 instead of 2.
    internal static int ToLegacyMode(FanMode mode) => mode switch
    {
        FanMode.Auto => 0,
        FanMode.Max => 1,
        FanMode.Silent => 3,
        FanMode.MaxQ => 5,
        FanMode.Custom => 6,
        _ => -1,
    };

    internal static FanMode? FromLegacyMode(int value) => value switch
    {
        0 => FanMode.Auto,
        1 => FanMode.Max,
        3 => FanMode.Silent,
        5 => FanMode.MaxQ,
        6 => FanMode.Custom,
        _ => null,
    };

    internal static int ToLegacyPowerMode(PowerMode mode) => mode switch
    {
        PowerMode.Quiet => 0,
        PowerMode.PowerSaving => 1,
        PowerMode.Performance => 2,
        PowerMode.Entertainment => 3,
        _ => -1,
    };

    /// <summary>Builds the 32-bit Data argument for CLEVO_GET SystemControlFunction.</summary>
    internal static uint SystemControlPacket(byte subCommand, uint value) =>
        ((uint)subCommand << 24) | (value & 0xFFFFFF);

    /// <summary>
    /// Package 13 byte 15 packs the keyboard type and language. Types 6/22/38 use the low
    /// nibble 6 with the full byte carrying the decimal type; other types use the low nibble.
    /// </summary>
    internal static int DecodeKeyboardType(byte raw)
    {
        int low = raw & 0x0F;
        return low == 6 ? raw : low;
    }

    // BIOS feature 82 (0x52) fallback when package 13 has no keyboard type: bit 22 is a
    // three-zone RGB keyboard, bit 30 is a white-only keyboard. The three-zone bit wins.
    internal static int KeyboardTypeFromBiosFeatures(uint flags) =>
        (flags & 0x00400000u) != 0 ? 2 : (flags & 0x40000000u) != 0 ? 1 : 0;

    // BIOS feature 122 (0x7A) bit 14 marks white-only keyboards with five brightness steps;
    // other white-only keyboards have off, half and full.
    internal static int WhiteBrightnessStepCount(uint flags122) =>
        (flags122 & 0x00004000u) != 0 ? 5 : 2;

    internal static bool SupportsFanSpeed(uint flags) => (flags & 0x00000001u) != 0;
    internal static bool SupportsCustomFan(uint flags) => (flags & 0x00000010u) != 0;
    internal static bool FanLess(uint flags) => (flags & 0x00008000u) != 0;
    internal static bool FanAbsent(uint flags) => (flags & 0x00010000u) != 0;

    /// <summary>Package 13 byte 14 equals 5 when the EC declares a MAXQ fan mode.</summary>
    internal static bool SupportsMaxQ(byte[]? package13) =>
        package13 is { Length: > 14 } && package13[14] == 5;

    internal static int FanCount(byte[]? package13, int? reported)
    {
        int count = package13 is { Length: > 12 } ? package13[12] : 0;
        if (count is >= 1 and <= 4) return count;
        return reported is >= 1 and <= 4 ? reported.Value : 0;
    }

    internal static int FanMask(int count) => count is >= 1 and <= 4 ? (1 << count) - 1 : 0;
}
