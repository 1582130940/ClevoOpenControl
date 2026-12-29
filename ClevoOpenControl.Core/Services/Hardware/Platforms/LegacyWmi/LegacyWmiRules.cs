// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Linq;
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

    // Clevo FlexiCharger values exposed by control centers: starts 40/50/60/70/80/95,
    // stops 60/70/80/90/100, start < stop.
    private static readonly int[] ChargeStarts = [40, 50, 60, 70, 80, 95];
    private static readonly int[] ChargeStops = [60, 70, 80, 90, 100];

    /// <summary>TalkECTime sub-command 0x06 writes start and stop thresholds.</summary>
    internal static uint ChargeThresholdPacket(int start, int stop) =>
        ((uint)0x06 << 24) | ((uint)start & 0xFF) | (((uint)stop & 0xFF) << 8);

    /// <summary>TalkECTime sub-command 0x05 enables or disables the charge limiter.</summary>
    internal static uint ChargeEnablePacket(bool enabled) =>
        ((uint)0x05 << 24) | (enabled ? 1u : 0u);

    internal const uint ChargeReplyOk = 118;

    /// <summary>Decodes GetChargingStatus: bit 0 enabled, bits 8..15 start, bits 16..23 stop.</summary>
    internal static ChargeModeInfo? DecodeChargingStatus(uint? raw)
    {
        if (raw is not uint value || (value & 0xFF000000u) != 0 || (value & 0xFFu) > 1) return null;
        bool enabled = (value & 1) != 0;
        int start = (int)((value >> 8) & 0xFF);
        int stop = (int)((value >> 16) & 0xFF);
        if (start < 1 || start >= stop || stop > 100) return null;
        return new ChargeModeInfo
        {
            IsLegacy = true,
            Enabled = enabled,
            StartPercent = start,
            StopPercent = stop,
            AllowedStarts = ChargeStarts.Append(start).Distinct().Order().ToArray(),
            AllowedStops = ChargeStops.Append(stop).Distinct().Order().ToArray(),
        };
    }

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

    /// <summary>Packs up to three fan duties (percent -> 0..255) for CLEVO_GET.SetFanDuty.</summary>
    internal static uint PackFanDuty(int fan1Percent, int fan2Percent, int fan3Percent = 0)
    {
        static byte ToRaw(int percent) => percent <= 0 ? (byte)0 : (byte)Math.Clamp((int)Math.Round(Math.Clamp(percent, 20, 100) * 255.0 / 100.0), 0, 255);
        return ToRaw(fan1Percent) | ((uint)ToRaw(fan2Percent) << 8) | ((uint)ToRaw(fan3Percent) << 16);
    }

    /// <summary>Converts a CLEVO_GET RPM value into the 16-bit tach period layout used by package 12.</summary>
    internal static int DecodeTachCounter(ushort raw) =>
        raw > 0 ? (int)Math.Round(2156250.0 / raw) : 0;

    internal static int ToLegacyCpuPerformance(PowerMode mode) => ToLegacyPowerMode(mode);

    internal static PowerMode? FromLegacyCpuPerformance(uint raw) => raw switch
    {
        0 => PowerMode.Quiet,
        1 => PowerMode.PowerSaving,
        2 => PowerMode.Performance,
        3 => PowerMode.Entertainment,
        _ => null,
    };

    internal static bool DecodeLegacyToggle(uint raw) => (raw & 1u) != 0;
}
