// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using ClevoOpenControl.Models;
using Microsoft.Win32;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Capability-gated hardware facade. Probe only uses read-only DCHU/OS calls; all mutating
/// operations are invoked explicitly by the user. Unsupported features remain disabled and
/// hidden by the UI.
/// </summary>
public sealed class HardwareService : IDisposable
{
    private const int AppKeyMode = 544;
    private const int AppKeySpeed = 546;
    private const int AppKeyBrightness = 547;
    private const int AppKeyEnabled = 592;
    private const int AppKeySleepEnabled = 548;
    private const int AppKeySleepTime = 549;
    private const int AppBreatheStatus = 564;
    private const int AppBreatheColor = 565;
    private const int AppBlinkStatus = 568;
    private const int AppBlinkColor = 569;
    private const int AppRippleStatus = 560;
    private const int AppRippleColor = 561;
    private const int AppFnColor = 557;
    private const int AppFadeStatus = 553;
    private const int AppFadeColor = 554;
    private const int AppPerKeyStatus = 307;

    // Power-mode fan memory slots: AppSettings page 4 offsets 70..77 (linear 1094..1101).
    // Index 0 = quiet/quiet+, 1 = power-saving, 2 = performance, 3 = entertainment.
    private const int AppFanModeSlotBase = 1094;

    private readonly SettingsService _settings;

    public HardwareService(SettingsService settings)
    {
        _settings = settings;
    }

    public OsHardwareProvider Os { get; } = new();
    public PawnIoPchTemperature Pch { get; } = new();
    public PawnIoPmtPchTemperature PmtPch { get; } = new();
    public PawnIoIntelMsr Msr { get; } = new();
    public LightBarService LightBar { get; } = new();
    public HardwareCapabilities Capabilities { get; private set; } = new();
    public bool IsInitialized { get; private set; }

    // Safe-mode state used only when --safe-mode is passed for UI development/tests.
    private PowerMode _mockMode = PowerMode.Entertainment;
    private FanMode _mockFanMode = FanMode.Custom;
    private bool _mockWinLock, _mockFnLock, _mockNoiseless;
    private bool _mockTouchpad = true, _mockCamera = true, _mockAirplane;
    private KeyboardState _mockKeyboard = new() { Effect = KeyboardEffect.Wave, Speed = 2, Brightness = 3 };
    private readonly GpuSwitchInfo _mockGpu = new()
    {
        CurrentMode = GpuMode.Hybrid, SupportsIntegrated = true, SupportsHybrid = true, SupportsDiscrete = true, SupportsDynamic = true,
    };
    private readonly ChargeModeInfo _mockCharge = new()
    {
        Enabled = false, StartPercent = 0, StopPercent = 0,
        AllowedStarts = [40, 50, 60, 70, 80, 90], AllowedStops = [50, 60, 70, 80, 90, 100],
    };

    public async Task InitializeAsync()
    {
        var caps = await Task.Run(ProbeCapabilities);
        Capabilities = caps;
        IsInitialized = true;
    }

    // ---------------------------------------------------------------------
    // Capability probing (read-only)
    // ---------------------------------------------------------------------
    private HardwareCapabilities ProbeCapabilities()
    {
        string model = Os.GetSystemModel();
        var (boardName, boardVendor) = Os.GetBoardInfo();
        string cpuName = Os.GetCpuName();
        var gpuNames = Os.GetGpuNames();
        string? discreteGpuName = gpuNames.FirstOrDefault(OsHardwareProvider.IsDiscreteGpuName);
        string? integratedGpuName = gpuNames.FirstOrDefault(n => !OsHardwareProvider.IsDiscreteGpuName(n));
        string gpuName = discreteGpuName ?? gpuNames.FirstOrDefault() ?? Os.GetGpuName();
        string? npuName = Os.FindNpuName();
        bool hasBattery = Os.HasBattery();
        bool hasBrightness = Os.TryGetBrightness(out _);
        bool hasVolume = Os.TryGetVolume(out _, out _);
        var acpiDevices = Os.GetAcpiBridgeDevices();
        bool hasWireless = Os.HasWirelessAdapter();
        double? diskTemp = Os.GetDiskTemperatureC();
        double? thermalTemp = Os.GetThermalZoneTemperatureC();
        bool nvidia = Os.TryGetNvidiaTelemetry(out var gpuUsage, out var gpuClock, out var gpuTemp, out var gpuPower, out var gpuMemUsed, out var gpuMemTotal);
        bool hasNpuUsage = npuName is not null && Os.TryGetNpuUsagePercent().HasValue;

        if (AppEnvironment.IsSafeMode)
        {
            return new HardwareCapabilities
            {
                IsSafeMode = true,
                HasDchu = true,
                HasCcdchuService = true,
                HasPawnIo = true,
                HasPowerModes = true,
                HasFanControl = true,
                FanCount = 2,
                HasCpuFan = true,
                HasGpuFan = true,
                HasSystemFan = false,
                HasFanTurbo = true,
                HasNoiselessMode = true,
                HasPl1Pl2 = true,
                HasGpuSwitch = true,
                GpuIntegratedSupported = true,
                GpuHybridSupported = true,
                GpuDiscreteSupported = true,
                HasTouchpadControl = true,
                HasCameraControl = true,
                HasAirplaneControl = true,
                HasKeyboardSettings = true,
                HasMicrophone = true,
                HasFnHotkeys = true,
                KeyboardBackend = KeyboardBackend.PerKey,
                HasKeyboardLed = true,
                HasPerKeyCustomColors = true,
                HasLightBar = true,
                HasKeyboardSleepTimer = true,
                HasBattery = true,
                HasBatteryChargeMode = true,
                HasBatteryChargePower = true,
                HasBrightness = true,
                HasBlueLightFilter = true,
                HasVolume = true,
                HasCpuTemperature = true,
                HasCpuPower = true,
                HasGpuTemperature = true,
                HasGpuPower = true,
                HasDiscreteGpu = true,
                HasIntegratedGpu = true,
                IntegratedGpuName = integratedGpuName ?? "Intel(R) Arc(TM) Graphics",
                DiscreteGpuName = discreteGpuName ?? gpuName,
                HasNpu = npuName is not null,
                HasNpuUsage = hasNpuUsage,
                HasMemoryTemperature = true,
                HasDiskTemperature = true,
                HasPchTemperature = true,
                NpuName = npuName,
                AcpiDevices = acpiDevices,
                Model = model,
                BoardName = boardName,
                BoardVendor = boardVendor,
                CpuName = cpuName,
                GpuName = gpuName,
                Notes = "Safe mode (hardware writes disabled)",
            };
        }

        bool hasDchu = DchuProtocol.TryGetBuffer(12, out var buf12);
        byte[] buf13 = new byte[256];
        bool hasFanInfo = DchuProtocol.TryGetBuffer(13, out buf13);
        if (!hasDchu && hasFanInfo) hasDchu = true;
        if (!hasDchu && !hasFanInfo) buf12 = new byte[256];

        // Live BIOS capability packet: SetDCHU_DataEx(4) with request byte 0 = 8.
        // Never rely on the cached page 7 AppSettings copy.
        byte[]? cap = DchuProtocol.TryGetCapabilities(out var liveCap) ? liveCap : null;
        bool extendedCap = cap is not null && cap[0] == 1;

        // Fan telemetry package 12: CPU temp at [18], GPU1 at [21], GPU2 at [24], SYS at [40].
        double? ecCpuTemp = PlausibleTemp(buf12[18]);
        double? ecGpuTemp = PlausibleTemp(buf12[21]);
        double? ecSysTemp = PlausibleTemp(buf12[40]);

        // Keyboard type / LED capabilities (CC 4.0 cmd 13 layout).
        int kbType = hasFanInfo ? buf13[15] : 0;
        if (kbType is 3 or 19 or 35 or 51 or 243) kbType = 3;
        bool perKey = hasDchu && DchuProtocol.TryReadAppLinear(AppPerKeyStatus, 1, out var pk) && pk[0] == 0;
        bool multiZone = !perKey && kbType != 0 && hasDchu && DchuProtocol.TryReadAppLinear(AppKeyMode, 1, out _);
        if (kbType == 3 && !perKey && hasDchu) perKey = true;
        KeyboardBackend backend = (kbType == 3 || perKey) ? KeyboardBackend.PerKey
            : multiZone ? KeyboardBackend.MultiZone : KeyboardBackend.None;
        bool perKeyCustom = backend == KeyboardBackend.PerKey && PerKeyHidService.IsPresent();

        // Light bar: extended capability bit cap[23] & 0x80 (_000F_2004), CC hotkey flag
        // or the dedicated 048D:8911 / usage FF89:00CD HID collection.
        bool lightBar = cap is not null && extendedCap && (cap[23] & 0x80) != 0;
        lightBar |= ReadCcHotkeyFlag("SupportLightbar") || LightBarService.IsHardwarePresent();

        // Fan channels: cmd13[12] = FANQ count (1..4), cmd13[50] = presence bitmask
        // (bit0 CPU, bit1 GPU1, bit2 GPU2, bit3 SYS fan).
        int fanCount = hasFanInfo && buf13[12] is >= 1 and <= 4 ? buf13[12] : 2;
        int fanMask = hasFanInfo ? buf13[50] : 0;
        int presentFans = fanMask != 0 ? Enumerable.Range(0, 4).Count(i => (fanMask & (1 << i)) != 0) : fanCount;
        if (presentFans > 0) fanCount = presentFans;
        bool hasCpuFan, hasGpuFan, hasSystemFan;
        if (fanMask != 0)
        {
            hasCpuFan = (fanMask & 1) != 0;
            hasGpuFan = (fanMask & 2) != 0;
            hasSystemFan = (fanMask & 8) != 0;
        }
        else
        {
            hasCpuFan = fanCount >= 1;
            hasGpuFan = fanCount >= 2;
            hasSystemFan = fanCount >= 4;
        }
        bool fanControl = hasDchu && (hasFanInfo ? (fanMask != 0 || buf13[12] is >= 1 and <= 4) : buf12[2] != 0 || buf12[3] != 0 || buf12[16] != 0);

        // Turbo fan capability: page 4 offset 4 = 5 (MaxQ), offset 8 = Turbo enabled, or
        // package cmd4/sub1 [1,11,...] turbo duty readback.
        bool fanTurbo = false;
        if (fanControl && hasDchu)
        {
            if (DchuProtocol.TryReadApp(4, 4, 1, out var p4) && p4[0] == 5) fanTurbo = true;
            if (DchuProtocol.TryReadApp(4, 8, 1, out var p8) && p8[0] == 1) fanTurbo = true;
            if (!fanTurbo && DchuProtocol.HasPackageChannel)
            {
                var req = new byte[256];
                req[1] = 11;
                req[6] = 192;
                if (DchuProtocol.TryPackage(1, req, out var turbo) && turbo[2] != 0 && turbo[2] != 255) fanTurbo = true;
            }
        }

        bool noiselessMode = hasDchu && cap is not null && extendedCap && (cap[20] & 0x01) != 0;
        bool pl1Pl2 = hasDchu;

        bool gpuSwitchCap = cap is not null && (cap[18] & 0x01) != 0;
        bool touchpad = hasDchu && ((cap is not null && (cap[21] & 0x20) != 0) || Os.HasPrecisionTouchpad());
        bool camera = hasDchu && Os.HasCameraDevice();
        bool winFn = hasDchu && TryReadLiveKeyboard(out _);
        bool airplane = hasWireless && RadioManagementService.TryGetAirplaneMode(out _);
        bool microphone = Os.HasMicrophone();
        bool fnHotkeys = hasDchu && Os.HasOutLog();

        // Battery charge protection: firmware package sub 30 with valid candidate lists.
        ChargeModeInfo? chargeInfo = null;
        if (hasDchu && hasBattery) chargeInfo = GetChargeModeInfo();

        // PCH temperature: PawnIO signed IntelPCHThermal first, then the signed OOBMSM PMT
        // route for non-zero-bus PCH platforms (Arrow Lake-HX), then EC SYS sensor fallback.
        bool pchPawnIo = Pch.TryInitialize();
        bool pchPmt = !pchPawnIo && PmtPch.TryInitialize();
        bool pchFallback = ecSysTemp.HasValue;
        bool hasPch = pchPawnIo || pchPmt || pchFallback;

        // CPU temperature and package power are read through PawnIO IntelMSR first; the EC/thermal zone
        // readings are only a capability fallback.
        bool msrInit = Msr.TryInitialize();
        bool msrCpuTemp = msrInit && Msr.TryReadCpuTemperature(out _);
        bool msrCpuPower = msrInit && Msr.TryProbePackageEnergy();
        bool cpuTempAvailable = msrCpuTemp || thermalTemp.HasValue || ecCpuTemp.HasValue;
        bool gpuTempAvailable = nvidia && gpuTemp.HasValue || ecGpuTemp.HasValue;

        return new HardwareCapabilities
        {
            IsSafeMode = false,
            HasDchu = hasDchu,
            HasCcdchuService = ComponentHealth.HasCcdchuService(),
            HasPawnIo = PawnIoDevice.IsPresent(),
            HasPowerModes = hasDchu,
            HasFanControl = fanControl,
            FanCount = Math.Clamp(fanCount, 1, 4),
            HasCpuFan = hasCpuFan,
            HasGpuFan = hasGpuFan,
            HasSystemFan = hasSystemFan,
            HasFanTurbo = fanTurbo,
            HasNoiselessMode = noiselessMode,
            HasPl1Pl2 = pl1Pl2,
            HasGpuSwitch = gpuSwitchCap,
            GpuIntegratedSupported = cap is not null && (cap[18] & 0x01) != 0,
            HasTouchpadControl = touchpad,
            HasCameraControl = camera,
            HasAirplaneControl = airplane,
            HasKeyboardSettings = winFn,
            HasMicrophone = microphone,
            HasFnHotkeys = fnHotkeys,
            KeyboardBackend = backend,
            HasKeyboardLed = backend != KeyboardBackend.None,
            HasPerKeyCustomColors = perKeyCustom,
            HasLightBar = hasDchu && lightBar,
            HasKeyboardSleepTimer = backend != KeyboardBackend.None,
            HasBattery = hasBattery,
            HasBatteryChargeMode = chargeInfo is not null,
            HasBatteryChargePower = hasBattery,
            HasBrightness = hasBrightness,
            HasBlueLightFilter = true,
            HasVolume = hasVolume,
            HasCpuTemperature = cpuTempAvailable,
            HasCpuPower = msrCpuPower,
            HasGpuTemperature = gpuTempAvailable,
            HasGpuPower = nvidia && gpuPower.HasValue,
            HasDiscreteGpu = discreteGpuName is not null,
            HasIntegratedGpu = integratedGpuName is not null,
            IntegratedGpuName = integratedGpuName ?? string.Empty,
            DiscreteGpuName = discreteGpuName ?? string.Empty,
            HasNpu = npuName is not null,
            HasNpuUsage = hasNpuUsage,
            HasMemoryTemperature = false,
            HasDiskTemperature = diskTemp.HasValue,
            HasPchTemperature = hasPch,
            NpuName = npuName,
            AcpiDevices = acpiDevices,
            Model = model,
            BoardName = boardName,
            BoardVendor = boardVendor,
            CpuName = cpuName,
            GpuName = gpuName,
            Notes = hasDchu ? string.Empty : "Insyde ACPI bridge not detected",
        };
    }

    private static double? PlausibleTemp(byte value) => value is > 5 and < 115 ? value : null;

    private static bool ReadCcHotkeyFlag(string name)
    {
        try { return Convert.ToString(Registry.CurrentUser.OpenSubKey(@"Software\hotkey")?.GetValue(name)) == "1"; }
        catch { return false; }
    }

    private static string? ReadCcRegistry(string subKey, string value)
    {
        try { return Registry.CurrentUser.OpenSubKey(subKey)?.GetValue(value)?.ToString(); }
        catch { return null; }
    }

    // ---------------------------------------------------------------------
    // Power modes + linked fan mode
    // ---------------------------------------------------------------------
    public PowerMode GetPowerMode()
    {
        if (AppEnvironment.IsSafeMode) return _mockMode;
        if (DchuProtocol.TryReadApp(1, 1, 1, out var data))
            return PowerModeExtensions.FromHardware(data[0]);
        return PowerMode.Entertainment;
    }

    public bool SetPowerMode(PowerMode mode)
    {
        if (AppEnvironment.IsSafeMode) { _mockMode = mode; return true; }
        byte value = mode.ToHardware();
        bool ok = DchuProtocol.WriteAppByte(1, 1, value);
        uint payload = value;
        if (mode == PowerMode.Performance)
        {
            // FnKey service ORs optional low-refresh / turbo bits into DCHU command 121/25.
            if (DchuProtocol.TryReadAppLinear(288, 1, out var x288) && x288[0] == 1) payload |= 0x80;
            if (DchuProtocol.TryReadAppLinear(1032, 1, out var x1032) && x1032[0] == 1) payload |= 0x40;
        }
        bool ok2 = DchuProtocol.SetSubCommand(121, 25, payload);
        return ok || ok2;
    }

    private static int FanSlotAddress(PowerMode mode) => mode switch
    {
        PowerMode.Performance => AppFanModeSlotBase + 2,
        PowerMode.Entertainment => AppFanModeSlotBase + 3,
        _ => AppFanModeSlotBase,
    };

    public static bool IsFanModeAllowed(PowerMode powerMode, FanMode fanMode) => powerMode switch
    {
        PowerMode.Performance => fanMode is FanMode.Auto or FanMode.Max or FanMode.Custom or FanMode.MaxQ,
        PowerMode.Entertainment => fanMode is FanMode.Auto or FanMode.Silent or FanMode.Max or FanMode.Custom,
        _ => fanMode is FanMode.Auto or FanMode.Max or FanMode.Custom,
    };

    /// <summary>
    /// Returns the fan mode linked to a power mode. Prefers the firmware per-mode slot
    /// (AppSettings page 4 offsets 70..73 as written by FnKey) and falls back to local
    /// settings; unsupported combinations resolve to Automatic.
    /// </summary>
    public FanMode GetLinkedFanMode(PowerMode powerMode)
    {
        FanMode saved = _settings.Current.FanModeByPowerMode.Get(powerMode);
        if (!AppEnvironment.IsSafeMode && DchuProtocol.TryReadAppLinear(FanSlotAddress(powerMode), 1, out var slot))
        {
            byte value = slot[0];
            // FnKey stores full speed as 0 (automatic); 0xFF means uninitialised.
            if (value != 0xFF && value != 1 && Enum.IsDefined(typeof(FanMode), (int)value))
                saved = (FanMode)value;
        }
        if (!IsFanModeAllowed(powerMode, saved)) saved = FanMode.Auto;
        return saved;
    }

    public bool SetFanModeForPowerMode(PowerMode powerMode, FanMode fanMode)
    {
        if (!IsFanModeAllowed(powerMode, fanMode)) fanMode = FanMode.Auto;
        bool ok = SetFanMode(fanMode);
        var settings = _settings.Current;
        settings.FanModeByPowerMode.Set(powerMode, fanMode);
        if (AppEnvironment.IsSafeMode) return ok;
        byte stored = fanMode == FanMode.Max ? (byte)FanMode.Auto : (byte)fanMode;
        DchuProtocol.WriteAppLinearByte(FanSlotAddress(powerMode), stored);
        return ok;
    }

    /// <summary>Switches power mode and applies the fan mode linked to that power mode.</summary>
    public bool SetPowerModeWithLinkedFan(PowerMode mode, out FanMode appliedFan)
    {
        appliedFan = GetLinkedFanMode(mode);
        bool ok = SetPowerMode(mode);
        if (ok || AppEnvironment.IsSafeMode)
            ok &= SetFanMode(appliedFan);
        return ok;
    }

    // ---------------------------------------------------------------------
    // Fan
    // ---------------------------------------------------------------------
    public FanMode GetFanMode()
    {
        if (AppEnvironment.IsSafeMode) return _mockFanMode;
        if (DchuProtocol.TryReadApp(4, 5, 1, out var data) && Enum.IsDefined(typeof(FanMode), (int)data[0]) && data[0] != 1)
            return (FanMode)data[0];
        if (DchuProtocol.TryReadApp(4, 5, 1, out data) && data[0] == 1)
            return FanMode.Max;
        return FanMode.Auto;
    }

    public bool SetFanMode(FanMode mode)
    {
        if (AppEnvironment.IsSafeMode) { _mockFanMode = mode; return true; }
        bool ok = DchuProtocol.WriteAppByte(4, 5, (byte)mode);
        ok |= DchuProtocol.SetSubCommand(121, 1, (uint)mode);
        return ok;
    }

    /// <summary>Direct fan duty override used by the low-latency custom fan scheduler.</summary>
    public bool ApplyManualFanDuty(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasFanControl) return false;
        int normalized = (int)Math.Round(255.0 * percent / 100.0);
        bool ok = DchuProtocol.SetSubCommand(121, 14, (uint)normalized);
        ok |= DchuProtocol.WriteAppByte(4, 7, (byte)percent);
        return ok;
    }

    /// <summary>Reads the Noiseless (quiet fan) flag stored in AppSettings page 4 offset 9.</summary>
    public bool TryReadNoiselessMode(out bool enabled)
    {
        enabled = false;
        if (AppEnvironment.IsSafeMode) { enabled = _mockNoiseless; return true; }
        if (!DchuProtocol.TryReadApp(4, 9, 1, out var data)) return false;
        enabled = data[0] != 0;
        return true;
    }

    /// <summary>
    /// Enables or disables CC's Noiseless mode (same sequence as CC 4.0):
    /// package 4 [55, 8/0] (PD power level), AppSettings 4/9 = 1/0, fan mode Auto, refresh package [54].
    /// </summary>
    public bool SetNoiselessMode(bool enabled)
    {
        if (AppEnvironment.IsSafeMode) { _mockNoiseless = enabled; return true; }
        if (!Capabilities.HasFanControl) return false;
        var request = new byte[256];
        request[0] = 55;
        request[1] = enabled ? (byte)8 : (byte)0;
        bool ok = DchuProtocol.TryPackage(55, request, out _);
        ok |= DchuProtocol.WriteAppByte(4, 9, enabled ? (byte)1 : (byte)0);
        ok |= DchuProtocol.WriteAppLinearByte(1029, 0); // fan mode = Auto
        DchuProtocol.TryPackage(54, null, out _);
        return ok;
    }

    private static int RpmFromCounter(int counter)
    {
        if (counter <= 0) return 0;
        double rpm = 60.0 / (5.565217391304348E-05 * counter) * 2.0;
        if (double.IsNaN(rpm) || double.IsInfinity(rpm) || rpm < 0 || rpm > 20000) return 0;
        return (int)Math.Round(rpm, MidpointRounding.ToEven);
    }

    public FanStatus GetFanStatus()
    {
        if (AppEnvironment.IsSafeMode)
        {
            return new FanStatus
            {
                Fan1Rpm = 1850, Fan2Rpm = 1720, Fan3Rpm = 0, Fan4Rpm = 0,
                Fan1Duty = 48, Fan2Duty = 45,
                CpuTemperatureC = 54, GpuTemperatureC = 46, SysTemperatureC = 45,
            };
        }
        if (!DchuProtocol.TryGetBuffer(12, out var b)) return new FanStatus();
        return new FanStatus
        {
            Fan1Rpm = RpmFromCounter((b[2] << 8) | b[3]),
            Fan2Rpm = RpmFromCounter((b[4] << 8) | b[5]),
            Fan3Rpm = RpmFromCounter((b[6] << 8) | b[7]),
            Fan4Rpm = RpmFromCounter((b[36] << 8) | b[37]),
            Fan1Duty = b[16],
            Fan2Duty = b[19],
            Fan3Duty = b[22],
            Fan4Duty = b[38],
            CpuTemperatureC = PlausibleTemp(b[18]),
            GpuTemperatureC = PlausibleTemp(b[21]),
            Gpu2TemperatureC = PlausibleTemp(b[24]),
            SysTemperatureC = PlausibleTemp(b[40]),
        };
    }

    /// <summary>Returns PCH temperature from PawnIO (thermal PCI/PMT), or EC SYS sensor fallback.</summary>
    public bool TryReadPchTemperature(out double temperatureC, out string source)
    {
        if (AppEnvironment.IsSafeMode)
        {
            temperatureC = 45;
            source = "Safe mode";
            return true;
        }
        if (Pch.TryRead(out temperatureC, out source))
            return true;
        if (PmtPch.TryRead(out temperatureC, out source))
            return true;
        var ec = PlausibleTemp(DchuProtocol.TryGetBuffer(12, out var b) ? b[40] : (byte)0);
        if (ec.HasValue)
        {
            temperatureC = ec.Value;
            source = "EC SYS sensor";
            return true;
        }
        source = string.Empty;
        return false;
    }

    /// <summary>Reads CPU temperature through PawnIO IntelMSR first, then the OS thermal zone.</summary>
    public bool TryReadCpuTemperature(out double temperatureC)
    {
        temperatureC = 0;
        if (AppEnvironment.IsSafeMode) { temperatureC = 54; return true; }
        if (Msr.TryReadCpuTemperature(out temperatureC)) return true;
        var tz = Os.GetThermalZoneTemperatureC();
        if (tz.HasValue && tz.Value is > 5 and < 115)
        {
            temperatureC = tz.Value;
            return true;
        }
        return false;
    }

    /// <summary>Reads CPU package power from the RAPL energy counter through PawnIO IntelMSR.</summary>
    public bool TryReadCpuPower(out double watts)
    {
        watts = 0;
        if (AppEnvironment.IsSafeMode) { watts = 42; return true; }
        return Msr.TryReadPackagePower(out watts);
    }

    private sealed class RawFanTable
    {
        public byte[] Bytes { get; init; } = new byte[112];
        public int MaxRpm => (Bytes[8] << 8) | Bytes[9];
        public int TurboMaxRpm => (Bytes[12] << 8) | Bytes[13];
    }

    /// <summary>Reads fan tables on explicit user request (fan curve panel).</summary>
    public Dictionary<int, FanCurve>? ReadFanCurves()
    {
        if (AppEnvironment.IsSafeMode)
        {
            var mock = new Dictionary<int, FanCurve>();
            for (int i = 0; i < Capabilities.FanCount; i++) mock[i] = new FanCurve();
            return mock;
        }
        var tables = ReadFanTablesRaw();
        if (tables is null) return null;
        var result = new Dictionary<int, FanCurve>();
        for (int i = 0; i < 4; i++)
        {
            var t = tables[i];
            if (t is null || !IsValidTable(t.Bytes)) continue;
            var curve = new FanCurve();
            int max = t.MaxRpm > 0 ? t.MaxRpm : 4000;
            for (int j = 0; j < FanCurve.PointCount; j++)
            {
                int temp = t.Bytes[32 + j];
                int dutyRpm = (t.Bytes[42 + j * 2] << 8) | t.Bytes[43 + j * 2];
                if (temp == 0 && dutyRpm == 0)
                {
                    curve.Points[j] = FanCurve.CreateDefaultPoints()[j];
                    continue;
                }
                curve.Points[j] = new FanCurvePoint
                {
                    Temperature = Math.Clamp(temp, 0, 120),
                    Duty = Math.Clamp((int)Math.Round(dutyRpm * 100.0 / max), 0, 100),
                };
            }
            result[i] = curve;
        }
        return result.Count > 0 ? result : null;
    }

    private RawFanTable?[]? ReadFanTablesRaw()
    {
        if (!DchuProtocol.TryPackage(40, null, out var f12)) return null;
        byte[] f34 = new byte[256];
        if (Capabilities.FanCount >= 3) DchuProtocol.TryPackage(42, null, out f34);
        var result = new RawFanTable?[4];
        if (IsValidTable(f12, 0)) result[0] = new RawFanTable { Bytes = f12[..112] };
        if (IsValidTable(f12, 128)) result[1] = new RawFanTable { Bytes = f12.Skip(128).Take(112).ToArray() };
        if (IsValidTable(f34, 0)) result[2] = new RawFanTable { Bytes = f34[..112] };
        if (IsValidTable(f34, 128)) result[3] = new RawFanTable { Bytes = f34.Skip(128).Take(112).ToArray() };
        return result;
    }

    private static bool IsValidTable(byte[] data, int offset = 0) => data.Length >= offset + 112 && data[offset] != 0;
    private static bool IsValidTable(byte[] table) => table.Length >= 112 && table[0] != 0;

    /// <summary>Writes custom fan curves using the same 256-byte package layout as CC 4.0.</summary>
    public bool WriteFanCurves(IReadOnlyDictionary<int, FanCurve> curves)
    {
        if (AppEnvironment.IsSafeMode) return true;
        var raw = ReadFanTablesRaw();
        if (raw is null) return false;
        var tables = new byte[4][];
        for (int i = 0; i < 4; i++)
        {
            tables[i] = raw[i]?.Bytes.ToArray() ?? new byte[112];
            if (!curves.TryGetValue(i, out var curve)) continue;
            if (tables[i][0] == 0) continue; // not present on this device
            int max = (tables[i][8] << 8) | tables[i][9];
            if (max <= 0) max = 4000;
            for (int j = 0; j < FanCurve.PointCount; j++)
            {
                var p = curve.Points.ElementAtOrDefault(j) ?? new FanCurvePoint { Temperature = 50, Duty = 50 };
                int prevTemp = j == 0 ? 0 : tables[i][32 + j - 1];
                int temp = j == 0
                    ? Math.Clamp(p.Temperature, 0, 110)
                    : Math.Clamp(p.Temperature, Math.Min(110, prevTemp + 1), 110);
                int duty = Math.Clamp(p.Duty, 0, 100);
                int rpm = (int)Math.Round(max * duty / 100.0);
                tables[i][22 + j] = (byte)(j == 0 ? 0 : Math.Min(110, prevTemp + 1));
                tables[i][32 + j] = (byte)temp;
                tables[i][42 + j * 2] = (byte)(rpm >> 8);
                tables[i][43 + j * 2] = (byte)rpm;
                tables[i][62 + j * 2] = (byte)(rpm >> 8);
                tables[i][63 + j * 2] = (byte)rpm;
                tables[i][82 + j] = 26;
                tables[i][92 + j] = 10;
                tables[i][102 + j] = 0x61;
            }
        }

        var payload12 = new byte[256];
        Array.Copy(tables[0], 0, payload12, 16, 112);
        Array.Copy(tables[1], 0, payload12, 128, 112);
        bool ok = DchuProtocol.TryPackage(41, payload12, out _);

        bool ok2 = false;
        if (tables[2][0] != 0 || tables[3][0] != 0)
        {
            var payload34 = new byte[256];
            Array.Copy(tables[2], 0, payload34, 16, 112);
            Array.Copy(tables[3], 0, payload34, 128, 112);
            ok2 = DchuProtocol.TryPackage(43, payload34, out _);
        }
        return ok || ok2;
    }

    // ---------------------------------------------------------------------
    // PL1 / PL2 (CC 4.0 AppSettings page 6 offsets 33/37, defaults at 110/112)
    // ---------------------------------------------------------------------
    public bool TryReadPl1Pl2(out int pl1, out int pl2)
    {
        pl1 = 0; pl2 = 0;
        if (AppEnvironment.IsSafeMode) { pl1 = 55; pl2 = 90; return true; }
        if (DchuProtocol.TryReadApp(6, 33, 4, out var cur1) && DchuProtocol.TryReadApp(6, 37, 4, out var cur2))
        {
            int a = BitConverter.ToInt32(cur1, 0);
            int b = BitConverter.ToInt32(cur2, 0);
            if (a is >= 5 and <= 350 && b is >= 5 and <= 450)
            {
                pl1 = a; pl2 = b;
                return true;
            }
        }
        if (!DchuProtocol.TryReadApp(6, 110, 2, out var b1)) return false;
        if (!DchuProtocol.TryReadApp(6, 112, 4, out var b2)) return false;
        int def1 = BitConverter.ToUInt16(b1, 0);
        int def2 = BitConverter.ToInt32(b2, 0);
        if (def1 is < 5 or > 350 || def2 is < 5 or > 450) return false;
        pl1 = def1; pl2 = def2;
        return true;
    }

    public bool SetPl1Pl2(int pl1, int pl2)
    {
        if (AppEnvironment.IsSafeMode) return true;
        pl1 = Math.Clamp(pl1, 5, 250);
        pl2 = Math.Clamp(pl2, 5, 350);
        // CC 4.0 CpuocViewModel writes Int32 values to DCHU AppSettings 6/33 (PL1) and 6/37 (PL2),
        // then flags the profile as saved at 6/32.
        bool ok = DchuProtocol.TryWriteApp(6, 33, BitConverter.GetBytes(pl1));
        ok |= DchuProtocol.TryWriteApp(6, 37, BitConverter.GetBytes(pl2));
        ok |= DchuProtocol.WriteAppByte(6, 32, 1);
        return ok;
    }

    // ---------------------------------------------------------------------
    // GPU switch (package 21 read / 22 write)
    // ---------------------------------------------------------------------
    public GpuSwitchInfo? GetGpuSwitchInfo()
    {
        if (AppEnvironment.IsSafeMode) return _mockGpu;
        if (!Capabilities.HasGpuSwitch) return null;
        if (!DchuProtocol.TryPackage(21, null, out var o)) return null;
        byte current = o[0];
        byte mask = o[1];
        if (current == 0 || mask == 0) return null;
        GpuMode mode = current switch
        {
            1 => GpuMode.Integrated,
            2 => GpuMode.Discrete,
            3 => GpuMode.Hybrid,
            4 => GpuMode.Dynamic,
            _ => GpuMode.Hybrid,
        };
        return new GpuSwitchInfo
        {
            CurrentMode = mode,
            SupportsIntegrated = (mask & 0x01) != 0,
            SupportsDiscrete = (mask & 0x02) != 0,
            SupportsHybrid = (mask & 0x04) != 0,
            SupportsDynamic = (mask & 0x08) != 0,
        };
    }

    public bool SetGpuMode(GpuMode mode)
    {
        if (AppEnvironment.IsSafeMode) return true;
        byte hardware = mode switch
        {
            GpuMode.Integrated => 1,
            GpuMode.Discrete => 2,
            GpuMode.Hybrid => 3,
            GpuMode.Dynamic => 4,
            _ => 3,
        };
        var payload = new byte[2];
        payload[1] = hardware;
        return DchuProtocol.TryPackage(22, payload, out _);
    }

    // ---------------------------------------------------------------------
    // System toggles (DCHU keyboard locks, touchpad, camera, airplane)
    // ---------------------------------------------------------------------
    public (bool WinKeyLock, bool SwapWinFn, bool FnKeyLock) ReadKeyboardSettings()
    {
        if (AppEnvironment.IsSafeMode) return (_mockWinLock, false, _mockFnLock);
        if (!TryReadLiveKeyboard(out var live)) return (false, false, false);
        // live[0] Fn lock (1 = on), live[1] Win lock (2 = on), live[2] Fn/Win swap (1 = on)
        return (live[1] == 2, live[2] == 1, live[0] == 1);
    }

    private static bool TryReadLiveKeyboard(out byte[] live)
    {
        live = new byte[5];
        if (AppEnvironment.IsSafeMode) return false;
        if (!DchuProtocol.TryPackage(24, null, out var packet)) return false;
        if (packet.Take(3).Any(v => v > 2)) return false;
        Array.Copy(packet, live, 5);
        return true;
    }

    public bool WriteKeyboardSettings(bool winLock, bool swapWinFn, bool fnLock)
    {
        if (AppEnvironment.IsSafeMode) { _mockWinLock = winLock; _mockFnLock = fnLock; return true; }
        if (!TryReadLiveKeyboard(out var live)) return false;
        byte[] target = [(byte)(fnLock ? 1 : 2), (byte)(winLock ? 2 : 1), (byte)(swapWinFn ? 1 : 2)];
        // Package 25 carries five live bytes; preserve the two trailing firmware states from the snapshot.
        var request = new byte[256];
        request[1] = target[0];
        request[2] = target[1];
        request[3] = target[2];
        request[4] = live[3];
        request[5] = live[4];
        bool ok = DchuProtocol.TryPackage(25, request, out _);
        if (ok && TryReadLiveKeyboard(out var verify))
            ok = verify.Take(3).SequenceEqual(target);
        bool saved = DchuProtocol.TryWriteAppLinear(292, target);
        return ok && saved;
    }

    private static bool ReadTouchpadRegistry(out bool enabled)
    {
        enabled = false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\PrecisionTouchPad\Status");
            if (key?.GetValue("Enabled") is int value && value is 0 or 1)
            {
                enabled = value == 1;
                return true;
            }
        }
        catch { }
        return false;
    }

    public bool ReadTouchpad()
    {
        if (AppEnvironment.IsSafeMode) return _mockTouchpad;
        if (ReadTouchpadRegistry(out var enabled)) return enabled;
        if (DchuProtocol.TryReadAppLinear(266, 1, out var d)) return d[0] == 1;
        return false;
    }

    public bool SetTouchpad(bool enabled)
    {
        if (AppEnvironment.IsSafeMode) { _mockTouchpad = enabled; return true; }
        if (!SendTouchpadToggle()) return false;
        bool verified = false;
        for (int i = 0; i < 40; i++)
        {
            if (ReadTouchpadRegistry(out var current) && current == enabled) { verified = true; break; }
            Thread.Sleep(50);
        }
        if (!verified) return false;
        // Persist the Clevo preference byte; the Windows registry is only read, never written.
        DchuProtocol.WriteAppLinearByte(266, enabled ? (byte)1 : (byte)0);
        return true;
    }

    public bool ToggleTouchpad(out bool enabled)
    {
        enabled = !ReadTouchpad();
        bool ok = SetTouchpad(enabled);
        if (!ok) enabled = !enabled;
        return ok;
    }

    private static bool SendTouchpadToggle()
    {
        // Windows Precision Touchpad toggle: Ctrl+Win+F24. Refuse when modifiers or F24 are already held.
        foreach (int vk in new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C, 0x87 })
            if ((GetAsyncKeyState(vk) & 0x8000) != 0) return false;
        var inputs = new INPUT[6];
        void Add(int i, ushort vk, bool up) => inputs[i] = new INPUT
        {
            type = 1,
            ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? 0x0002u : 0u },
        };
        Add(0, 0x11, false);
        Add(1, 0x5B, false);
        Add(2, 0x87, false);
        Add(3, 0x11, true);
        Add(4, 0x5B, true);
        Add(5, 0x87, true);
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent == inputs.Length) return true;
        // Release any keys that went down when the input was partial.
        var held = new List<INPUT>();
        for (int i = 0; i < sent && i < 3; i++) held.Add(new INPUT { type = 1, ki = new KEYBDINPUT { wVk = inputs[i].ki.wVk, dwFlags = 0x0002u } });
        if (held.Count > 0) SendInput((uint)held.Count, held.ToArray(), Marshal.SizeOf<INPUT>());
        return false;
    }

    public bool ReadCamera()
    {
        if (AppEnvironment.IsSafeMode) return _mockCamera;
        if (DchuProtocol.TryReadAppLinear(262, 1, out var d)) return d[0] == 1;
        return true;
    }

    public bool SetCamera(bool enabled)
    {
        if (AppEnvironment.IsSafeMode) { _mockCamera = enabled; return true; }
        byte value = enabled ? (byte)1 : (byte)0;
        bool saved = DchuProtocol.WriteAppLinearByte(262, value);
        // DCHU command 34 (SetCCD): 4-byte little-endian 0/1 via SetDCHU_Data.
        bool command = DchuProtocol.SetSubCommand(34, 0, value);
        return command || saved;
    }

    public bool ToggleCamera(out bool enabled)
    {
        enabled = !ReadCamera();
        bool ok = SetCamera(enabled);
        if (!ok) enabled = !enabled;
        return ok;
    }

    public bool ReadAirplaneMode()
    {
        if (AppEnvironment.IsSafeMode) return _mockAirplane;
        return RadioManagementService.TryGetAirplaneMode(out var enabled) && enabled;
    }

    public bool SetAirplaneMode(bool enabled)
    {
        if (AppEnvironment.IsSafeMode) { _mockAirplane = enabled; return true; }
        return RadioManagementService.SetAirplaneMode(enabled);
    }

    public bool ToggleAirplaneMode(out bool enabled)
    {
        enabled = !ReadAirplaneMode();
        bool ok = SetAirplaneMode(enabled);
        if (!ok) enabled = !enabled;
        return ok;
    }

    public bool ToggleMicrophone(out bool muted)
    {
        muted = false;
        if (AppEnvironment.IsSafeMode) { muted = true; return true; }
        return Os.TryToggleMicrophoneMute(out muted);
    }

    /// <summary>Cycles the EC power mode: Quiet → Performance → Entertainment → Quiet.</summary>
    public bool CyclePowerMode(out PowerMode mode)
    {
        var current = GetPowerMode();
        mode = current switch
        {
            PowerMode.Quiet => PowerMode.Performance,
            PowerMode.Performance => PowerMode.Entertainment,
            _ => PowerMode.Quiet,
        };
        return SetPowerModeWithLinkedFan(mode, out _);
    }

    /// <summary>Adjusts screen brightness by a delta (used by F1/F2 hotkey events).</summary>
    public bool TryAdjustBrightness(int delta, out int brightness)
    {
        brightness = 0;
        if (AppEnvironment.IsSafeMode) { brightness = 50; return true; }
        if (!Os.TryGetBrightness(out var current)) return false;
        brightness = Math.Clamp(current + delta, 0, 100);
        return Os.TrySetBrightness(brightness);
    }

    /// <summary>Adjusts keyboard backlight brightness by a delta using the lighting backend.</summary>
    public bool TryAdjustKeyboardBrightness(int delta, out int brightness)
    {
        brightness = 0;
        if (!Capabilities.HasKeyboardLed) return false;
        if (AppEnvironment.IsSafeMode) { brightness = Math.Clamp(_mockKeyboard.Brightness + delta, 0, 4); _mockKeyboard.Brightness = brightness; return true; }
        var state = ReadKeyboardState();
        brightness = Math.Clamp(state.Brightness + delta, 0, 4);
        bool ok = SetKeyboardBrightness(brightness);
        if (ok)
        {
            var saved = _settings.Current.Keyboard;
            saved.Brightness = brightness;
            saved.Enabled = brightness > 0;
            _settings.Save();
        }
        return ok;
    }

    // Touchpad toggle input structures (WH_KEYBOARD_LL style SendInput).
    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public KEYBDINPUT ki;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    // ---------------------------------------------------------------------
    // Battery charge protection (package 30 read / 31 write)
    // ---------------------------------------------------------------------
    public ChargeModeInfo? GetChargeModeInfo()
    {
        if (AppEnvironment.IsSafeMode) return _mockCharge;
        if (!DchuProtocol.TryPackage(30, null, out var o)) return null;
        // An all-zero packet means the firmware does not provide charging protection.
        if (o.Take(48).All(b => b == 0)) return null;
        var starts = new List<int>();
        var stops = new List<int>();
        for (int i = 16; i < 32; i++) if (o[i] > 0) starts.Add(o[i]);
        for (int i = 32; i < 48; i++) if (o[i] > 0) stops.Add(o[i]);
        return new ChargeModeInfo
        {
            Enabled = o[0] == 1,
            StartPercent = o[1],
            StopPercent = o[2],
            AllowedStarts = starts,
            AllowedStops = stops,
        };
    }

    public bool SetChargeMode(BatteryChargeMode mode, int start, int stop, ChargeModeInfo? current)
    {
        if (AppEnvironment.IsSafeMode) return true;
        byte enabled;
        byte s, e;
        switch (mode)
        {
            case BatteryChargeMode.Maximum:
                enabled = 0;
                s = (byte)(current is { AllowedStarts.Count: > 0 } ? current.AllowedStarts[^1] : 100);
                if (s == 0) s = 100;
                e = 100;
                break;
            case BatteryChargeMode.Recommended:
                enabled = 1;
                s = NearestAllowed(current?.AllowedStarts, 70);
                e = NearestAllowed(current?.AllowedStops, 80);
                break;
            default:
                enabled = 1;
                s = (byte)Math.Clamp(start, 1, 99);
                e = (byte)Math.Clamp(stop, s + 1, 100);
                break;
        }
        var payload = new byte[4];
        payload[1] = enabled; // payload[0] is replaced by package sub-command 31
        payload[2] = s;
        payload[3] = e;
        if (!DchuProtocol.TryPackage(31, payload, out _)) return false;
        // Verify the firmware accepted the policy (empty/unchanged packet is failure).
        var verify = GetChargeModeInfo();
        if (verify is null) return false;
        return verify.Enabled == (enabled == 1) && verify.StartPercent == s && verify.StopPercent == e;
    }

    private static byte NearestAllowed(IReadOnlyList<int>? allowed, int target)
    {
        if (allowed is null || allowed.Count == 0) return (byte)target;
        return (byte)allowed.OrderBy(v => Math.Abs(v - target)).First();
    }

    // ---------------------------------------------------------------------
    // Keyboard / light bar (CC 4.0 protocol)
    // ---------------------------------------------------------------------
    public KeyboardState ReadKeyboardState()
    {
        var state = new KeyboardState();
        if (AppEnvironment.IsSafeMode) return CloneState(_mockKeyboard);
        if (Capabilities.KeyboardBackend != KeyboardBackend.None)
        {
            if (DchuProtocol.TryReadAppLinear(AppKeyMode, 1, out var mode))
                state.Effect = (KeyboardEffect)mode[0];
            if (DchuProtocol.TryReadAppLinear(AppKeySpeed, 1, out var speed))
            {
                // Per-key MCU stores speed as 0..2; other backends store 1..3.
                state.Speed = Capabilities.KeyboardBackend == KeyboardBackend.PerKey
                    ? Math.Clamp((int)speed[0] + 1, 1, 3)
                    : Math.Clamp((int)speed[0], 1, 3);
            }
            if (DchuProtocol.TryReadAppLinear(AppKeyBrightness, 1, out var bright) && bright[0] <= 4) state.Brightness = bright[0];
            if (DchuProtocol.TryReadAppLinear(AppKeyEnabled, 1, out var en)) state.Enabled = en[0] != 0;
            if (DchuProtocol.TryReadAppLinear(AppKeySleepEnabled, 1, out var st)) state.SleepTimerEnabled = st[0] != 0;
            if (DchuProtocol.TryReadAppLinear(AppKeySleepTime, 3, out var tm))
            {
                // AppSettings 549..551 stores hours, minutes, seconds (CC computes total seconds).
                int seconds = (tm[0] * 60 + tm[1]) * 60 + tm[2];
                state.SleepTimerSeconds = seconds >= 5 ? seconds : 30;
            }

            if (DchuProtocol.TryReadAppLinear(AppBreatheStatus, 1, out var bs)) state.BreatheCustom = bs[0] != 0;
            if (DchuProtocol.TryReadAppLinear(AppBreatheColor, 3, out var bc)) state.BreatheColor = Rgb(bc, 0);
            if (DchuProtocol.TryReadAppLinear(AppBlinkStatus, 1, out var bls)) state.BlinkCustom = bls[0] != 0;
            if (DchuProtocol.TryReadAppLinear(AppBlinkColor, 3, out var blc)) state.BlinkColor = Rgb(blc, 0);
            if (DchuProtocol.TryReadAppLinear(AppRippleStatus, 1, out var rs)) state.RippleCustom = rs[0] != 0;
            if (DchuProtocol.TryReadAppLinear(AppRippleColor, 3, out var rc)) state.RippleColor = Rgb(rc, 0);
            if (DchuProtocol.TryReadAppLinear(AppFadeStatus, 1, out var fs)) state.FadeCustom = fs[0] != 0;
            if (DchuProtocol.TryReadAppLinear(AppFadeColor, 3, out var fc)) state.FadeColor = Rgb(fc, 0);
            if (DchuProtocol.TryReadAppLinear(AppFnColor, 3, out var fnc)) state.FnColor = Rgb(fnc, 0);
            int[] zoneRegs = [597, 601, 605, 522];
            for (int i = 0; i < zoneRegs.Length; i++)
            {
                if (DchuProtocol.TryReadAppLinear(zoneRegs[i], 3, out var z)) state.ZoneColors[i] = Rgb(z, 0);
            }
        }

        // Light bar persisted state: 19-byte block at AppSettings linear 620.
        if (LightBar.TryReadPersistedState(out var lb))
        {
            state.LightBarEffect = lb[0] switch
            {
                0 => LightBarEffect.Static,
                1 => LightBarEffect.Breathe,
                2 => LightBarEffect.Wave,
                3 => LightBarEffect.Random,
                4 => LightBarEffect.Scan,
                5 => LightBarEffect.Color,
                _ => LightBarEffect.Static,
            };
            state.LightBarBrightness = lb[3];
            state.LightBarSpeed = Math.Clamp(lb[2] + 1, 1, 3);
            state.LightBarColor = PaletteIdToRgb(lb[1]);
        }
        return state;
    }

    private static int PaletteIdToRgb(byte id) => id switch
    {
        1 => 0xFF0000,
        2 => 0xFFFF00,
        3 => 0x80FF00,
        4 => 0x00FF00,
        5 => 0x00FFFF,
        6 => 0x0000FF,
        7 => 0x8000FF,
        _ => 0x0000FF,
    };

    private static KeyboardState CloneState(KeyboardState s) => new()
    {
        Effect = s.Effect, Speed = s.Speed, Brightness = s.Brightness, Enabled = s.Enabled,
        SleepTimerEnabled = s.SleepTimerEnabled, SleepTimerSeconds = s.SleepTimerSeconds,
        PerKeyColors = s.PerKeyColors.ToArray(),
        BreatheCustom = s.BreatheCustom, BreatheColor = s.BreatheColor,
        BlinkCustom = s.BlinkCustom, BlinkColor = s.BlinkColor,
        RippleCustom = s.RippleCustom, RippleColor = s.RippleColor,
        FadeCustom = s.FadeCustom, FadeColor = s.FadeColor, FnColor = s.FnColor, DefaultColor = s.DefaultColor,
        ZoneColors = [.. s.ZoneColors], LightBarEffect = s.LightBarEffect,
        LightBarBrightness = s.LightBarBrightness, LightBarSpeed = s.LightBarSpeed, LightBarColor = s.LightBarColor,
    };

    public bool SetKeyboardBrightness(int brightness)
    {
        brightness = Math.Clamp(brightness, 0, 4);
        if (AppEnvironment.IsSafeMode) { _mockKeyboard.Brightness = brightness; _mockKeyboard.Enabled = brightness > 0; return true; }
        bool ok = DchuProtocol.WriteAppLinearByte(AppKeyBrightness, (byte)brightness);
        ok |= DchuProtocol.WriteAppLinearByte(AppKeyEnabled, brightness > 0 ? (byte)1 : (byte)0);
        if (Capabilities.KeyboardBackend == KeyboardBackend.MultiZone)
        {
            var state = ReadKeyboardState();
            state.Brightness = brightness;
            state.Enabled = brightness > 0;
            ok |= WriteMultiZone(state);
        }
        return ok;
    }

    public bool SetKeyboardSpeed(int speed)
    {
        speed = Math.Clamp(speed, 1, 3);
        if (AppEnvironment.IsSafeMode) { _mockKeyboard.Speed = speed; return true; }
        byte stored = Capabilities.KeyboardBackend == KeyboardBackend.PerKey ? (byte)(speed - 1) : (byte)speed;
        return DchuProtocol.WriteAppLinearByte(AppKeySpeed, stored);
    }

    public bool SetKeyboardSleepTimer(bool enabled, int seconds)
    {
        seconds = Math.Clamp(seconds, 5, 43200);
        if (AppEnvironment.IsSafeMode) { _mockKeyboard.SleepTimerEnabled = enabled; _mockKeyboard.SleepTimerSeconds = seconds; return true; }
        bool ok = DchuProtocol.WriteAppLinearByte(AppKeySleepEnabled, enabled ? (byte)1 : (byte)0);
        ok |= DchuProtocol.WriteAppLinearBytes(AppKeySleepTime,
            (byte)(seconds / 3600), (byte)((seconds / 60) % 60), (byte)(seconds % 60));
        // CC also sends the live timer command: cmd121/sub24 = (seconds << 8) | 0xFF, 0 disables.
        uint command = enabled ? (uint)((seconds << 8) + 255) : 0u;
        ok |= DchuProtocol.SetSubCommand(121, 24, command);
        return ok;
    }

    // ---------------------------------------------------------------------
    // Per-key RGB (HID PID 8910 + AppSettings page 2/3 matrix)
    // ---------------------------------------------------------------------
    private const int AppPerKeyMatrixAddress = 640; // page 2 offset 128

    private static int PerKeyMatrixOffset(int ledIndex)
    {
        int row = ledIndex / 20;
        int col = ledIndex % 20;
        return row * 64 + col * 3 + col / 5;
    }

    /// <summary>Reads the saved 120-LED static color matrix (page2 128..255 + page3 0..255).</summary>
    public bool TryReadPerKeyColors(out int[] colors)
    {
        colors = new int[120];
        if (Capabilities.KeyboardBackend != KeyboardBackend.PerKey) return false;
        if (AppEnvironment.IsSafeMode)
        {
            colors = _mockKeyboard.PerKeyColors.ToArray();
            return true;
        }
        if (!DchuProtocol.TryReadApp(2, 128, 128, out var first) || !DchuProtocol.TryReadApp(3, 0, 256, out var second))
            return false;
        var matrix = new byte[384];
        Array.Copy(first, 0, matrix, 0, 128);
        Array.Copy(second, 0, matrix, 128, 256);
        for (int i = 0; i < 120; i++)
        {
            int offset = PerKeyMatrixOffset(i);
            colors[i] = (matrix[offset] << 16) | (matrix[offset + 1] << 8) | matrix[offset + 2];
        }
        return true;
    }

    /// <summary>
    /// Applies a per-key static color map through the HID MCU and persists the CC layout:
    /// page2[32..35] = [12 static mode, static flag, speed 0..2, brightness 0..4], page2[80] = enabled,
    /// matrix at absolute 640 with row padding row*64 + col*3 + col/5.
    /// </summary>
    public bool ApplyPerKeyCustom(int[] colors, int brightness, int speed, bool enabled)
    {
        if (colors is null || colors.Length < 120) return false;
        brightness = Math.Clamp(brightness, 0, 4);
        int speedIndex = Math.Clamp(speed - 1, 0, 2);
        if (Capabilities.KeyboardBackend != KeyboardBackend.PerKey) return false;
        if (AppEnvironment.IsSafeMode)
        {
            _mockKeyboard.Effect = KeyboardEffect.Custom;
            _mockKeyboard.Brightness = brightness;
            _mockKeyboard.Speed = speed;
            _mockKeyboard.Enabled = enabled;
            _mockKeyboard.PerKeyColors = colors.Take(120).ToArray();
            return true;
        }
        if (!Capabilities.HasPerKeyCustomColors) return false;
        using var hid = PerKeyHidService.TryOpen(out var error);
        if (hid is null)
        {
            AppEnvironment.Log("Per-key HID open failed: " + error);
            return false;
        }
        bool ok = hid.ApplyStatic(colors, brightness, speedIndex, enabled);

        byte[] settings = [12, 1, (byte)speedIndex, (byte)brightness];
        ok &= DchuProtocol.TryWriteApp(2, 32, settings);
        ok &= DchuProtocol.TryWriteApp(2, 80, [enabled ? (byte)1 : (byte)0]);
        var matrix = new byte[384];
        for (int i = 0; i < 120; i++)
        {
            int offset = PerKeyMatrixOffset(i);
            int rgb = colors[i] & 0xFFFFFF;
            matrix[offset] = (byte)((rgb >> 16) & 0xFF);
            matrix[offset + 1] = (byte)((rgb >> 8) & 0xFF);
            matrix[offset + 2] = (byte)(rgb & 0xFF);
        }
        ok &= DchuProtocol.TryWriteApp(2, 128, matrix[..128]);
        ok &= DchuProtocol.TryWriteApp(3, 0, matrix[128..]);
        return ok;
    }

    public bool ApplyKeyboardState(KeyboardState state)
    {
        if (AppEnvironment.IsSafeMode) { _mockKeyboard = CloneState(state); return true; }
        if (Capabilities.KeyboardBackend == KeyboardBackend.None) return false;
        bool ok = false;
        int effect = (int)state.Effect;

        if (Capabilities.KeyboardBackend == KeyboardBackend.PerKey)
        {
            ok |= DchuProtocol.WriteAppLinearByte(AppKeyMode, (byte)effect);
            ok |= DchuProtocol.WriteAppLinearByte(545, 0); // clear per-key static flag (page2[33])
            switch (state.Effect)
            {
                case KeyboardEffect.Breathe:
                    ok |= DchuProtocol.WriteAppLinearByte(AppBreatheStatus, state.BreatheCustom ? (byte)1 : (byte)0);
                    if (state.BreatheCustom) ok |= DchuProtocol.WriteAppLinearBytes(AppBreatheColor, RgbBytes(state.BreatheColor));
                    break;
                case KeyboardEffect.Blink:
                    ok |= DchuProtocol.WriteAppLinearByte(AppBlinkStatus, state.BlinkCustom ? (byte)1 : (byte)0);
                    if (state.BlinkCustom) ok |= DchuProtocol.WriteAppLinearBytes(AppBlinkColor, RgbBytes(state.BlinkColor));
                    break;
                case KeyboardEffect.Ripple:
                    ok |= DchuProtocol.WriteAppLinearByte(AppRippleColor, state.RippleCustom ? (byte)1 : (byte)0);
                    if (state.RippleCustom) ok |= DchuProtocol.WriteAppLinearBytes(AppRippleColor, RgbBytes(state.RippleColor));
                    break;
                case KeyboardEffect.FadeInOut:
                    ok |= DchuProtocol.WriteAppLinearByte(AppFadeStatus, state.FadeCustom ? (byte)1 : (byte)0);
                    if (state.FadeCustom) ok |= DchuProtocol.WriteAppLinearBytes(AppFadeColor, RgbBytes(state.FadeColor));
                    break;
                case KeyboardEffect.Fn:
                    ok |= DchuProtocol.WriteAppLinearBytes(AppFnColor, RgbBytes(state.FnColor));
                    break;
                case KeyboardEffect.Custom:
                    ok |= DchuProtocol.WriteAppLinearBytes(593, RgbBytes(state.DefaultColor));
                    break;
            }
        }
        else if (Capabilities.KeyboardBackend == KeyboardBackend.MultiZone)
        {
            ok |= WriteMultiZone(state);
        }
        return ok;
    }

    private bool WriteMultiZone(KeyboardState state)
    {
        // CC 4.0 multizone command: package 44, 37 bytes.
        var buf = new byte[37];
        buf[1] = (byte)MapMultiZoneEffect(state.Effect);
        buf[2] = (byte)Math.Clamp(state.Speed, 1, 3);
        if (!state.Enabled || state.Brightness == 0)
        {
            buf[16] = 0; buf[32] = 0; buf[36] = 0;
        }
        else
        {
            buf[16] = (byte)Math.Clamp(state.Brightness, 1, 4);
        }
        for (int i = 0; i < 4; i++)
        {
            var c = RgbBytes(state.ZoneColors.ElementAtOrDefault(i));
            buf[17 + i * 3] = c[0]; buf[18 + i * 3] = c[1]; buf[19 + i * 3] = c[2];
        }
        return DchuProtocol.TryPackage(44, buf, out _);
    }

    private static int MapMultiZoneEffect(KeyboardEffect effect) => effect switch
    {
        KeyboardEffect.Wave => 1,
        KeyboardEffect.Breathe => 2,
        KeyboardEffect.Random => 3,
        KeyboardEffect.Scan => 4,
        KeyboardEffect.Ripple => 5,
        KeyboardEffect.Snake => 6,
        KeyboardEffect.Custom => 7,
        _ => 0,
    };

    /// <summary>Applies light bar settings through the OEM HID light bar device.</summary>
    public bool ApplyLightBar(LightBarEffect effect, int brightness, int speed, int color)
    {
        brightness = Math.Clamp(brightness, 0, 4);
        speed = Math.Clamp(speed, 1, 3);
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasLightBar) return false;
        int firmwareMode = effect switch
        {
            LightBarEffect.Static => 0,
            LightBarEffect.Breathe => 1,
            LightBarEffect.Wave => 2,
            LightBarEffect.Random => 3,
            LightBarEffect.Scan => 4,
            LightBarEffect.Color => 5,
            _ => 0,
        };
        int colorId = LightBarService.ColorToPaletteId(color);
        return LightBar.Apply(firmwareMode, brightness, speed, colorId);
    }

    public static int MapLightBarEffect(LightBarEffect effect) => effect switch
    {
        LightBarEffect.Static => 0,
        LightBarEffect.Breathe => 1,
        LightBarEffect.Wave => 2,
        LightBarEffect.Random => 3,
        LightBarEffect.Scan => 4,
        LightBarEffect.Color => 5,
        _ => 0,
    };

    private static int Rgb(byte[] data, int offset) =>
        (data[offset] << 16) | (data[offset + 1] << 8) | data[offset + 2];

    private static byte[] RgbBytes(int rgb) =>
        [(byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF)];

    // ---------------------------------------------------------------------
    // Lock keys (synthetic key press + read-back state)
    // ---------------------------------------------------------------------
    [DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    private const uint KeyEventKeyUp = 0x0002;

    /// <summary>Sends a synthetic tap for Caps/Num/Scroll Lock so the switch toggles the OS lock state.</summary>
    public static void ToggleLockKey(byte virtualKey)
    {
        if (AppEnvironment.IsSafeMode) return;
        try
        {
            keybd_event(virtualKey, 0, 0, UIntPtr.Zero);
            keybd_event(virtualKey, 0, KeyEventKeyUp, UIntPtr.Zero);
        }
        catch (Exception ex) { AppEnvironment.Log($"Toggle lock key 0x{virtualKey:X2} failed", ex); }
    }

    public static (bool Caps, bool Num, bool Scroll) GetLockKeyStates()
    {
        bool caps = (GetKeyState(0x14) & 0x0001) != 0;
        bool num = (GetKeyState(0x90) & 0x0001) != 0;
        bool scroll = (GetKeyState(0x91) & 0x0001) != 0;
        return (caps, num, scroll);
    }

    public void Dispose()
    {
        try { Pch.Dispose(); } catch { }
        try { PmtPch.Dispose(); } catch { }
        try { Msr.Dispose(); } catch { }
        try { LightBar.Dispose(); } catch { }
    }
}
