// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Models;

/// <summary>
/// Result of runtime capability probing. Anything not confirmed is left false so the UI
/// never exposes a control that this machine cannot drive.
/// </summary>
public sealed class AcpiBridgeDevice
{
    public string Name { get; set; } = string.Empty;
    public string DeviceId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string DriverVersion { get; set; } = string.Empty;
    public string InfName { get; set; } = string.Empty;
}

/// <summary>
/// One Windows processor power-efficiency class (for example class 0 E-cores and class 1
/// P-cores on Intel hybrid CPUs) with its nominal and maximum frequency.
/// </summary>
public sealed class ProcessorCoreClassInfo
{
    public int EfficiencyClass { get; set; }
    public int CoreCount { get; set; }
    public int NominalMhz { get; set; }
    public int MaxMhz { get; set; }
    public bool IsPerformanceClass { get; set; }
    public bool IsEfficiencyClass { get; set; }
}

public sealed class HardwareCapabilities
{
    public bool IsSafeMode { get; set; }
    /// <summary>True only when a Clevo ACPI bridge or Clevo PCI subsystem vendor (0x1558) is present.</summary>
    public bool IsClevoPlatform { get; set; }
    public bool HasDchu { get; set; }
    /// <summary>Legacy CLEVO_GET WMI platform without DCHU (early AMI/Insyde Control Center 2.0 era).</summary>
    public bool HasLegacyClevoWmi { get; set; }
    /// <summary>
    /// Older Clevo platform without DCHU, CLEVO_GET WMI or CLV0001/CLV0002 ACPI devices; EC access
    /// relies on the signed PawnIO LpcACPIEC module and the legacy 0x99 fan protocol.
    /// </summary>
    public bool HasLegacyClevoEc { get; set; }
    /// <summary>
    /// Compatibility fallback: package 12 fan telemetry is unavailable, but the legacy DCHU
    /// integer channel (0x63/0x64 info, 0x68 duty, 0x69 auto) drives the CPU and GPU fans.
    /// </summary>
    public bool HasLegacyDchuIntegerFan { get; set; }
    /// <summary>Software fan-curve scheduling is enabled on DCHU (0xC1), legacy DCHU integer fan (0x68), and SetFanDuty-only legacy WMI.</summary>
    public bool AllowSoftwareFanCurve { get; set; } = true;
    /// <summary>
    /// Compatibility fallback: the live package 4/8 capability query was unavailable, so flags
    /// came from the cached AppSettings page 7 block read by Control Center 3.0.
    /// </summary>
    public bool HasPackageChannel { get; set; }
    // Missing transport data must never be interpreted as a negative firmware declaration.
    public bool FanTableReadIncomplete { get; set; }
    public bool PowerLimitSupportKnown { get; set; }
    public bool FanOffsetSupportKnown { get; set; }
    public bool FanTurboSupportKnown { get; set; }
    public bool PowerModesKnown { get; set; }
    public bool KeyboardTimerSupportKnown { get; set; }
    public bool CanMigrateHardwareSettings { get; set; }
    public bool CanMigrateChargeSettings { get; set; }
    public bool CanMigrateKeyboardSettings { get; set; }
    public bool CanMigrateLightBarSettings { get; set; }
    public int[] ChargeStartCandidates { get; set; } = [];
    public int[] ChargeStopCandidates { get; set; } = [];
    public bool UsesCachedCapabilityPage { get; set; }
    public bool HasCcdchuService { get; set; }
    public bool HasPawnIo { get; set; }
    public bool HasPowerModes { get; set; }
    public bool HasPowerSavingMode { get; set; }
    /// <summary>Firmware WMI 122 flags were readable and bit 30 (SupportHW_P_state) is clear, so CMD 79 (EnergyStar) should sync on mode switches.</summary>
    public bool HasEnergyStarSync { get; set; }
    /// <summary>Extended capability packet v1.0 declares Quiet+ mode (byte 17 bit 7).</summary>
    public bool HasQuietPlus { get; set; }
    /// <summary>Firmware-declared power mode mask (bit 0 Quiet, 1 PowerSaving, 2 Performance, 3 Entertainment).</summary>
    public int PowerModeMask { get; set; } = 0x0F;
    // An unreadable capability packet permits the legacy mode list, a confirmed zero does not.
    public bool CanSwitchPowerMode => HasPowerModes && (!PowerModesKnown || PowerModeMask != 0);
    public bool HasPStateControl { get; set; }
    public bool HasEppControl { get; set; }
    public int EppMin { get; set; }
    public int EppMax { get; set; } = 100;
    public int EppIncrement { get; set; } = 1;
    public bool HasMaxFrequencyControl { get; set; }
    /// <summary>Detected processor efficiency classes with nominal and maximum frequencies.</summary>
    public List<ProcessorCoreClassInfo> ProcessorClasses { get; set; } = [];
    public bool HasCoreUnparkControl { get; set; }
    /// <summary>Firmware declares PCIe ASPM power-plan control (WMI 96 bit 9 or page 7 byte 16 bit 3).</summary>
    public bool HasPcieAspmControl { get; set; }
    public bool HasGpuPowerLimit { get; set; }

    public bool HasFanControl { get; set; }
    public int FanCount { get; set; }
    /// <summary>Present fan channel mask from cmd13[50] (bit 0 CPU, bit 1 GPU1, bit 2 GPU2, bit 3 SYS). 0 = no confirmed manual slots.</summary>
    public int FanChannelMask { get; set; }
    public bool HasCpuFan { get; set; }
    public bool HasGpuFan { get; set; }
    public bool HasSystemFan { get; set; }
    public bool HasFanTurbo { get; set; }
    /// <summary>Firmware declares the one-shot fan dust-cleaning routine (WMI 96 bit 7).</summary>
    public bool HasAntiDustFan { get; set; }
    public bool HasTurboFanSwitch { get; set; }
    public bool HasFanOffsetControl { get; set; }
    /// <summary>Any capability that makes the Cooling page and navigation entry meaningful.</summary>
    public bool HasCoolingControls =>
        HasFanControl || HasNoiselessMode || HasTurboFanSwitch || HasFanOffsetControl || HasAntiDustFan;
    /// <summary>
    /// Compatibility fallback: firmware lacks the 10-point table capability bit and exposes the
    /// classic 4-point DCHU command 13/14 fan table instead.
    /// </summary>
    public bool HasLegacyFanTable { get; set; }
    /// <summary>Editable fan curve point count (10 = package 40-43, 4 = legacy command 13/14, 0 = unavailable).</summary>
    public int FanCurvePointCount { get; set; }
    public int FanCurveChannelMask { get; set; }
    /// <summary>Fan channels exposed by the selected fan curve table (legacy command 13/14 has at most 3).</summary>
    public int FanCurveChannelCount => System.Numerics.BitOperations.PopCount((uint)FanCurveChannelMask);
    public bool HasNoiselessMode { get; set; }
    /// <summary>Firmware declares Dynamic Tuning (DCHU 121/25 bit 7).</summary>
    public bool HasDtt { get; set; }
    public bool HasPl1Pl2 { get; set; }

    public bool HasGpuSwitch { get; set; }
    public bool GpuIntegratedSupported { get; set; }
    public bool GpuHybridSupported { get; set; }
    public bool GpuDiscreteSupported { get; set; }
    /// <summary>Present display adapters in probe order; used by the dashboard GPU selector.</summary>
    public IReadOnlyList<GpuDeviceInfo> Gpus { get; set; } = [];

    public bool HasTouchpadControl { get; set; }
    public bool HasCameraControl { get; set; }
    public bool HasAirplaneControl { get; set; }
    /// <summary>Firmware declares WMI 122 bit 6: use DCHU 19 to disable the airplane hotkey/OSD.</summary>
    public bool HasAirplaneHotkeyCheck { get; set; }
    public bool HasWirelessAdapter { get; set; }
    /// <summary>Without a wireless adapter, airplane toggling is blocked on every platform.</summary>
    public bool AirplaneHotkeyDisabled => !HasWirelessAdapter;
    /// <summary>Show the airplane toggle disabled on Clevo systems without a wireless adapter.</summary>
    public bool ShowAirplaneControl => HasAirplaneControl || (IsClevoPlatform && !HasWirelessAdapter);
    public bool HasKeyboardSettings { get; set; }
    public bool HasMicrophone { get; set; }

    public KeyboardBackend KeyboardBackend { get; set; }
    /// <summary>Highest keyboard brightness step: 0..4 for RGB/legacy, 0..2 or 0..5 for white-only.</summary>
    public int KeyboardBrightnessMax { get; set; } = 4;
    public int MultiZoneCount { get; set; } = 3;
    public bool LegacyRgbKeyboard { get; set; }
    public bool HasLegacyRgbEffects { get; set; }
    public int LegacyRgbZoneCount { get; set; }
    public int ClevoModelId { get; set; }
    public bool HasClevoWmi { get; set; }
    public bool HasKeyboardLed { get; set; }
    public bool HasPerKeyCustomColors { get; set; }
    public bool HasLightBar { get; set; }
    /// <summary>True when the light bar is driven via DCHU command 103/0xF6 rather than HID 048D:8911.</summary>
    public bool HasDchuLightBar { get; set; }
    public bool HasKeyboardSleepTimer { get; set; }
    /// <summary>Keyboard backlight-at-startup command is supported by the detected keyboard protocol.</summary>
    public bool HasKeyboardBootLight { get; set; }

    public bool HasBattery { get; set; }
    public bool HasBatteryChargeMode { get; set; }
    public bool HasReadOnlyChargeThresholds { get; set; }
    /// <summary>
    /// Compatibility fallback: FlexiCharger package 30/31 is unavailable; thresholds come from
    /// DCHU integer 119 (with 118 sub-commands 5/6) or legacy CLEVO_GET GetChargingStatus/TalkECTime.
    /// </summary>
    public bool BatteryChargeModeIsLegacy { get; set; }

    public bool HasBrightness { get; set; }
    public bool HasBlueLightFilter { get; set; }
    public bool HasVolume { get; set; }

    public bool HasCpuTemperature { get; set; }
    public bool HasCpuPower { get; set; }
    public bool HasGpuTemperature { get; set; }
    public bool HasGpuPower { get; set; }
    public CpuVendor CpuVendor { get; set; }
    public bool HasNvidiaGpu { get; set; }
    public bool HasAmdGpu { get; set; }
    public bool HasIntelGpu { get; set; }
    public bool HasDiscreteGpu { get; set; }
    public bool HasIntegratedGpu { get; set; }
    public string IntegratedGpuName { get; set; } = string.Empty;
    public string DiscreteGpuName { get; set; } = string.Empty;
    public bool HasNpu { get; set; }
    public bool HasNpuUsage { get; set; }
    public bool HasMemoryTemperature { get; set; }
    public bool HasDiskTemperature { get; set; }
    public bool HasPchTemperature { get; set; }

    public string? NpuName { get; set; }
    public string Model { get; set; } = string.Empty;
    public string BoardName { get; set; } = string.Empty;
    public string BoardVendor { get; set; } = string.Empty;
    public string CpuName { get; set; } = string.Empty;
    public string GpuName { get; set; } = string.Empty;
    public bool AcpiQueryFailed { get; set; }
    public List<AcpiBridgeDevice> AcpiDevices { get; set; } = [];
    public string Notes { get; set; } = string.Empty;

    public bool HasPowerReadings => HasCpuPower || (HasDiscreteGpu && HasGpuPower);
    public bool HasPowerControls => HasPl1Pl2 || HasPStateControl || HasEppControl || HasMaxFrequencyControl || HasGpuPowerLimit;

    /// <summary>Returns a new capabilities instance sharing immutable collections for atomic publication.</summary>
    internal HardwareCapabilities CloneForUpdate() => (HardwareCapabilities)MemberwiseClone();
}

/// <summary>Safety-relevant live telemetry, each field may be null when unavailable.</summary>
public sealed class TelemetrySnapshot
{
    public string CpuName { get; set; } = "—";
    public double? CpuUsagePercent { get; set; }
    public double? CpuFrequencyMhz { get; set; }
    public FanStatus? FanReadings { get; internal set; }
    /// <summary>Canonical per-channel fan rows shared by the dashboard and cooling page.</summary>
    public List<FanChannelTelemetry> FanChannels { get; set; } = [];
    public int? CpuFanRpm { get; set; }
    public int? SystemFanRpm { get; set; }
    public double? CpuTemperatureC { get; set; }
    public double? CpuPowerW { get; set; }
    public double? CpuIAPowerW { get; set; }
    public double? CpuGtPowerW { get; set; }
    public double? CpuDramPowerW { get; set; }
    public double? CpuVoltageV { get; set; }
    public List<double?> CpuCoreTemperaturesC { get; set; } = [];

    public string GpuName { get; set; } = "—";
    public GpuPowerState GpuPowerState { get; set; } = GpuPowerState.Unknown;
    public double? GpuUsagePercent { get; set; }
    public double? GpuClockMhz { get; set; }
    public double? GpuMemoryClockMhz { get; set; }
    public double? GpuMemoryClockEffectiveMhz { get; set; }
    public int? GpuFanRpm { get; set; }
    public double? GpuTemperatureC { get; set; }
    public double? GpuHotspotTemperatureC { get; set; }
    public double? GpuMemoryTemperatureC { get; set; }
    public double? GpuPowerW { get; set; }
    public double? GpuAuxPowerW { get; set; }
    public double? GpuMemoryUsedMb { get; set; }
    public double? GpuMemoryTotalMb { get; set; }
    /// <summary>Second GPU fan RPM when the EC exposes both GPU fan channels (physical Fan 2 and Fan 3).</summary>
    public int? GpuFan2Rpm { get; set; }
    /// <summary>Per-adapter telemetry for systems with an integrated GPU and one or more discrete GPUs.</summary>
    public List<GpuTelemetryReading> GpuReadings { get; set; } = [];

    public string? NpuName { get; set; }
    public double? NpuUsagePercent { get; set; }

    public double? PchTemperatureC { get; set; }
    public string? PchTemperatureSource { get; set; }
    public string BatteryStatus { get; set; } = "—";
    public double? BatteryPercent { get; set; }
    public double? BatteryChargeW { get; set; }
    public double? BatteryDischargeW { get; set; }
    public double? BatteryVoltageV { get; set; }

    public double? MemoryUsagePercent { get; set; }
    public double? MemoryUsedGb { get; set; }
    public double? MemoryTotalGb { get; set; }
    public int? MemoryModuleCount { get; set; }
    public int? MemorySlotCount { get; set; }
    public string? MemoryType { get; set; }
    public int? MemorySpeedMts { get; set; }
    public double? MemoryTemperatureC { get; set; }
    public List<MemoryModuleTelemetry> MemoryModules { get; set; } = [];
    public double? DiskUsagePercent { get; set; }
    public double? DiskUsedGb { get; set; }
    public double? DiskTotalGb { get; set; }
    public double? DiskTemperatureC { get; set; }
    public List<DiskTelemetry> Disks { get; set; } = [];
    /// <summary>True for a lightweight hidden/tray sample that does not replace the full foreground snapshot.</summary>
    public bool IsBackground { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.Now;

    internal TelemetrySnapshot Clone()
    {
        var copy = (TelemetrySnapshot)MemberwiseClone();
        copy.FanChannels = [.. FanChannels];
        copy.CpuCoreTemperaturesC = [.. CpuCoreTemperaturesC];
        copy.GpuReadings = [.. GpuReadings];
        copy.MemoryModules = [.. MemoryModules];
        copy.Disks = [.. Disks];
        return copy;
    }
}

public sealed class MemoryModuleTelemetry
{
    public string Locator { get; set; } = string.Empty;
    public string BankLabel { get; set; } = string.Empty;
    public double? CapacityGb { get; set; }
    public int? SpeedMts { get; set; }
    public double? TemperatureC { get; set; }
}

public sealed class DiskTelemetry
{
    public int Index { get; set; }
    public string Model { get; set; } = string.Empty;
    public string Interface { get; set; } = string.Empty;
    public double? SizeGb { get; set; }
    public double? TemperatureC { get; set; }
    /// <summary>Second NVMe temperature sensor (usually NAND) when the drive reports it.</summary>
    public double? Temperature2C { get; set; }
}

public enum FanChannelRole
{
    Cpu,
    Gpu,
    Gpu2,
    System,
}

/// <summary>One physical EC fan channel as presented by every UI surface.</summary>
public sealed class FanChannelTelemetry
{
    public int Slot { get; init; }
    public FanChannelRole Role { get; init; }
    /// <summary>Measured tachometer speed in RPM; null when the transport reports no RPM.</summary>
    public int? Rpm { get; init; }
    /// <summary>Current EC duty feedback in percent.</summary>
    public int Duty { get; init; }
}

public sealed class FanStatus
{
    internal int Generation { get; init; }
    internal bool FromDchu { get; init; }
    public int ReportedMask { get; init; }
    public bool HasRpm { get; init; }
    public int Fan1Rpm { get; set; }
    public int Fan2Rpm { get; set; }
    public int Fan3Rpm { get; set; }
    public int Fan4Rpm { get; set; }
    public int Fan1Duty { get; set; }
    public int Fan2Duty { get; set; }
    public int Fan3Duty { get; set; }
    public int Fan4Duty { get; set; }
    public double? CpuTemperatureC { get; set; }
    public double? GpuTemperatureC { get; set; }
    public double? Gpu2TemperatureC { get; set; }
    public double? SysTemperatureC { get; set; }
    public int GetDuty(int index) => index switch { 0 => Fan1Duty, 1 => Fan2Duty, 2 => Fan3Duty, 3 => Fan4Duty, _ => -1 };
    public int GetRpm(int index) => index switch { 0 => Fan1Rpm, 1 => Fan2Rpm, 2 => Fan3Rpm, 3 => Fan4Rpm, _ => 0 };
    /// <summary>Returns a copy so callers may annotate a sample without mutating the shared cache.</summary>
    internal FanStatus Clone() => (FanStatus)MemberwiseClone();
}

public sealed class BatteryDetailedInfo
{
    public int? Percent { get; set; }
    public string StatusText { get; set; } = string.Empty;
    public bool IsCharging { get; set; }
    public bool IsOnAc { get; set; }
    public long? CurrentCapacityMah { get; set; }
    public long? FullChargeCapacityMah { get; set; }
    public long? DesignCapacityMah { get; set; }
    public double? DesignCapacityWh { get; set; }
    public double? FullChargeCapacityWh { get; set; }
    public double? CurrentCapacityWh { get; set; }
    public double? ChargeRateW { get; set; }
    public double? DischargeRateW { get; set; }
    public double? VoltageV { get; set; }
    public double? HealthPercent { get; set; }
    public BatteryHealthState HealthState { get; set; }
    public int? CycleCount { get; set; }
    public DateTime? ManufactureDate { get; set; }
    public string? Manufacturer { get; set; }
    public string? Model { get; set; }
    public string? DeviceName { get; set; }
    public string? SerialNumber { get; set; }
    public string? UniqueId { get; set; }
    /// <summary>ACPI/WMI battery chemistry code (for example "LION"), when exposed.</summary>
    public string? Chemistry { get; set; }
    /// <summary>Win32_Battery numeric chemistry fallback (1 Other .. 8 Lithium polymer).</summary>
    public int? ChemistryCode { get; set; }
}

public sealed class ChargeModeInfo
{
    public bool IsReadOnly { get; set; }
    public bool Enabled { get; set; }
    public int StartPercent { get; set; }
    public int StopPercent { get; set; }
    public IReadOnlyList<int> AllowedStarts { get; set; } = [];
    public IReadOnlyList<int> AllowedStops { get; set; } = [];
    /// <summary>Compatibility channel 119 or read-only thresholds from buffer 17.</summary>
    public bool IsLegacy { get; set; }
}

public sealed class GpuSwitchInfo
{
    public GpuMode CurrentMode { get; set; }
    public bool SupportsIntegrated { get; set; }
    public bool SupportsHybrid { get; set; }
    public bool SupportsDiscrete { get; set; }
    public bool SupportsDynamic { get; set; }
}

public enum GpuVendor
{
    Unknown,
    Intel,
    Amd,
    Nvidia,
}

/// <summary>Stable identity of one present display adapter for the telemetry selector.</summary>
public sealed class GpuDeviceInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsDiscrete { get; set; }
    public GpuVendor Vendor { get; set; }
    public ulong? Luid { get; set; }
    public uint? PhysAddr { get; set; }
    /// <summary>NVML device ordinal for NVIDIA adapters, or -1 when not applicable.</summary>
    public int NvidiaIndex { get; set; } = -1;
}

/// <summary>One sampled adapter. Fields that the adapter or driver does not expose stay null.</summary>
public sealed class GpuTelemetryReading
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsDiscrete { get; set; }
    public GpuVendor Vendor { get; set; }
    public GpuPowerState PowerState { get; set; } = GpuPowerState.Unknown;
    public double? UsagePercent { get; set; }
    public double? ClockMhz { get; set; }
    public double? MemoryClockMhz { get; set; }
    public double? MemoryClockEffectiveMhz { get; set; }
    public double? TemperatureC { get; set; }
    public double? HotspotTemperatureC { get; set; }
    public double? MemoryTemperatureC { get; set; }
    public double? PowerW { get; set; }
    public double? AuxPowerW { get; set; }
    public double? MemoryUsedMb { get; set; }
    public double? MemoryTotalMb { get; set; }
    public bool IsSleeping => PowerState is GpuPowerState.D3Sleep or GpuPowerState.Disabled;
}

public sealed class GpuPowerLimitInfo
{
    /// <summary>Active ceiling: enforced limit when reported, otherwise the requested or default limit.</summary>
    public double CurrentW { get; set; }
    public double MinW { get; set; }
    public double MaxW { get; set; }
    public double DefaultW { get; set; }
    /// <summary>Software-requested limit (nvidia-smi power.limit); null when left at the firmware default.</summary>
    public double? RequestedW { get; set; }
    /// <summary>Power-management ceiling reported by the driver (enforced.power.limit / Current Power Limit).</summary>
    public double? EnforcedW { get; set; }
    /// <summary>True when the NVIDIA driver exposes a software-writable board power limit.</summary>
    public bool SupportsSoftwareLimit { get; set; } = true;

    /// <summary>Dynamic TDP is configurable only when the driver exposes a writable limit interface and range.</summary>
    public bool IsConfigurable => SupportsSoftwareLimit && double.IsFinite(MinW) && double.IsFinite(MaxW) &&
        MinW >= 0 && MaxW > 0 && MaxW - MinW >= 0.5;

    /// <summary>
    /// The active power ceiling shown to the user. An enforced limit that differs from the
    /// default (for example a Dynamic Boost ceiling) wins; otherwise a software request is
    /// used; when the driver reports no request (N/A) and the GPU exposes headroom above the
    /// default, the maximum dynamic TGP is the current ceiling.
    /// </summary>
    public double ActiveW
    {
        get
        {
            if (!IsConfigurable) return CurrentW;
            if (EnforcedW is double enforced && double.IsFinite(enforced) &&
                enforced >= MinW && enforced <= MaxW && Math.Abs(enforced - DefaultW) >= 0.05)
                return enforced;
            if (RequestedW is double requested && double.IsFinite(requested) &&
                requested >= MinW && requested <= MaxW)
                return requested;
            if (MaxW > DefaultW && DefaultW >= MinW && DefaultW <= MaxW)
                return MaxW;
            return Math.Clamp(CurrentW, MinW, MaxW);
        }
    }

    public bool HasDistinctRequest => IsConfigurable && RequestedW is double requested &&
        double.IsFinite(requested) && requested >= MinW && requested <= MaxW &&
        Math.Abs(requested - ActiveW) >= 0.05;

    public bool DiffersFromCurrent(double watts) => Math.Abs(watts - ActiveW) >= 0.005;

    public bool CanReset => IsConfigurable && DefaultW >= MinW && DefaultW <= MaxW &&
        Math.Abs(DefaultW - ActiveW) >= 0.005;

    /// <summary>nvidia-smi reports two decimals; prefer the software request over an unrelated enforced ceiling.</summary>
    public bool Confirms(double watts) => (RequestedW ?? EnforcedW) is double reported &&
        double.IsFinite(reported) && Math.Abs(reported - watts) < 0.005;
}

public sealed class KeyboardState
{
    public KeyboardEffect Effect { get; set; }
    public int Speed { get; set; } = 2;
    public int Brightness { get; set; } = 2;
    public bool Enabled { get; set; } = true;
    public bool SleepTimerEnabled { get; set; }
    public int SleepTimerSeconds { get; set; } = 30;
    public bool BootLightEnabled { get; set; } = true;
    public int[] PerKeyColors { get; set; } = Enumerable.Repeat(0x0000FF, 120).ToArray();
    public bool BreatheCustom { get; set; }
    public int BreatheColor { get; set; } = 0x0000FF;
    public bool BlinkCustom { get; set; }
    public int BlinkColor { get; set; } = 0x0000FF;
    public bool RippleCustom { get; set; }
    public int RippleColor { get; set; } = 0x0000FF;
    public bool FadeCustom { get; set; }
    public int FadeColor { get; set; } = 0x0000FF;
    public int FnColor { get; set; } = 0xFF0000;
    public int DefaultColor { get; set; } = 0x0000FF;
    public List<int> ZoneColors { get; set; } = [0x0000FF, 0x0000FF, 0x0000FF, 0x0000FF, 0x000000, 0x000000];

    // Light bar
    public LightBarEffect LightBarEffect { get; set; } = LightBarEffect.Static;
    public int LightBarBrightness { get; set; } = 2;
    public int LightBarSpeed { get; set; } = 2;
    public int LightBarColor { get; set; } = 0x0000FF;
    /// <summary>Last chosen color per light bar effect (firmware only persists two palette slots).</summary>
    public Dictionary<LightBarEffect, int> LightBarColorsByEffect { get; set; } = CreateDefaultLightBarColors();

    public static Dictionary<LightBarEffect, int> CreateDefaultLightBarColors()
    {
        var result = new Dictionary<LightBarEffect, int>();
        foreach (LightBarEffect effect in Enum.GetValues<LightBarEffect>()) result[effect] = 0x0000FF;
        return result;
    }

    public KeyboardState Clone() => new()
    {
        Effect = Effect,
        Speed = Speed,
        Brightness = Brightness,
        Enabled = Enabled,
        SleepTimerEnabled = SleepTimerEnabled,
        SleepTimerSeconds = SleepTimerSeconds,
        BootLightEnabled = BootLightEnabled,
        PerKeyColors = PerKeyColors?.ToArray() ?? Enumerable.Repeat(0x0000FF, 120).ToArray(),
        BreatheCustom = BreatheCustom,
        BreatheColor = BreatheColor,
        BlinkCustom = BlinkCustom,
        BlinkColor = BlinkColor,
        RippleCustom = RippleCustom,
        RippleColor = RippleColor,
        FadeCustom = FadeCustom,
        FadeColor = FadeColor,
        FnColor = FnColor,
        DefaultColor = DefaultColor,
        ZoneColors = ZoneColors is null ? [0x0000FF, 0x0000FF, 0x0000FF, 0x0000FF, 0x000000, 0x000000] : [.. ZoneColors],
        LightBarEffect = LightBarEffect,
        LightBarBrightness = LightBarBrightness,
        LightBarSpeed = LightBarSpeed,
        LightBarColor = LightBarColor,
        LightBarColorsByEffect = LightBarColorsByEffect is null
            ? CreateDefaultLightBarColors()
            : new Dictionary<LightBarEffect, int>(LightBarColorsByEffect),
    };
}

/// <summary>Memory of the last lit light-bar state so Turn off can be undone.</summary>
public sealed class LightBarSnapshot
{
    public LightBarEffect Effect { get; set; } = LightBarEffect.Static;
    public int Brightness { get; set; } = 2;
    public int Speed { get; set; } = 2;
    public int Color { get; set; } = 0x0000FF;
}

/// <summary>Read-only firmware/identity information shown in the system information dialog.</summary>
public sealed class SystemInfoSnapshot
{
    public string Manufacturer { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public string Family { get; set; } = string.Empty;
    public string Sku { get; set; } = string.Empty;
    public string BiosVendor { get; set; } = string.Empty;
    public string BiosVersion { get; set; } = string.Empty;
    public string BiosDate { get; set; } = string.Empty;
    public string EcFirmware { get; set; } = string.Empty;
    public string MeFirmware { get; set; } = string.Empty;
    public string SerialNumber { get; set; } = string.Empty;
    public string Uuid { get; set; } = string.Empty;
    public string BoardManufacturer { get; set; } = string.Empty;
    public string BoardProduct { get; set; } = string.Empty;
    public string BoardVersion { get; set; } = string.Empty;
    public string BoardSerial { get; set; } = string.Empty;
    public string CpuName { get; set; } = string.Empty;
    public string GpuNames { get; set; } = string.Empty;
    public string OsVersion { get; set; } = string.Empty;
    public string OsProduct { get; set; } = string.Empty;
    public string OsDisplayVersion { get; set; } = string.Empty;
    public string OsBuild { get; set; } = string.Empty;
    public string AcpiBridges { get; set; } = string.Empty;
    public string DchuDll { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
}


/// <summary>Static memory hardware details read once from SMBIOS/WMI.</summary>
public sealed class MemoryHardwareInfo
{
    public int Modules { get; set; }
    public int Slots { get; set; }
    public string Type { get; set; } = string.Empty;
    public int SpeedMts { get; set; }
    public double TotalGb { get; set; }
    public List<MemoryModuleInfo> ModuleDetails { get; set; } = [];
}

public sealed class MemoryModuleInfo
{
    public string Locator { get; set; } = string.Empty;
    public string BankLabel { get; set; } = string.Empty;
    public string Manufacturer { get; set; } = string.Empty;
    public string PartNumber { get; set; } = string.Empty;
    public double? CapacityGb { get; set; }
    public int? SpeedMts { get; set; }
}
