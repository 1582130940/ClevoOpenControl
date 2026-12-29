// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

internal static class CapabilityRules
{
    internal static int PhysicalSlots(bool valid, int count, int mask)
    {
        if (!valid || mask is < 0 or > 15) return 0;
        if (mask != 0) return mask;
        return count is >= 1 and <= 4 ? (1 << count) - 1 : 0;
    }

    internal static KeyboardBackend Keyboard(int type, bool dchu, bool packages, bool perKeyHid, bool legacyWmi = false)
    {
        if (legacyWmi && !dchu)
            return type switch
            {
                1 => KeyboardBackend.WhiteOnly,
                6 or 22 or 38 => KeyboardBackend.LegacySingleZone,
                2 => KeyboardBackend.LegacyMultiZone,
                _ => KeyboardBackend.None,
            };
        return !dchu ? KeyboardBackend.None : type switch
        {
            1 => KeyboardBackend.WhiteOnly,
            6 or 22 or 38 => KeyboardBackend.LegacySingleZone,
            2 => KeyboardBackend.LegacyMultiZone,
            7 or 23 when packages => KeyboardBackend.MultiZone,
            3 or 19 or 35 or 51 or 243 when perKeyHid => KeyboardBackend.PerKey,
            _ => KeyboardBackend.None,
        };
    }

    /// <summary>A dust-cleaning routine needs DCHU, a confirmed fan channel and WMI 96 bit 7.</summary>
    internal static bool AntiDustFan(bool dchu, int fanMask, uint flags) =>
        dchu && fanMask != 0 && (flags & CapabilityMasks.Wmi96AntiDust) != 0;

    /// <summary>PCIe ASPM control needs DCHU plus WMI 96 bit 9 or page 7 byte 16 bit 3.</summary>
    internal static bool PcieAspm(bool dchu, uint flags, bool pageFlag) =>
        dchu && ((flags & CapabilityMasks.Wmi96PcieAspm) != 0 || pageFlag);

    /// <summary>Airplane hotkey/OSD disabling on missing wireless hardware needs DCHU and WMI 122 bit 6.</summary>
    internal static bool AirplaneHotkeyCheck(bool dchu, uint flags) =>
        dchu && (flags & CapabilityMasks.Wmi122AirplaneHotkey) != 0;

    internal static int BrightnessSteps(KeyboardBackend backend, uint flags) =>
        backend == KeyboardBackend.WhiteOnly ? ((flags & CapabilityMasks.Wmi122BrightnessFiveSteps) != 0 ? 5 : 2) : 4;

    // A cleared settings page is not a declaration of timer support unless WMI 122 bit 28
    // (SupportKBLEDsleep_WMI) explicitly declares it. Otherwise require a populated, valid
    // H:M:S slot on a supported RGB controller, never a lone enable byte.
    internal static bool HasTimer(KeyboardBackend backend, byte[]? fields, uint keyboardFlags = 0)
    {
        if (backend is KeyboardBackend.None or KeyboardBackend.WhiteOnly) return false;
        if ((keyboardFlags & CapabilityMasks.Wmi122KeyboardSleepTimer) != 0) return true;
        if (fields is not { Length: 4 } || fields[0] > 1 || fields[2] >= 60 || fields[3] >= 60) return false;
        return SettingRanges.KeyboardSleepSeconds.Contains(fields[1] * 3600 + fields[2] * 60 + fields[3]);
    }

    internal static (int Mask, bool Known) PowerModes(bool dchu, int bits, bool cached, uint? liveCpu, uint? cachedCpu)
    {
        if (!dchu) return (0, false);
        if (!cached && bits != 0) return (bits, true);
        if (liveCpu.HasValue) return ((liveCpu.Value & 1) != 0 ? 15 : 0, true);
        // The CC3 cache can select a compatibility path, never erase a saved choice.
        if (bits != 0) return (bits, false);
        return (cachedCpu.HasValue && (cachedCpu.Value & 1) == 0 ? 0 : 15, false);
    }

    internal static bool HadFirmwareTable(AppSettings settings) => settings.LastLegacyFanTable ||
        settings.LastHardwareCapabilitySignature.Split(';').Any(item => item is "fanPoints=10" or "fanPoints=4");

    internal static bool AcceptClassic(AppSettings previous, bool incomplete, string model, string board)
    {
        static bool Changed(string? old, string? current) => !string.IsNullOrWhiteSpace(old) &&
            !string.IsNullOrWhiteSpace(current) && !string.Equals(old.Trim(), current.Trim(), StringComparison.OrdinalIgnoreCase);
        return !incomplete || previous.LastLegacyFanTable || !HadFirmwareTable(previous) ||
            Changed(previous.LastHardwareModel, model) || Changed(previous.LastHardwareBoard, board);
    }

    internal static (int Mask, bool Incomplete) ReadTables(int slots, Func<int, byte[]?> read)
    {
        int mask = 0;
        bool incomplete = false;
        for (int first = 0; first < 4; first += 2)
        {
            int pair = slots & (3 << first);
            if (pair == 0) continue;
            bool valid = false;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (read(40 + first) is not { Length: >= 240 } packet) continue;
                int observed = 0;
                bool corrupt = false;
                for (int i = 0; i < 2; i++)
                {
                    int bit = 1 << (first + i);
                    if ((pair & bit) == 0) continue;
                    int offset = i * 128;
                    if (FanTableNative.IsValidTable(packet, offset)) observed |= bit;
                    else if (packet.AsSpan(offset, FanTableNative.TableSize).ContainsAnyExcept((byte)0)) corrupt = true;
                }
                if (corrupt || (observed != pair && attempt == 0)) continue;
                mask |= observed;
                valid = true;
                break;
            }
            if (!valid) incomplete = true;
        }
        return (mask, incomplete || (mask != 0 && mask != slots));
    }
}
