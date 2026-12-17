// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Models;

/// <summary>One sampled telemetry point kept in the rolling trend history.</summary>
public sealed class TrendPoint
{
    public DateTime Timestamp { get; init; }
    public double? CpuTemperatureC { get; init; }
    public double? GpuTemperatureC { get; init; }
    public double? CpuPowerW { get; init; }
    public double? GpuPowerW { get; init; }
    public int? CpuFanRpm { get; init; }
    public int? GpuFanRpm { get; init; }
    public double? BatteryPercent { get; init; }
    public double? BatteryChargeW { get; init; }
    public double? BatteryDischargeW { get; init; }
}
