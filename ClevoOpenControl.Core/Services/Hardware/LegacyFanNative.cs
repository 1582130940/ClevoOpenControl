// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// P/Invoke surface for the classic 4-point Clevo fan curve compatibility layer
/// (DCHU command 13 read / command 14 write) in the Rust core. EC/DCHU I/O stays managed.
/// </summary>
internal static class LegacyFanNative
{
    private const string Library = "coc_native";
    private const uint ExpectedAbiVersion = 21;
    internal const int ChannelCount = 3;
    internal const int PointCount = 4;
    internal const int ReadMinLength = 0x28;
    internal const int PayloadLength = 256;

    static LegacyFanNative()
    {
        uint version = AbiVersion();
        if (version != ExpectedAbiVersion)
            throw new InvalidOperationException($"coc_native ABI mismatch: expected {ExpectedAbiVersion}, got {version}.");
    }

    [DllImport(Library, EntryPoint = "coc_abi_version", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint AbiVersion();

    [DllImport(Library, EntryPoint = "coc_legacy_fan_decode", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int DecodeNative(byte* payload, int length, byte* outTemps, byte* outDutyRaw, byte* outPresent);

    [DllImport(Library, EntryPoint = "coc_legacy_fan_encode", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int EncodeNative(byte* temps, byte* dutiesPct, byte* present, byte* outPayload);

    internal sealed class DecodedCurves
    {
        public int[,] Temperatures { get; } = new int[ChannelCount, PointCount];
        public int[,] DutiesRaw { get; } = new int[ChannelCount, PointCount];
        public bool[] Present { get; } = new bool[ChannelCount];

        public int DutyPercent(int fan, int point) => RawToPercent(DutiesRaw[fan, point]);

        public FanCurve Curve(int fan)
        {
            var points = new List<FanCurvePoint>(PointCount);
            for (int i = 0; i < PointCount; i++)
                points.Add(new FanCurvePoint { Temperature = Temperatures[fan, i], Duty = DutyPercent(fan, i) });
            return new FanCurve { Points = points };
        }
    }

    internal static int RawToPercent(int raw) => (raw * 100 + 127) / 255;

    internal static int PercentToRaw(int percent) => Math.Clamp((percent * 255 + 50) / 100, 0, 255);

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
                duties[index] = (byte)Math.Clamp(dutiesPercent[fan, point], 0, 100);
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
