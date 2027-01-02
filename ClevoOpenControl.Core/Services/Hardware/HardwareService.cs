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
    private const int AppKeyMode = LightingAppSettings.Mode;
    private const int AppKeySpeed = LightingAppSettings.Speed;
    private const int AppKeyBrightness = LightingAppSettings.Brightness;
    private const int AppKeyEnabled = LightingAppSettings.Enabled;
    private const int AppKeySleepEnabled = LightingAppSettings.SleepEnabled;
    private const int AppKeySleepTime = LightingAppSettings.SleepTime;
    private const int AppBreatheStatus = LightingAppSettings.BreatheStatus;
    private const int AppBreatheColor = LightingAppSettings.BreatheColor;
    private const int AppBlinkStatus = LightingAppSettings.BlinkStatus;
    private const int AppBlinkColor = LightingAppSettings.BlinkColor;
    private const int AppRippleStatus = LightingAppSettings.RippleStatus;
    private const int AppRippleColor = LightingAppSettings.RippleColor;
    private const int AppFnColor = LightingAppSettings.FnColor;
    private const int AppFadeStatus = LightingAppSettings.FadeStatus;
    private const int AppFadeColor = LightingAppSettings.FadeColor;

    // Power-mode fan memory slots: AppSettings page 4 offsets 70..77 (linear 1094..1101).
    // Index 0 = quiet/quiet+, 1 = power-saving, 2 = performance, 3 = entertainment.
    private const int AppFanModeSlotBase = 1094;

    private readonly SettingsService _settings;

    public HardwareService(SettingsService settings)
    {
        _settings = settings;
        _perKeyBackend = new PerKeyHidBackend(() => IsLightingAsleep, EnsureKeyboardAwake);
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
    internal ClevoEcService LegacyEc { get; } = new();
    private HardwareInventoryService? _inventory;

    /// <summary>Captures an on-demand read-only hardware inventory snapshot.</summary>
    public HardwareInventorySnapshot CaptureInventory(LocalizationService loc) =>
        (_inventory ??= new HardwareInventoryService(this)).Capture(loc);
    private readonly object _memoryTempGate = new();
    private readonly object _hardwareWriteGate = new();
    private readonly object _capabilityUpdateGate = new();
    private volatile bool _manualFanOverride;
    private volatile bool _manualFanOverrideFromCustom;
    private long _memoryTempCheckedMs;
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
    /// (it has no independent sleep timer on X58xWNx), so UI previews pause for both together.
    /// </summary>
    public bool IsLightingAsleep
    {
        get
        {
            if (AppEnvironment.IsSafeMode) return false;
            var kb = _settings.Current.Keyboard;
            if (!kb.SleepTimerEnabled) return false;
            int seconds = SettingRanges.KeyboardSleepSeconds.Clamp(kb.SleepTimerSeconds);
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
                setLimit = !current.HasGpuPowerLimit && Os.TryGetNvidiaPowerLimits(out var nvidiaLimit) &&
                    nvidiaLimit.IsConfigurable;
            if (setPower || setTemp || setLimit)
            {
                // Publish a fresh snapshot copy instead of mutating fields that UI threads
                // may be reading concurrently.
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

    /// <summary>
    /// Promotes read-only telemetry capabilities when a fallback provider (LibreHardwareMonitor)
    /// reports a sensor the startup probe could not read. Only missing flags are added and a
    /// fresh snapshot is published so UI pages re-evaluate visibility safely.
    /// </summary>
    public void ConfirmTelemetryCapabilities(bool cpuTemp, bool cpuPower, bool gpuTemp, bool gpuPower,
        bool memoryTemp, bool diskTemp, bool pchTemp)
    {
        if (AppEnvironment.IsSafeMode) return;
        bool changed = false;
        lock (_capabilityUpdateGate)
        {
            var current = Capabilities;
            bool setCpuTemp = cpuTemp && !current.HasCpuTemperature;
            bool setCpuPower = cpuPower && !current.HasCpuPower;
            bool setGpuTemp = gpuTemp && !current.HasGpuTemperature;
            bool setGpuPower = gpuPower && !current.HasGpuPower;
            bool setMemory = memoryTemp && !current.HasMemoryTemperature;
            bool setDisk = diskTemp && !current.HasDiskTemperature;
            bool setPch = pchTemp && !current.HasPchTemperature;
            if (setCpuTemp || setCpuPower || setGpuTemp || setGpuPower || setMemory || setDisk || setPch)
            {
                var updated = current.CloneForUpdate();
                if (setCpuTemp) updated.HasCpuTemperature = true;
                if (setCpuPower) updated.HasCpuPower = true;
                if (setGpuTemp) updated.HasGpuTemperature = true;
                if (setGpuPower) updated.HasGpuPower = true;
                if (setMemory) updated.HasMemoryTemperature = true;
                if (setDisk) updated.HasDiskTemperature = true;
                if (setPch) updated.HasPchTemperature = true;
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
                HasPcieAspmControl = true,
                HasGpuPowerLimit = true,
                HasFanControl = true,
                FanCount = 2,
                FanChannelMask = 3,
                FanCurveChannelMask = 3,
                FanCurvePointCount = FanCurve.PointCount,
                HasPackageChannel = true,
                HasCpuFan = true,
                HasGpuFan = true,
                HasSystemFan = false,
                HasFanTurbo = true,
                HasAntiDustFan = true,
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
                HasAirplaneHotkeyCheck = true,
                HasWirelessAdapter = true,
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
                HasKeyboardBootLight = true,
                HasBattery = true,
                HasBatteryChargeMode = true,
                ChargeStartCandidates = [.. _mockCharge.AllowedStarts],
                ChargeStopCandidates = [.. _mockCharge.AllowedStops],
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
                Gpus =
                [
                    new GpuDeviceInfo
                    {
                        Id = "safe:discrete",
                        Name = SafeModeData.GpuName,
                        IsDiscrete = true,
                        Vendor = GpuVendor.Nvidia,
                        NvidiaIndex = 0,
                    },
                    new GpuDeviceInfo
                    {
                        Id = "safe:integrated",
                        Name = SafeModeData.IntegratedGpuName,
                        IsDiscrete = false,
                        Vendor = GpuVendor.Intel,
                    },
                ],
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
                        DeviceId = ClevoHardware.AcpiBridgeId,
                        Name = "AcpiBridge (safe mode)",
                        Status = "OK",
                        DriverVersion = "1.0.0.9",
                    },
                    new AcpiBridgeDevice
                    {
                        DeviceId = ClevoHardware.AcpiBridge1Id,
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
                gpuLimit = Os.TryGetNvidiaPowerLimits(out var nvidiaLimit) && nvidiaLimit.IsConfigurable;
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
            bool buffer12Plausible = dchu && FanTelemetryNative.TryDecodeFanStatus(b12, out var telemetry) &&
                (telemetry.CpuTempC >= 0 || telemetry.GpuTempC >= 0 || telemetry.Gpu2TempC >= 0 || telemetry.SysTempC >= 0 ||
                 telemetry.Fan1Duty > 0 || telemetry.Fan2Duty > 0 || telemetry.Fan1Rpm > 0 || telemetry.Fan2Rpm > 0);
            var b13 = new byte[256];
            bool fanInfo = DchuProtocol.TryGetBuffer(13, out b13);
            if (!fanInfo) fanInfo = DchuProtocol.TryGetBuffer(13, out b13);
            if (!dchu && fanInfo) dchu = true;
            if (!dchu && !fanInfo) b12 = new byte[256];
            bool integerFan = false;
            double? integerCpuTemp = null;
            double? integerGpuTemp = null;
            if (!buffer12Plausible && !fanInfo &&
                DchuProtocol.TryGetInteger(DchuConstants.Commands.LegacyFanInfoCpu, out int cpuFan) &&
                DchuProtocol.TryGetInteger(DchuConstants.Commands.LegacyFanInfoGpu, out int gpuFan) &&
                DchuIntegerFanCodec.TryDecodeInfo(cpuFan, out _, out int cpuTemp) &&
                DchuIntegerFanCodec.TryDecodeInfo(gpuFan, out _, out int gpuTemp))
            {
                integerFan = true;
                integerCpuTemp = cpuTemp;
                integerGpuTemp = gpuTemp;
            }
            var capabilities = DchuCapabilities.Read();
            return (dchu, b12, b13, fanInfo, capabilities, integerFan, integerCpuTemp, integerGpuTemp);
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
            WindowsProcessorPolicyService.Probe(out var ss, out var sh);
            return (ss, sh);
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
        var gpuDevices = Os.GetGpuDevices().ToList();
        if (gpuDevices.Count > 0)
        {
            var deviceNames = gpuDevices.Select(g => g.Name)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (deviceNames.Count > 0) gpuNames = deviceNames;
            discreteGpuName = gpuDevices.FirstOrDefault(g => g.IsDiscrete)?.Name ?? discreteGpuName;
            integratedGpuName = gpuDevices.FirstOrDefault(g => !g.IsDiscrete)?.Name ?? integratedGpuName;
            gpuName = discreteGpuName ?? gpuNames.FirstOrDefault() ?? Os.GetGpuName();
            hasNvidiaGpu = gpuNames.Any(OsHardwareProvider.IsNvidiaGpuName);
            hasAmdGpu = gpuNames.Any(OsHardwareProvider.IsAmdGpuName);
            hasIntelGpu = gpuNames.Any(OsHardwareProvider.IsIntelGpuName);
            Os.AssignNvidiaIndices(gpuDevices, hasNvidiaGpu && !gpuCapabilitiesDeferred);
        }
        int discreteGpuCount = gpuDevices.Count(g => g.IsDiscrete);
        if (discreteGpuCount == 0 && discreteGpuName is not null) discreteGpuCount = 1;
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
                              || clevoModelId != 0
                              || device.Item10;
        bool hasClevoWmi = device.Item10 && isClevoPlatform;
        var dchuRaw = dchuRawTask.Result;
        bool integerFan = dchuRaw.Item6 && isClevoPlatform;
        bool hasDchu = dchuRaw.Item1 && isClevoPlatform && !integerFan;
        byte[] buf12 = dchuRaw.Item2;
        byte[] buf13 = dchuRaw.Item3;
        bool hasFanInfo = dchuRaw.Item4;
        var dchuCap = dchuRaw.Item5;
        bool usesCachedCapabilityPage = dchuCap.FromCache;
        bool legacyWmi = hasClevoWmi && !hasDchu && !integerFan;
        uint legacyFlags82 = 0;
        bool legacyHas82 = false;
        uint legacyFlags122 = 0;
        bool legacyHas122 = false;
        bool legacySystemControl = false;
        bool legacySetFanDuty = false;
        bool legacyPowerPerf = false;
        int? legacyReportedCount = null;
        if (legacyWmi)
        {
            // Pre-DCHU AMI/Insyde platforms expose the same EC packages through CLEVO_GET WMI.
            legacySystemControl = ClevoWmiService.HasMethod("SystemControlFunction");
            legacySetFanDuty = ClevoWmiService.HasMethod("SetFanDuty") && ClevoWmiService.HasMethod("SetFanAutoDuty");
            legacyPowerPerf = ClevoWmiService.HasMethod("SetCPUPerformance");
            if (ClevoWmiService.TryReadLegacyBuffer(13, out var w13)) { buf13 = w13; hasFanInfo = true; }
            if (ClevoWmiService.TryReadLegacyBuffer(12, out var w12)) buf12 = w12;
            else if (ClevoWmiService.TryReadFanTelemetry(out var wfan, out _, out _)) buf12 = wfan;
            if (ClevoWmiService.TryReadLegacyFeature(82, out var f82)) { legacyFlags82 = f82; legacyHas82 = true; }
            if (ClevoWmiService.TryReadLegacyFeature(122, out var f122)) { legacyFlags122 = f122; legacyHas122 = true; }
            if (ClevoWmiService.TryReadLegacyFeature(56, out var count) && count is >= 1 and <= 4)
                legacyReportedCount = (int)count;
            AppEnvironment.Log($"Legacy CLEVO_GET WMI platform: package13={hasFanInfo}, " +
                               $"fanCount={legacyReportedCount?.ToString() ?? "n/a"}, " +
                               $"flags82=0x{legacyFlags82:X8}, flags122=0x{legacyFlags122:X8}");
        }
        // Oldest Clevo platforms have no CLV0001/CLV0002 ACPI devices, no DCHU and no CLEVO_GET.
        // Keep the platform gated on the PCI subsystem signature so other OEMs never touch the EC.
        bool legacyEc = PlatformDetector.SelectTransport(isClevoPlatform, hasClevoWmi, hasDchu || integerFan,
            identity.acpiQueryFailed, acpiDevices.Count) == PlatformTransport.LegacyEc;
        bool legacyEcAccess = false;
        ClevoEcStatus legacyEcStatus = default;
        if (legacyEc)
        {
            legacyEcAccess = LegacyEc.TryProbe(out legacyEcStatus);
            AppEnvironment.Log($"Legacy Clevo EC platform: PawnIO access={legacyEcAccess}, " +
                $"fans={LegacyEcRules.FanCount(null, discreteGpuCount)}, discreteGpus={discreteGpuCount}" +
                (legacyEcAccess ? $", CPU={legacyEcStatus.CpuTemp}C, GPU={legacyEcStatus.GpuTemp}C" : string.Empty));
        }
        if (usesCachedCapabilityPage)
            AppEnvironment.Log("DCHU live capability packet unavailable; using cached AppSettings page 7");
        // Firmware feature flags (WMI 16/82/96/122). v1.0 capability packets carry live copies
        // at the same offsets as the cached page-7 layout; fall back to GetDCHU_Data_Integer.
        // A cached flag can select a compatible path, but cannot disprove a saved capability.
        var dchuFlags = DchuCapabilities.ResolveFlags(dchuCap);
        uint? cpuFlags = dchuFlags.CpuKnown ? dchuFlags.Wmi16 : null;
        uint? platformFlags = dchuFlags.PlatformKnown ? dchuFlags.Wmi96 : null;
        uint? keyboardFlags = dchuFlags.KeyboardKnown ? dchuFlags.Wmi122 : null;
        uint wmi16 = dchuFlags.Wmi16;
        uint wmi96 = dchuFlags.Wmi96;
        uint wmi122 = dchuFlags.Wmi122;
        bool fanless = legacyWmi
            ? legacyHas122 && LegacyWmiRules.FanLess(legacyFlags122)
            : (wmi122 & CapabilityMasks.Wmi122FanLess) != 0;
        bool legacyFanAbsent = legacyWmi && legacyHas122 && LegacyWmiRules.FanAbsent(legacyFlags122);
        bool legacyFanSpeedSupport = !legacyWmi || !legacyHas122 || LegacyWmiRules.SupportsFanSpeed(legacyFlags122);
        bool legacyCustomFanSupport = !legacyWmi || !legacyHas122 || LegacyWmiRules.SupportsCustomFan(legacyFlags122);
        bool cpuOcSupported = (wmi16 & CapabilityMasks.Wmi16CpuOc) != 0;
        bool dttSupported = (wmi96 & CapabilityMasks.Wmi96Dtt) != 0;
        bool fanOffsetAllowed = (wmi96 & CapabilityMasks.Wmi96NoFanOffset) == 0;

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
        if (integerFan)
        {
            ecCpuTemp ??= dchuRaw.Item7;
            ecGpuTemp ??= dchuRaw.Item8;
        }
        if (legacyEcAccess)
        {
            ecCpuTemp ??= PlausibleTemp(legacyEcStatus.CpuTemp);
            ecGpuTemp ??= PlausibleTemp(legacyEcStatus.GpuTemp);
        }

        bool packages = hasDchu && DchuProtocol.HasPackageChannel;
        int rawKbType = hasDchu && hasFanInfo ? buf13[15]
            : legacyWmi && hasFanInfo ? LegacyWmiRules.DecodeKeyboardType(buf13[15]) : 0;
        if (legacyWmi && rawKbType == 0 && legacyHas82)
            rawKbType = LegacyWmiRules.KeyboardTypeFromBiosFeatures(legacyFlags82);
        _legacyKbType = rawKbType;
        var keyboard = KeyboardProfile.Resolve(rawKbType, hasDchu, packages, () => PerKeyHidService.IsPresent(),
            legacyWmi, legacyHas122, legacyFlags122, dchuCap, wmi122);
        var backend = keyboard.Backend;
        bool perKeyCustom = keyboard.PerKeyCustomColors;
        bool legacyRgb = keyboard.IsLegacyRgb;
        int legacyZones = keyboard.LegacyZoneCount;
        int multiZoneCount = keyboard.MultiZoneCount;
        int keyboardBrightnessMax = keyboard.BrightnessMax;
        bool timerSupported = !legacyWmi && backend is not (KeyboardBackend.None or KeyboardBackend.WhiteOnly) &&
            (CapabilityRules.HasTimer(backend, null, wmi122) ||
             (DchuProtocol.TryReadAppLinear(AppKeySleepEnabled, 4, out var timer) && CapabilityRules.HasTimer(backend, timer, wmi122)));
        bool bootLight = (hasDchu && backend != KeyboardBackend.None && (timerSupported || legacyRgb)) ||
            (legacyWmi && legacyRgb && ClevoWmiService.HasMethod("SetKBLED"));
        bool hidLightBar = hasDchu && LightBarService.IsHardwarePresent();
        bool dchuLightBar = hasDchu && !hidLightBar && (wmi122 & CapabilityMasks.Wmi122LightBar) != 0;
        bool lightBar = hidLightBar || dchuLightBar;
        bool barDeclared = dchuCap.LightBarPageFlag || (wmi96 & CapabilityMasks.Wmi96LightBarX170) != 0 || dchuLightBar;

        // Command 12 is telemetry, not authority to address a fan. Validate each table
        // separately; a missing firmware table does not preclude manual cooling.
        int fanMask = 0;
        bool fanControl = false;
        int curveMask = 0;
        bool incomplete = false;
        bool hasLegacyFanTable = false;
        bool fanTurbo = false;
        var previous = _settings.Current;
        if (legacyWmi)
        {
            int legacyCount = LegacyWmiRules.FanCount(hasFanInfo ? buf13 : null, legacyReportedCount);
            fanMask = CapabilityRules.PhysicalSlots(
                legacyFanSpeedSupport && !fanless && !legacyFanAbsent && legacyCount > 0, legacyCount, 0);
            fanControl = fanMask != 0 && (legacySystemControl || legacySetFanDuty);
            if (fanControl && legacySystemControl && hasFanInfo &&
                LegacyWmiFanCodec.TrySelectMask(buf13, fanMask, legacyCustomFanSupport, out var legacyCurveMask))
            {
                curveMask = legacyCurveMask;
                hasLegacyFanTable = true;
            }
        }
        else if (legacyEc)
        {
            // One CPU fan plus one fan per detected discrete GPU (up to three channels); the
            // legacy EC has no fan-count register, and access is already confirmed by the probe.
            fanMask = legacyEcAccess ? LegacyEcRules.FanMask(null, discreteGpuCount) : 0;
            fanControl = fanMask != 0;
        }
        else
        {
            fanMask = CapabilityRules.PhysicalSlots(hasDchu && hasFanInfo && !fanless, buf13[12], buf13[50]);
            fanControl = fanMask != 0;
            (curveMask, incomplete) = packages ? CapabilityRules.ReadTables(fanMask,
                command => DchuProtocol.TryPackage(command, null, out var table) ? table : null) : (0, false);
            if (fanControl && curveMask == 0)
            {
                bool hasClassic = DchuClassicFanCodec.TrySelectMask(buf13, fanMask, previous, model, boardName,
                    out var classicMask, out bool classicIncomplete);
                if (hasClassic)
                {
                    curveMask = classicMask;
                    hasLegacyFanTable = true;
                    incomplete = false;
                }
                else if (classicIncomplete)
                {
                    incomplete = true;
                }
            }
            if (fanControl && curveMask == 0 && CapabilityRules.HadFirmwareTable(previous)) incomplete = true;
            if (integerFan)
            {
                // Package 12/13 are unavailable; the legacy integer channel becomes the
                // telemetry and software-duty backend for both confirmed fan channels.
                fanMask = DchuIntegerFanCodec.ChannelMask;
                fanControl = true;
                curveMask = 0;
                hasLegacyFanTable = false;
                incomplete = false;
            }
        }
        int fanCurvePointCount = curveMask == 0 ? 0 : hasLegacyFanTable ? FanCurve.LegacyPointCount : FanCurve.PointCount;

        // Turbo fan capability: page 4 offset 4 = 5 (MaxQ), offset 8 = Turbo enabled, or
        // package cmd4/sub1 [1,11,...] turbo duty readback.
        if (fanControl && hasDchu)
        {
            if (DchuProtocol.TryReadApp(DchuConstants.Pages.Fan, 4, 2, out var p45) && (p45[0] == 5 || p45[1] == 5)) fanTurbo = true;
            if (DchuProtocol.TryReadApp(DchuConstants.Pages.Fan, DchuConstants.Fan.TurboOffset, 1, out var p8) && p8[0] == 1) fanTurbo = true;
            if (!fanTurbo && DchuProtocol.HasPackageChannel)
            {
                var req = new byte[256];
                req[1] = 11;
                req[6] = 192;
                if (DchuProtocol.TryPackage(DchuConstants.Commands.FanControlPacket, req, out var turbo) && turbo[2] != 0 && turbo[2] != 255) fanTurbo = true;
            }
        }
        if (fanControl && legacyWmi)
            fanTurbo = hasFanInfo && LegacyWmiRules.SupportsMaxQ(buf13);

        bool antiDustFan = CapabilityRules.AntiDustFan(hasDchu, fanMask, wmi96);
        bool pcieAspm = CapabilityRules.PcieAspm(hasDchu, wmi96, dchuCap.PcieAspmPageFlag);
        bool noiselessMode = hasDchu && dchuCap.NoiselessPageFlag;
        bool pl1Pl2 = hasDchu && cpuOcSupported;
        bool hasPowerModes = hasDchu || (legacyWmi && (legacySystemControl || legacyPowerPerf));

        // A GPU mode switch requires a discrete adapter; iGPU-only systems must not expose it.
        // The integrated adapter may be hidden from Windows while the MUX is in Discrete mode,
        // so the firmware package 21 mask remains the authority for the available modes.
        bool hasDiscreteGpu = discreteGpuName is not null;
        bool gpuSwitchCap = isClevoPlatform && hasDchu && dchuCap.GpuSwitchPageFlag && hasDiscreteGpu;
        bool touchpad = (hasDchu && Os.HasPrecisionTouchpad()) ||
            (legacyWmi && ClevoWmiService.HasMethod("SetTP"));
        bool camera = (hasDchu || (legacyWmi && ClevoWmiService.HasMethod("SetCamera"))) && Os.HasCameraDevice();
        bool winFn = hasDchu && DchuSystemBackend.TryReadLiveKeyboard(out _);
        bool airplane = hasWireless && RadioManagementService.TryGetAirplaneMode(out _);
        bool airplaneHotkeyCheck = CapabilityRules.AirplaneHotkeyCheck(hasDchu, wmi122);
        bool microphone = Os.HasMicrophone();

        // Battery charge protection: firmware package sub 30 with valid candidate lists.
        ChargeModeInfo? chargeInfo = null;
        _chargeChannel = !hasBattery ? ChargeChannel.Unknown
            : hasDchu ? ProbeChargeChannel(out chargeInfo)
            : legacyWmi ? LegacyWmiChargeBackend.Probe(out chargeInfo)
            : ChargeChannel.Unknown;

        // PCH temperature: PawnIO signed IntelPCHThermal first, then the signed OOBMSM PMT
        // route for non-zero-bus PCH platforms (Arrow Lake-HX). The EC SYS sensor is a
        // mainboard sensor, not PCH temperature, so it is never reported under this label.
        bool hasPch = pchPawnIo || pchPmt;

        // CPU temperature and package power are read through PawnIO IntelMSR first; the EC/thermal zone
        // readings are only a capability fallback.
        bool hasFanOffset = hasDchu && fanOffsetAllowed && DchuProtocol.TryReadApp(DchuConstants.Pages.Fan, DchuConstants.Fan.OffsetOffset, 1, out _);
        // Turbo fan switch requires the v1.0 capability packet flag byte 16 bit 4 and a readable
        // AppSettings slot; a readable AppSettings byte alone does not prove firmware support.
        bool turboSwitchCap = dchuCap.TurboFanPageFlag;
        bool hasTurboSwitch = hasDchu && turboSwitchCap && DchuProtocol.TryReadApp(DchuConstants.Pages.Fan, DchuConstants.Fan.TurboOffset, 1, out _);
        int modeBits = dchuCap.PowerModeBits;
        var (powerModeMask, modesKnown) = CapabilityRules.PowerModes(hasDchu, modeBits, usesCachedCapabilityPage,
            cpuFlags, dchuCap.HasFlagBlock ? wmi16 : null);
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
        var processorClasses = ProcessorFrequencyService.Probe(isIntelCpu ? Msr : null);
        bool maxFrequency = processorClasses.Count > 0 && processorClasses.Any(c =>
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
                _memoryTempCheckedMs = Environment.TickCount64;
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
            HasLegacyClevoWmi = legacyWmi,
            HasLegacyClevoEc = legacyEc,
            HasLegacyDchuIntegerFan = integerFan,
            AllowSoftwareFanCurve = !legacyEc && (!legacyWmi || (!legacySystemControl && legacySetFanDuty)),
            HasPackageChannel = packages,
            CanMigrateHardwareSettings = hasDchu && hasFanInfo && (fanControl || (fanless && keyboardFlags.HasValue)),
            FanTableReadIncomplete = incomplete,
            PowerLimitSupportKnown = cpuFlags.HasValue,
            FanOffsetSupportKnown = platformFlags.HasValue && (!fanOffsetAllowed || hasFanOffset),
            FanTurboSupportKnown = fanTurbo || (fanless && keyboardFlags.HasValue) || (legacyWmi && hasFanInfo),
            KeyboardTimerSupportKnown = timerSupported || backend is KeyboardBackend.WhiteOnly or KeyboardBackend.None,
            CanMigrateKeyboardSettings = hasFanInfo && (backend != KeyboardBackend.None || rawKbType == 0) &&
                (backend != KeyboardBackend.WhiteOnly || keyboardFlags.HasValue),
            CanMigrateLightBarSettings = lightBar || (dchuCap.IsExtended && !barDeclared && !usesCachedCapabilityPage &&
                platformFlags.HasValue && keyboardFlags.HasValue),
            CanMigrateChargeSettings = _chargeChannel is ChargeChannel.FlexiCharger or ChargeChannel.Legacy119 or
                ChargeChannel.LegacyWmi or ChargeChannel.Unsupported,
            ChargeStartCandidates = chargeInfo?.AllowedStarts.ToArray() ?? [],
            ChargeStopCandidates = chargeInfo?.AllowedStops.ToArray() ?? [],
            UsesCachedCapabilityPage = usesCachedCapabilityPage,
            HasCcdchuService = hasCcdchuService,
            HasPawnIo = hasPawnIo,
            HasPowerModes = hasPowerModes,
            HasPowerSavingMode = legacyWmi && hasPowerModes ? true : hasPowerSaving,
            HasEnergyStarSync = keyboardFlags.HasValue && (wmi122 & CapabilityMasks.Wmi122HwPState) == 0,
            HasQuietPlus = dchuCap.QuietPlusPageFlag,
            PowerModesKnown = legacyWmi ? hasPowerModes : modesKnown,
            PowerModeMask = legacyWmi && hasPowerModes ? 0x0F : powerModeMask,
            HasPStateControl = pStates,
            HasEppControl = epp,
            EppMin = eppMin,
            EppMax = eppMax,
            EppIncrement = eppIncrement,
            HasMaxFrequencyControl = maxFrequency,
            ProcessorClasses = processorClasses,
            HasCoreUnparkControl = WindowsProcessorPolicyService.HasCoreParking(processorClasses),
            HasPcieAspmControl = pcieAspm,
            HasGpuPowerLimit = gpuPowerLimit,
            HasFanControl = fanControl,
            FanCount = System.Numerics.BitOperations.PopCount((uint)fanMask),
            FanChannelMask = fanMask,
            HasCpuFan = (fanMask & 1) != 0,
            HasGpuFan = (fanMask & 6) != 0,
            HasSystemFan = (fanMask & 8) != 0,
            HasFanTurbo = fanTurbo,
            HasAntiDustFan = antiDustFan,
            HasTurboFanSwitch = hasTurboSwitch,
            HasFanOffsetControl = hasFanOffset,
            HasLegacyFanTable = hasLegacyFanTable,
            FanCurvePointCount = fanCurvePointCount,
            FanCurveChannelMask = curveMask,
            HasNoiselessMode = noiselessMode,
            HasDtt = dttSupported,
            HasPl1Pl2 = pl1Pl2,
            HasGpuSwitch = gpuSwitchCap,
            GpuIntegratedSupported = gpuSwitchCap,
            HasTouchpadControl = touchpad,
            HasCameraControl = camera,
            HasAirplaneControl = airplane,
            HasAirplaneHotkeyCheck = airplaneHotkeyCheck,
            HasWirelessAdapter = hasWireless,
            HasKeyboardSettings = winFn,
            HasMicrophone = microphone,
            KeyboardBackend = backend,
            KeyboardBrightnessMax = keyboardBrightnessMax,
            MultiZoneCount = multiZoneCount,
            LegacyRgbKeyboard = legacyRgb,
            HasLegacyRgbEffects = legacyRgb,
            LegacyRgbZoneCount = legacyZones,
            ClevoModelId = clevoModelId,
            HasClevoWmi = hasClevoWmi,
            HasKeyboardLed = backend != KeyboardBackend.None,
            HasPerKeyCustomColors = perKeyCustom,
            HasLightBar = isClevoPlatform && hasDchu && lightBar,
            HasDchuLightBar = isClevoPlatform && hasDchu && dchuLightBar,
            // White-only firmware has no keyboard idle timer protocol in the references.
            HasKeyboardSleepTimer = timerSupported,
            HasKeyboardBootLight = bootLight,
            HasBattery = hasBattery,
            HasBatteryChargeMode = _chargeChannel is ChargeChannel.FlexiCharger or ChargeChannel.Legacy119 or ChargeChannel.LegacyWmi,
            HasReadOnlyChargeThresholds = HasReadOnlyChargeThresholds,
            BatteryChargeModeIsLegacy = _chargeChannel is ChargeChannel.Legacy119 or ChargeChannel.LegacyWmi,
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
            Gpus = gpuDevices,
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
                : !hasDchu ? (legacyWmi ? "Legacy CLEVO_GET WMI" : integerFan ? "Legacy DCHU integer fan" : "Insyde ACPI bridge not detected")
                : string.Empty,
        };
    }

    private static double? PlausibleTemp(byte value)
    {
        int temp = FanTelemetryNative.PlausibleTemp(value);
        return temp < 0 ? null : temp;
    }
}
