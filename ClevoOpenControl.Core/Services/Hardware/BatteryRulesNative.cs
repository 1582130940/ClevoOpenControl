// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

internal sealed class ChargePolicyResult
{
    public int Status { get; init; }
    public int Enabled { get; init; }
    public int Start { get; init; }
    public int Stop { get; init; }
}

internal struct BatteryDerivedResult
{
    public int HasDesignWh;
    public double DesignWh;
    public int HasFullWh;
    public double FullWh;
    public int HasCurrentWh;
    public double CurrentWh;
    public int HasDesignMah;
    public long DesignMah;
    public int HasFullMah;
    public long FullMah;
    public int HasCurrentMah;
    public long CurrentMah;
    public int HasHealth;
    public double HealthPercent;
    public int HasVoltage;
    public double VoltageV;
    public int StatusCode;
}

/// <summary>
/// P/Invoke surface for the pure battery charge-protection rules in the Rust core
/// (native/crates/coc-core). EC/DCHU transport stays managed.
/// </summary>
internal static class BatteryRulesNative
{
    private const string Library = "coc_native";
    private const uint ExpectedAbiVersion = 21;
    private const int MaxCandidates = 16;
    internal const int PolicyOk = 0;
    internal const int PolicyInvalidRange = -1;
    internal const int PolicyStartNotAllowed = -2;
    internal const int PolicyStopNotAllowed = -3;
    internal const int PolicyInvalidArgs = -4;

    static BatteryRulesNative()
    {
        uint version = AbiVersion();
        if (version != ExpectedAbiVersion)
            throw new InvalidOperationException($"coc_native ABI mismatch: expected {ExpectedAbiVersion}, got {version}.");
    }

    [DllImport(Library, EntryPoint = "coc_abi_version", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint AbiVersion();

    [DllImport(Library, EntryPoint = "coc_battery_decode_charge_mode", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int DecodeChargeModeNative(byte* packet, int length,
        out int enabled, out int start, out int stop,
        int* starts, int startsCapacity, out int startsCount,
        int* stops, int stopsCapacity, out int stopsCount);

    [DllImport(Library, EntryPoint = "coc_battery_select_charge_policy", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int SelectChargePolicyNative(int mode, int requestedStart, int requestedStop,
        int* allowedStarts, int startsCount, int* allowedStops, int stopsCount,
        out int enabled, out int start, out int stop);

    [DllImport(Library, EntryPoint = "coc_battery_nearest_allowed", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int NearestAllowedNative(int target, int* allowed, int count);

    [DllImport(Library, EntryPoint = "coc_battery_restore_valid", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int RestoreValidNative(int enabled, int start, int stop,
        out int outEnabled, out int outStart, out int outStop);

    [DllImport(Library, EntryPoint = "coc_battery_verify_policy", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int VerifyPolicyNative(int expectedEnabled, int expectedStart, int expectedStop,
        int actualEnabled, int actualStart, int actualStop);

    [DllImport(Library, EntryPoint = "coc_battery_derive", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int DeriveBatteryNative(int hasDesignMwh, double designMwh, int hasFullMwh,
        double fullMwh, int hasRemainingMwh, double remainingMwh, int hasVoltageV, double voltageV,
        int designVoltageMv, int percent, int charging, int discharging, int online, int batteryStatus,
        out BatteryDerivedResult result);

    [DllImport(Library, EntryPoint = "coc_battery_decode_date_number", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int DecodeDateNumberNative(long value, out int year, out int month, out int day);

    [DllImport(Library, EntryPoint = "coc_battery_classify_health", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int ClassifyHealthNative(int hasHealth, double healthPercent,
        int hasCycles, int cycleCount, int hasAge, double ageYears);

    internal static bool TryDecodeChargeMode(byte[] packet, out ChargeModeInfo info)
    {
        info = null!;
        if (packet.Length == 0) return false;
        int[] starts = new int[MaxCandidates];
        int[] stops = new int[MaxCandidates];
        int ok;
        int enabled, start, stop, startsCount, stopsCount;
        unsafe
        {
            fixed (byte* packetPtr = packet)
            fixed (int* startsPtr = starts)
            fixed (int* stopsPtr = stops)
            {
                ok = DecodeChargeModeNative(packetPtr, packet.Length,
                    out enabled, out start, out stop,
                    startsPtr, starts.Length, out startsCount,
                    stopsPtr, stops.Length, out stopsCount);
            }
        }
        if (ok == 0) return false;
        var startList = new List<int>(startsCount);
        for (int i = 0; i < startsCount; i++) startList.Add(starts[i]);
        var stopList = new List<int>(stopsCount);
        for (int i = 0; i < stopsCount; i++) stopList.Add(stops[i]);
        info = new ChargeModeInfo
        {
            Enabled = enabled != 0,
            StartPercent = start,
            StopPercent = stop,
            AllowedStarts = startList,
            AllowedStops = stopList,
        };
        return true;
    }

    internal static ChargePolicyResult SelectChargePolicy(BatteryChargeMode mode, int requestedStart, int requestedStop,
        IReadOnlyList<int>? allowedStarts, IReadOnlyList<int>? allowedStops)
    {
        int startsCount = Math.Min(allowedStarts?.Count ?? 0, MaxCandidates);
        int stopsCount = Math.Min(allowedStops?.Count ?? 0, MaxCandidates);
        int[] starts = new int[Math.Max(1, startsCount)];
        int[] stops = new int[Math.Max(1, stopsCount)];
        for (int i = 0; i < startsCount; i++) starts[i] = allowedStarts![i];
        for (int i = 0; i < stopsCount; i++) stops[i] = allowedStops![i];
        int status, enabled, start, stop;
        unsafe
        {
            fixed (int* startsPtr = starts)
            fixed (int* stopsPtr = stops)
            {
                status = SelectChargePolicyNative((int)mode, requestedStart, requestedStop,
                    startsPtr, startsCount, stopsPtr, stopsCount,
                    out enabled, out start, out stop);
            }
        }
        return new ChargePolicyResult { Status = status, Enabled = enabled, Start = start, Stop = stop };
    }

    internal static int NearestAllowed(int target, IReadOnlyList<int>? allowed)
    {
        if (allowed is null || allowed.Count == 0) return target;
        int count = Math.Min(allowed.Count, MaxCandidates);
        int[] values = new int[count];
        for (int i = 0; i < count; i++) values[i] = allowed[i];
        unsafe
        {
            fixed (int* ptr = values)
                return NearestAllowedNative(target, ptr, count);
        }
    }

    internal static bool TryGetRestorePolicy(ChargeModeInfo info, out byte enabled, out byte start, out byte stop)
    {
        int ok = RestoreValidNative(info.Enabled ? 1 : 0, info.StartPercent, info.StopPercent,
            out int outEnabled, out int outStart, out int outStop);
        enabled = (byte)(outEnabled != 0 ? 1 : 0);
        start = (byte)outStart;
        stop = (byte)outStop;
        return ok != 0;
    }

    internal static bool VerifyPolicy(bool expectedEnabled, int expectedStart, int expectedStop,
        bool actualEnabled, int actualStart, int actualStop) =>
        VerifyPolicyNative(expectedEnabled ? 1 : 0, expectedStart, expectedStop,
            actualEnabled ? 1 : 0, actualStart, actualStop) != 0;

    internal static BatteryDerivedResult DeriveBattery(double? designMwh, double? fullMwh,
        double? remainingMwh, double? voltageV, int designVoltageMv, int percent,
        bool charging, bool discharging, bool online, int batteryStatus)
    {
        int ok = DeriveBatteryNative(
            designMwh.HasValue ? 1 : 0, designMwh ?? 0.0,
            fullMwh.HasValue ? 1 : 0, fullMwh ?? 0.0,
            remainingMwh.HasValue ? 1 : 0, remainingMwh ?? 0.0,
            voltageV.HasValue ? 1 : 0, voltageV ?? 0.0,
            designVoltageMv, percent,
            charging ? 1 : 0, discharging ? 1 : 0, online ? 1 : 0, batteryStatus,
            out var result);
        if (ok == 0)
            throw new InvalidOperationException("coc_native battery derivation failed.");
        return result;
    }

    internal static bool TryDecodeBatteryDateNumber(long value, out int year, out int month, out int day) =>
        DecodeDateNumberNative(value, out year, out month, out day) != 0;

    /// <summary>
    /// Read-only condition classification absorbed from Control Center 3.x BatteryUtility
    /// (battery.ini defaults). Returns Unknown when the available data cannot decide.
    /// </summary>
    internal static BatteryHealthState ClassifyBatteryHealth(bool hasHealth, double healthPercent,
        int? cycleCount, double? ageYears)
    {
        int result = ClassifyHealthNative(hasHealth ? 1 : 0, healthPercent,
            cycleCount.HasValue ? 1 : 0, cycleCount ?? 0,
            ageYears.HasValue ? 1 : 0, ageYears ?? 0.0);
        return result switch
        {
            1 => BatteryHealthState.Healthy,
            2 => BatteryHealthState.Deteriorated,
            3 => BatteryHealthState.Replace,
            _ => BatteryHealthState.Unknown,
        };
    }

    internal static string StatusText(int statusCode) => statusCode switch
    {
        1 => "Charging",
        2 => "Discharging",
        3 => "OnAc",
        4 => "FullyCharged",
        _ => "Unknown",
    };
}
