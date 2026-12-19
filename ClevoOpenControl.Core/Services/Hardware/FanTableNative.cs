// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// P/Invoke surface for the pure fan table layout rules in the Rust core
/// (native/crates/coc-core). EC/DCHU reads and writes stay managed.
/// </summary>
internal static class FanTableNative
{
    private const string Library = "coc_native";
    private const uint ExpectedAbiVersion = 14;
    internal const int TableSize = 112;
    internal const int PointCount = 10;
    internal const int InvalidTemperatures = -2;

    static FanTableNative()
    {
        uint version = AbiVersion();
        if (version != ExpectedAbiVersion)
            throw new InvalidOperationException($"coc_native ABI mismatch: expected {ExpectedAbiVersion}, got {version}.");
    }

    [DllImport(Library, EntryPoint = "coc_abi_version", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint AbiVersion();

    [DllImport(Library, EntryPoint = "coc_fan_table_is_valid", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int IsValidTableNative(byte* data, int length);

    [DllImport(Library, EntryPoint = "coc_fan_table_decode", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int DecodeCurveNative(byte* table, int length, int* temperatures, int* duties);

    [DllImport(Library, EntryPoint = "coc_fan_table_apply_curve", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int ApplyCurveNative(byte* table, int length, int fanIndex, int powerModeId,
        int* temperatures, int* duties);

    internal static unsafe bool IsValidTable(byte[] data, int offset = 0)
    {
        if (offset < 0 || data.Length < offset + TableSize) return false;
        fixed (byte* ptr = data)
            return IsValidTableNative(ptr + offset, data.Length - offset) != 0;
    }

    internal static bool TryDecodeCurve(byte[] table, out int[] temperatures, out int[] duties)
    {
        temperatures = new int[PointCount];
        duties = new int[PointCount];
        if (table.Length < TableSize) return false;
        unsafe
        {
            fixed (byte* tablePtr = table)
            fixed (int* tempPtr = temperatures)
            fixed (int* dutyPtr = duties)
                return DecodeCurveNative(tablePtr, table.Length, tempPtr, dutyPtr) == 0;
        }
    }

    internal static int ApplyCurve(byte[] table, int fanIndex, int powerModeId, int[] temperatures, int[] duties)
    {
        if (table.Length < TableSize || temperatures.Length < PointCount || duties.Length < PointCount) return -1;
        unsafe
        {
            fixed (byte* tablePtr = table)
            fixed (int* tempPtr = temperatures)
            fixed (int* dutyPtr = duties)
                return ApplyCurveNative(tablePtr, table.Length, fanIndex, powerModeId, tempPtr, dutyPtr);
        }
    }
}
