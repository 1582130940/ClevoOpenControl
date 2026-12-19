// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// P/Invoke surface for the pure EC fan telemetry decoding in the Rust core
/// (native/crates/coc-core). DCHU/WMI reads stay managed.
/// </summary>
internal static class FanTelemetryNative
{
    private const string Library = "coc_native";
    private const uint ExpectedAbiVersion = 17;

    [StructLayout(LayoutKind.Sequential)]
    internal struct FanTelemetry
    {
        public int Fan1Rpm;
        public int Fan2Rpm;
        public int Fan3Rpm;
        public int Fan4Rpm;
        public int Fan1Duty;
        public int Fan2Duty;
        public int Fan3Duty;
        public int Fan4Duty;
        public int CpuTempC;
        public int GpuTempC;
        public int Gpu2TempC;
        public int SysTempC;
    }

    static FanTelemetryNative()
    {
        uint version = AbiVersion();
        if (version != ExpectedAbiVersion)
            throw new InvalidOperationException($"coc_native ABI mismatch: expected {ExpectedAbiVersion}, got {version}.");
    }

    [DllImport(Library, EntryPoint = "coc_abi_version", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint AbiVersion();

    [DllImport(Library, EntryPoint = "coc_telemetry_plausible_temp", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int PlausibleTempNative(byte value);

    [DllImport(Library, EntryPoint = "coc_telemetry_decode_fan_status", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int DecodeFanStatusNative(byte* buffer, int length, out FanTelemetry telemetry);

    internal static int PlausibleTemp(byte value) => PlausibleTempNative(value);

    internal static bool TryDecodeFanStatus(byte[] buffer, out FanTelemetry telemetry)
    {
        telemetry = default;
        if (buffer.Length == 0) return false;
        unsafe
        {
            fixed (byte* ptr = buffer)
                return DecodeFanStatusNative(ptr, buffer.Length, out telemetry) != 0;
        }
    }
}
