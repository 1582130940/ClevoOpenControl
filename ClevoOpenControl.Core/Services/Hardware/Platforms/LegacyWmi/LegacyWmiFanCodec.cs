// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Legacy CLEVO_GET four-point fan curves: package 13 (PackageReadEC) provides the live
/// tables and package 14 (PackageWriteEC) writes the middle points plus all three slopes.
/// </summary>
internal static class LegacyWmiFanCodec
{
    internal static bool TrySelectMask(byte[] package13, int fanMask, bool customFanSupported, out int curveMask)
    {
        curveMask = 0;
        if (!customFanSupported || !ClevoWmiService.HasMethod("PackageWriteEC") ||
            !LegacyFanNative.TryDecode(package13, out var table)) return false;
        int classicMask = 0;
        for (int slot = 0; slot < LegacyFanNative.ChannelCount; slot++)
        {
            if (!table.Present[slot] || (fanMask & (1 << slot)) == 0) continue;
            if (table.Curve(slot).NormalizeLegacy() is not null) classicMask |= 1 << slot;
        }
        if (classicMask == 0) return false;
        curveMask = classicMask;
        return true;
    }

    internal static bool TryReadTable(out LegacyFanNative.DecodedCurves table)
    {
        if (ClevoWmiService.TryReadLegacyBuffer(DchuConstants.Packages.FanInfo, out var payload) &&
            LegacyFanNative.TryDecode(payload, out table)) return true;
        table = null!;
        return false;
    }

    internal static bool WriteCurves(Dictionary<int, FanCurve> curves)
    {
        if (!TryReadTable(out var current) || !current.TryBuildWmiPayload(out var restore)) return false;

        var temperatures = new int[LegacyFanNative.ChannelCount, FanCurve.LegacyPointCount];
        var duties = new int[LegacyFanNative.ChannelCount, FanCurve.LegacyPointCount];
        var edited = new bool[LegacyFanNative.ChannelCount];
        foreach (int slot in curves.Keys)
        {
            if (!current.Present[slot] || curves[slot].WithLegacyEndpoints(current.Curve(slot)) is not { } merged)
                return false;
            curves[slot] = merged;
            edited[slot] = true;
            for (int i = 1; i <= 2; i++)
            {
                temperatures[slot, i] = merged.Points[i].Temperature;
                duties[slot, i] = merged.Points[i].Duty;
            }
        }
        if (!LegacyFanNative.TryEncode(temperatures, duties, edited, out var changes, out _)) return false;
        var payload = (byte[])restore.Clone();
        foreach (int slot in curves.Keys)
        {
            current.PreserveRawDuties(changes, slot, duties[slot, 1], duties[slot, 2]);
            int pos = 2 + slot * 4;
            Array.Copy(changes, pos, payload, pos, 4);
            current.WriteWmiSlopes(payload, slot);
        }
        if (payload.AsSpan().SequenceEqual(restore)) return true;
        if (ClevoWmiService.TryWriteLegacyFanTable(payload) && TryReadTable(out var wmiResult) &&
            wmiResult.Matches(payload, current)) return true;
        ClevoWmiService.TryWriteLegacyFanTable(restore);
        bool rollback = TryReadTable(out var wmiReadBack) && wmiReadBack.Matches(restore, current);
        AppEnvironment.Log($"Legacy CLEVO_GET fan curve write failed; rollback verified={rollback}");
        return false;
    }
}
