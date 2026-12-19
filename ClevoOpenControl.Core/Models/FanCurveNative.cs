// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace ClevoOpenControl.Models;

/// <summary>
/// P/Invoke surface for the portable Rust core (native/crates/coc-abi). Only pure math
/// crosses this boundary; Win32 and WPF code stays in the managed layers.
/// </summary>
internal static class FanCurveNative
{
    private const string Library = "coc_native";
    private const uint ExpectedAbiVersion = 19;
    private const int MaxPoints = 256;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int Temperature;
        public int Duty;
    }

    [DllImport(Library, EntryPoint = "coc_abi_version", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint AbiVersion();

    [DllImport(Library, EntryPoint = "coc_fan_curve_default", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int DefaultPoints(int controlCenter, [Out] NativePoint[] points, int capacity);

    [DllImport(Library, EntryPoint = "coc_fan_curve_normalize", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int Normalize([In] NativePoint[] points, int count, [Out] NativePoint[] output, int capacity);

    [DllImport(Library, EntryPoint = "coc_fan_curve_evaluate", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern double Evaluate([In] NativePoint[] points, int count, double temperatureC);

    [DllImport(Library, EntryPoint = "coc_fan_curve_smooth", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int Smooth([In, Out] NativePoint[] points, int count, int passes);

    [DllImport(Library, EntryPoint = "coc_fan_curve_is_builtin", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int IsBuiltIn([In] NativePoint[] points, int count);

    [DllImport(Library, EntryPoint = "coc_fan_curve_is_cc_default", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int IsControlCenterDefault([In] NativePoint[] points, int count);

    static FanCurveNative()
    {
        uint version = AbiVersion();
        if (version != ExpectedAbiVersion)
            throw new InvalidOperationException($"coc_native ABI mismatch: expected {ExpectedAbiVersion}, got {version}.");
    }

    internal static FanCurvePoint[] GetDefaultPoints(bool controlCenter)
    {
        var buffer = new NativePoint[FanCurve.PointCount];
        int count = DefaultPoints(controlCenter ? 1 : 0, buffer, buffer.Length);
        if (count != FanCurve.PointCount)
            throw new InvalidOperationException($"coc_native returned {count} default fan points.");
        return FromNative(buffer, count);
    }

    internal static FanCurvePoint[] Normalize(IReadOnlyList<FanCurvePoint> points)
    {
        if (points.Count == 0) return [];
        var input = ToNative(points);
        var output = new NativePoint[input.Length];
        int count = Normalize(input, input.Length, output, output.Length);
        if (count != input.Length)
            throw new InvalidOperationException($"coc_native normalize returned {count} for {input.Length} points.");
        return FromNative(output, count);
    }

    internal static double Evaluate(IReadOnlyList<FanCurvePoint> points, double temperatureC)
    {
        if (points.Count == 0) return Evaluate(Array.Empty<NativePoint>(), 0, temperatureC);
        var input = ToNative(points);
        return Evaluate(input, input.Length, temperatureC);
    }

    internal static void SmoothDuties(List<FanCurvePoint> points, int passes)
    {
        if (points.Count == 0) return;
        var input = ToNative(points);
        int status = Smooth(input, input.Length, passes);
        if (status != 0)
            throw new InvalidOperationException($"coc_native smooth failed with status {status}.");
        for (int i = 0; i < points.Count && i < input.Length; i++)
            points[i].Duty = input[i].Duty;
    }

    internal static bool IsBuiltIn(IReadOnlyList<FanCurvePoint> points)
    {
        var input = ToNative(points);
        return IsBuiltIn(input, input.Length) != 0;
    }

    internal static bool IsControlCenterDefault(IReadOnlyList<FanCurvePoint> points)
    {
        var input = ToNative(points);
        return IsControlCenterDefault(input, input.Length) != 0;
    }

    private static NativePoint[] ToNative(IReadOnlyList<FanCurvePoint> points)
    {
        if (points.Count > MaxPoints)
            throw new InvalidOperationException($"Fan curve has {points.Count} points; the limit is {MaxPoints}.");
        var result = new NativePoint[points.Count];
        for (int i = 0; i < points.Count; i++)
        {
            var p = points[i];
            result[i] = new NativePoint { Temperature = p.Temperature, Duty = p.Duty };
        }
        return result;
    }

    private static FanCurvePoint[] FromNative(NativePoint[] points, int count)
    {
        var result = new FanCurvePoint[count];
        for (int i = 0; i < count; i++)
            result[i] = new FanCurvePoint { Temperature = points[i].Temperature, Duty = points[i].Duty };
        return result;
    }
}
