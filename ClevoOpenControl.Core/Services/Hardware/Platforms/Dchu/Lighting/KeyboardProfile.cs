// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Keyboard protocol profile derived from the EC keyboard type byte and the transport's
/// declared capabilities. It chooses one lighting backend without assuming that a model
/// or firmware generation always ships the same keyboard controller.
/// </summary>
internal sealed record KeyboardProfile(
    int RawType,
    KeyboardBackend Backend,
    int LegacyZoneCount,
    int MultiZoneCount,
    int BrightnessMax,
    bool PerKeyCustomColors,
    bool HasLegacyEffects)
{
    internal bool IsLegacyRgb => Backend is KeyboardBackend.LegacySingleZone or KeyboardBackend.LegacyMultiZone;
    internal bool IsWhiteOnly => Backend == KeyboardBackend.WhiteOnly;
    internal bool IsPerKey => Backend == KeyboardBackend.PerKey;

    internal static KeyboardProfile Resolve(int rawType, bool hasDchu, bool hasPackageChannel,
        Func<bool> perKeyHidPresent, bool legacyWmi, bool legacyHas122, uint legacyFlags122,
        DchuCapabilitySnapshot capabilities, uint wmi122)
    {
        bool perKeyCustom = !legacyWmi && rawType is 3 or 19 or 35 or 51 or 243 && perKeyHidPresent();
        var backend = CapabilityRules.Keyboard(rawType, hasDchu, hasPackageChannel, perKeyCustom, legacyWmi);
        bool legacyRgb = backend is KeyboardBackend.LegacySingleZone or KeyboardBackend.LegacyMultiZone;
        int legacyZones = legacyRgb ? (rawType == 2 ? 3 : 1) : 0;
        int multiZoneCount = 0;
        if (backend == KeyboardBackend.MultiZone)
        {
            int bits = capabilities.MultiZoneBits;
            multiZoneCount = (bits & CapabilityMasks.Cap23MultiZoneSix) != 0 ? 6
                : (bits & CapabilityMasks.Cap23MultiZoneFive) != 0 ? 5 : 4;
        }
        int brightnessMax = legacyWmi && backend == KeyboardBackend.WhiteOnly
            ? (legacyHas122 ? LegacyWmiRules.WhiteBrightnessStepCount(legacyFlags122) : 5)
            : CapabilityRules.BrightnessSteps(backend, wmi122);
        return new(rawType, backend, legacyZones, multiZoneCount, brightnessMax, perKeyCustom, legacyRgb);
    }
}
