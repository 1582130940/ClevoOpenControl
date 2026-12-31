// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services.Hardware;

/// <summary>Named WMI/EC capability bits shared by probes, rules and telemetry.</summary>
internal static class CapabilityMasks
{
    // WMI 16 (CPU feature flags)
    internal const uint Wmi16CpuOc = 0x40;

    // WMI 96 (platform feature flags)
    internal const uint Wmi96NoFanOffset = 0x0400;
    internal const uint Wmi96LightBarX170 = 0x0800;
    internal const uint Wmi96Dtt = 0x1000;
    internal const uint Wmi96AntiDust = 0x80;
    internal const uint Wmi96PcieAspm = 0x200;

    // WMI 122 (keyboard feature flags)
    internal const uint Wmi122AirplaneHotkey = 0x40;
    internal const uint Wmi122LightBar = 0x1000;
    internal const uint Wmi122BrightnessFiveSteps = 0x4000;
    internal const uint Wmi122FanLess = 0x8000;
    internal const uint Wmi122LogoColor = 0x40000;
    internal const uint Wmi122KeyboardSleepTimer = 0x10000000;
    internal const uint Wmi122HwPState = 0x40000000;

    // Extended capability page bytes (page 7)
    internal const byte Cap16PcieAspm = 0x08;
    internal const byte Cap16TurboFan = 0x10;
    internal const byte Cap17QuietPlus = 0x80;
    internal const byte Cap18GpuSwitch = 0x01;
    internal const byte Cap20Noiseless = 0x01;
    internal const byte Cap21FnLockDefault = 0x10;
    internal const byte Cap21Fn09HotkeyDisable = 0x20;
    internal const byte Cap23LogoACover = 0x40;
    internal const byte Cap23LightBar = 0x80;
    internal const byte Cap23MultiZoneSix = 0x20;
    internal const byte Cap23MultiZoneFive = 0x08;

    internal const int FanChannelAll = 0x0F;
    internal const int FanChannelCpu = 0x01;
    internal const int FanChannelGpu = 0x06;
    internal const int FanChannel2 = 0x02;
    internal const int FanChannel3 = 0x04;
    internal const int FanChannelSystem = 0x08;
}
