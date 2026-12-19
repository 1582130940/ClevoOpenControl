// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// P/Invoke surface for the pure fan control mathematics in the Rust core
/// (native/crates/coc-safety). EC/DCHU writes and scheduling stay managed.
/// </summary>
internal static class FanControlMathNative
{
    private const string Library = "coc_native";
    private const uint ExpectedAbiVersion = 13;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeFilterState
    {
        public int HasSmoothed;
        public double Smoothed;
        public double Slope;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeHysteresisState
    {
        public int HasAnchor;
        public double Anchor;
    }

    [DllImport(Library, EntryPoint = "coc_abi_version", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint AbiVersion();

    static FanControlMathNative()
    {
        uint version = AbiVersion();
        if (version != ExpectedAbiVersion)
            throw new InvalidOperationException($"coc_native ABI mismatch: expected {ExpectedAbiVersion}, got {version}.");
    }

    [DllImport(Library, EntryPoint = "coc_fan_filter_update", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern double FilterUpdateNative(double rawC, double dtSeconds, ref NativeFilterState state);

    [DllImport(Library, EntryPoint = "coc_fan_hysteresis", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern double HysteresisNative(double temperatureC, ref NativeHysteresisState state);

    [DllImport(Library, EntryPoint = "coc_fan_prediction_offset", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern double PredictionOffsetNative(double slope);

    [DllImport(Library, EntryPoint = "coc_fan_thermal_guard", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern double ThermalGuardNative(double duty, double maxTemp);

    [DllImport(Library, EntryPoint = "coc_fan_target_with_deadband", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern double TargetWithDeadbandNative(double previousTarget, double newTarget, double maxTemp);

    [DllImport(Library, EntryPoint = "coc_fan_slew_duty", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern double SlewDutyNative(double current, double target, double dtSeconds,
        double cpuSlope, double gpuSlope, double maxTemp);

    internal static double UpdateTemperatureFilter(double rawC, double dtSeconds, ref double? smoothed, ref double slope)
    {
        var state = new NativeFilterState
        {
            HasSmoothed = smoothed.HasValue ? 1 : 0,
            Smoothed = smoothed ?? 0,
            Slope = slope,
        };
        double result = FilterUpdateNative(rawC, dtSeconds, ref state);
        smoothed = state.Smoothed;
        slope = state.Slope;
        return result;
    }

    internal static double ApplyHysteresis(double temperatureC, ref double? anchorC)
    {
        var state = new NativeHysteresisState
        {
            HasAnchor = anchorC.HasValue ? 1 : 0,
            Anchor = anchorC ?? 0,
        };
        double result = HysteresisNative(temperatureC, ref state);
        anchorC = state.Anchor;
        return result;
    }

    internal static double PredictionOffset(double slope) => PredictionOffsetNative(slope);

    internal static double ThermalGuard(double duty, double maxTemp) => ThermalGuardNative(duty, maxTemp);

    internal static double TargetWithDeadband(double previousTarget, double newTarget, double maxTemp) =>
        TargetWithDeadbandNative(previousTarget, newTarget, maxTemp);

    internal static double SlewDuty(double current, double target, double dtSeconds,
        double cpuSlope, double gpuSlope, double maxTemp) =>
        SlewDutyNative(current, target, dtSeconds, cpuSlope, gpuSlope, maxTemp);
}
