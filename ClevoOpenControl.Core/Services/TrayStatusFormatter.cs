// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Services;

/// <summary>Shared multi-line tray tooltip formatting for the UI and headless shell.</summary>
public static class TrayStatusFormatter
{
    public static string BuildStatus(PowerMode? powerMode, FanMode? fanMode, TelemetrySnapshot snapshot)
    {
        var loc = LocalizationService.Instance;
        var lines = new List<string>(3);
        lines.Add(string.Format(CultureInfo.CurrentCulture, loc["Tray.Status.State"],
            powerMode.HasValue ? loc[$"Mode.{powerMode}"] : loc["Common.Unknown"],
            fanMode.HasValue ? loc[$"FanMode.{fanMode}"] : loc["Common.Unknown"]));

        bool gpuAwake = snapshot.GpuPowerState is not (GpuPowerState.D3Sleep or GpuPowerState.Disabled);
        var environment = new List<string>(2);
        AddEnvironmentPart(environment, "CPU", snapshot.CpuTemperatureC, snapshot.CpuPowerW);
        if (gpuAwake) AddEnvironmentPart(environment, "GPU", snapshot.GpuTemperatureC, snapshot.GpuPowerW);
        if (environment.Count > 0) lines.Add(string.Join("  ", environment));

        var fans = new List<int>(4);
        AddFan(fans, snapshot.CpuFanRpm);
        if (gpuAwake)
        {
            AddFan(fans, snapshot.GpuFanRpm);
            AddFan(fans, snapshot.GpuFan2Rpm);
        }
        AddFan(fans, snapshot.SystemFanRpm);
        if (fans.Count > 0)
        {
            string fanText = string.Join(" / ", fans.Select(static rpm => rpm.ToString("0", CultureInfo.InvariantCulture)));
            lines.Add(string.Format(CultureInfo.CurrentCulture, loc["Tray.Status.Fan"], fanText));
        }
        return string.Join("\n", lines);
    }

    private static void AddEnvironmentPart(List<string> parts, string label, double? temperatureC, double? powerW)
    {
        if (!temperatureC.HasValue && !powerW.HasValue) return;
        var tokens = new List<string>(3) { label };
        if (temperatureC.HasValue) tokens.Add(FormatValue(temperatureC.Value) + "°C");
        if (powerW.HasValue) tokens.Add(FormatValue(powerW.Value) + "W");
        parts.Add(string.Join(" ", tokens));
    }

    private static void AddFan(List<int> fans, int? rpm)
    {
        if (rpm is >= 0) fans.Add(rpm.Value);
    }

    private static string FormatValue(double value) =>
        Math.Abs(value) >= 100 ? value.ToString("0", CultureInfo.InvariantCulture) : value.ToString("0.#", CultureInfo.InvariantCulture);
}

/// <summary>
/// Core-service background tray telemetry. The headless shell polls this read-only snapshot
/// instead of running the managed TelemetryService or hardware polling loops.
/// </summary>
public static class CoreTrayStatus
{
    public static bool TryRead(HardwareService hardware, out PowerMode? powerMode, out FanMode? fanMode,
        out TelemetrySnapshot snapshot)
    {
        powerMode = null;
        fanMode = null;
        snapshot = new TelemetrySnapshot();
        if (!CoreServiceClient.IsActive) return false;
        var caps = hardware.Capabilities;
        int flags = (caps.HasDiscreteGpu ? 1 : 0) | (caps.HasNvidiaGpu ? 2 : 0);
        if (!CoreServiceClient.TryGetTrayStatus((int)CpuIdentity.Vendor, CpuIdentity.Name, flags, out var status))
            return false;
        powerMode = status.PowerMode is >= 0 and <= 3 ? (PowerMode)status.PowerMode : null;
        fanMode = status.FanMode switch
        {
            0 => FanMode.Auto,
            1 => FanMode.Max,
            2 => FanMode.Silent,
            5 => FanMode.MaxQ,
            6 => FanMode.Custom,
            _ => null,
        };
        snapshot.GpuPowerState = Enum.IsDefined((GpuPowerState)status.GpuState)
            ? (GpuPowerState)status.GpuState : GpuPowerState.Unknown;
        snapshot.CpuTemperatureC = status.CpuTemperatureC;
        snapshot.CpuPowerW = status.CpuPowerW;
        snapshot.GpuTemperatureC = status.GpuTemperatureC;
        snapshot.GpuPowerW = status.GpuPowerW;
        ApplyFanReadings(caps, snapshot, status.Fan1Rpm, status.Fan2Rpm, status.Fan3Rpm, status.Fan4Rpm);
        snapshot.IsBackground = true;
        snapshot.Timestamp = DateTime.Now;
        return true;
    }

    /// <summary>
    /// Maps the four raw core fan slots onto snapshot roles using the same capability mask and
    /// GPU sleep rules as the foreground TelemetryService, so absent slots are not shown as 0 RPM.
    /// </summary>
    internal static void ApplyFanReadings(HardwareCapabilities caps, TelemetrySnapshot snapshot,
        int fan1Rpm, int fan2Rpm, int fan3Rpm, int fan4Rpm)
    {
        snapshot.CpuFanRpm = null;
        snapshot.GpuFanRpm = null;
        snapshot.GpuFan2Rpm = null;
        snapshot.SystemFanRpm = null;
        if (!caps.HasFanControl) return;
        static int? Rpm(int value) => value >= 0 ? value : null;
        int mask = caps.FanChannelMask & CapabilityMasks.FanChannelAll;
        snapshot.CpuFanRpm = caps.HasCpuFan ? Rpm(fan1Rpm) : null;
        snapshot.SystemFanRpm = caps.HasSystemFan ? Rpm(fan4Rpm) : null;
        if (snapshot.GpuPowerState is GpuPowerState.D3Sleep or GpuPowerState.Disabled) return;
        if (!caps.HasGpuFan) return;
        bool hasFan2 = (mask & CapabilityMasks.FanChannel2) != 0;
        bool hasFan3 = (mask & CapabilityMasks.FanChannel3) != 0;
        if (hasFan2)
        {
            snapshot.GpuFanRpm = Rpm(fan2Rpm);
            if (hasFan3) snapshot.GpuFan2Rpm = Rpm(fan3Rpm);
        }
        else if (hasFan3)
        {
            snapshot.GpuFanRpm = Rpm(fan3Rpm);
        }
    }
}
