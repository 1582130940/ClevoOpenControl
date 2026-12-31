// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

public sealed partial class HardwareService
{
    // Page 6 contains a saved profile. Package 18 reports firmware values; MSR
    // 0x610/0x601 are read-only register samples, not proof of enforcement.
    public const int PowerLimitMinWatts = PowerLimitTransaction.MinWatts;
    public const int PowerLimitMaxWatts = PowerLimitTransaction.MaxWatts;
    public static readonly int[] PlTimeOptions = PowerLimitTransaction.TimeOptions.ToArray();

    private byte[]? _previewPl;
    private bool HasPowerProfile => AppEnvironment.IsSafeMode ||
        (Capabilities.IsClevoPlatform && Capabilities.HasDchu && Capabilities.HasPl1Pl2);

    private byte[]? ReadProfileBlock()
    {
        if (AppEnvironment.IsSafeMode)
        {
            _previewPl ??= [1, .. BitConverter.GetBytes(55), .. BitConverter.GetBytes(90), .. BitConverter.GetBytes(28f)];
            return _previewPl.ToArray();
        }
        return DchuProtocol.TryReadApp(DchuConstants.Pages.Power, PowerLimitTransaction.Start, PowerLimitTransaction.Length, out var block)
            ? block : null;
    }

    private bool WriteProfileField(int offset, byte[] payload)
    {
        if (!AppEnvironment.IsSafeMode) return DchuProtocol.TryWriteApp(DchuConstants.Pages.Power, offset, payload);
        payload.CopyTo(_previewPl!, offset - PowerLimitTransaction.Start);
        return true;
    }

    /// <summary>One coherent snapshot, including the saved flag. Null means unreadable, not zero.</summary>
    public DchuPowerProfile? ReadDchuPowerProfile()
    {
        lock (_hardwareWriteGate)
        {
            if (!HasPowerProfile || ReadProfileBlock() is not { } block ||
                !PowerRulesNative.TryDecodeSavedBlock(block, out var state)) return null;
            return new(block, state.Pl1Set != 0 ? state.Pl1 : null, state.Pl2Set != 0 ? state.Pl2 : null,
                state.Pl1TimeSet != 0 ? state.Pl1Time : null);
        }
    }

    /// <summary>Package 18 is a firmware report, not a BIOS default. It has no separate PL2 time.</summary>
    public bool TryReadDchuPowerReported(out int pl1, out int pl2, out float pl1Time, out float pl2Time,
        out bool pl1TimeSet, out bool pl2TimeSet)
    {
        pl1 = pl2 = 0;
        pl1Time = pl2Time = 0;
        pl1TimeSet = pl2TimeSet = false;
        if (AppEnvironment.IsSafeMode) { pl1 = 55; pl2 = 90; pl1Time = 28; pl1TimeSet = true; return true; }
        if (!HasPowerProfile || !DchuProtocol.TryGetBuffer(18, out var pkg)) return false;
        if (!PowerRulesNative.TryDecodePackageReported(pkg, out var state)) return false;
        pl1 = state.Pl1;
        pl2 = state.Pl2;
        pl1Time = state.Pl1Time;
        pl2Time = state.Pl2Time;
        pl1TimeSet = state.Pl1TimeSet != 0;
        pl2TimeSet = state.Pl2TimeSet != 0;
        return true;
    }

    /// <summary>Live register values from MSR 0x610; no MSR writes.</summary>
    public bool TryReadLivePl1Pl2(out double pl1, out double pl2, out double pl1Seconds, out double pl2Seconds)
    {
        pl1 = pl2 = pl1Seconds = pl2Seconds = 0;
        if (AppEnvironment.IsSafeMode) { pl1 = 55; pl2 = 90; pl1Seconds = 28; pl2Seconds = 28; return true; }
        if (!CpuIdentity.IsIntel) return false;
        if (!Msr.TryReadRapPowerLimits(out pl1, out pl2, out pl1Seconds, out pl2Seconds)) return false;
        return PowerRulesNative.PlausibleLivePl(pl1, pl2);
    }

    /// <summary>Reads the firmware-managed PL4 peak power limit from MSR 0x601 (read-only).</summary>
    public bool TryReadLivePl4(out double pl4)
    {
        if (AppEnvironment.IsSafeMode) { pl4 = 240; return true; }
        pl4 = 0;
        if (!CpuIdentity.IsIntel) return false;
        return Msr.TryReadRapPl4PowerLimit(out pl4);
    }

    private readonly object _limitReasonsGate = new();
    private long _limitReasonsCheckedMs;
    private LimitReasonsSnapshot _limitReasonsCached;
    private bool _limitReasonsHasCached;

    /// <summary>
    /// Reads live (non-sticky) CPU and GPU throttling reasons from read-only Intel MSRs
    /// (0x64F/0x6B1/0x1B1) and NVML without waking a sleeping discrete GPU.
    /// </summary>
    public bool TryReadLimitReasons(bool gpuAsleep, out LimitReasonsSnapshot snapshot)
    {
        if (AppEnvironment.IsSafeMode)
        {
            snapshot = new LimitReasonsSnapshot(true, 0, 0, false, false, true, false, 0, 0, true, 100);
            return true;
        }
        lock (_limitReasonsGate)
        {
            long now = Environment.TickCount64;
            if (_limitReasonsHasCached && now - _limitReasonsCheckedMs < TelemetryCadence.LimitReasonsPollMs)
            {
                snapshot = _limitReasonsCached;
                return snapshot.HasAny;
            }
            uint coreActive = 0, ringActive = 0, gtActive = 0;
            bool hasGt = false, pkgThermal = false, pkgPower = false;
            int? prochotTempC = null;
            bool hasCpu = CpuIdentity.IsIntel &&
                Msr.TryReadLimitReasons(out coreActive, out ringActive, out gtActive, out hasGt,
                    out pkgThermal, out pkgPower, out prochotTempC);
            bool hasNvidia = Capabilities.HasNvidiaGpu;
            bool asleep = gpuAsleep ||
                (Capabilities.HasDiscreteGpu && DiscreteGpu.GetDiscretePowerState() is GpuPowerState.D3Sleep or GpuPowerState.Disabled);
            ulong gpuReasons = 0;
            bool hasGpu = false;
            if (hasNvidia)
            {
                if (asleep)
                    hasGpu = true;
                else
                {
                    int nvidiaIndex = Capabilities.Gpus
                        .FirstOrDefault(g => g.Vendor == GpuVendor.Nvidia && g.NvidiaIndex >= 0)?.NvidiaIndex ?? 0;
                    if (Os.TryReadNvidiaThrottleReasons(nvidiaIndex, out gpuReasons))
                        hasGpu = true;
                }
            }
            snapshot = new LimitReasonsSnapshot(hasCpu, coreActive, ringActive, pkgThermal, pkgPower,
                hasNvidia && hasGpu, asleep, gpuReasons, gtActive, hasGt, prochotTempC);
            _limitReasonsCached = snapshot;
            _limitReasonsCheckedMs = Environment.TickCount64;
            _limitReasonsHasCached = true;
            return snapshot.HasAny;
        }
    }

    /// <summary>Confirms only the saved DCHU page. Null time preserves all four original bytes.</summary>
    public PowerWriteResult SavePl1Pl2(int pl1, int pl2, float? plTime, DchuPowerProfile expected)
    {
        PowerWriteResult result;
        lock (_hardwareWriteGate)
        {
            // Tuple validation is performed once by PowerLimitTransaction.ValidRequest before I/O.
            if (!HasPowerProfile)
                return new(PowerWriteStatus.NotWritten, "DCHU 6");
            result = PowerLimitTransaction.Save(pl1, pl2, plTime, expected.Block, ReadProfileBlock, WriteProfileField,
                block => PowerRulesNative.VerifyPlReadback(block, pl1, pl2, plTime),
                () => _settings.Update(s => { s.Pl1Watts = pl1; s.Pl2Watts = pl2; }));
        }
        if (!result.Success)
            AppEnvironment.Log($"DCHU profile save: {result.Status} at {result.Target}; PL1={pl1}, PL2={pl2}, time={plTime}");
        else if (result.PreferenceNotSaved)
            AppEnvironment.Log("DCHU profile verified but power limit preferences were not saved");
        return result;
    }

    // Windows PCIe ASPM is a power-plan policy, gated by the firmware capability bit.
    public bool TryReadPcieAspm(out PcieAspmReading reading)
    {
        reading = Capabilities.HasPcieAspmControl ? WindowsPcieAspmService.Read() : default;
        return reading.Readable;
    }

    public PowerWriteResult ApplyPcieAspm(PcieAspmPreference preference)
    {
        lock (_hardwareWriteGate)
        {
            if (!Capabilities.HasPcieAspmControl || !Enum.IsDefined(preference))
                return new(PowerWriteStatus.NotWritten, "ASPM");
            PowerMode? mode = TryGetPowerMode(out var current) ? current : null;
            return ApplyPcieAspmCore(preference, mode);
        }
    }

    internal void ApplyPcieAspmOnStartup()
    {
        lock (_hardwareWriteGate)
        {
            if (!Capabilities.HasPcieAspmControl) return;
            var preference = _settings.Current.PcieAspm;
            if (!Enum.IsDefined(preference)) preference = PcieAspmPreference.Auto;
            PowerMode? mode = TryGetPowerMode(out var current) ? current : null;
            ApplyPcieAspmCore(preference, mode);
        }
    }

    private PowerWriteResult ApplyPcieAspmCore(PcieAspmPreference preference, PowerMode? mode)
    {
        if (!Capabilities.HasPcieAspmControl) return new(PowerWriteStatus.NotWritten, "ASPM");
        if (!Enum.IsDefined(preference)) preference = PcieAspmPreference.Auto;
        return WindowsPcieAspmService.Apply(WindowsPcieAspmService.ValueFor(preference, mode));
    }

    // Windows processor plan settings, never hardware feature switches.
    public PowerWriteResult ApplyPStates(bool enabled, ProcessorSwitchReading expected) => Capabilities.HasPStateControl
        ? WindowsProcessorPolicyService.ApplyPStates(enabled, expected) : new(PowerWriteStatus.NotWritten);

    public PowerWriteResult ApplyCoreUnpark(bool enabled, Guid active, CoreParkingReading row) =>
        WindowsProcessorPolicyService.ApplyCoreUnpark(enabled, active, row, Capabilities, _settings);

    public IReadOnlyList<ProcessorPolicyReading> ReadProcessorPolicies() =>
        WindowsProcessorPolicyService.ReadPolicies(Capabilities);

    public PowerWriteResult ApplyProcessorPolicies(IReadOnlyList<ProcessorPolicyChange> changes) =>
        WindowsProcessorPolicyService.ApplyPolicies(Capabilities, changes);

    // nvidia-smi may wait for a process. Serialize its limit operations separately
    // so they cannot block EC fan control while waiting for the driver.
    private readonly object _gpuLimitGate = new();
    private double? _previewGpuLimit;
    private double? _softwareGpuLimitW;

    public bool TryGetGpuPowerLimit(out GpuPowerLimitInfo info)
    {
        lock (_gpuLimitGate)
        {
            info = new();
            if (AppEnvironment.IsSafeMode)
            {
                info = new()
                {
                    CurrentW = _previewGpuLimit ?? 175,
                    MinW = 5,
                    MaxW = 175,
                    DefaultW = 150,
                    RequestedW = _previewGpuLimit,
                    EnforcedW = _previewGpuLimit ?? 175
                };
                return true;
            }
            if (!Capabilities.HasGpuPowerLimit || !Capabilities.HasNvidiaGpu) return false;
            if (Capabilities.HasDiscreteGpu &&
                DiscreteGpu.GetDiscretePowerState() is GpuPowerState.D3Sleep or GpuPowerState.Disabled) return false;
            if (!Os.TryGetNvidiaPowerLimits(out info) || !info.IsConfigurable)
            {
                info = new();
                return false;
            }
            // A verified software limit survives refreshes even when the driver keeps
            // power.limit N/A and reports the default enforced ceiling.
            if (info.RequestedW is null && _softwareGpuLimitW is double software &&
                software >= info.MinW && software <= info.MaxW &&
                (info.EnforcedW is null || Math.Abs(info.EnforcedW.Value - info.DefaultW) < 0.05))
                info.RequestedW = software;
            return true;
        }
    }

    public PowerWriteResult ApplyGpuPowerLimit(double watts, GpuPowerLimitInfo? expected, out GpuPowerLimitInfo? current)
    {
        lock (_gpuLimitGate)
        {
            current = null;
            // The native rule enforces finite/positive/<= GpuMaxWatts and the reported range;
            // only nvidia-smi's two-decimal precision is app-specific.
            if (Math.Round(watts, 2) != watts || !TryGetGpuPowerLimit(out var before))
                return new(PowerWriteStatus.NotWritten);
            current = before;
            if (expected is not null && (expected.MinW != before.MinW || expected.MaxW != before.MaxW ||
                expected.DefaultW != before.DefaultW || expected.RequestedW != before.RequestedW ||
                expected.EnforcedW != before.EnforcedW || Math.Abs(expected.CurrentW - before.CurrentW) >= 0.005))
                return new(PowerWriteStatus.Stale);
            if (!PowerRulesNative.ValidateGpuPowerLimit(watts, before.MinW, before.MaxW))
                return new(PowerWriteStatus.NotWritten);
            if (AppEnvironment.IsSafeMode) _previewGpuLimit = watts;
            GpuPowerLimitInfo? readback = null;
            bool ok = AppEnvironment.IsSafeMode || Os.SetNvidiaPowerLimit(watts, before, out readback);
            current = readback ?? (TryGetGpuPowerLimit(out var after) ? after : before);
            if (ok)
            {
                _softwareGpuLimitW = watts;
                if (current is not null && current.RequestedW is null) current.RequestedW = watts;
            }
            return GpuLimitConfirmed(ok, watts, current)
                ? new(PowerWriteStatus.Verified) : new(PowerWriteStatus.Partial, "NVIDIA");
        }
    }

    // nvidia-smi uses two decimal places. Never accept an unchanged request just
    // because a separate, firmware-enforced ceiling happens to match the input.
    internal static bool GpuLimitConfirmed(bool accepted, double watts, GpuPowerLimitInfo? current) =>
        accepted && current?.Confirms(watts) == true;

    // ---------------------------------------------------------------------
    // GPU switch (package 21 read / 22 write)
    // ---------------------------------------------------------------------
    public GpuSwitchInfo? GetGpuSwitchInfo()
    {
        if (AppEnvironment.IsSafeMode) return _mockGpu;
        if (!Capabilities.HasGpuSwitch || !Capabilities.HasDiscreteGpu) return null;
        if (!DchuProtocol.TryPackage(DchuConstants.Packages.GpuSwitch, null, out var o)) return null;
        if (!PowerRulesNative.TryDecodeGpuSwitch(o[0], o[1], out var sw)) return null;
        return new GpuSwitchInfo
        {
            CurrentMode = (GpuMode)sw.CurrentMode,
            SupportsIntegrated = sw.SupportsIntegrated != 0,
            SupportsDiscrete = sw.SupportsDiscrete != 0,
            SupportsHybrid = sw.SupportsHybrid != 0,
            SupportsDynamic = sw.SupportsDynamic != 0,
        };
    }

    public bool SetGpuMode(GpuMode mode)
    {
        lock (_hardwareWriteGate) { return SetGpuModeCore(mode); }
    }

    private bool SetGpuModeCore(GpuMode mode)
    {
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasGpuSwitch) return false;
        var info = GetGpuSwitchInfo();
        if (info is null) return false;
        bool supported = mode switch
        {
            GpuMode.Integrated => info.SupportsIntegrated,
            GpuMode.Discrete => info.SupportsDiscrete,
            GpuMode.Hybrid => info.SupportsHybrid,
            GpuMode.Dynamic => info.SupportsDynamic,
            _ => false,
        };
        if (!supported)
        {
            AppEnvironment.Log($"GPU mode {mode} rejected: not declared by the package 21 capability mask");
            return false;
        }
        if (info.CurrentMode == mode) return true;
        int hardware = PowerRulesNative.GpuModeHardware(mode);
        var payload = new byte[2];
        payload[1] = (byte)hardware;
        bool ok = DchuProtocol.TryPackage(DchuConstants.Packages.GpuSwitchSet, payload, out _);
        if (!ok) AppEnvironment.Log($"GPU mode {mode} command failed");
        return ok;
    }
}
