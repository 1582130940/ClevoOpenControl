// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Models;

/// <summary>One sampled telemetry point kept in the rolling trend history.</summary>
public sealed class TrendPoint
{
    public DateTime Timestamp { get; init; }
    public double? CpuTemperatureC { get; init; }
    public double? GpuTemperatureC { get; init; }
    public double? PchTemperatureC { get; init; }
    public double? GpuHotspotTemperatureC { get; init; }
    public double? GpuMemoryTemperatureC { get; init; }
    public double? MemoryTemperatureC { get; init; }
    public double? DiskTemperatureC { get; init; }
    public double? CpuPowerW { get; init; }
    public double? CpuIaPowerW { get; init; }
    public double? CpuGtPowerW { get; init; }
    public double? CpuDramPowerW { get; init; }
    public double? GpuPowerW { get; init; }
    public double? GpuAuxPowerW { get; init; }
    public int? CpuFanRpm { get; init; }
    public int? GpuFanRpm { get; init; }
    public int? GpuFan2Rpm { get; init; }
    public int? SystemFanRpm { get; init; }
    public double? BatteryPercent { get; init; }
    public double? BatteryChargeW { get; init; }
    public double? BatteryDischargeW { get; init; }
}

/// <summary>One timeline marker kept beside the rolling trend history.</summary>
public sealed class TrendEvent
{
    public DateTime Timestamp { get; init; }
    public string Kind { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
}

/// <summary>Stable event kinds recorded by the resident services.</summary>
public static class TrendEventKinds
{
    public const string Suspend = "suspend";
    public const string Resume = "resume";
    public const string Gap = "gap";
    public const string Mode = "mode";
}
