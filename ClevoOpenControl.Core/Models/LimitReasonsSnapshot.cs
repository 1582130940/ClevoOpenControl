// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Generic;

namespace ClevoOpenControl.Models;

/// <summary>
/// Live hardware throttling / performance limit reasons read from Intel MSRs
/// (<c>0x64F</c> CORE, <c>0x6B0</c> GT/iGPU, <c>0x6B1</c> RING, <c>0x19C</c>/<c>0x1B1</c>
/// thermal/power status, <c>0x1A2</c> PROCHOT threshold) and NVIDIA NVML. Read-only.
/// </summary>
public readonly record struct LimitReasonsSnapshot(
    bool HasCpu,
    uint CoreActive,
    uint RingActive,
    bool PackageThermalActive,
    bool PackagePowerActive,
    bool HasGpu,
    bool GpuAsleep,
    ulong GpuThrottleReasons,
    uint GtActive = 0,
    bool HasGt = false,
    int? ProchotTempC = null)
{
    public bool HasAny => HasCpu || HasGpu;

    public static IReadOnlyList<string> FormatIntelReasons(uint activeBits, bool pkgThermal = false, bool pkgPower = false)
    {
        var labels = new List<string>(6);
        if ((activeBits & 0x0001u) != 0) labels.Add("PROCHOT");
        if ((activeBits & 0x0002u) != 0 || pkgThermal) labels.Add("THERMAL");
        if ((activeBits & 0x0400u) != 0) labels.Add("PL1");
        if ((activeBits & 0x0800u) != 0) labels.Add("PL2");
        if (pkgPower && (activeBits & 0x0C00u) == 0) labels.Add("POWER");
        if ((activeBits & 0x0040u) != 0) labels.Add("VR THERM");
        if ((activeBits & 0x0080u) != 0) labels.Add("VR TDC");
        if ((activeBits & 0x0100u) != 0) labels.Add("EDP/OTHER");
        if ((activeBits & 0x0010u) != 0) labels.Add("RESIDENCY");
        if ((activeBits & 0x0020u) != 0) labels.Add("RATL");
        // Bit 12 (0x1000, Max Turbo Limit) is normal fused turbo operation, not throttling.
        if ((activeBits & 0x2000u) != 0) labels.Add("TURBO ATTEN");
        return labels;
    }

    public static IReadOnlyList<string> FormatIntelGtReasons(uint activeBits) =>
        FormatIntelReasons(activeBits & 0x0DC3u);

    public static IReadOnlyList<string> FormatNvidiaReasons(ulong reasons)
    {
        var labels = new List<string>(5);
        // Ignore GpuIdle (0x01) and ApplicationsClocksSetting (0x02): not throttling.
        if ((reasons & 0x0000_0000_0000_0004UL) != 0) labels.Add("PwrCap");
        if ((reasons & 0x0000_0000_0000_0020UL) != 0) labels.Add("SW Thermal");
        if ((reasons & 0x0000_0000_0000_0040UL) != 0) labels.Add("HW Thermal");
        if ((reasons & 0x0000_0000_0000_0080UL) != 0) labels.Add("Power Brake");
        // HW Slowdown (0x08) is a generic umbrella bit also raised alongside HW Thermal (0x40) or Power Brake (0x80).
        if ((reasons & 0x0000_0000_0000_0008UL) != 0 && (reasons & 0x0000_0000_0000_00C0UL) == 0)
            labels.Add("HW Slowdown");
        return labels;
    }
}
