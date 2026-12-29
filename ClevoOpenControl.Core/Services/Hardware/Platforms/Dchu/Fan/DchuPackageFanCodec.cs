// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Modern DCHU ten-point fan tables. Packages 40/42 return two blocks at offsets 0 and 128;
/// packages 41/43 expect them at 16 and 128. Writes preserve the sibling block and roll back
/// every attempted pair when a read-back fails.
/// </summary>
internal static class DchuPackageFanCodec
{
    internal static bool TryReadCurves(int firmwareMask, out Dictionary<int, FanCurve> curves)
    {
        curves = [];
        for (int first = 0; first < 4; first += 2)
        {
            int mask = firmwareMask & (3 << first);
            if (mask == 0 || !DchuProtocol.TryPackage(DchuConstants.Packages.FanTableReadBase + first, null, out var pair)) continue;
            foreach (int slot in FanLayout.Slots(mask))
            {
                int offset = (slot - first) * 128;
                if (!FanTableNative.IsValidTable(pair, offset) ||
                    !FanTableNative.TryDecodeCurve(pair[offset..(offset + FanTableNative.TableSize)],
                        out var temps, out var duties)) continue;
                var points = new List<FanCurvePoint>(FanCurve.PointCount);
                for (int i = 0; i < FanCurve.PointCount; i++)
                    points.Add(new FanCurvePoint { Temperature = temps[i], Duty = duties[i] });
                curves[slot] = new FanCurve(points);
            }
        }
        return curves.Count > 0;
    }

    private static bool TryReadPair(int first, out byte[] payload)
    {
        if (!DchuProtocol.TryPackage(DchuConstants.Packages.FanTableReadBase + first, null, out payload)) return false;
        Array.Copy(payload, 0, payload, 16, FanTableNative.TableSize);
        Array.Clear(payload, 0, 16);
        Array.Clear(payload, 240, 16);
        return DchuProtocolRulesNative.ValidateFanTablePair(payload);
    }

    internal static bool WriteCurves(Dictionary<int, FanCurve> curves, byte power)
    {
        var pairs = new List<(int First, byte[] Before, byte[] After)>(2);
        for (int first = 0; first < 4; first += 2)
        {
            if (!curves.ContainsKey(first) && !curves.ContainsKey(first + 1)) continue;
            if (!TryReadPair(first, out var before)) return false;
            var after = (byte[])before.Clone();
            for (int slot = first; slot < first + 2; slot++)
            {
                if (!curves.TryGetValue(slot, out var curve)) continue;
                int offset = slot == first ? 16 : 128;
                if (!FanTableNative.IsValidTable(before, offset)) return false;
                var table = before[offset..(offset + FanTableNative.TableSize)];
                if (FanTableNative.ApplyCurve(table, slot, power,
                        curve.Points.Select(p => p.Temperature).ToArray(),
                        curve.Points.Select(p => p.Duty).ToArray()) != 0) return false;
                table.CopyTo(after, offset);
            }
            if (!DchuProtocolRulesNative.ValidateFanTablePair(after)) return false;
            if (!after.AsSpan().SequenceEqual(before)) pairs.Add((first, before, after));
        }

        static bool Matches(int first, byte[] expected) =>
            TryReadPair(first, out var actual) && actual.AsSpan().SequenceEqual(expected);

        int attempted = 0;
        foreach (var pair in pairs)
        {
            attempted++;
            if (DchuProtocol.TryPackage(DchuConstants.Packages.FanTableWriteBase + pair.First, pair.After, out _) &&
                Matches(pair.First, pair.After)) continue;
            // A failure can happen after transmission. Verify the failed pair too.
            bool restored = true;
            for (int i = attempted - 1; i >= 0; i--)
            {
                var original = pairs[i];
                DchuProtocol.TryPackage(DchuConstants.Packages.FanTableWriteBase + original.First, original.Before, out _);
                restored &= Matches(original.First, original.Before);
            }
            AppEnvironment.Log($"Fan curve package {41 + pair.First} failed; rollback verified={restored}");
            return false;
        }
        return true;
    }
}
