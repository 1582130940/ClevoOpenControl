// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// P/Invoke surface for the classic 4-point Clevo fan curve compatibility layer
/// (DCHU command 13 read / command 14 write) in the Rust core. EC/DCHU I/O stays managed.
/// </summary>
internal static class LegacyFanNative
{
    private const string Library = NativeRuntime.Library;
    internal const int ChannelCount = 3;
    internal const int PointCount = 4;
    internal const int ReadMinLength = 0x28;
    internal const int PayloadLength = 256;
    internal const int WmiPayloadLength = 255;

    static LegacyFanNative()
    {
        NativeRuntime.EnsureCompatible();
    }

    [DllImport(Library, EntryPoint = "coc_legacy_fan_decode", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int DecodeNative(byte* payload, int length, byte* outTemps, byte* outDutyRaw, byte* outPresent);

    [DllImport(Library, EntryPoint = "coc_legacy_fan_encode", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int EncodeNative(byte* temps, byte* dutiesPct, byte* present, byte* outPayload);

    internal sealed class DecodedCurves
    {
        public int[,] Temperatures { get; } = new int[ChannelCount, PointCount];
        public int[,] DutiesRaw { get; } = new int[ChannelCount, PointCount];
        public bool[] Present { get; } = new bool[ChannelCount];

        public int DutyPercent(int fan, int point) => (DutiesRaw[fan, point] * 100 + 127) / 255;

        public FanCurve Curve(int fan)
        {
            var points = new List<FanCurvePoint>(PointCount);
            for (int i = 0; i < PointCount; i++)
                points.Add(new FanCurvePoint { Temperature = Temperatures[fan, i], Duty = DutyPercent(fan, i) });
            return new FanCurve(points);
        }

        /// <summary>Build a reversible command 14 from command 13. Percent round-trips lose EC duty bits.</summary>
        internal bool TryBuildRestorePayload(out byte[] payload)
        {
            payload = new byte[PayloadLength];
            for (int fan = 0; fan < ChannelCount; fan++)
            {
                if (!Present[fan]) continue;
                int t2 = Temperatures[fan, 1], t3 = Temperatures[fan, 2];
                if (t2 < 0 || t3 <= t2 || t3 > FanCurve.MaxTemperatureC) return false;
                int pos = 2 + fan * 4;
                payload[pos] = (byte)t2;
                payload[pos + 1] = (byte)DutiesRaw[fan, 1];
                payload[pos + 2] = (byte)t3;
                payload[pos + 3] = (byte)DutiesRaw[fan, 2];
                WriteRawSlope(payload, fan);
            }
            return true;
        }

        // Command 13 does not expose R2. Recompute it in raw space for an unchanged channel,
        // or a mixed edit where one of the raw bytes is not representable as an integer percent.
        private static void WriteRawSlope(byte[] payload, int fan)
        {
            int pos = 2 + fan * 4;
            int dt = payload[pos + 2] - payload[pos];
            int dd = Math.Max(0, payload[pos + 3] - payload[pos + 1]);
            ushort slope = (ushort)((dd * 16 + dt / 2) / dt);
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(16 + fan * 6), slope);
        }

        /// <summary>
        /// Builds the 255-byte CLEVO_GET PackageWriteEC payload used by Control Center 2.0:
        /// middle points at [2..13] and all three big-endian slopes at [14..31].
        /// </summary>
        internal bool TryBuildWmiPayload(out byte[] payload)
        {
            payload = new byte[WmiPayloadLength];
            for (int fan = 0; fan < ChannelCount; fan++)
            {
                if (!Present[fan]) continue;
                int t2 = Temperatures[fan, 1], t3 = Temperatures[fan, 2];
                if (t2 < 0 || t3 <= t2 || t3 > FanCurve.MaxTemperatureC) return false;
                int pos = 2 + fan * 4;
                payload[pos] = (byte)t2;
                payload[pos + 1] = (byte)DutiesRaw[fan, 1];
                payload[pos + 2] = (byte)t3;
                payload[pos + 3] = (byte)DutiesRaw[fan, 2];
                WriteWmiSlopes(payload, fan);
            }
            return true;
        }

        internal void WriteWmiSlopes(byte[] payload, int fan)
        {
            int pos = 2 + fan * 4;
            int t2 = payload[pos], raw2 = payload[pos + 1], t3 = payload[pos + 2], raw3 = payload[pos + 3];
            int t1 = Temperatures[fan, 0], raw1 = DutiesRaw[fan, 0];
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(14 + fan * 6),
                LegacySlope(t1, raw1, t2, raw2));
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(16 + fan * 6),
                LegacySlope(t2, raw2, t3, raw3));
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(18 + fan * 6),
                LegacySlope(t3, raw3, 100, 255));
        }

        // Matches Control Center 2.0: percent duties rounded to integers, then
        // (D2 - D1) / (T2 - T1) * 2.55 * 16 rounded to a big-endian 16-bit slope.
        private static ushort LegacySlope(int t1, int raw1, int t2, int raw2)
        {
            int dt = t2 - t1;
            if (dt <= 0) return 0;
            double d1 = Math.Round(raw1 / 255.0 * 100.0);
            double d2 = Math.Round(raw2 / 255.0 * 100.0);
            double value = Math.Round((d2 - d1) / dt * 2.55 * 16.0);
            if (!double.IsFinite(value) || value <= 0) return 0;
            return (ushort)Math.Min(value, ushort.MaxValue);
        }

        internal void PreserveRawDuties(byte[] payload, int fan, int duty2, int duty3)
        {
            int pos = 2 + fan * 4;
            bool keep2 = DutyPercent(fan, 1) == duty2, keep3 = DutyPercent(fan, 2) == duty3;
            if (keep2) payload[pos + 1] = (byte)DutiesRaw[fan, 1];
            if (keep3) payload[pos + 3] = (byte)DutiesRaw[fan, 2];
            if (keep2 || keep3) WriteRawSlope(payload, fan);
        }

        internal bool Matches(byte[] payload, DecodedCurves original)
        {
            for (int fan = 0; fan < ChannelCount; fan++)
            {
                if (Present[fan] != original.Present[fan]) return false;
                if (!Present[fan]) continue;
                int pos = 2 + fan * 4;
                if (Temperatures[fan, 1] != payload[pos] || DutiesRaw[fan, 1] != payload[pos + 1] ||
                    Temperatures[fan, 2] != payload[pos + 2] || DutiesRaw[fan, 2] != payload[pos + 3] ||
                    Temperatures[fan, 0] != original.Temperatures[fan, 0] || DutiesRaw[fan, 0] != original.DutiesRaw[fan, 0] ||
                    Temperatures[fan, 3] != original.Temperatures[fan, 3] || DutiesRaw[fan, 3] != original.DutiesRaw[fan, 3])
                    return false;
            }
            return true;
        }
    }

    internal static int RawToPercent(int raw) => (raw * 100 + 127) / 255;

    internal static int PercentToRaw(int percent) => (SettingRanges.Percent.Clamp(percent) * 255 + 50) / 100;

    /// <summary>Decodes the command 13 response into fan-major temperatures and raw duties.</summary>
    internal static bool TryDecode(byte[] payload, out DecodedCurves decoded)
    {
        decoded = new DecodedCurves();
        if (payload.Length < ReadMinLength) return false;
        var temps = new byte[ChannelCount * PointCount];
        var raw = new byte[ChannelCount * PointCount];
        var present = new byte[ChannelCount];
        unsafe
        {
            fixed (byte* payloadPtr = payload)
            fixed (byte* tempsPtr = temps)
            fixed (byte* rawPtr = raw)
            fixed (byte* presentPtr = present)
            {
                if (DecodeNative(payloadPtr, payload.Length, tempsPtr, rawPtr, presentPtr) == 0) return false;
            }
        }
        for (int fan = 0; fan < ChannelCount; fan++)
        {
            decoded.Present[fan] = present[fan] != 0;
            for (int point = 0; point < PointCount; point++)
            {
                int index = fan * PointCount + point;
                decoded.Temperatures[fan, point] = temps[index];
                decoded.DutiesRaw[fan, point] = raw[index];
            }
        }
        return true;
    }

    /// <summary>
    /// Encodes a command 14 payload from fan-major temperatures and percentage duties.
    /// Absent channels are left zero so the EC keeps its existing curve.
    /// </summary>
    internal static bool TryEncode(int[,] temperatures, int[,] dutiesPercent, bool[] present, out byte[] payload, out int error)
    {
        payload = new byte[PayloadLength];
        error = 0;
        var temps = new byte[ChannelCount * PointCount];
        var duties = new byte[ChannelCount * PointCount];
        var presentBytes = new byte[ChannelCount];
        for (int fan = 0; fan < ChannelCount; fan++)
        {
            presentBytes[fan] = present[fan] ? (byte)1 : (byte)0;
            for (int point = 0; point < PointCount; point++)
            {
                int index = fan * PointCount + point;
                temps[index] = (byte)Math.Clamp(temperatures[fan, point], 0, 255);
                duties[index] = (byte)SettingRanges.FanCurveDuty.Clamp(dutiesPercent[fan, point]);
            }
        }
        unsafe
        {
            fixed (byte* tempsPtr = temps)
            fixed (byte* dutiesPtr = duties)
            fixed (byte* presentPtr = presentBytes)
            fixed (byte* payloadPtr = payload)
                error = EncodeNative(tempsPtr, dutiesPtr, presentPtr, payloadPtr);
        }
        return error == 0;
    }
}
