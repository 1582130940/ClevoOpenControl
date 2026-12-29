// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Classic DCHU four-point fan curves: command 13 provides the live tables and command 14
/// replaces the whole set. Only the middle points T2/D2/T3/D3 and the R2 slope are edited;
/// T1/T4 stay EC-owned. A command-14 failure restores the original payload and verifies it.
/// </summary>
internal static class DchuClassicFanCodec
{
    internal static bool TrySelectMask(byte[] package13, int fanMask, AppSettings previous, string model,
        string board, out int curveMask, out bool incomplete)
    {
        curveMask = 0;
        incomplete = false;
        // Older Insyde firmware may reject packages 40/42 while still exposing command 13.
        // Require a complete classic reply; never infer a protocol change solely from a failed package read.
        if (!LegacyFanNative.TryDecode(package13, out var legacy)) return false;
        int classicMask = 0;
        for (int slot = 0; slot < LegacyFanNative.ChannelCount; slot++)
        {
            if (!legacy.Present[slot] || (fanMask & (1 << slot)) == 0) continue;
            if (legacy.Curve(slot).NormalizeLegacy() is not null) classicMask |= 1 << slot;
            else incomplete = true;
        }
        if (classicMask != 0 && classicMask == (fanMask & 7) &&
            CapabilityRules.AcceptClassic(previous, incomplete, model, board))
        {
            curveMask = classicMask;
            incomplete = false;
            return true;
        }
        if (classicMask != 0) incomplete = true;
        return false;
    }

    internal static bool TryReadTable(out LegacyFanNative.DecodedCurves table)
    {
        if (DchuProtocol.TryGetBuffer(DchuConstants.Packages.FanInfo, out var payload) &&
            LegacyFanNative.TryDecode(payload, out table)) return true;
        table = null!;
        return false;
    }

    internal static bool WriteCurves(Dictionary<int, FanCurve> curves)
    {
        if (!TryReadTable(out var current)) return false;
        if (!current.TryBuildRestorePayload(out var restore) ||
            !DchuProtocolRulesNative.ValidateSetData(DchuConstants.Commands.LegacyFanTable, restore, restore.Length))
            return false;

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
            int pos = 2 + slot * 4, slope = 16 + slot * 6;
            Array.Copy(changes, pos, payload, pos, 4);
            Array.Copy(changes, slope, payload, slope, 2);
        }
        if (payload.AsSpan().SequenceEqual(restore)) return true;
        if (DchuProtocol.TrySetData(DchuConstants.Commands.LegacyFanTable, payload, payload.Length) &&
            TryReadTable(out var dchuResult) && dchuResult.Matches(payload, current)) return true;

        DchuProtocol.TrySetData(DchuConstants.Commands.LegacyFanTable, restore, restore.Length);
        bool dchuRestored = TryReadTable(out var dchuReadBack) && dchuReadBack.Matches(restore, current);
        AppEnvironment.Log($"Legacy fan curve command 14 failed; rollback verified={dchuRestored}");
        return false;
    }
}
