// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Models;

/// <summary>UI power modes mapped to Clevo EC power-mode IDs.</summary>
public enum PowerMode
{
    Quiet = 0,
    Entertainment = 1,
    Performance = 2,
    PowerSaving = 3,
}

public static class PowerModeExtensions
{
    // EC / DCHU values (same order as Control Center): 0 quiet, 1 power saving, 2 performance, 3 entertainment.
    public static byte ToHardware(this PowerMode mode) =>
        (byte)PowerRulesNative.PowerModeToHardware((int)mode);

    public static PowerMode FromHardware(byte value) =>
        (PowerMode)PowerRulesNative.PowerModeFromHardware(value);
}

/// <summary>PCIe ASPM policy written to the active Windows power plan.</summary>
public enum PcieAspmPreference
{
    Auto = 0,
    Off = 1,
    Moderate = 2,
    Maximum = 3,
}

/// <summary>Fan table IDs from the decompiled fan control component.</summary>
public enum FanMode
{
    Auto = 0,
    Max = 1,
    Silent = 2,
    MaxQ = 5,
    Custom = 6,
}

public enum GpuMode
{
    Integrated = 1,
    Discrete = 2,
    Hybrid = 3,
    Dynamic = 4,
}

/// <summary>Windows power mode overlay values exposed by the powrprof overlay API.</summary>
public enum WindowsPowerMode
{
    BestPowerEfficiency = 0,
    Balanced = 1,
    BestPerformance = 2,
}

public enum BatteryChargeMode
{
    Maximum = 0,
    Recommended = 1,
    Custom = 2,
}

public enum KeyboardBackend
{
    None = 0,
    PerKey = 1,
    MultiZone = 2,
    /// <summary>Older Clevo Insyde RGB keyboard driven by DCHU command 103 (single zone).</summary>
    LegacySingleZone = 3,
    /// <summary>Older Clevo Insyde RGB keyboard driven by DCHU command 103 (three zones).</summary>
    LegacyMultiZone = 4,
    /// <summary>
    /// Fixed-color white backlight (Clevo KB type 1). Brightness only: DCHU command 0x27
    /// writes 0..5 and 0x3D reads it; color and effect controls do not apply.
    /// </summary>
    WhiteOnly = 5,
}

/// <summary>CPU vendor used to gate vendor-specific telemetry and controls.</summary>
public enum CpuVendor
{
    Unknown,
    Intel,
    Amd,
    Other,
}

/// <summary>Power state of the discrete GPU without waking it (CfgMgr32 DEVPKEY_Device_PowerData).</summary>
public enum GpuPowerState
{
    Unknown,
    Active,
    D3Sleep,
    Disabled,
}

public enum ThemePreference
{
    System = 0,
    Dark = 1,
    Light = 2,
}

public enum UpdateChannel
{
    GitHubRelease = 0,
}

/// <summary>Per-key LED effect values from CC 4.0 (AppSettings 544).</summary>
public enum KeyboardEffect
{
    Wave = 0,
    Breathe = 1,
    Blink = 2,
    Random = 3,
    Scan = 4,
    Ripple = 5,
    Snake = 6,
    Fn = 11,
    Custom = 12,
    FadeInOut = 13,
}

/// <summary>Light bar effects exposed by the lighting page.</summary>
public enum LightBarEffect
{
    Static = 0,
    Breathe = 1,
    Wave = 2,
    Random = 3,
    Scan = 4,
    Color = 12,
}

public enum FanCurvePointKind
{
    Temperature,
    Duty,
}

/// <summary>Dashboard presentation of the GPU memory clock.</summary>
public enum VramClockDisplayMode
{
    Frequency = 0,
    Effective = 1,
}

/// <summary>
/// Read-only battery condition derived from the Control Center 3.0/4.x BatteryUtility
/// thresholds (battery.ini defaults). The vendor diagnostic/refresh worker is not reproduced.
/// </summary>
public enum BatteryHealthState
{
    Unknown = 0,
    Healthy = 1,
    Deteriorated = 2,
    Replace = 3,
}
