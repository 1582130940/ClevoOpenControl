// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Text;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

internal sealed class NvidiaTelemetryData
{
    public double? Usage { get; init; }
    public double? ClockMhz { get; init; }
    public double? MemClockMhz { get; init; }
    public double? TempC { get; init; }
    public double? MemTempC { get; init; }
    public double? PowerW { get; init; }
    public double? MemUsedMb { get; init; }
    public double? MemTotalMb { get; init; }
}

/// <summary>
/// P/Invoke surface for the pure nvidia-smi output parsers in the Rust core
/// (native/crates/coc-core). Process spawning, NVML and hardware I/O stay managed.
/// </summary>
internal static class NvidiaParseNative
{
    private const string Library = "coc_native";
    private const uint ExpectedAbiVersion = 20;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeTelemetry
    {
        public int Valid;
        public int HasUsage;
        public double Usage;
        public int HasClock;
        public double ClockMhz;
        public int HasMemClock;
        public double MemClockMhz;
        public int HasTemp;
        public double TempC;
        public int HasMemTemp;
        public double MemTempC;
        public int HasPower;
        public double PowerW;
        public int HasMemUsed;
        public double MemUsedMb;
        public int HasMemTotal;
        public double MemTotalMb;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePowerLimit
    {
        public int Valid;
        public int HasRequested;
        public int HasEnforced;
        public double CurrentW;
        public double MinW;
        public double MaxW;
        public double DefaultW;
        public double RequestedW;
        public double EnforcedW;
    }

    static NvidiaParseNative()
    {
        uint version = AbiVersion();
        if (version != ExpectedAbiVersion)
            throw new InvalidOperationException($"coc_native ABI mismatch: expected {ExpectedAbiVersion}, got {version}.");
    }

    [DllImport(Library, EntryPoint = "coc_abi_version", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint AbiVersion();

    [DllImport(Library, EntryPoint = "coc_nvidia_parse_telemetry_csv", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int ParseTelemetryCsvNative(byte* output, int length, int fields, out NativeTelemetry telemetry);

    [DllImport(Library, EntryPoint = "coc_nvidia_parse_power_csv", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int ParsePowerCsvNative(byte* output, int length, int modern, out NativePowerLimit limit);

    [DllImport(Library, EntryPoint = "coc_nvidia_parse_power_details", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int ParsePowerDetailsNative(byte* output, int length, out NativePowerLimit limit);

    internal static bool TryParseTelemetryCsv(string output, int fields, out NvidiaTelemetryData values)
    {
        values = new NvidiaTelemetryData();
        byte[] input = Encoding.UTF8.GetBytes(output);
        NativeTelemetry telemetry;
        int ok;
        unsafe
        {
            fixed (byte* ptr = input)
                ok = ParseTelemetryCsvNative(ptr, input.Length, fields, out telemetry);
        }
        if (ok == 0 || telemetry.Valid == 0) return false;
        values = new NvidiaTelemetryData
        {
            Usage = Optional(telemetry.HasUsage, telemetry.Usage),
            ClockMhz = Optional(telemetry.HasClock, telemetry.ClockMhz),
            MemClockMhz = Optional(telemetry.HasMemClock, telemetry.MemClockMhz),
            TempC = Optional(telemetry.HasTemp, telemetry.TempC),
            MemTempC = Optional(telemetry.HasMemTemp, telemetry.MemTempC),
            PowerW = Optional(telemetry.HasPower, telemetry.PowerW),
            MemUsedMb = Optional(telemetry.HasMemUsed, telemetry.MemUsedMb),
            MemTotalMb = Optional(telemetry.HasMemTotal, telemetry.MemTotalMb),
        };
        return true;
    }

    internal static bool TryParsePowerCsv(string output, bool modern, out GpuPowerLimitInfo info)
    {
        byte[] input = Encoding.UTF8.GetBytes(output);
        NativePowerLimit limit;
        int ok;
        unsafe
        {
            fixed (byte* ptr = input)
                ok = ParsePowerCsvNative(ptr, input.Length, modern ? 1 : 0, out limit);
        }
        return ToPowerLimit(ok, limit, out info);
    }

    internal static bool TryParsePowerDetails(string output, out GpuPowerLimitInfo info)
    {
        byte[] input = Encoding.UTF8.GetBytes(output);
        NativePowerLimit limit;
        int ok;
        unsafe
        {
            fixed (byte* ptr = input)
                ok = ParsePowerDetailsNative(ptr, input.Length, out limit);
        }
        return ToPowerLimit(ok, limit, out info);
    }

    private static bool ToPowerLimit(int ok, NativePowerLimit limit, out GpuPowerLimitInfo info)
    {
        info = new GpuPowerLimitInfo();
        if (ok == 0 || limit.Valid == 0) return false;
        info = new GpuPowerLimitInfo
        {
            CurrentW = limit.CurrentW,
            MinW = limit.MinW,
            MaxW = limit.MaxW,
            DefaultW = limit.DefaultW,
            RequestedW = limit.HasRequested != 0 ? limit.RequestedW : null,
            EnforcedW = limit.HasEnforced != 0 ? limit.EnforcedW : null,
        };
        return true;
    }

    private static double? Optional(int hasValue, double value) => hasValue != 0 ? value : null;
}
