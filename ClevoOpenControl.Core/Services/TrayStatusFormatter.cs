// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services;

/// <summary>Shared multi-line tray tooltip formatting for the UI.</summary>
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
