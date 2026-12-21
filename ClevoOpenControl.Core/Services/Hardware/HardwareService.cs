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
public sealed partial class HardwareService : IDisposable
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
        DiscreteGpu = new DiscreteGpuService(this);
    }

    public DiscreteGpuService DiscreteGpu { get; }
    public OsHardwareProvider Os { get; } = new();
    public PawnIoPchTemperature Pch { get; } = new();
    public PawnIoPmtPchTemperature PmtPch { get; } = new();
    public PawnIoIntelMsr Msr { get; } = new();
    public PawnIoAmdCpu AmdCpu { get; } = new();
    public PawnIoSmbusMemoryTemperature MemoryTemp { get; } = new();
    public LightBarService LightBar { get; } = new();
    private readonly object _memoryTempGate = new();
    private readonly object _hardwareWriteGate = new();
    private readonly object _capabilityUpdateGate = new();
    private volatile bool _manualFanOverride;
    private volatile bool _manualFanOverrideFromCustom;
    private readonly object _perKeyEngineGate = new();
    private PerKeyEffectEngine? _perKeyEngine;
    private DateTime _memoryTempCheckedUtc = DateTime.MinValue;
    private double? _memoryTempCached;
    private List<MemoryTemperatureReading>? _memoryTempListCached;
    private string _memoryTempSource = string.Empty;
    private volatile HardwareCapabilities _capabilities = new();
    public HardwareCapabilities Capabilities { get => _capabilities; private set => _capabilities = value; }
    public event EventHandler? CapabilitiesChanged;
    private int _gpuCapabilitiesDeferred;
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
    private bool _mockWinLock, _mockFnLock, _mockNoiseless, _mockTurbo;
    private bool _mockTouchpad = true, _mockCamera = true, _mockAirplane;
    private KeyboardState _mockKeyboard = new() { Effect = KeyboardEffect.Wave, Speed = 2, Brightness = 2 };
    private readonly GpuSwitchInfo _mockGpu = new()
    {
        CurrentMode = GpuMode.Hybrid,
        SupportsIntegrated = true,
        SupportsHybrid = true,
        SupportsDiscrete = true,
        SupportsDynamic = true,
    };
    private readonly ChargeModeInfo _mockCharge = new()
    {
        Enabled = false,
        StartPercent = 0,
        StopPercent = 0,
        AllowedStarts = [40, 50, 60, 70, 80, 90],
        AllowedStops = [50, 60, 70, 80, 90, 100],
    };

    public async Task InitializeAsync()
    {
        var caps = await Task.Run(ProbeCapabilities);
        Capabilities = caps;
        IsInitialized = true;
    }

    /// <summary>
    /// Confirms NVIDIA-derived capabilities after a discrete GPU that was sleeping during startup
    /// wakes. Called from telemetry on its polling thread; never wakes the GPU itself.
    /// </summary>
    public void ConfirmGpuCapabilitiesAfterWake(bool telemetryOk, double? gpuTempC, double? gpuPowerW)
    {
        if (AppEnvironment.IsSafeMode || !Capabilities.HasNvidiaGpu || !telemetryOk) return;
        bool changed = false;
        lock (_capabilityUpdateGate)
        {
            var current = Capabilities;
            bool setPower = gpuPowerW.HasValue && !current.HasGpuPower;
            bool setTemp = gpuTempC.HasValue && !current.HasGpuTemperature;
            bool setLimit = false;
            if (Interlocked.Exchange(ref _gpuCapabilitiesDeferred, 0) == 1)
                setLimit = !current.HasGpuPowerLimit && Os.TryGetNvidiaPowerLimits(out _);
            if (setPower || setTemp || setLimit)
            {
                // Publish a fresh immutable-ish snapshot instead of mutating fields that UI
                // threads may be reading concurrently.
                var updated = current.CloneForUpdate();
                if (setPower) updated.HasGpuPower = true;
                if (setTemp) updated.HasGpuTemperature = true;
                if (setLimit) updated.HasGpuPowerLimit = true;
                Capabilities = updated;
                changed = true;
            }
        }
        if (changed) CapabilitiesChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---------------------------------------------------------------------
    // Capability probing (read-only)
    // ---------------------------------------------------------------------
    private HardwareCapabilities ProbeCapabilities()
    {
        // Safe mode returns before any WMI/COM/DLL probing: pure UI preview with no hardware access.
        if (AppEnvironment.IsSafeMode)
        {
            return new HardwareCapabilities
            {
                IsSafeMode = true,
                IsClevoPlatform = true,
                CpuVendor = CpuVendor.Intel,
                HasNvidiaGpu = true,
                HasAmdGpu = false,
                HasIntelGpu = true,
                HasDchu = true,
                HasCcdchuService = true,
                HasPawnIo = true,
                HasPowerModes = true,
                HasPowerSavingMode = true,
                PowerModeMask = 0x0F,
                HasPStateControl = true,
                HasEppControl = true,
                EppMin = 0,
                EppMax = 100,
                EppIncrement = 1,
                HasMaxFrequencyControl = true,
                ProcessorClasses = ProcessorFrequencyService.SafeModeClasses(),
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
                HasDtt = true,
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
                KeyboardBrightnessMax = 4,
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
                IntegratedGpuName = SafeModeData.IntegratedGpuName,
                DiscreteGpuName = SafeModeData.GpuName,
                HasNpu = true,
                HasNpuUsage = true,
                HasMemoryTemperature = true,
                HasDiskTemperature = true,
                HasPchTemperature = true,
                NpuName = SafeModeData.NpuName,
                AcpiDevices =
                [
                    new AcpiBridgeDevice
                    {
                        DeviceId = @"ACPI\CLV0001",
                        Name = "AcpiBridge (safe mode)",
                        Status = "OK",
                        DriverVersion = "1.0.0.9",
                    },
                    new AcpiBridgeDevice
                    {
                        DeviceId = @"ACPI\CLV0002",
                        Name = "AcpiBridge1 (safe mode)",
                        Status = "OK",
                        DriverVersion = "7.0.67.0",
                    },
                ],
                Model = SafeModeData.Model,
                BoardName = SafeModeData.BoardName,
                BoardVendor = SafeModeData.BoardVendor,
                CpuName = SafeModeData.CpuName,
                GpuName = SafeModeData.GpuName,
                Notes = "Safe mode (hardware access disabled)",
            };
        }

        // Probe independent subsystems in parallel: WMI, DCHU and PawnIO calls are mostly
        // latency-bound, so running them concurrently keeps logon fan startup fast.
        bool isIntelCpu = CpuIdentity.IsIntel;
        bool isAmdCpu = CpuIdentity.IsAmd;
        var identityTask = Task.Run(() =>
        {
            string modelValue = Os.GetSystemModel();
            var board = Os.GetBoardInfo();
            string cpuValue = Os.GetCpuName();
            var gpus = Os.GetGpuNames();
            string? npuValue = Os.FindNpuName();
            var bridges = Os.GetAcpiBridgeDevices(out bool acpiQueryFailed);
            int modelId = Os.GetClevoModelId();
            return (modelValue, board.Item1, board.Item2, cpuValue, gpus, npuValue, bridges, modelId, acpiQueryFailed);
        });
        var deviceTask = Task.Run(() =>
        {
            bool battery = Os.HasBattery();
            bool brightness = Os.TryGetBrightness(out _);
            bool volume = Os.TryGetVolume(out _, out _);
            bool wireless = Os.HasWirelessAdapter();
            double? disk = Os.GetDiskTemperatureC();
            bool hasNvidiaGpu = Os.GetGpuNames().Any(OsHardwareProvider.IsNvidiaGpuName);
            // A dGPU in D3 sleep or disabled must not be woken by NVML or nvidia-smi during
            // startup probing. Keep its PnP identity and confirm NVIDIA capabilities once awake.
            GpuPowerState dgpuState = hasNvidiaGpu ? DiscreteGpu.GetDiscretePowerState() : GpuPowerState.Unknown;
            bool gpuInactive = hasNvidiaGpu && dgpuState is GpuPowerState.D3Sleep or GpuPowerState.Disabled;
            double? gpuT = null, gpuP = null;
            bool nv = false, gpuLimit = false;
            if (hasNvidiaGpu && !gpuInactive)
            {
                // AMD/Intel-only systems must not spawn nvidia-smi or report NVIDIA limits.
                nv = Os.TryGetNvidiaTelemetry(out _, out _, out gpuT, out gpuP, out _, out _, out _, out _);
                gpuLimit = Os.TryGetNvidiaPowerLimits(out _);
            }
            bool clevoWmi = ClevoWmiService.IsAvailable();
            return (battery, brightness, volume, wireless, disk, nv, gpuT, gpuP, gpuLimit, clevoWmi, gpuInactive);
        });
        var dchuRawTask = Task.Run(() =>
        {
            // Some Insyde EC builds require command 70 before the keyboard/capability page
            // becomes readable (same warm-up as Control Center's BaseKB::GetWmi13).
            DchuProtocol.TryPrimeRead();
            bool dchu = DchuProtocol.TryGetBuffer(12, out var b12);
            var b13 = new byte[256];
            bool fanInfo = DchuProtocol.TryGetBuffer(13, out b13);
            if (!dchu && fanInfo) dchu = true;
            if (!dchu && !fanInfo) b12 = new byte[256];
            byte[]? capValue = null;
            bool cachedCapability = false;
            if (DchuProtocol.TryGetCapabilities(out var liveCap))
            {
                capValue = liveCap;
            }
            else if (DchuProtocol.TryGetCachedCapabilities(out var cachedCap))
            {
                capValue = cachedCap;
                cachedCapability = true;
            }
            return (dchu, b12, b13, fanInfo, capValue, cachedCapability);
        });
        var pawnIoTask = Task.Run(() =>
        {
            // The bundled PawnIO modules (IntelMSR, IntelPCHThermal, IntelOOBMSM, SmbusI801)
            // target Intel silicon. Skip them entirely on AMD/other CPUs so they cannot fail,
            // log noise or touch wrong registers; EC/ACPI/OS fallbacks cover those machines.
            bool pchP = isIntelCpu && Pch.TryInitialize();
            bool pchM = isIntelCpu && !pchP && PmtPch.TryInitialize();
            bool msr = isIntelCpu && Msr.TryInitialize();
            bool msrTemp = msr && Msr.TryReadCpuTemperature(out _);
            bool msrPower = msr && Msr.TryProbePackageEnergy();
            bool paired = PawnIoDevice.IsPresent();
            bool ccdchu = ComponentHealth.HasCcdchuService();
            List<MemoryTemperatureReading> memReadings = [];
            if (isIntelCpu) MemoryTemp.TryReadAll(out memReadings);
            bool amdTemp = false, amdPower = false, amdVoltage = false;
            if (CpuIdentity.SupportsAmdFamily17Module)
                AmdCpu.TryInitialize(out amdTemp, out amdPower, out amdVoltage);
            return (pchP, pchM, msrTemp, msrPower, paired, ccdchu, memReadings, amdTemp, amdPower, amdVoltage);
        });
        var policyTask = Task.Run(() =>
        {
            WindowsProcessorPolicyService.Probe(out var ss, out var sh, out var coreUnpark, out _);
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
        bool hasNvidiaGpu = gpuNames.Any(OsHardwareProvider.IsNvidiaGpuName);
        bool hasAmdGpu = gpuNames.Any(OsHardwareProvider.IsAmdGpuName);
        bool hasIntelGpu = gpuNames.Any(OsHardwareProvider.IsIntelGpuName);
        string? npuName = identity.Item6;
        var acpiDevices = identity.Item7;
        int clevoModelId = identity.Item8;
        var device = deviceTask.Result;
        bool hasBattery = device.Item1;
        bool hasBrightness = device.Item2;
        bool hasVolume = device.Item3;
        bool hasWireless = device.Item4;
        double? diskTemp = device.Item5;
        bool nvidia = hasNvidiaGpu && device.Item6;
        double? gpuTemp = device.Item7;
        double? gpuPower = hasNvidiaGpu ? device.Item8 : null;
        bool gpuPowerLimit = hasNvidiaGpu && device.Item9;
        bool gpuCapabilitiesDeferred = device.Item11;
        if (gpuCapabilitiesDeferred)
        {
            Volatile.Write(ref _gpuCapabilitiesDeferred, 1);
            AppEnvironment.Log("Discrete GPU inactive; deferred NVIDIA capability probing");
        }
        else
        {
            Volatile.Write(ref _gpuCapabilitiesDeferred, 0);
        }
        // NPU presence is detected from PnP; usage is sampled lazily by telemetry so startup
        // never waits for the Windows GPU Engine counter provider.
        bool hasNpuUsage = npuName is not null;
        // Vendor-specific DCHU commands are only meaningful on Clevo/Insyde hardware.
        // Require a Clevo ACPI bridge (CLV0001/CLV0002) or Clevo PCI subsystem vendor 0x1558
        // before exposing any DCHU-backed write feature, so a portable build on another OEM
        // machine cannot touch unrelated firmware with Clevo command IDs.
        bool isClevoPlatform = acpiDevices.Any(d =>
                                  ClevoHardware.CoreAcpiIds.Contains(d.DeviceId, StringComparer.OrdinalIgnoreCase))
                              || clevoModelId != 0;
        bool hasClevoWmi = device.Item10 && isClevoPlatform;
        var dchuRaw = dchuRawTask.Result;
        bool hasDchu = dchuRaw.Item1 && isClevoPlatform;
        byte[] buf12 = dchuRaw.Item2;
        byte[] buf13 = dchuRaw.Item3;
        bool hasFanInfo = dchuRaw.Item4;
        byte[]? cap = dchuRaw.Item5;
        bool usesCachedCapabilityPage = dchuRaw.Item6;
        if (usesCachedCapabilityPage)
            AppEnvironment.Log("DCHU live capability packet unavailable; using cached AppSettings page 7");
        bool extendedCap = cap is not null && cap[0] == 1;
        // Firmware feature flags (WMI 16/82/96/122). v1.0 capability packets carry live copies
        // at the same offsets as the cached page-7 layout; fall back to GetDCHU_Data_Integer.
        uint wmi82 = 0, wmi122 = 0, wmi96 = 0, wmi16 = 0;
        bool haveWmiFlags = false;
        if (cap is not null && cap.Length >= 15 && cap[0] == 1 && cap[1] == 0)
        {
            wmi82 = BitConverter.ToUInt32(cap, 2);
            wmi122 = BitConverter.ToUInt32(cap, 6);
            wmi96 = BitConverter.ToUInt16(cap, 10);
            wmi16 = BitConverter.ToUInt16(cap, 13);
            haveWmiFlags = wmi82 + wmi122 + wmi96 + wmi16 != 0;
        }
        if (!haveWmiFlags)
        {
            bool any = false;
            if (DchuProtocol.TryGetInteger(16, out var f16)) { wmi16 = (uint)f16; any = true; }
            if (DchuProtocol.TryGetInteger(96, out var f96)) { wmi96 = (uint)f96; any = true; }
            if (DchuProtocol.TryGetInteger(122, out var f122)) { wmi122 = (uint)f122; any = true; }
            if (DchuProtocol.TryGetInteger(82, out var f82)) { wmi82 = (uint)f82; any = true; }
            haveWmiFlags = any;
        }
        bool fanless = haveWmiFlags && (wmi122 & 0x8000) != 0;
        bool cpuOcSupported = haveWmiFlags && (wmi16 & 0x40) != 0;
        bool dttSupported = haveWmiFlags && (wmi96 & 0x1000) != 0;
        bool fanOffsetAllowed = !haveWmiFlags || (wmi96 & 0x0400) == 0;

        var pawnIo = pawnIoTask.Result;
        bool pchPawnIo = pawnIo.Item1;
        bool pchPmt = pawnIo.Item2;
        bool msrCpuTemp = pawnIo.Item3;
        bool msrCpuPower = pawnIo.Item4;
        bool hasPawnIo = pawnIo.Item5;
        bool hasCcdchuService = pawnIo.Item6;
        var memoryReadings = pawnIo.Item7;
        bool amdCpuTemp = pawnIo.Item8;
        bool amdCpuPower = pawnIo.Item9;
        double? memoryTemp = memoryReadings.Count > 0 ? memoryReadings.Max(r => r.TemperatureC) : null;

        // Fan telemetry package 12: CPU temp at [18], GPU1 at [21], GPU2 at [24], SYS at [40].
        double? ecCpuTemp = PlausibleTemp(buf12[18]);
        double? ecGpuTemp = PlausibleTemp(buf12[21]);

        // Keyboard type / LED capabilities (CC 4.0 cmd 13 layout, byte 15).
        // Type 1 is a fixed-colour white backlight (TUXEDO clevo_leds.h, Clevo-Helper,
        // ClevoControl, klavye-isik-studyosu): it has no colour or effect protocol and must
        // not fall into the legacy DCHU 103 RGB path.
        int rawKbType = isClevoPlatform && hasFanInfo ? buf13[15] : 0;
        _legacyKbType = rawKbType;
        int kbType = rawKbType;
        if (kbType is 3 or 19 or 35 or 51 or 243) kbType = 3;
        bool whiteOnly = isClevoPlatform && hasDchu && rawKbType == 1;
        bool perKey = !whiteOnly && hasDchu &&
                      DchuProtocol.TryReadAppLinear(AppPerKeyStatus, 1, out var pk) && pk[0] == 0;
        bool multiZone = !whiteOnly && !perKey && kbType != 0 && hasDchu &&
                         DchuProtocol.TryReadAppLinear(AppKeyMode, 1, out _);
        if (kbType == 3 && !perKey && hasDchu && !whiteOnly) perKey = true;
        KeyboardBackend backend = whiteOnly ? KeyboardBackend.WhiteOnly
            : (kbType == 3 || perKey) ? KeyboardBackend.PerKey
            : multiZone ? KeyboardBackend.MultiZone : KeyboardBackend.None;
        if (!isClevoPlatform) backend = KeyboardBackend.None;
        bool perKeyCustom = isClevoPlatform && backend == KeyboardBackend.PerKey && PerKeyHidService.IsPresent();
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
        // 103 carries one RGB value per zone. KB types 6/22/38 are single-zone RGB/15-color
        // (22 = 0x16), type 2 is a 3-zone RGB controller. Types 7/23 use the modern AppSettings
        // multi-zone package 44 path above. Only used when the modern path is unavailable.
        bool legacyRgb = false;
        bool legacyEffects = false;
        int legacyZones = 0;
        if (hasDchu && backend == KeyboardBackend.None && kbType != 0)
        {
            if (kbType is 6 or 22 or 38)
            {
                backend = KeyboardBackend.LegacySingleZone; legacyRgb = true; legacyZones = 1;
                legacyEffects = true;
            }
            else if (kbType == 2)
            {
                backend = KeyboardBackend.LegacyMultiZone; legacyRgb = true; legacyZones = 3;
                legacyEffects = true;
            }
        }
        if (backend == KeyboardBackend.MultiZone && multiZoneCount == 0) multiZoneCount = 3;
        // White-only brightness range: 0..2 (off / half / full) unless BIOS feature 0x7A
        // bit 0x4000 declares the older five-step white controller (0..5 plus off).
        int keyboardBrightnessMax = backend == KeyboardBackend.WhiteOnly
            ? (haveWmiFlags && (wmi122 & 0x4000) != 0 ? 5 : 2)
            : 4;

        // Light bar: extended capability bit cap[23] & 0x80 (_000F_2004), CC hotkey flag
        // or the dedicated 048D:8911 / usage FF89:00CD HID collection. The X58 AppSettings
        // layout and HID report are Clevo-specific, so never expose them without a Clevo gate.
        bool lightBar = isClevoPlatform && hasDchu && cap is not null && extendedCap && (cap[23] & 0x80) != 0;
        lightBar |= isClevoPlatform && hasDchu &&
                    (ReadCcHotkeyFlag("SupportLightbar") || LightBarService.IsHardwarePresent());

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
        bool fanControl = hasDchu && !fanless && (hasFanInfo ? (fanMask != 0 || buf13[12] is >= 1 and <= 4) : buf12[2] != 0 || buf12[3] != 0 || buf12[16] != 0);

        // Compatibility fallback: firmware without the 10-point package 40-43 table exposes
        // the classic 4-point command 13/14 table instead. Prefer the modern table whenever a
        // valid package 40 block can be read; only then probe the legacy layout.
        bool hasLegacyFanTable = false;
        int fanCurvePointCount = FanCurve.PointCount;
        int fanCurveChannelCount = Math.Clamp(fanCount, 1, 4);
        if (hasDchu && isClevoPlatform && fanControl && hasFanInfo)
        {
            bool modernFanTable = false;
            if (DchuProtocol.HasPackageChannel && DchuProtocol.TryPackage(40, null, out var fanProbe))
                modernFanTable = FanTableNative.IsValidTable(fanProbe, 0) || FanTableNative.IsValidTable(fanProbe, 128);
            if (!modernFanTable && LegacyFanNative.TryDecode(buf13, out var legacyProbe))
            {
                int highest = -1;
                for (int fan = 0; fan < LegacyFanNative.ChannelCount; fan++)
                    if (legacyProbe.Present[fan]) highest = fan;
                if (highest >= 0)
                {
                    hasLegacyFanTable = true;
                    fanCurvePointCount = FanCurve.LegacyPointCount;
                    fanCurveChannelCount = Math.Min(LegacyFanNative.ChannelCount, highest + 1);
                }
            }
        }

        // Turbo fan capability: page 4 offset 4 = 5 (MaxQ), offset 8 = Turbo enabled, or
        // package cmd4/sub1 [1,11,...] turbo duty readback.
        bool fanTurbo = false;
        if (fanControl && hasDchu)
        {
            if (DchuProtocol.TryReadApp(4, 4, 2, out var p45) && (p45[0] == 5 || p45[1] == 5)) fanTurbo = true;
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
        bool pl1Pl2 = hasDchu && cpuOcSupported;

        // A GPU mode switch requires a discrete adapter; iGPU-only systems must not expose it.
        // The integrated adapter may be hidden from Windows while the MUX is in Discrete mode,
        // so the firmware package 21 mask remains the authority for the available modes.
        bool hasDiscreteGpu = discreteGpuName is not null;
        bool gpuSwitchCap = isClevoPlatform && hasDchu && cap is not null && (cap[18] & 0x01) != 0 && hasDiscreteGpu;
        bool touchpad = hasDchu && ((cap is not null && (cap[21] & 0x20) != 0) || Os.HasPrecisionTouchpad());
        bool camera = hasDchu && Os.HasCameraDevice();
        bool winFn = hasDchu && TryReadLiveKeyboard(out _);
        bool airplane = hasWireless && RadioManagementService.TryGetAirplaneMode(out _);
        bool microphone = Os.HasMicrophone();

        // Battery charge protection: firmware package sub 30 with valid candidate lists.
        ChargeModeInfo? chargeInfo = null;
        if (hasDchu && hasBattery) chargeInfo = GetChargeModeInfo();

        // PCH temperature: PawnIO signed IntelPCHThermal first, then the signed OOBMSM PMT
        // route for non-zero-bus PCH platforms (Arrow Lake-HX). The EC SYS sensor is a
        // mainboard sensor, not PCH temperature, so it is never reported under this label.
        bool hasPch = pchPawnIo || pchPmt;

        // CPU temperature and package power are read through PawnIO IntelMSR first; the EC/thermal zone
        // readings are only a capability fallback.
        bool hasFanOffset = hasDchu && fanOffsetAllowed && DchuProtocol.TryReadApp(4, 7, 1, out _);
        // Turbo fan switch requires the v1.0 capability packet flag byte 16 bit 4 and a readable
        // AppSettings slot; a readable AppSettings byte alone does not prove firmware support.
        bool turboSwitchCap = extendedCap && cap is not null && cap.Length > 16 && (cap[16] & 0x10) != 0;
        bool hasTurboSwitch = hasDchu && turboSwitchCap && DchuProtocol.TryReadApp(4, 8, 1, out _);
        // Power mode support comes from the live BIOS capability packet (never the stale page-7
        // cache): byte 17 low nibble is a bitmask for hardware modes 0-3. When the packet has
        // no explicit mask, WMI16 bit0 declares the base four modes (upstream DCHU contract).
        int powerModeMask = hasDchu ? 0x0F : 0;
        if (hasDchu && cap is not null)
        {
            int modeBits = cap.Length > 17 ? cap[17] & 0x0F : 0;
            if (modeBits != 0)
                powerModeMask = modeBits;
            else if (haveWmiFlags)
                powerModeMask = (wmi16 & 1) != 0 ? 0x0F : 0;
        }
        bool hasPowerSaving = (powerModeMask & (1 << PowerMode.PowerSaving.ToHardware())) != 0;
        // Only fall back to the slower ACPI thermal-zone WMI query when no EC/MSR reading exists.
        bool cpuTempAvailable = msrCpuTemp || amdCpuTemp || ecCpuTemp.HasValue;
        if (!cpuTempAvailable && Os.GetThermalZoneTemperatureC().HasValue) cpuTempAvailable = true;
        bool gpuTempAvailable = (nvidia && gpuTemp.HasValue) || ecGpuTemp.HasValue;
        bool memoryTempAvailable = isIntelCpu && memoryTemp.HasValue;
        bool pchTempAvailable = isIntelCpu && hasPch;

        // Extended modules: CPU power policies via Windows (safe, no raw MSR writes) and the
        // GPU board limit through read-only nvidia-smi probing (both completed in parallel above).
        bool pStates = policyTask.Result.ss;
        bool epp = policyTask.Result.sh;
        bool coreUnpark = policyTask.Result.coreUnpark;
        var processorClasses = ProcessorFrequencyService.Probe(isIntelCpu ? Msr : null);
        bool maxFrequency = processorClasses.Count > 0 && processorClasses.All(c =>
            c.MaxMhz > 0 && WindowsProcessorPolicyService.HasMaxFrequencySetting(c.EfficiencyClass));
        if (!WindowsProcessorPolicyService.TryGetEppRange(out var eppMin, out var eppMax, out var eppIncrement) ||
            eppMax < eppMin || eppIncrement <= 0)
        {
            eppMin = WindowsProcessorPolicyService.EppDefaultMin;
            eppMax = WindowsProcessorPolicyService.EppDefaultMax;
            eppIncrement = 1;
        }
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
            IsClevoPlatform = isClevoPlatform,
            CpuVendor = CpuIdentity.Vendor,
            HasNvidiaGpu = hasNvidiaGpu,
            HasAmdGpu = hasAmdGpu,
            HasIntelGpu = hasIntelGpu,
            HasDchu = hasDchu,
            UsesCachedCapabilityPage = usesCachedCapabilityPage,
            HasCcdchuService = hasCcdchuService,
            HasPawnIo = hasPawnIo,
            HasPowerModes = hasDchu,
            HasPowerSavingMode = hasPowerSaving,
            PowerModeMask = powerModeMask,
            HasPStateControl = pStates,
            HasEppControl = epp,
            EppMin = eppMin,
            EppMax = eppMax,
            EppIncrement = eppIncrement,
            HasMaxFrequencyControl = maxFrequency,
            ProcessorClasses = processorClasses,
            HasCoreUnparkControl = coreUnpark,
            HasGpuPowerLimit = gpuPowerLimit,
            HasFanControl = fanControl,
            FanCount = Math.Clamp(fanCount, 1, 4),
            FanChannelMask = fanMask != 0 ? fanMask & 0x0F : (1 << Math.Clamp(fanCount, 1, 4)) - 1,
            HasCpuFan = hasCpuFan,
            HasGpuFan = hasGpuFan,
            HasSystemFan = hasSystemFan,
            HasFanTurbo = fanTurbo,
            HasTurboFanSwitch = hasTurboSwitch,
            HasFanOffsetControl = hasFanOffset,
            HasLegacyFanTable = hasLegacyFanTable,
            FanCurvePointCount = fanCurvePointCount,
            FanCurveChannelCount = fanCurveChannelCount,
            HasNoiselessMode = noiselessMode,
            HasDtt = dttSupported,
            HasPl1Pl2 = pl1Pl2,
            HasGpuSwitch = gpuSwitchCap,
            GpuIntegratedSupported = gpuSwitchCap,
            HasTouchpadControl = touchpad,
            HasCameraControl = camera,
            HasAirplaneControl = airplane,
            HasKeyboardSettings = winFn,
            HasMicrophone = microphone,
            KeyboardBackend = backend,
            KeyboardBrightnessMax = keyboardBrightnessMax,
            MultiZoneCount = multiZoneCount,
            LegacyRgbKeyboard = legacyRgb,
            HasLegacyRgbEffects = legacyEffects,
            LegacyRgbZoneCount = legacyZones,
            ClevoModelId = clevoModelId,
            HasClevoWmi = hasClevoWmi,
            HasKeyboardLed = backend != KeyboardBackend.None,
            HasPerKeyCustomColors = perKeyCustom,
            HasLightBar = isClevoPlatform && hasDchu && lightBar,
            // White-only firmware has no keyboard idle timer protocol in the references.
            HasKeyboardSleepTimer = backend is not (KeyboardBackend.None or KeyboardBackend.WhiteOnly),
            HasBattery = hasBattery,
            HasBatteryChargeMode = chargeInfo is not null,
            BatteryChargeModeIsLegacy = chargeInfo?.IsLegacy == true,
            HasBatteryChargePower = hasBattery,
            HasBrightness = hasBrightness,
            HasBlueLightFilter = true,
            HasVolume = hasVolume,
            HasCpuTemperature = cpuTempAvailable,
            HasCpuPower = (isIntelCpu && msrCpuPower) || (isAmdCpu && amdCpuPower),
            HasGpuTemperature = gpuTempAvailable,
            HasGpuPower = nvidia && gpuPower.HasValue,
            HasDiscreteGpu = discreteGpuName is not null,
            HasIntegratedGpu = integratedGpuName is not null,
            IntegratedGpuName = integratedGpuName ?? string.Empty,
            DiscreteGpuName = discreteGpuName ?? string.Empty,
            HasNpu = npuName is not null,
            HasNpuUsage = hasNpuUsage,
            HasMemoryTemperature = memoryTempAvailable,
            HasDiskTemperature = diskTemp.HasValue,
            HasPchTemperature = pchTempAvailable,
            NpuName = npuName,
            AcpiQueryFailed = identity.acpiQueryFailed,
            AcpiDevices = acpiDevices,
            Model = model,
            BoardName = boardName,
            BoardVendor = boardVendor,
            CpuName = cpuName,
            GpuName = gpuName,
            Notes = !isClevoPlatform ? "Clevo ACPI bridge not detected"
                : !hasDchu ? "Insyde ACPI bridge not detected" : string.Empty,
        };
    }

    private static double? PlausibleTemp(byte value)
    {
        int temp = FanTelemetryNative.PlausibleTemp(value);
        return temp < 0 ? null : temp;
    }

    private static bool ReadCcHotkeyFlag(string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\hotkey");
            return Convert.ToString(key?.GetValue(name)) == "1";
        }
        catch { return false; }
    }

    private static string? ReadCcRegistry(string subKey, string value)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(subKey);
            return key?.GetValue(value)?.ToString();
        }
        catch { return null; }
    }
}
