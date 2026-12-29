// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Linq;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Multi-zone RGB backend (keyboard types 7/23): builds the 37-byte package-44 payload
/// with 3-6 zones and restores the previous payload on failure.
/// </summary>
internal static class MultiZone44KeyboardBackend
{
    internal static int MapEffect(KeyboardEffect effect) => LightingRulesNative.MultizoneEffect(effect);

    internal static bool Apply(LightingWrite write, KeyboardState state, KeyboardState? previous,
        bool hasPackageChannel, int multiZoneCount)
    {
        bool Build(KeyboardState value, out byte[] bytes) => LightingRulesNative.TryBuildMultizonePayload(
            value.Effect, value.Speed, value.Brightness, value.Enabled, multiZoneCount,
            Enumerable.Range(0, 6).Select(i => value.ZoneColors.ElementAtOrDefault(i)).ToArray(), out bytes);
        if (!hasPackageChannel || !Build(state, out var payload)) return false;
        Func<bool>? restore = previous is not null && Build(previous, out var original)
            ? () => write.Io.SetZones(original) : null;
        return write.Send("multi-zone keyboard", () => write.Io.SetZones(payload), restore);
    }
}
