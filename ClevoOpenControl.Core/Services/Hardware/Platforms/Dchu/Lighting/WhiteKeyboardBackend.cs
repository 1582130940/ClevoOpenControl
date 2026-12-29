// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Brightness-only keyboard backend (EC keyboard type 1). DCHU uses integer 0x3D and
/// command 0x27; legacy CLEVO_GET uses GetWhiteLedKB/SetWhiteLedKB. The maximum level
/// comes from the probed keyboard profile (2 or 5 steps).
/// </summary>
internal sealed class WhiteKeyboardBackend(bool legacyWmi, int maxBrightness)
{
    internal int MaxBrightness => maxBrightness;

    /// <summary>Firmware without a readable level returns false so callers keep saved brightness.</summary>
    internal bool TryRead(out int level)
    {
        level = 0;
        if (legacyWmi)
        {
            if (ClevoWmiService.TryReadLegacyWhiteBrightness(out var legacy) && legacy >= 0 && legacy <= maxBrightness)
            {
                level = legacy;
                return true;
            }
            return false;
        }
        if (DchuProtocol.TryGetInteger(DchuConstants.Commands.WhiteKeyboardBrightness, out var raw) &&
            raw >= 0 && raw <= maxBrightness)
        {
            level = raw;
            return true;
        }
        return false;
    }

    internal bool Send(int level)
    {
        int clamped = Math.Clamp(level, SettingRanges.KeyboardBrightness.Min, maxBrightness);
        bool ok = legacyWmi
            ? ClevoWmiService.TrySetLegacyWhiteBrightness(clamped)
            : DchuProtocol.SetWhiteKeyboardBrightness(clamped);
        if (!ok) AppEnvironment.Log($"White keyboard brightness write failed (level={clamped})");
        return ok;
    }

    internal bool Apply(LightingWrite write, int level)
    {
        level = Math.Clamp(level, SettingRanges.KeyboardBrightness.Min, maxBrightness);
        int? ReadLevel() => write.Io.ReadWhite() is int value && value >= 0 && value <= maxBrightness ? value : null;
        int? previous = ReadLevel();
        bool Restore()
        {
            int old = previous!.Value;
            bool sent = write.Io.SetWhite(old);
            bool confirmed = ReadLevel() == old;
            return sent && confirmed;
        }
        if (!write.Send("white brightness", () => write.Io.SetWhite(level), previous.HasValue ? Restore : null)) return false;
        // Some white controllers support the setter only. A missing getter is not a
        // brightness of zero, and the user's saved preference is not a device sample.
        int? actual = ReadLevel();
        return actual == level || (previous is null && actual is null);
    }
}
