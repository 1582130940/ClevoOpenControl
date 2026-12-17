// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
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
    public PawnIoSmbusMemoryTemperature MemoryTemp { get; } = new();
    public LightBarService LightBar { get; } = new();
    private readonly object _memoryTempGate = new();
    private volatile bool _manualFanOverride;
    private readonly object _perKeyEngineGate = new();
    private PerKeyEffectEngine? _perKeyEngine;
    private DateTime _memoryTempCheckedUtc = DateTime.MinValue;
    private double? _memoryTempCached;
    private List<MemoryTemperatureReading>? _memoryTempListCached;
    private string _memoryTempSource = string.Empty;
    public HardwareCapabilities Capabilities { get; private set; } = new();
    public bool IsInitialized { get; private set; }
    public bool HasManualFanOverride => _manualFanOverride;

    /// <summary>
    /// True when the keyboard idle-off timer has elapsed. The light bar follows the same timer
    /// (it has no independent sleep timer on X58), so UI previews pause for both together.
    /// </summary>
    public bool IsLightingAsleep
    {
        get
        {
            if (AppEnvironment.IsSafeMode) return false;
            var kb = _settings.Current.Keyboard;
            if (!kb.SleepTimerEnabled) return false;
            int seconds = Math.Clamp(kb.SleepTimerSeconds, 5, 43200);
            return LightingIdleState.IsIdle(seconds);
        }
    }

    // Safe-mode state used only when --safe-mode is passed for UI development/tests.
    private PowerMode _mockMode = PowerMode.Entertainment;
    private FanMode _mockFanMode = FanMode.Custom;
    private bool _mockWinLock, _mockFnLock, _mockNoiseless;
    private bool _mockTouchpad = true, _mockCamera = true, _mockAirplane;
    private KeyboardState _mockKeyboard = new() { Effect = KeyboardEffect.Wave, Speed = 2, Brightness = 2 };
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
        // Safe mode returns before any WMI/COM/DLL probing: pure UI preview with no hardware access.
        if (AppEnvironment.IsSafeMode)
        {
            string safeModel = "Safe mode notebook";
            string safeCpu = "Safe mode CPU";
            try
            {
                safeModel = Convert.ToString(Microsoft.Win32.Registry.GetValue(
                    @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName", null)) ?? safeModel;
                safeCpu = Convert.ToString(Microsoft.Win32.Registry.GetValue(
                    @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null)) ?? safeCpu;
            }
            catch { }
            return new HardwareCapabilities
            {
                IsSafeMode = true,
                HasDchu = true,
                HasCcdchuService = true,
                HasPawnIo = true,
                HasPowerModes = true,
                HasPowerSavingMode = true,
                PowerModeMask = 0x0F,
                HasSpeedStepControl = true,
                HasSpeedShiftControl = true,
                HasCoreUnparkControl = true,
                HasGpuPowerLimit = true,
                HasFanControl = true,
                FanCount = 2,
                HasCpuFan = true,
                HasGpuFan = true,
                HasSystemFan = false,
                HasFanTurbo = true,
                HasTurboFanSwitch = true,
                HasFanOffsetControl = true,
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
                KeyboardBackend = KeyboardBackend.PerKey,
                MultiZoneCount = 3,
                LegacyRgbKeyboard = false,
                HasLegacyRgbEffects = false,
                LegacyRgbZoneCount = 0,
                ClevoModelId = 0,
                HasClevoWmi = true,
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
                IntegratedGpuName = "Intel(R) Arc(TM) Graphics (safe mode)",
                DiscreteGpuName = "NVIDIA GeForce RTX (safe mode)",
                HasNpu = true,
                HasNpuUsage = true,
                HasMemoryTemperature = true,
                HasDiskTemperature = true,
                HasPchTemperature = true,
                NpuName = "Intel(R) AI Boost (safe mode)",
                AcpiDevices = [],
                Model = safeModel,
                BoardName = "Safe mode board",
                BoardVendor = "Safe mode",
                CpuName = safeCpu,
                GpuName = "NVIDIA GeForce RTX (safe mode)",
                Notes = "Safe mode (hardware access disabled)",
            };
        }

        // Probe independent subsystems in parallel: WMI, DCHU and PawnIO calls are mostly
        // latency-bound, so running them concurrently keeps logon fan startup fast.
        var identityTask = Task.Run(() =>
        {
            string modelValue = Os.GetSystemModel();
            var board = Os.GetBoardInfo();
            string cpuValue = Os.GetCpuName();
            var gpus = Os.GetGpuNames();
            string? npuValue = Os.FindNpuName();
            var bridges = Os.GetAcpiBridgeDevices();
            int modelId = Os.GetClevoModelId();
            return (modelValue, board.Item1, board.Item2, cpuValue, gpus, npuValue, bridges, modelId);
        });
        var deviceTask = Task.Run(() =>
        {
            bool battery = Os.HasBattery();
            bool brightness = Os.TryGetBrightness(out _);
            bool volume = Os.TryGetVolume(out _, out _);
            bool wireless = Os.HasWirelessAdapter();
            double? disk = Os.GetDiskTemperatureC();
            double? thermal = Os.GetThermalZoneTemperatureC();
            bool nv = Os.TryGetNvidiaTelemetry(out _, out _, out var gpuT, out var gpuP, out _, out _, out _, out _);
            double? npuUsage = Os.TryGetNpuUsagePercent();
            bool gpuLimit = Os.TryGetNvidiaPowerLimits(out _);
            bool clevoWmi = ClevoWmiService.IsAvailable();
            return (battery, brightness, volume, wireless, disk, thermal, nv, gpuT, gpuP, npuUsage, gpuLimit, clevoWmi);
        });
        var dchuRawTask = Task.Run(() =>
        {
            bool dchu = DchuProtocol.TryGetBuffer(12, out var b12);
            var b13 = new byte[256];
            bool fanInfo = DchuProtocol.TryGetBuffer(13, out b13);
            if (!dchu && fanInfo) dchu = true;
            if (!dchu && !fanInfo) b12 = new byte[256];
            byte[]? capValue = DchuProtocol.TryGetCapabilities(out var liveCap) ? liveCap : null;
            return (dchu, b12, b13, fanInfo, capValue);
        });
        var pawnIoTask = Task.Run(() =>
        {
            bool pchP = Pch.TryInitialize();
            bool pchM = !pchP && PmtPch.TryInitialize();
            bool msr = Msr.TryInitialize();
            bool msrTemp = msr && Msr.TryReadCpuTemperature(out _);
            bool msrPower = msr && Msr.TryProbePackageEnergy();
            bool paired = PawnIoDevice.IsPresent();
            bool ccdchu = ComponentHealth.HasCcdchuService();
            List<MemoryTemperatureReading> memReadings = [];
            MemoryTemp.TryReadAll(out memReadings);
            return (pchP, pchM, msrTemp, msrPower, paired, ccdchu, memReadings);
        });
        var policyTask = Task.Run(() =>
        {
            WindowsProcessorPolicyService.Probe(out var ss, out var sh, out var coreUnpark);
            return (ss, sh, coreUnpark);
        });
        Task.WaitAll(identityTask, deviceTask, dchuRawTask, pawnIoTask, policyTask);

        var identity = identityTask.Result;
        string model = identity.Item1;
        string boardName = identity.Item2;
        string boardVendor = identity.Item3;
        string cpuName = identity.Item4;
        var gpuNames = identity.Item5;
        string? discreteGpuName = gpuNames.FirstOrDefault(OsHardwareProvider.IsDiscreteGpuName);
        string? integratedGpuName = gpuNames.FirstOrDefault(n => !OsHardwareProvider.IsDiscreteGpuName(n));
        string gpuName = discreteGpuName ?? gpuNames.FirstOrDefault() ?? Os.GetGpuName();
        string? npuName = identity.Item6;
        var acpiDevices = identity.Item7;
        int clevoModelId = identity.Item8;
        var device = deviceTask.Result;
        bool hasBattery = device.Item1;
        bool hasBrightness = device.Item2;
        bool hasVolume = device.Item3;
        bool hasWireless = device.Item4;
        double? diskTemp = device.Item5;
        double? thermalTemp = device.Item6;
        bool nvidia = device.Item7;
        double? gpuTemp = device.Item8;
        double? gpuPower = device.Item9;
        bool hasNpuUsage = npuName is not null && device.Item10.HasValue;
        bool gpuPowerLimit = device.Item11;
        bool hasClevoWmi = device.Item12;
        var dchuRaw = dchuRawTask.Result;
        bool hasDchu = dchuRaw.Item1;
        byte[] buf12 = dchuRaw.Item2;
        byte[] buf13 = dchuRaw.Item3;
        bool hasFanInfo = dchuRaw.Item4;
        byte[]? cap = dchuRaw.Item5;
        bool extendedCap = cap is not null && cap[0] == 1;
        var pawnIo = pawnIoTask.Result;
        bool pchPawnIo = pawnIo.Item1;
        bool pchPmt = pawnIo.Item2;
        bool msrCpuTemp = pawnIo.Item3;
        bool msrCpuPower = pawnIo.Item4;
        bool hasPawnIo = pawnIo.Item5;
        bool hasCcdchuService = pawnIo.Item6;
        var memoryReadings = pawnIo.Item7;
        double? memoryTemp = memoryReadings.Count > 0 ? memoryReadings.Max(r => r.TemperatureC) : null;

        // Fan telemetry package 12: CPU temp at [18], GPU1 at [21], GPU2 at [24], SYS at [40].
        double? ecCpuTemp = PlausibleTemp(buf12[18]);
        double? ecGpuTemp = PlausibleTemp(buf12[21]);
        double? ecSysTemp = PlausibleTemp(buf12[40]);

        // Keyboard type / LED capabilities (CC 4.0 cmd 13 layout).
        int kbType = hasFanInfo ? buf13[15] : 0;
        _legacyKbType = kbType;
        if (kbType is 3 or 19 or 35 or 51 or 243) kbType = 3;
        bool perKey = hasDchu && DchuProtocol.TryReadAppLinear(AppPerKeyStatus, 1, out var pk) && pk[0] == 0;
        bool multiZone = !perKey && kbType != 0 && hasDchu && DchuProtocol.TryReadAppLinear(AppKeyMode, 1, out _);
        if (kbType == 3 && !perKey && hasDchu) perKey = true;
        KeyboardBackend backend = (kbType == 3 || perKey) ? KeyboardBackend.PerKey
            : multiZone ? KeyboardBackend.MultiZone : KeyboardBackend.None;
        bool perKeyCustom = backend == KeyboardBackend.PerKey && PerKeyHidService.IsPresent();
        int multiZoneCount = 0;
        if (backend == KeyboardBackend.MultiZone)
        {
            multiZoneCount = kbType is 7 or 23 ? 4 : 3;
            if (cap is not null && extendedCap)
            {
                if ((cap[23] & 0x08) != 0) multiZoneCount = Math.Max(multiZoneCount, 5);
                if ((cap[23] & 0x20) != 0) multiZoneCount = 6;
            }
        }
        // Legal/firmware fallback for older Clevo models (protocol references:
        // CppKeyboardColour and ClevoControlPanel): DCHU command
        // 103 carries one RGB value per zone. KB types 1/6/22/38 are single-zone RGB/15-color
        // (22 = 0x16), type 2 is a 3-zone RGB controller. Types 7/23 use the modern AppSettings
        // multi-zone package 44 path above. Only used when the modern path is unavailable.
        bool legacyRgb = false;
        bool legacyEffects = false;
        int legacyZones = 0;
        if (hasDchu && backend == KeyboardBackend.None && kbType != 0)
        {
            if (kbType is 1 or 6 or 22 or 38)
            {
                backend = KeyboardBackend.LegacySingleZone; legacyRgb = true; legacyZones = 1;
                legacyEffects = kbType is 6 or 22 or 38;
            }
            else if (kbType == 2)
            {
                backend = KeyboardBackend.LegacyMultiZone; legacyRgb = true; legacyZones = 3;
                legacyEffects = true;
            }
        }
        if (backend == KeyboardBackend.MultiZone && multiZoneCount == 0) multiZoneCount = 3;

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

        // Battery charge protection: firmware package sub 30 with valid candidate lists.
        ChargeModeInfo? chargeInfo = null;
        if (hasDchu && hasBattery) chargeInfo = GetChargeModeInfo();

        // PCH temperature: PawnIO signed IntelPCHThermal first, then the signed OOBMSM PMT
        // route for non-zero-bus PCH platforms (Arrow Lake-HX), then EC SYS sensor fallback.
        bool pchFallback = ecSysTemp.HasValue;
        bool hasPch = pchPawnIo || pchPmt || pchFallback;

        // CPU temperature and package power are read through PawnIO IntelMSR first; the EC/thermal zone
        // readings are only a capability fallback.
        bool hasFanOffset = hasDchu && DchuProtocol.TryReadApp(4, 7, 1, out _);
        bool hasTurboSwitch = hasDchu && DchuProtocol.TryReadApp(4, 8, 1, out _);
        // Power mode support comes from the live BIOS capability packet (never the stale page-7
        // cache): byte 17 low nibble is a bitmask for hardware modes 0-3. When a v1.0 packet has
        // no explicit mask, WMI16 bit0 declares the base four modes (upstream DCHU contract).
        int powerModeMask = hasDchu ? 0x0F : 0;
        if (hasDchu && cap is not null && cap.Length > 17)
        {
            int modeBits = cap[17] & 0x0F;
            if (modeBits != 0)
            {
                powerModeMask = modeBits;
            }
            else if (cap[0] == 1 && cap[1] == 0)
            {
                uint wmi82 = BitConverter.ToUInt32(cap, 2);
                uint wmi122 = BitConverter.ToUInt32(cap, 6);
                uint wmi96 = BitConverter.ToUInt16(cap, 10);
                uint wmi16 = BitConverter.ToUInt16(cap, 13);
                if (wmi82 + wmi122 + wmi96 + wmi16 != 0)
                    powerModeMask = (wmi16 & 1) != 0 ? 0x0F : 0;
                else if (DchuProtocol.TryGetInteger(16, out var legacy16))
                    powerModeMask = (legacy16 & 1) != 0 ? 0x0F : 0;
            }
        }
        bool hasPowerSaving = (powerModeMask & (1 << PowerMode.PowerSaving.ToHardware())) != 0;
        bool cpuTempAvailable = msrCpuTemp || thermalTemp.HasValue || ecCpuTemp.HasValue;
        bool gpuTempAvailable = nvidia && gpuTemp.HasValue || ecGpuTemp.HasValue;

        // Extended modules: CPU power policies via Windows (safe, no raw MSR writes) and the
        // GPU board limit through read-only nvidia-smi probing (both completed in parallel above).
        bool speedStep = policyTask.Result.ss;
        bool speedShift = policyTask.Result.sh;
        bool coreUnpark = policyTask.Result.coreUnpark;
        if (memoryTemp.HasValue)
        {
            lock (_memoryTempGate)
            {
                _memoryTempCached = memoryTemp;
                _memoryTempListCached = memoryReadings;
                _memoryTempSource = $"PawnIO SMBus (SPD5118 ×{memoryReadings.Count})";
                _memoryTempCheckedUtc = DateTime.UtcNow;
            }
        }

        return new HardwareCapabilities
        {
            IsSafeMode = false,
            HasDchu = hasDchu,
            HasCcdchuService = hasCcdchuService,
            HasPawnIo = hasPawnIo,
            HasPowerModes = hasDchu,
            HasPowerSavingMode = hasPowerSaving,
            PowerModeMask = powerModeMask,
            HasSpeedStepControl = speedStep,
            HasSpeedShiftControl = speedShift,
            HasCoreUnparkControl = coreUnpark,
            HasGpuPowerLimit = gpuPowerLimit,
            HasFanControl = fanControl,
            FanCount = Math.Clamp(fanCount, 1, 4),
            HasCpuFan = hasCpuFan,
            HasGpuFan = hasGpuFan,
            HasSystemFan = hasSystemFan,
            HasFanTurbo = fanTurbo,
            HasTurboFanSwitch = hasTurboSwitch,
            HasFanOffsetControl = hasFanOffset,
            HasNoiselessMode = noiselessMode,
            HasPl1Pl2 = pl1Pl2,
            HasGpuSwitch = gpuSwitchCap,
            GpuIntegratedSupported = cap is not null && (cap[18] & 0x01) != 0,
            HasTouchpadControl = touchpad,
            HasCameraControl = camera,
            HasAirplaneControl = airplane,
            HasKeyboardSettings = winFn,
            HasMicrophone = microphone,
            KeyboardBackend = backend,
            MultiZoneCount = multiZoneCount,
            LegacyRgbKeyboard = legacyRgb,
            HasLegacyRgbEffects = legacyEffects,
            LegacyRgbZoneCount = legacyZones,
            ClevoModelId = clevoModelId,
            HasClevoWmi = hasClevoWmi,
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
            HasMemoryTemperature = memoryTemp.HasValue,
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
        // Page 1 offset 1 is the saved/current mode read back by GetPowerMode; page 1 offset 16
        // is the AC preference. Both must be persisted before the immediate cmd121/sub25 switch.
        bool saved = DchuProtocol.WriteAppByte(1, 1, value);
        if (!saved && DchuProtocol.TryReadApp(1, 1, 1, out var check) && check[0] == value) saved = true;
        DchuProtocol.WriteAppByte(1, 16, value);
        uint payload = value;
        if (mode == PowerMode.Performance)
        {
            // FnKey service ORs optional low-refresh / turbo bits into DCHU command 121/25.
            if (DchuProtocol.TryReadAppLinear(288, 1, out var x288) && x288[0] == 1) payload |= 0x80;
            if (DchuProtocol.TryReadAppLinear(1032, 1, out var x1032) && x1032[0] == 1) payload |= 0x40;
        }
        bool command = DchuProtocol.SetSubCommand(121, 25, payload);
        if (!saved)
            AppEnvironment.Log($"Power mode {mode}: page1[1] save failed");
        if (!command)
            AppEnvironment.Log($"Power mode {mode}: cmd121/sub25 failed");
        return saved && command;
    }

    private static int FanSlotAddress(PowerMode mode) => mode switch
    {
        PowerMode.PowerSaving => AppFanModeSlotBase + 1,
        PowerMode.Performance => AppFanModeSlotBase + 2,
        PowerMode.Entertainment => AppFanModeSlotBase + 3,
        _ => AppFanModeSlotBase,
    };

    public static bool IsFanModeAllowed(PowerMode powerMode, FanMode fanMode) => powerMode switch
    {
        PowerMode.Performance => fanMode is FanMode.Auto or FanMode.Max or FanMode.Custom or FanMode.MaxQ,
        PowerMode.Entertainment => fanMode is FanMode.Auto or FanMode.Silent or FanMode.Max or FanMode.Custom,
        PowerMode.PowerSaving => fanMode is FanMode.Auto or FanMode.Silent or FanMode.Max or FanMode.Custom,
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
        if (ok) settings.FanModeByPowerMode.Set(powerMode, fanMode);
        if (AppEnvironment.IsSafeMode) return ok;
        if (ok)
        {
            byte stored = fanMode == FanMode.Max ? (byte)FanMode.Auto : (byte)fanMode;
            DchuProtocol.WriteAppLinearByte(FanSlotAddress(powerMode), stored);
        }
        return ok;
    }

    /// <summary>
    /// Switches the EC power mode together with the automatic fan mode. Each power mode has its
    /// own firmware fan profile, so a leftover Custom/Max/Silent rule would mask the mode change.
    /// </summary>
    public bool SetPowerModeWithLinkedFan(PowerMode mode, out FanMode appliedFan)
    {
        appliedFan = FanMode.Auto;
        bool modeOk = SetPowerMode(mode);
        if (!modeOk) return false;
        // SetFanMode(Auto) releases any manual PK04/C1 override and hands the channels back to
        // firmware control; the mode's remembered fan rule is also reset to Auto.
        if (SetFanModeForPowerMode(mode, FanMode.Auto))
        {
            _settings.Current.FanModeByPowerMode.Set(mode, FanMode.Auto);
        }
        else
        {
            // A rejected fan command must not turn a completed mode switch into a failure.
            AppEnvironment.Log($"Power mode {mode}: automatic fan mode was not applied");
        }
        return true;
    }

    // ---------------------------------------------------------------------
    // Fan
    // ---------------------------------------------------------------------
    /// <summary>
    /// Decodes the live EC D7 fan-mode bitmap returned by cmd13[14]:
    /// Auto 0x02, Max 0x10, Silent 0x08, MaxQ 0x01, Custom 0x04. Unknown values return null.
    /// </summary>
    private static FanMode? DecodeFanModeBits(byte bits) => bits switch
    {
        0x02 => FanMode.Auto,
        0x10 => FanMode.Max,
        0x08 => FanMode.Silent,
        0x01 => FanMode.MaxQ,
        0x04 => FanMode.Custom,
        _ => null,
    };

    /// <summary>Reads the live fan mode from cmd13[14]; false when the EC reports no known bitmap.</summary>
    public bool TryReadLiveFanMode(out FanMode mode)
    {
        mode = FanMode.Auto;
        if (AppEnvironment.IsSafeMode) { mode = _mockFanMode; return true; }
        if (!DchuProtocol.TryGetBuffer(13, out var info)) return false;
        var decoded = DecodeFanModeBits(info[14]);
        if (decoded is null) return false;
        mode = decoded.Value;
        return true;
    }

    public FanMode GetFanMode()
    {
        if (AppEnvironment.IsSafeMode) return _mockFanMode;
        if (TryReadLiveFanMode(out var live)) return live;
        // Fall back to the saved mode when this firmware does not expose cmd13[14].
        if (DchuProtocol.TryReadApp(4, 5, 1, out var data) && Enum.IsDefined(typeof(FanMode), (int)data[0]))
            return (FanMode)data[0];
        return FanMode.Auto;
    }

    /// <summary>
    /// Sets the EC fan mode. Always releases any C1 manual override first, then sends
    /// cmd121/sub1 (EC D7) and verifies the live cmd13[14] bitmap when the firmware exposes it.
    /// Firmware builds that ignore D7 (cmd13[14] stays 0x00 and duty does not move, e.g. some
    /// X58/XMG EC images) still get a working Max/MaxQ through a direct 100% C1 duty override.
    /// </summary>
    public bool SetFanMode(FanMode mode)
    {
        if (AppEnvironment.IsSafeMode) { _mockFanMode = mode; return true; }
        if (!Enum.IsDefined(typeof(FanMode), mode)) return false;

        // Hand the channels back to firmware before changing the EC mode. This clears stale
        // manual C1 duties from the custom scheduler or a previous Max/MaxQ override.
        if (!RestoreFirmwareFanAuto())
            AppEnvironment.Log("Fan mode: releasing manual fan override returned failure");

        static bool accepted(FanMode live, FanMode wanted) =>
            live == wanted || (wanted == FanMode.Auto && live == FanMode.Silent);

        bool cmdOk = DchuProtocol.SetSubCommand(121, 1, (uint)mode);
        if (cmdOk && TryReadLiveFanMode(out var live) && !accepted(live, mode))
        {
            // The EC applied the previous mode; give it time to update cmd13[14] and retry once.
            bool verified = false;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 400)
            {
                Thread.Sleep(50);
                if (TryReadLiveFanMode(out live) && accepted(live, mode)) { verified = true; break; }
            }
            if (!verified)
            {
                cmdOk = DchuProtocol.SetSubCommand(121, 1, (uint)mode);
                if (cmdOk)
                {
                    Thread.Sleep(120);
                    if (TryReadLiveFanMode(out live) && !accepted(live, mode))
                    {
                        AppEnvironment.Log($"Fan mode verification failed: requested={mode}, live={live}");
                        cmdOk = false;
                    }
                }
            }
        }

        bool overrideOk = true;
        if (mode is FanMode.Max or FanMode.MaxQ && Capabilities.HasFanControl)
        {
            // On ECs where the D7 fan-mode command is a no-op, Max/MaxQ must still change
            // fan speed. A 100% PK04/C1 override is equivalent to full speed and is released
            // by RestoreFirmwareFanAuto when the user leaves the mode or exits the app.
            var duties = Enumerable.Repeat(100, Math.Clamp(Capabilities.FanCount, 1, 4)).ToArray();
            overrideOk = ApplyManualFanDuties(duties);
            AppEnvironment.Log(overrideOk
                ? $"Fan mode {mode}: applied 100% manual duty fallback"
                : $"Fan mode {mode}: manual duty fallback failed");
        }

        bool saved = DchuProtocol.WriteAppByte(4, 5, (byte)mode);
        bool effective = mode is FanMode.Max or FanMode.MaxQ ? overrideOk || cmdOk : cmdOk;
        if (!effective || !saved || !overrideOk)
            AppEnvironment.Log($"Fan mode set failed: mode={mode} cmd={cmdOk} saved={saved} override={overrideOk}");
        else
        {
            bool liveKnown = TryReadLiveFanMode(out var verified);
            AppEnvironment.Log($"Fan mode set: mode={mode} cmd={cmdOk} saved={saved} live={(liveKnown ? verified.ToString() : "unknown")} override={_manualFanOverride}");
        }
        return effective && saved && overrideOk;
    }

    /// <summary>
    /// Direct per-fan duty override used by the low-latency custom fan scheduler.
    /// Uses the SetDCHU_Data(4) PK04(1) packet with EC command 0xC1, matching
    /// ClevoFanControl: [1, fanIndex+1, rawDuty, 0, 0, 0, 0xC1, ...]. The fan offset
    /// field (AppSettings 4/7) is a separate EC setting and is never written here.
    /// </summary>
    public bool ApplyManualFanDuty(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasFanControl) return false;
        int count = Math.Clamp(Capabilities.FanCount, 1, 4);
        bool ok = true;
        for (int i = 0; i < count; i++)
        {
            var packet = new byte[256];
            packet[0] = 1;
            packet[1] = (byte)(i + 1);
            packet[2] = (byte)Math.Round(255.0 * percent / 100.0);
            packet[6] = 0xC1;
            ok &= DchuProtocol.TrySetData(4, packet, 256);
        }
        if (ok) _manualFanOverride = true;
        return ok;
    }

    /// <summary>Applies separate per-fan duties (0..100) using the PK04(1)/0xC1 direct protocol.</summary>
    public bool ApplyManualFanDuties(IReadOnlyList<int> duties)
    {
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasFanControl || duties.Count == 0) return false;
        int count = Math.Clamp(Capabilities.FanCount, 1, 4);
        bool ok = true;
        for (int i = 0; i < count; i++)
        {
            int percent = Math.Clamp(i < duties.Count ? duties[i] : duties[^1], 0, 100);
            var packet = new byte[256];
            packet[0] = 1;
            packet[1] = (byte)(i + 1);
            packet[2] = (byte)Math.Round(255.0 * percent / 100.0);
            packet[6] = 0xC1;
            ok &= DchuProtocol.TrySetData(4, packet, 256);
        }
        if (ok) _manualFanOverride = true;
        return ok;
    }

    /// <summary>Returns the fan channels to firmware-automatic control (SetDCHU_Data 0x69 mask).</summary>
    public bool RestoreFirmwareFanAuto()
    {
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasFanControl) return false;
        int count = Math.Clamp(Capabilities.FanCount, 1, 4);
        uint mask = (uint)((1 << count) - 1);
        var payload = BitConverter.GetBytes(mask);
        bool ok = DchuProtocol.TrySetData(0x69, payload, payload.Length);
        if (ok) _manualFanOverride = false;
        return ok;
    }

    public bool TryReadFanOffset(out int percent)
    {
        percent = 0;
        if (AppEnvironment.IsSafeMode) { percent = 0; return true; }
        if (!Capabilities.HasFanOffsetControl) return false;
        if (!DchuProtocol.TryReadApp(4, 7, 1, out var data) || data[0] > 100) return false;
        percent = data[0];
        return true;
    }

    /// <summary>Sets the CC fan speed offset (0..100 %) and stores it in the active power-mode slot.</summary>
    public bool SetFanOffset(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasFanOffsetControl) return false;
        uint raw = (uint)Math.Round(255.0 * percent / 100.0);
        bool ok = DchuProtocol.SetSubCommand(121, 14, raw);
        ok |= DchuProtocol.WriteAppByte(4, 7, (byte)percent);
        var mode = GetPowerMode();
        int slot = mode switch { PowerMode.PowerSaving => 1, PowerMode.Performance => 2, PowerMode.Entertainment => 3, _ => 0 };
        DchuProtocol.WriteAppLinearByte(1098 + slot, (byte)percent);
        return ok;
    }

    public bool TryReadTurboFan(out bool enabled)
    {
        enabled = false;
        if (AppEnvironment.IsSafeMode) { enabled = false; return true; }
        if (!Capabilities.HasTurboFanSwitch) return false;
        if (!DchuProtocol.TryReadApp(4, 8, 1, out var data)) return false;
        enabled = data[0] != 0;
        return true;
    }

    /// <summary>CC Turbo Fan switch (AppSettings 4/8 + power-mode command bit 0x40).</summary>
    public bool SetTurboFan(bool enabled)
    {
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasTurboFanSwitch) return false;
        bool ok = DchuProtocol.WriteAppByte(4, 8, enabled ? (byte)1 : (byte)0);
        // Re-apply the current power mode so FnKey-equivalent turbo bits are refreshed.
        ok &= SetPowerMode(GetPowerMode());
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
        // Drop any Max/MaxQ or custom-scheduler manual duty before handing control back to EC.
        RestoreFirmwareFanAuto();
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
        if (!DchuProtocol.TryGetBuffer(12, out var b))
        {
            if (Capabilities.HasClevoWmi && ClevoWmiService.TryReadFanTelemetry(out var wmi)) b = wmi;
            else return new FanStatus();
        }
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

    /// <summary>
    /// Reads DDR5 SPD5118 DIMM temperatures through PawnIO SMBus (cached for 10 seconds so
    /// telemetry polling does not hammer the SMBus). One reading per installed temperature hub.
    /// </summary>
    public bool TryReadMemoryTemperatures(out List<MemoryTemperatureReading> readings)
    {
        readings = [];
        if (AppEnvironment.IsSafeMode)
        {
            readings = [new MemoryTemperatureReading { SmbusAddress = 0x50, TemperatureC = 43 },
                        new MemoryTemperatureReading { SmbusAddress = 0x51, TemperatureC = 41 }];
            return true;
        }
        lock (_memoryTempGate)
        {
            if ((DateTime.UtcNow - _memoryTempCheckedUtc).TotalSeconds < 10)
            {
                if (_memoryTempListCached is { Count: > 0 })
                {
                    readings = new List<MemoryTemperatureReading>(_memoryTempListCached);
                    return true;
                }
                return false;
            }
            _memoryTempCheckedUtc = DateTime.UtcNow;
            if (MemoryTemp.TryReadAll(out var found) && found.Count > 0)
            {
                _memoryTempListCached = found;
                _memoryTempCached = found.Max(r => r.TemperatureC);
                _memoryTempSource = $"PawnIO SMBus (SPD5118 ×{found.Count})";
                readings = new List<MemoryTemperatureReading>(found);
                return true;
            }
            _memoryTempListCached = null;
            _memoryTempCached = null;
            _memoryTempSource = string.Empty;
            return false;
        }
    }

    /// <summary>Reads the highest DDR5 SPD5118 DIMM temperature (kept for capability probes).</summary>
    public bool TryReadMemoryTemperature(out double temperatureC, out string source)
    {
        temperatureC = 0;
        source = string.Empty;
        if (!TryReadMemoryTemperatures(out var readings) || readings.Count == 0) return false;
        temperatureC = readings.Max(r => r.TemperatureC);
        source = $"PawnIO SMBus (SPD5118 ×{readings.Count})";
        return true;
    }

    /// <summary>Reads the EC firmware version through the InsydeDCHU package channel (FnKey protocol).</summary>
    public bool TryReadEcVersion(out string version)
    {
        version = string.Empty;
        if (AppEnvironment.IsSafeMode) { version = "1.00.00"; return true; }
        return DchuProtocol.TryReadEcVersion(out version);
    }

    /// <summary>Reads Fn-lock support and state from the firmware (package subcommand 24).</summary>
    public bool TryReadFnLock(out bool supported, out bool locked)
    {
        if (AppEnvironment.IsSafeMode) { supported = true; locked = false; return true; }
        return DchuProtocol.TryReadFnLock(out supported, out locked);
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

    /// <summary>Reads per-physical-core CPU temperatures from Intel thermal MSRs; NaN marks N/A cores.</summary>
    public bool TryReadCpuCoreTemperatures(out double[] temperatures)
    {
        temperatures = [];
        if (AppEnvironment.IsSafeMode)
        {
            temperatures = [52, 54, 53, 55, 51, 56, 58, 54];
            return true;
        }
        return Msr.TryReadCpuCoreTemperatures(out temperatures);
    }

    /// <summary>Reads the current CPU core voltage from IA32_PERF_STATUS through PawnIO IntelMSR.</summary>
    public bool TryReadCpuVoltage(out double volts)
    {
        volts = 0;
        if (AppEnvironment.IsSafeMode) { volts = 1.235; return true; }
        return Msr.TryReadCpuVoltage(out volts);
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
        // [8..13]: idle RPM, max RPM, turbo max RPM (u16 big-endian each).
        public int MaxRpm => (Bytes[10] << 8) | Bytes[11];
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
                    curve.Points[j] = FanCurve.CreateControlCenterDefaultPoints()[j];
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
        byte powerModeId = GetPowerMode().ToHardware();
        for (int i = 0; i < 4; i++)
        {
            tables[i] = raw[i]?.Bytes.ToArray() ?? new byte[112];
            if (!curves.TryGetValue(i, out var curve)) continue;
            if (tables[i][0] == 0) continue; // not present on this device
            // Fan-key layout: table[0] identifies the fan channel and the active power mode
            // profile (128 + fanIndex * 16 + hardwarePowerMode).
            tables[i][0] = (byte)(128 + i * 16 + powerModeId);
            // Max RPM lives at [10..11]; [8..9] is the idle RPM and must not be used here.
            int max = (tables[i][10] << 8) | tables[i][11];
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
    // PL1 / PL2 / PL time
    //   page 6 offsets 33/37/41: values saved by Control Center (0 = never saved)
    //   package 18 offsets 8..15 / 219: firmware defaults
    //   MSR 0x610: limits actually active on the CPU
    // ---------------------------------------------------------------------
    public const int PowerLimitMinWatts = 1;
    public const int PowerLimitMaxWatts = 330;

    /// <summary>PL time values offered by Control Center's CPU OC panel (seconds).</summary>
    public static readonly int[] PlTimeOptions = [1, 2, 3, 4, 5, 6, 7, 8, 10, 12, 14, 16, 20, 24, 28, 32, 40, 48, 56, 64, 80, 96, 112, 128];

    /// <summary>
    /// Reads the PL values saved by Control Center in DCHU AppSettings page 6. A saved
    /// value of 0 means Control Center has never stored that field; it is not an error.
    /// DCHU stores a single PL time field (page 6 offset 41) which the firmware applies to
    /// the PL1 time window; no separate PL2 time window is stored (pl2TimeSet is false).
    /// </summary>
    public bool TryReadDchuPowerState(out int pl1, out int pl2, out float pl1Time, out float pl2Time,
        out bool pl1Set, out bool pl2Set, out bool pl1TimeSet, out bool pl2TimeSet)
    {
        pl1 = pl2 = 0;
        pl1Time = pl2Time = 0;
        pl1Set = pl2Set = pl1TimeSet = pl2TimeSet = false;
        if (AppEnvironment.IsSafeMode)
        {
            pl1 = 55; pl2 = 90; pl1Time = 28;
            pl1Set = pl2Set = pl1TimeSet = true;
            return true;
        }
        if (!DchuProtocol.TryReadApp(6, 33, 4, out var b1) ||
            !DchuProtocol.TryReadApp(6, 37, 4, out var b2) ||
            !DchuProtocol.TryReadApp(6, 41, 4, out var b3)) return false;
        int a = BitConverter.ToInt32(b1, 0);
        int b = BitConverter.ToInt32(b2, 0);
        float t = BitConverter.ToSingle(b3, 0);
        if (a is >= PowerLimitMinWatts and <= PowerLimitMaxWatts) { pl1 = a; pl1Set = true; }
        if (b is >= PowerLimitMinWatts and <= PowerLimitMaxWatts) { pl2 = b; pl2Set = true; }
        if (!float.IsNaN(t) && !float.IsInfinity(t) && t is >= 1 and <= 128) { pl1Time = t; pl1TimeSet = true; }
        return true;
    }

    /// <summary>
    /// Reads the firmware default PL values from DCHU package 18: u32 LE at [8..11] and
    /// [12..15] auto-scaled from uW/mW/W, and the default PL1 time window u16 LE at [219..220].
    /// No separate PL2 time window is present in the package (pl2TimeSet is false).
    /// </summary>
    public bool TryReadDchuPowerDefaults(out int pl1, out int pl2, out float pl1Time, out float pl2Time,
        out bool pl1TimeSet, out bool pl2TimeSet)
    {
        pl1 = pl2 = 0;
        pl1Time = pl2Time = 0;
        pl1TimeSet = pl2TimeSet = false;
        if (AppEnvironment.IsSafeMode) { pl1 = 55; pl2 = 90; pl1Time = 28; pl1TimeSet = true; return true; }
        if (!DchuProtocol.TryGetBuffer(18, out var pkg) || pkg.Length < 221) return false;
        static double Scale(uint raw) => raw > 1_000_000 ? raw / 1_000_000.0 : raw > 1_000 ? raw / 1_000.0 : raw;
        int d1 = (int)Math.Round(Scale(BitConverter.ToUInt32(pkg, 8)));
        int d2 = (int)Math.Round(Scale(BitConverter.ToUInt32(pkg, 12)));
        if (d1 is >= PowerLimitMinWatts and <= PowerLimitMaxWatts) pl1 = d1;
        if (d2 is >= PowerLimitMinWatts and <= PowerLimitMaxWatts) pl2 = d2;
        int t = BitConverter.ToUInt16(pkg, 219);
        if (t is >= 1 and <= 128) { pl1Time = t; pl1TimeSet = true; }
        return pl1 > 0 || pl2 > 0 || pl1TimeSet;
    }

    /// <summary>
    /// Live package PL1/PL2 limits and time windows read from MSR 0x610 via PawnIO.
    /// Reflects the actual hardware registers rather than the cached DCHU values.
    /// </summary>
    public bool TryReadLivePl1Pl2(out double pl1, out double pl2, out double pl1Seconds, out double pl2Seconds)
    {
        pl1 = pl2 = pl1Seconds = pl2Seconds = 0;
        if (AppEnvironment.IsSafeMode) { pl1 = 55; pl2 = 90; pl1Seconds = 28; pl2Seconds = 28; return true; }
        if (!Msr.TryReadRapPowerLimits(out pl1, out pl2, out pl1Seconds, out pl2Seconds)) return false;
        if (pl1 is < PowerLimitMinWatts or > 1000 || pl2 is < PowerLimitMinWatts or > 1000) return false;
        return true;
    }

    public bool TryReadLivePl1Pl2(out double pl1, out double pl2) =>
        TryReadLivePl1Pl2(out pl1, out pl2, out _, out _);

    public bool SetPl1Pl2(int pl1, int pl2, float? plTime = null)
    {
        pl1 = Math.Clamp(pl1, PowerLimitMinWatts, PowerLimitMaxWatts);
        pl2 = Math.Clamp(pl2, PowerLimitMinWatts, PowerLimitMaxWatts);
        if (plTime.HasValue) plTime = Math.Clamp(plTime.Value, 1f, 128f);
        if (AppEnvironment.IsSafeMode)
        {
            _settings.Current.Pl1Watts = pl1;
            _settings.Current.Pl2Watts = pl2;
            return true;
        }
        // CC 4.0 CpuocViewModel writes Int32 PL1 at 6/33, Int32 PL2 at 6/37, float PL time at
        // 6/41, then flags the profile as saved at 6/32.
        bool ok = DchuProtocol.TryWriteApp(6, 33, BitConverter.GetBytes(pl1));
        ok |= DchuProtocol.TryWriteApp(6, 37, BitConverter.GetBytes(pl2));
        if (plTime.HasValue) ok |= DchuProtocol.TryWriteApp(6, 41, BitConverter.GetBytes(plTime.Value));
        ok |= DchuProtocol.WriteAppByte(6, 32, 1);
        return ok;
    }

    // ---------------------------------------------------------------------
    // CPU power policy controls (SpeedStep / Speed Shift EPP)
    // ---------------------------------------------------------------------
    public bool TryReadSpeedStep(out bool enabled)
    {
        enabled = true;
        if (!Capabilities.HasSpeedStepControl) return false;
        return WindowsProcessorPolicyService.TryReadSpeedStep(out enabled);
    }

    public bool SetSpeedStep(bool enabled)
    {
        if (!Capabilities.HasSpeedStepControl) return false;
        return WindowsProcessorPolicyService.SetSpeedStep(enabled);
    }

    public bool TryReadSpeedShiftEpp(out int ac, out int dc)
    {
        ac = dc = 0;
        if (!Capabilities.HasSpeedShiftControl) return false;
        return WindowsProcessorPolicyService.TryReadSpeedShiftEpp(out ac, out dc);
    }

    public bool SetSpeedShiftEpp(int value)
    {
        if (!Capabilities.HasSpeedShiftControl) return false;
        return WindowsProcessorPolicyService.SetSpeedShiftEpp(value);
    }

    // ---------------------------------------------------------------------
    // GPU board power limit (NVIDIA nvidia-smi)
    // ---------------------------------------------------------------------
    public bool TryGetGpuPowerLimit(out GpuPowerLimitInfo info)
    {
        info = new GpuPowerLimitInfo { CurrentW = 175, MinW = 5, MaxW = 175, DefaultW = 150, EnforcedW = 175 };
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasGpuPowerLimit) return false;
        return Os.TryGetNvidiaPowerLimits(out info);
    }

    public bool SetGpuPowerLimit(double watts)
    {
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasGpuPowerLimit) return false;
        if (!Os.TryGetNvidiaPowerLimits(out var info)) return false;
        if (watts < info.MinW || watts > info.MaxW) return false;
        return Os.SetNvidiaPowerLimit(watts);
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
        bool registryAvailable = false;
        for (int i = 0; i < 40; i++)
        {
            if (ReadTouchpadRegistry(out var current))
            {
                registryAvailable = true;
                if (current == enabled) { verified = true; break; }
            }
            else if (i >= 3)
            {
                // Without the PrecisionTouchPad status key there is nothing to read back; the
                // system hotkey was accepted, so treat the toggle as applied instead of leaving
                // the UI and OSD without feedback.
                break;
            }
            Thread.Sleep(50);
        }
        if (registryAvailable && !verified) return false;
        // Persist the Clevo preference byte; the Windows registry is only read, never written.
        DchuProtocol.WriteAppLinearByte(266, enabled ? (byte)1 : (byte)0);
        return true;
    }

    public bool ToggleTouchpad(out bool enabled)
    {
        enabled = !ReadTouchpad();
        bool ok = SetTouchpad(enabled);
        if (!ok) enabled = !enabled;
        else if (ReadTouchpadRegistry(out var current)) enabled = current;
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

    /// <summary>Modes the firmware declares in the live capability packet, in FnKey cycle order.</summary>
    public IReadOnlyList<PowerMode> GetAvailablePowerModes()
    {
        // FnKey cycles Quiet -> Performance -> Entertainment -> Power Saving and skips modes the
        // firmware does not declare in capability page 7 offset 17 low nibble (codes 0/1/2/3).
        PowerMode[] order = [PowerMode.Quiet, PowerMode.Performance, PowerMode.Entertainment, PowerMode.PowerSaving];
        int bits = Capabilities.PowerModeMask;
        var available = new List<PowerMode>();
        if (bits != 0)
        {
            foreach (var candidate in order)
            {
                // Quiet (hardware mode 0) is the base EC mode and is always offered; the
                // optional modes follow the firmware capability mask so unsupported profiles
                // (such as Power Saving on this generation) stay hidden.
                if (candidate == PowerMode.Quiet || (bits & (1 << candidate.ToHardware())) != 0)
                    available.Add(candidate);
            }
        }
        if (available.Count == 0)
        {
            // No explicit mask (older firmware / unavailable capability packet): fall back to all modes.
            foreach (var candidate in order) available.Add(candidate);
        }
        return available;
    }

    /// <summary>Cycles the EC power mode in FnKey order (Quiet, Performance, Entertainment, Power Saving).</summary>
    public bool CyclePowerMode(out PowerMode mode)
    {
        var current = GetPowerMode();
        var available = GetAvailablePowerModes();
        if (available.Count == 0) { mode = current; return false; }
        int index = -1;
        for (int i = 0; i < available.Count; i++)
            if (available[i] == current) { index = i; break; }
        mode = available[(index + 1) % available.Count];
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

    /// <summary>
    /// Sends a media key (for example VK_VOLUME_MUTE) through the system input queue so Windows
    /// performs the action and shows its own native OSD instead of a duplicated custom overlay.
    /// </summary>
    public bool SendMediaKey(ushort virtualKey)
    {
        if (AppEnvironment.IsSafeMode) return true;
        var inputs = new INPUT[2];
        inputs[0] = new INPUT { type = 1, ki = new KEYBDINPUT { wVk = virtualKey } };
        inputs[1] = new INPUT { type = 1, ki = new KEYBDINPUT { wVk = virtualKey, dwFlags = 0x0002u } };
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == inputs.Length;
    }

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

            // 0 = random/multicolor (default), 1 = custom color; uninitialised values default to random.
            if (DchuProtocol.TryReadAppLinear(AppBreatheStatus, 1, out var bs)) state.BreatheCustom = bs[0] == 1;
            if (DchuProtocol.TryReadAppLinear(AppBreatheColor, 3, out var bc)) state.BreatheColor = Rgb(bc, 0);
            if (DchuProtocol.TryReadAppLinear(AppBlinkStatus, 1, out var bls)) state.BlinkCustom = bls[0] == 1;
            if (DchuProtocol.TryReadAppLinear(AppBlinkColor, 3, out var blc)) state.BlinkColor = Rgb(blc, 0);
            if (DchuProtocol.TryReadAppLinear(AppRippleStatus, 1, out var rs)) state.RippleCustom = rs[0] == 1;
            if (DchuProtocol.TryReadAppLinear(AppRippleColor, 3, out var rc)) state.RippleColor = Rgb(rc, 0);
            if (DchuProtocol.TryReadAppLinear(AppFadeStatus, 1, out var fs)) state.FadeCustom = fs[0] == 1;
            if (DchuProtocol.TryReadAppLinear(AppFadeColor, 3, out var fc)) state.FadeColor = Rgb(fc, 0);
            if (DchuProtocol.TryReadAppLinear(AppFnColor, 3, out var fnc)) state.FnColor = Rgb(fnc, 0);
            if (Capabilities.KeyboardBackend is KeyboardBackend.MultiZone or KeyboardBackend.LegacyMultiZone)
            {
                // CC 4.0 stores six zone colors: 1-4 at 597/601/605/522, zone 5 at 539, zone 6 at 525.
                int[] zoneRegs = [597, 601, 605, 522, 539, 525];
                for (int i = 0; i < zoneRegs.Length; i++)
                {
                    if (DchuProtocol.TryReadAppLinear(zoneRegs[i], 3, out var z)) state.ZoneColors[i] = Rgb(z, 0);
                }
            }
            if (Capabilities.KeyboardBackend is KeyboardBackend.LegacySingleZone or KeyboardBackend.LegacyMultiZone)
            {
                // Legacy 15-color page-2 layout (CC30): 32 effect, 35 brightness,
                // 36-39 sleep timer, 80 power, 81..83 all-color, 84+4*i zone [flag,R,G,B].
                if (DchuProtocol.TryReadApp(2, 80, 1, out var on)) state.Enabled = on[0] != 0;
                if (DchuProtocol.TryReadApp(2, 32, 1, out var modeByte))
                    state.Effect = MapLegacyEffectFromByte(modeByte[0]);
                if (DchuProtocol.TryReadApp(2, 35, 1, out var lvl) && lvl[0] <= 4) state.Brightness = lvl[0];
                if (DchuProtocol.TryReadApp(2, 36, 4, out var timer))
                {
                    int seconds = (timer[1] * 60 + timer[2]) * 60 + timer[3];
                    state.SleepTimerEnabled = timer[0] != 0;
                    if (seconds >= 5) state.SleepTimerSeconds = seconds;
                }
                if (DchuProtocol.TryReadApp(2, 81, 3, out var allRgb)) state.DefaultColor = Rgb(allRgb, 0);
                for (int i = 0; i < 3; i++)
                {
                    if (DchuProtocol.TryReadApp(2, 84 + 4 * i, 4, out var z) && z[0] != 0)
                        state.ZoneColors[i] = (z[1] << 16) | (z[2] << 8) | z[3];
                }
            }
        }

        // Light bar persisted state (X58): 19-byte block at AppSettings linear 620:
        // [0] effect 0..5, [1] speed 1..3, [2] brightness 0..4, [3] static color, [4] scan color.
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
            state.LightBarSpeed = Math.Clamp((int)lb[1], 1, 3);
            state.LightBarBrightness = Math.Clamp((int)lb[2], 0, 4);
            byte colorId = state.LightBarEffect == LightBarEffect.Scan ? lb[4] : lb[3];
            if (colorId is >= 1 and <= 7) state.LightBarColor = PaletteIdToRgb(colorId);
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

    private bool LegacyKeyboardType6 => AppEnvironment.IsSafeMode
        ? Capabilities.KeyboardBackend == KeyboardBackend.LegacySingleZone
        : Capabilities.LegacyRgbKeyboard && _legacyKbType == 6;
    private bool LegacyKeyboardType38 => AppEnvironment.IsSafeMode
        ? false
        : Capabilities.LegacyRgbKeyboard && _legacyKbType == 38;
    private int _legacyKbType;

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

    /// <summary>
    /// Defaults: Wave effect, speed 2, brightness 2, sleep timer 30 s enabled, random multicolor
    /// for every effect that supports it, blue accent colors (Fn color red), light bar static
    /// blue at speed 2 brightness 2.
    /// </summary>
    public static KeyboardState CreateCcDefaultState() => new()
    {
        Effect = KeyboardEffect.Wave,
        Speed = 2,
        Brightness = 2,
        Enabled = true,
        SleepTimerEnabled = true,
        SleepTimerSeconds = 30,
        PerKeyColors = Enumerable.Repeat(0x0000FF, 120).ToArray(),
        BreatheCustom = false,
        BreatheColor = 0x0000FF,
        BlinkCustom = false,
        BlinkColor = 0x0000FF,
        RippleCustom = false,
        RippleColor = 0x0000FF,
        FadeCustom = false,
        FadeColor = 0x0000FF,
        FnColor = 0xFF0000,
        DefaultColor = 0x0000FF,
        ZoneColors = [0x0000FF, 0x0000FF, 0x0000FF, 0x0000FF, 0x000000, 0x000000],
        LightBarEffect = LightBarEffect.Static,
        LightBarBrightness = 2,
        LightBarSpeed = 2,
        LightBarColor = 0x0000FF,
    };

    /// <summary>Restores the keyboard to CC defaults, applies them, and persists the state.</summary>
    public KeyboardState ResetKeyboardDefaults()
    {
        var defaults = CreateCcDefaultState();
        if (Capabilities.LegacyRgbKeyboard) defaults.Effect = KeyboardEffect.Custom;
        if (Capabilities.KeyboardBackend != KeyboardBackend.None)
        {
            if (Capabilities.KeyboardBackend == KeyboardBackend.PerKey && Capabilities.HasPerKeyCustomColors &&
                !AppEnvironment.IsSafeMode)
            {
                ApplyPerKeyCustom(defaults.PerKeyColors, defaults.Brightness, defaults.Speed, enabled: true);
            }
            ApplyKeyboardState(defaults);
            // Reset every random-capable effect back to its default random multicolor mode;
            // ApplyKeyboardState only writes the status byte of the active effect.
            if (Capabilities.KeyboardBackend == KeyboardBackend.PerKey)
            {
                DchuProtocol.WriteAppLinearByte(AppBreatheStatus, 0);
                DchuProtocol.WriteAppLinearByte(AppBlinkStatus, 0);
                DchuProtocol.WriteAppLinearByte(AppRippleStatus, 0);
                DchuProtocol.WriteAppLinearByte(AppFadeStatus, 0);
            }
        }
        _settings.Current.Keyboard = CloneState(defaults);
        _settings.Save();
        return defaults;
    }

    /// <summary>Restores the light bar to the CC default static blue state.</summary>
    public bool ResetLightBarDefaults()
    {
        var defaults = CreateCcDefaultState();
        if (Capabilities.HasLightBar)
            ApplyLightBar(defaults.LightBarEffect, defaults.LightBarBrightness, defaults.LightBarSpeed, defaults.LightBarColor);
        var saved = _settings.Current.Keyboard;
        saved.LightBarEffect = defaults.LightBarEffect;
        saved.LightBarBrightness = defaults.LightBarBrightness;
        saved.LightBarSpeed = defaults.LightBarSpeed;
        saved.LightBarColor = defaults.LightBarColor;
        _settings.Save();
        return true;
    }

    public bool SetKeyboardBrightness(int brightness)
    {
        brightness = Math.Clamp(brightness, 0, 4);
        if (AppEnvironment.IsSafeMode) { _mockKeyboard.Brightness = brightness; _mockKeyboard.Enabled = brightness > 0; return true; }
        EnsureKeyboardAwake();
        StopPerKeyEffect();
        bool ok = DchuProtocol.WriteAppLinearByte(AppKeyBrightness, (byte)brightness);
        ok |= DchuProtocol.WriteAppLinearByte(AppKeyEnabled, brightness > 0 ? (byte)1 : (byte)0);
        if (Capabilities.KeyboardBackend == KeyboardBackend.PerKey)
        {
            int speedIndex = 0;
            if (DchuProtocol.TryReadAppLinear(AppKeySpeed, 1, out var sp)) speedIndex = Math.Clamp((int)sp[0], 0, 2);
            bool hidOk = TrySendPerKeyLevel(brightness, speedIndex, brightness > 0);
            ok = ok && hidOk;
        }
        else if (Capabilities.KeyboardBackend == KeyboardBackend.MultiZone)
        {
            var state = ReadKeyboardState();
            state.Brightness = brightness;
            state.Enabled = brightness > 0;
            ok |= WriteMultiZone(state);
        }
        else if (Capabilities.KeyboardBackend is KeyboardBackend.LegacySingleZone or KeyboardBackend.LegacyMultiZone)
        {
            var saved = _settings.Current.Keyboard;
            int[] colors = [saved.ZoneColors.ElementAtOrDefault(0), saved.ZoneColors.ElementAtOrDefault(1), saved.ZoneColors.ElementAtOrDefault(2)];
            var currentEffect = saved.Effect;
            ok |= ApplyLegacyRgb(colors, brightness, brightness > 0, currentEffect, saved.Speed);
        }
        return ok;
    }

    public bool SetKeyboardSpeed(int speed)
    {
        speed = Math.Clamp(speed, 1, 3);
        if (AppEnvironment.IsSafeMode) { _mockKeyboard.Speed = speed; return true; }
        EnsureKeyboardAwake();
        StopPerKeyEffect();
        byte stored = Capabilities.KeyboardBackend == KeyboardBackend.PerKey ? (byte)(speed - 1) : (byte)speed;
        bool ok = DchuProtocol.WriteAppLinearByte(AppKeySpeed, stored);
        if (Capabilities.KeyboardBackend == KeyboardBackend.PerKey)
        {
            int brightness = 0; bool enabled = true;
            if (DchuProtocol.TryReadAppLinear(AppKeyBrightness, 1, out var br)) brightness = Math.Clamp((int)br[0], 0, 4);
            if (DchuProtocol.TryReadAppLinear(AppKeyEnabled, 1, out var en)) enabled = en[0] != 0;
            bool hidOk = TrySendPerKeyLevel(brightness, speed - 1, enabled);
            ok = ok && hidOk;
        }
        return ok;
    }

    private static byte PerKeyBrightnessRaw(int brightness) => brightness switch
    {
        0 => 0,
        1 => 2,
        2 => 4,
        3 => 6,
        _ => 10,
    };

    /// <summary>Sends only the per-key brightness/speed command [9, level, speed, 0, 0].</summary>
    private bool TrySendPerKeyLevel(int brightness, int speedIndex, bool enabled)
    {
        if (!Capabilities.HasPerKeyCustomColors) return false;
        EnsureKeyboardAwake();
        using var hid = PerKeyHidService.TryOpen(out var error);
        if (hid is null)
        {
            AppEnvironment.Log("Per-key HID open failed: " + error);
            return false;
        }
        byte level = enabled ? PerKeyBrightnessRaw(Math.Clamp(brightness, 0, 4)) : (byte)0;
        byte speed = enabled ? (byte)Math.Clamp(speedIndex, 0, 2) : (byte)0;
        bool ok = hid.TrySend(9, level, speed, 0, 0);
        if (!ok) AppEnvironment.Log($"Per-key level command failed (brightness={brightness}, speed={speedIndex}, enabled={enabled})");
        return ok;
    }

    private void StopPerKeyEffect()
    {
        PerKeyEffectEngine? engine;
        lock (_perKeyEngineGate) engine = _perKeyEngine;
        try { engine?.Stop(); } catch (Exception ex) { AppEnvironment.Log("Per-key effect stop failed", ex); }
    }

    private PerKeyEffectEngine EnsurePerKeyEngine()
    {
        lock (_perKeyEngineGate)
        {
            _perKeyEngine ??= new PerKeyEffectEngine(() => IsLightingAsleep);
            return _perKeyEngine;
        }
    }

    /// <summary>Exposes the host-driven blink frame to the lighting preview for frame-accurate sync.</summary>
    public bool TryGetPerKeyBlinkFrame(out bool on, out int[] colors)
    {
        PerKeyEffectEngine? engine;
        lock (_perKeyEngineGate) engine = _perKeyEngine;
        if (engine is null)
        {
            on = false;
            colors = [];
            return false;
        }
        return engine.TryGetBlinkFrame(out on, out colors);
    }

    private bool WritePerKeyColorMatrix(int[] colors)
    {
        var matrix = new byte[384];
        for (int i = 0; i < 120 && i < colors.Length; i++)
        {
            int offset = PerKeyMatrixOffset(i);
            int rgb = colors[i] & 0xFFFFFF;
            matrix[offset] = (byte)((rgb >> 16) & 0xFF);
            matrix[offset + 1] = (byte)((rgb >> 8) & 0xFF);
            matrix[offset + 2] = (byte)(rgb & 0xFF);
        }
        bool ok = DchuProtocol.TryWriteApp(2, 128, matrix[..128]);
        ok &= DchuProtocol.TryWriteApp(3, 0, matrix[128..]);
        return ok;
    }

    /// <summary>
    /// Applies the per-key dynamic effect. MCU-native effects are sent directly as before.
    /// Blink is driven on the host with per-LED frames (matrix colours or random per-LED colours),
    /// and Ripple / FadeInOut are event-driven: a low-level keyboard hook forwards key presses to
    /// MCU commands 7/8 so the firmware animates the ripple/fade.
    /// </summary>
    private bool TryApplyPerKeyEffect(KeyboardState state)
    {
        if (!Capabilities.HasPerKeyCustomColors) return false;
        EnsureKeyboardAwake();
        StopPerKeyEffect();
        int brightness = Math.Clamp(state.Brightness, 0, 4);
        int speedIndex = Math.Clamp(state.Speed - 1, 0, 2);
        bool enabled = state.Enabled && brightness > 0;

        if (state.Effect == KeyboardEffect.Blink)
        {
            var engine = EnsurePerKeyEngine();
            bool engineOk = engine.StartBlink(state.PerKeyColors, randomPerKey: !state.BlinkCustom, brightness, state.Speed, enabled);
            AppEnvironment.Log($"Per-key blink engine {(engineOk ? "started" : "failed")}: random={!state.BlinkCustom} brightness={brightness} speed={state.Speed} enabled={enabled}");
            return engineOk;
        }

        if (state.Effect is KeyboardEffect.Ripple or KeyboardEffect.FadeInOut)
        {
            if (!enabled)
            {
                using var offHid = PerKeyHidService.TryOpen(out var offError);
                if (offHid is null)
                {
                    AppEnvironment.Log("Per-key HID open failed: " + offError);
                    return false;
                }
                return offHid.TrySend(9, 0, 0, 0, 0);
            }
            bool custom = state.Effect == KeyboardEffect.Ripple ? state.RippleCustom : state.FadeCustom;
            int color = state.Effect == KeyboardEffect.Ripple ? state.RippleColor : state.FadeColor;
            var engine = EnsurePerKeyEngine();
            bool engineOk = engine.StartReactive(state.Effect, custom, color, brightness, state.Speed, enabled);
            AppEnvironment.Log($"Per-key {state.Effect} reactive engine {(engineOk ? "started" : "failed")}: custom={custom} brightness={brightness} speed={state.Speed}");
            return engineOk;
        }

        using var hid = PerKeyHidService.TryOpen(out var error);
        if (hid is null)
        {
            AppEnvironment.Log("Per-key HID open failed: " + error);
            return false;
        }
        if (!enabled) return hid.TrySend(9, 0, 0, 0, 0);

        bool ok = true;
        switch (state.Effect)
        {
            case KeyboardEffect.Wave:
                ok = hid.TrySend(0, 4, 0, 0, 0);
                break;
            case KeyboardEffect.Breathe:
                if (state.BreatheCustom)
                {
                    var c = RgbBytes(state.BreatheColor);
                    ok = hid.TrySend(10, 170, c[0], c[1], c[2]);
                }
                else ok = hid.TrySend(10, 0, 0, 0, 0);
                break;
            case KeyboardEffect.Random:
                ok = hid.TrySend(0, 9, 0, 0, 0);
                break;
            case KeyboardEffect.Scan:
                ok = hid.TrySend(0, 10, 0, 0, 0);
                break;
            case KeyboardEffect.Snake:
                ok = hid.TrySend(0, 11, 0, 0, 0);
                break;
            case KeyboardEffect.Fn:
                ok = hid.TrySend(0, 12, 0, 0, 0);
                break;
            default:
                ok = hid.TrySend(0, 12, 0, 0, 0);
                break;
        }
        ok &= hid.TrySend(9, PerKeyBrightnessRaw(brightness), (byte)speedIndex, 0, 0);
        if (!ok) AppEnvironment.Log($"Per-key effect command failed: effect={state.Effect} brightness={brightness} speed={state.Speed}");
        return ok;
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

    /// <summary>
    /// Re-sends the saved keyboard idle-off timer command (cmd121/sub24). Besides programming
    /// the timer, this wakes the keyboard lighting MCU from its idle sleep; HID feature writes
    /// alone are ignored while the MCU is asleep (observed on X58: keyboard stays dark until
    /// this command is sent again). FnKey sends the same command at startup.
    /// </summary>
    public bool ReapplyKeyboardSleepTimer()
    {
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasKeyboardLed) return false;
        var kb = _settings.Current.Keyboard;
        int seconds = Math.Clamp(kb.SleepTimerSeconds, 5, 43200);
        uint command = kb.SleepTimerEnabled ? (uint)((seconds << 8) + 255) : 0u;
        return DchuProtocol.SetSubCommand(121, 24, command);
    }

    private void EnsureKeyboardAwake()
    {
        if (AppEnvironment.IsSafeMode) return;
        if (!Capabilities.HasKeyboardLed) return;
        try { ReapplyKeyboardSleepTimer(); } catch { }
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
        EnsureKeyboardAwake();
        StopPerKeyEffect();
        using var hid = PerKeyHidService.TryOpen(out var error);
        if (hid is null)
        {
            AppEnvironment.Log("Per-key HID open failed: " + error);
            return false;
        }
        bool ok = hid.ApplyStatic(colors, brightness, speedIndex, enabled);
        AppEnvironment.Log($"Per-key custom applied: brightness={brightness} speedIndex={speedIndex} enabled={enabled} hid={ok}");

        byte[] settings = [12, 1, (byte)speedIndex, (byte)brightness];
        ok &= DchuProtocol.TryWriteApp(2, 32, settings);
        ok &= DchuProtocol.TryWriteApp(2, 80, [enabled ? (byte)1 : (byte)0]);
        ok &= WritePerKeyColorMatrix(colors);
        return ok;
    }

    public bool ApplyKeyboardState(KeyboardState state)
    {
        if (AppEnvironment.IsSafeMode) { _mockKeyboard = CloneState(state); return true; }
        if (Capabilities.KeyboardBackend == KeyboardBackend.None) return false;
        EnsureKeyboardAwake();
        StopPerKeyEffect();
        bool ok = false;
        int effect = (int)state.Effect;

        if (Capabilities.KeyboardBackend == KeyboardBackend.PerKey)
        {
            if (state.Effect == KeyboardEffect.Custom && Capabilities.HasPerKeyCustomColors)
                return ApplyPerKeyCustom(state.PerKeyColors, state.Brightness, state.Speed, state.Enabled);

            int speedIndex = Math.Clamp(state.Speed - 1, 0, 2);
            bool appOk = true;
            appOk &= DchuProtocol.WriteAppLinearByte(AppKeyMode, (byte)effect);
            appOk &= DchuProtocol.WriteAppLinearByte(545, 0); // clear per-key static flag (page2[33])
            appOk &= DchuProtocol.WriteAppLinearByte(AppKeySpeed, (byte)speedIndex);
            appOk &= DchuProtocol.WriteAppLinearByte(AppKeyBrightness, (byte)Math.Clamp(state.Brightness, 0, 4));
            appOk &= DchuProtocol.WriteAppLinearByte(AppKeyEnabled, state.Enabled && state.Brightness > 0 ? (byte)1 : (byte)0);
            switch (state.Effect)
            {
                case KeyboardEffect.Breathe:
                    appOk &= DchuProtocol.WriteAppLinearByte(AppBreatheStatus, state.BreatheCustom ? (byte)1 : (byte)0);
                    appOk &= DchuProtocol.WriteAppLinearBytes(AppBreatheColor, RgbBytes(state.BreatheColor));
                    break;
                case KeyboardEffect.Blink:
                    appOk &= DchuProtocol.WriteAppLinearByte(AppBlinkStatus, state.BlinkCustom ? (byte)1 : (byte)0);
                    appOk &= DchuProtocol.WriteAppLinearBytes(AppBlinkColor, RgbBytes(state.BlinkColor));
                    // Blink (custom variant) blinks the per-key matrix colours; persist it.
                    if (state.BlinkCustom) appOk &= WritePerKeyColorMatrix(state.PerKeyColors);
                    break;
                case KeyboardEffect.Ripple:
                    appOk &= DchuProtocol.WriteAppLinearByte(AppRippleStatus, state.RippleCustom ? (byte)1 : (byte)0);
                    appOk &= DchuProtocol.WriteAppLinearBytes(AppRippleColor, RgbBytes(state.RippleColor));
                    break;
                case KeyboardEffect.FadeInOut:
                    appOk &= DchuProtocol.WriteAppLinearByte(AppFadeStatus, state.FadeCustom ? (byte)1 : (byte)0);
                    appOk &= DchuProtocol.WriteAppLinearBytes(AppFadeColor, RgbBytes(state.FadeColor));
                    break;
                case KeyboardEffect.Fn:
                    appOk &= DchuProtocol.WriteAppLinearBytes(AppFnColor, RgbBytes(state.FnColor));
                    break;
                case KeyboardEffect.Custom:
                    appOk &= DchuProtocol.WriteAppLinearBytes(593, RgbBytes(state.DefaultColor));
                    break;
            }
            bool hidOk = TryApplyPerKeyEffect(state);
            ok = appOk && hidOk;
            AppEnvironment.Log($"Keyboard applied: effect={state.Effect} brightness={state.Brightness} speed={state.Speed} enabled={state.Enabled} app={appOk} hid={hidOk}");
        }
        else if (Capabilities.KeyboardBackend == KeyboardBackend.MultiZone)
        {
            ok |= WriteMultiZone(state);
        }
        else if (Capabilities.KeyboardBackend is KeyboardBackend.LegacySingleZone or KeyboardBackend.LegacyMultiZone)
        {
            ok |= ApplyLegacyRgb(GetLegacyZoneColors(state), state.Brightness, state.Enabled, state.Effect, state.Speed);
        }
        return ok;
    }

    private static KeyboardEffect MapLegacyEffectFromByte(byte value) => value switch
    {
        1 => KeyboardEffect.Random,
        2 => KeyboardEffect.Breathe,
        3 => KeyboardEffect.FadeInOut, // cycle
        4 => KeyboardEffect.Wave,
        5 => KeyboardEffect.Scan,      // dance
        7 => KeyboardEffect.Blink,     // flash
        _ => KeyboardEffect.Custom,
    };

    private static byte MapLegacyEffectToByte(KeyboardEffect effect) => effect switch
    {
        KeyboardEffect.Random => 1,
        KeyboardEffect.Breathe => 2,
        KeyboardEffect.FadeInOut => 3,
        KeyboardEffect.Wave => 4,
        KeyboardEffect.Scan => 5,
        KeyboardEffect.Blink => 7,
        _ => 0,
    };

    private int[] GetLegacyZoneColors(KeyboardState state) =>
        Capabilities.KeyboardBackend == KeyboardBackend.LegacySingleZone
            ? [state.ZoneColors.ElementAtOrDefault(0)]
            : [state.ZoneColors.ElementAtOrDefault(0), state.ZoneColors.ElementAtOrDefault(1), state.ZoneColors.ElementAtOrDefault(2)];

    private bool SendLegacyKbPacket(uint rawPacket)
    {
        // Raw 4-byte little-endian SetDCHU_Data(103) packet. RawPacket low 3 bytes are the
        // payload and the top byte is the subcommand selector (0xF0/0xF1/0xF2/0xF4/0xE0/...).
        uint value = rawPacket & 0x00FFFFFF;
        byte sub = (byte)((rawPacket >> 24) & 0xFF);
        bool ok = DchuProtocol.SetSubCommand(103, sub, value);
        if (!ok && Capabilities.HasClevoWmi) ok = ClevoWmiService.TrySendKbLed(rawPacket);
        return ok;
    }

    /// <summary>
    /// Applies legacy Clevo RGB/15-color values through DCHU command 103 (0x67):
    /// 0xF0/0xF1/0xF2 zone colors, 0xF4 brightness, 0xE0 master power and effect packets.
    /// Encoding follows CC 4.0: KB type 6 uses half-range channels; other types scale blue by
    /// 200/255. Protocol cross-checked with CC 4.0, CppKeyboardColour, ClevoControlPanel and
    /// legacy 15-color keyboard protocol.
    /// </summary>
    public bool ApplyLegacyRgb(int[] colors, int brightness, bool enabled, KeyboardEffect effect = KeyboardEffect.Custom, int speed = 1)
    {
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.LegacyRgbKeyboard) return false;
        if (Capabilities.KeyboardBackend == KeyboardBackend.None) return false;
        brightness = Math.Clamp(brightness, 0, 4);
        speed = Math.Clamp(speed, 1, 3);
        bool ok = true;
        if (!enabled || brightness == 0)
        {
            ok &= SendLegacyKbPacket(0xF4000000u); // brightness 0 first (CC order)
            ok &= SendLegacyKbPacket(0xE0000007u); // master off
            _settings.Current.Keyboard.Brightness = brightness;
            _settings.Current.Keyboard.Enabled = false;
            return ok;
        }
        byte level = LegacyKeyboardType38
            ? (byte)(brightness switch { 1 => 47, 2 => 102, 3 => 155, _ => 212 })
            : (byte)(brightness switch { 1 => 47, 2 => 95, 3 => 143, _ => 191 });
        ok &= SendLegacyKbPacket(0xF4000000u | level);
        bool effectMode = Capabilities.HasLegacyRgbEffects && effect != KeyboardEffect.Custom;
        if (effectMode)
        {
            // Breathe uses the current zone colors plus the EC breathe packet.
            if (effect == KeyboardEffect.Breathe) ok &= WriteLegacyZones(colors);
            uint effectPacket = effect switch
            {
                KeyboardEffect.Random => 0x70000000u,
                KeyboardEffect.Breathe => 0x1002A000u,
                KeyboardEffect.FadeInOut => 0x33010000u | (uint)speed, // cycle
                KeyboardEffect.Wave => 0xB0000000u | (uint)speed,
                KeyboardEffect.Scan => 0x80000000u | (uint)speed,       // dance
                KeyboardEffect.Blink => 0xA0000000u | (uint)speed,      // flash
                _ => 0u,
            };
            ok &= SendLegacyKbPacket(effectPacket);
        }
        else
        {
            ok &= WriteLegacyZones(colors);
        }
        // Master power word: enable RGB controller + left/mid/right channels (0xE007B001).
        ok &= SendLegacyKbPacket(0xE007B001u);
        PersistLegacyKeyboard(colors, brightness, enabled, effect);
        return ok;
    }

    private bool WriteLegacyZones(int[] colors)
    {
        bool ok = true;
        int[] subs = Capabilities.KeyboardBackend == KeyboardBackend.LegacySingleZone ? [0xF0] : [0xF0, 0xF1, 0xF2];
        bool half = LegacyKeyboardType6;
        for (int i = 0; i < subs.Length; i++)
        {
            int rgb = colors.ElementAtOrDefault(i) & 0xFFFFFF;
            int r = (rgb >> 16) & 0xFF, g = (rgb >> 8) & 0xFF, b = rgb & 0xFF;
            uint payload;
            if (half)
            {
                payload = (uint)(((b >> 1) << 16) | ((r >> 1) << 8) | (g >> 1));
            }
            else
            {
                int scaledBlue = (int)Math.Round(200.0 / 255.0 * b);
                payload = (uint)((scaledBlue << 16) | (r << 8) | g);
            }
            ok &= SendLegacyKbPacket(((uint)subs[i] << 24) | (payload & 0x00FFFFFF));
        }
        return ok;
    }

    private void PersistLegacyKeyboard(int[] colors, int brightness, bool enabled, KeyboardEffect effect)
    {
        DchuProtocol.WriteAppByte(2, 80, enabled ? (byte)1 : (byte)0);
        DchuProtocol.WriteAppByte(2, 32, MapLegacyEffectToByte(effect));
        DchuProtocol.WriteAppByte(2, 35, (byte)brightness);
        int[] padded = [0, 0, 0, 0, 0, 0];
        for (int i = 0; i < colors.Length && i < 6; i++) padded[i] = colors[i] & 0xFFFFFF;
        DchuProtocol.TryWriteApp(2, 81, RgbBytes(padded[0]));
        for (int i = 0; i < 3; i++)
            DchuProtocol.TryWriteApp(2, 84 + 4 * i, [1, (byte)((padded[i] >> 16) & 0xFF), (byte)((padded[i] >> 8) & 0xFF), (byte)(padded[i] & 0xFF)]);
    }

    private bool WriteMultiZone(KeyboardState state)
    {
        // CC 4.0 multizone command: package 44, 37 bytes. Zones 1-4 are at 17..28, zone 5 at
        // 29..31 with brightness 32, zone 6 at 33..35 with brightness 36.
        int zoneCount = Math.Clamp(Capabilities.MultiZoneCount, 3, 6);
        var buf = new byte[37];
        buf[1] = (byte)MapMultiZoneEffect(state.Effect);
        buf[2] = (byte)Math.Clamp(state.Speed, 1, 3);
        int brightness = !state.Enabled || state.Brightness == 0 ? 0 : Math.Clamp(state.Brightness, 1, 4);
        buf[16] = (byte)brightness;
        for (int i = 0; i < 4; i++)
        {
            // A 3-zone keyboard leaves the fourth field dark.
            var c = i < zoneCount ? RgbBytes(state.ZoneColors.ElementAtOrDefault(i)) : new byte[3];
            buf[17 + i * 3] = c[0]; buf[18 + i * 3] = c[1]; buf[19 + i * 3] = c[2];
        }
        if (zoneCount >= 5)
        {
            var c5 = RgbBytes(state.ZoneColors.ElementAtOrDefault(4));
            buf[29] = c5[0]; buf[30] = c5[1]; buf[31] = c5[2];
            buf[32] = (byte)brightness;
        }
        if (zoneCount >= 6)
        {
            var c6 = RgbBytes(state.ZoneColors.ElementAtOrDefault(5));
            buf[33] = c6[0]; buf[34] = c6[1]; buf[35] = c6[2];
            buf[36] = (byte)brightness;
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
        try { StopPerKeyEffect(); } catch { }
        // Never leave a manual C1 override behind for the next process or after exiting.
        if (_manualFanOverride)
        {
            try { RestoreFirmwareFanAuto(); } catch { }
        }
        try { Pch.Dispose(); } catch { }
        try { PmtPch.Dispose(); } catch { }
        try { Msr.Dispose(); } catch { }
        try { MemoryTemp.Dispose(); } catch { }
        try { LightBar.Dispose(); } catch { }
    }
}
