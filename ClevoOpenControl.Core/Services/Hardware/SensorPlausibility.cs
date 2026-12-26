// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services.Hardware;

/// <summary>Named physical plausibility bounds shared by telemetry providers.</summary>
public static class SensorPlausibility
{
    public const int MaxGpuTemperatureC = 150;
    public const double MaxCpuPackagePowerW = 500;
    public const double MaxGpuPowerLaptopW = 500;
    public const double MaxGpuPowerDesktopW = 2000;
    public const double MaxDiskTemperatureC = 100;
}
