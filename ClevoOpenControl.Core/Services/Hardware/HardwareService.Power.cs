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
        return DchuProtocol.TryReadApp(6, PowerLimitTransaction.Start, PowerLimitTransaction.Length, out var block)
            ? block : null;
    }

    private bool WriteProfileField(int offset, byte[] payload)
    {
        if (!AppEnvironment.IsSafeMode) return DchuProtocol.TryWriteApp(6, offset, payload);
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

    public bool TryReadDchuPowerState(out int pl1, out int pl2, out float pl1Time, out float pl2Time,
        out bool pl1Set, out bool pl2Set, out bool pl1TimeSet, out bool pl2TimeSet)
    {
        var profile = ReadDchuPowerProfile();
        pl1 = profile?.Pl1 ?? 0;
        pl2 = profile?.Pl2 ?? 0;
        pl1Time = profile?.Pl1Time ?? 0;
        pl2Time = 0;
        pl1Set = pl1 > 0;
        pl2Set = pl2 > 0;
        pl1TimeSet = pl1Time > 0;
        pl2TimeSet = false;
        return profile is not null;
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

    public bool TryReadLivePl1Pl2(out double pl1, out double pl2) =>
        TryReadLivePl1Pl2(out pl1, out pl2, out _, out _);

    /// <summary>Reads the firmware-managed PL4 peak power limit from MSR 0x601 (read-only).</summary>
    public bool TryReadLivePl4(out double pl4)
    {
        if (AppEnvironment.IsSafeMode) { pl4 = 240; return true; }
        pl4 = 0;
        if (!CpuIdentity.IsIntel) return false;
        return Msr.TryReadRapPl4PowerLimit(out pl4);
    }

    public bool SetPl1Pl2(int pl1, int pl2, float? plTime = null) => SavePl1Pl2(pl1, pl2, plTime).Success;

    /// <summary>Confirms only the saved DCHU page. Null time preserves all four original bytes.</summary>
    public PowerWriteResult SavePl1Pl2(int pl1, int pl2, float? plTime, DchuPowerProfile? expected = null)
    {
        PowerWriteResult result;
        lock (_hardwareWriteGate)
        {
            if (!HasPowerProfile || !PowerRulesNative.ValidatePlSet(pl1, pl2, plTime))
                return new(PowerWriteStatus.NotWritten, "DCHU 6");
            result = PowerLimitTransaction.Save(pl1, pl2, plTime, expected?.Block, ReadProfileBlock, WriteProfileField,
                block => PowerRulesNative.VerifyPlReadback(block, pl1, pl2, plTime),
                () => _settings.Update(s => { s.Pl1Watts = pl1; s.Pl2Watts = pl2; }));
        }
        if (!result.Success)
            AppEnvironment.Log($"DCHU profile save: {result.Status} at {result.Target}; PL1={pl1}, PL2={pl2}, time={plTime}");
        else if (result.PreferenceNotSaved)
            AppEnvironment.Log("DCHU profile verified but power limit preferences were not saved");
        return result;
    }

    // Windows processor plan settings, never hardware feature switches.
    public bool TryReadPStates(out bool enabled)
    {
        enabled = false;
        return Capabilities.HasPStateControl && WindowsProcessorPolicyService.TryReadPStates(out enabled);
    }

    public bool SetPStates(bool enabled) => ApplyPStates(enabled).Success;

    public PowerWriteResult ApplyPStates(bool enabled, ProcessorSwitchReading? expected = null) => Capabilities.HasPStateControl
        ? WindowsProcessorPolicyService.ApplyPStates(enabled, expected) : new(PowerWriteStatus.NotWritten);

    public IReadOnlyList<ProcessorPolicyReading> ReadProcessorPolicies() =>
        WindowsProcessorPolicyService.ReadPolicies(Capabilities);

    public PowerWriteResult ApplyProcessorPolicies(IReadOnlyList<ProcessorPolicyChange> changes) =>
        WindowsProcessorPolicyService.ApplyPolicies(Capabilities, changes);

    public bool TryReadEpp(int efficiencyClass, out int ac, out int dc)
    {
        ac = dc = 0;
        return Capabilities.HasEppControl && WindowsProcessorPolicyService.TryReadEpp(efficiencyClass, out ac, out dc);
    }

    /// <summary>Only report a common value when every detected class agrees.</summary>
    public bool TryReadEpp(out int ac, out int dc)
    {
        ac = dc = 0;
        var rows = ReadProcessorPolicies().Where(r => r.Kind == ProcessorPolicyKind.Epp).ToArray();
        if (rows.Length == 0 || rows[0].Ac is not int a || rows[0].Dc is not int d ||
            rows.Any(r => r.Ac != a || r.Dc != d)) return false;
        ac = a;
        dc = d;
        return true;
    }

    /// <summary>The legacy all-class operation must not silently skip a failed read.
    /// The page explicitly selects editable classes from its displayed snapshot instead.</summary>
    public bool SetEpp(int value)
    {
        var changes = ReadProcessorPolicies().Where(r => r.Kind == ProcessorPolicyKind.Epp)
            .Select(r => new ProcessorPolicyChange(r, value, value)).ToArray();
        return ApplyProcessorPolicies(changes).Success;
    }

    public bool TryReadMaxFrequency(int efficiencyClass, out int acMhz, out int dcMhz)
    {
        acMhz = dcMhz = 0;
        return Capabilities.HasMaxFrequencyControl &&
            WindowsProcessorPolicyService.TryReadMaxFrequency(efficiencyClass, out acMhz, out dcMhz);
    }

    public bool TryReadMaxFrequency(int efficiencyClass, out int mhz)
    {
        mhz = 0;
        if (!TryReadMaxFrequency(efficiencyClass, out int ac, out int dc) || ac != dc) return false;
        mhz = ac;
        return true;
    }

    public bool SetMaxFrequency(int efficiencyClass, int mhz)
    {
        var row = ReadProcessorPolicies().FirstOrDefault(r => r.Kind == ProcessorPolicyKind.MaxFrequency &&
            r.EfficiencyClass == efficiencyClass);
        return row is not null && ApplyProcessorPolicies([new(row, mhz, mhz)]).Success;
    }

    // nvidia-smi may wait for a process. Serialize its limit operations separately
    // so they cannot block EC fan control while waiting for the driver.
    private readonly object _gpuLimitGate = new();
    private double? _previewGpuLimit;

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
            return Os.TryGetNvidiaPowerLimits(out info);
        }
    }

    public bool SetGpuPowerLimit(double watts) => ApplyGpuPowerLimit(watts, null, out _).Success;

    public PowerWriteResult ApplyGpuPowerLimit(double watts, GpuPowerLimitInfo? expected, out GpuPowerLimitInfo? current)
    {
        lock (_gpuLimitGate)
        {
            current = null;
            if (!double.IsFinite(watts) || watts is <= 0 or > 1000 || Math.Round(watts, 2) != watts ||
                !TryGetGpuPowerLimit(out var before)) return new(PowerWriteStatus.NotWritten);
            current = before;
            if (expected is not null && (expected.MinW != before.MinW || expected.MaxW != before.MaxW ||
                expected.RequestedW != before.RequestedW || (before.RequestedW is null && expected.CurrentW != before.CurrentW)))
                return new(PowerWriteStatus.Stale);
            if (!PowerRulesNative.ValidateGpuPowerLimit(watts, before.MinW, before.MaxW))
                return new(PowerWriteStatus.NotWritten);
            if (AppEnvironment.IsSafeMode) _previewGpuLimit = watts;
            bool ok = AppEnvironment.IsSafeMode || Os.SetNvidiaPowerLimit(watts);
            current = TryGetGpuPowerLimit(out var after) ? after : null;
            return GpuLimitConfirmed(ok, watts, current)
                ? new(PowerWriteStatus.Verified) : new(PowerWriteStatus.Partial, "NVIDIA");
        }
    }

    // nvidia-smi uses two decimal places. Never accept an unchanged request just
    // because a separate, firmware-enforced ceiling happens to match the input.
    internal static bool GpuLimitConfirmed(bool accepted, double watts, GpuPowerLimitInfo? current) =>
        accepted && (current?.RequestedW ?? current?.EnforcedW) is double reported &&
        Math.Abs(reported - watts) < 0.005;

    // ---------------------------------------------------------------------
    // GPU switch (package 21 read / 22 write)
    // ---------------------------------------------------------------------
    public GpuSwitchInfo? GetGpuSwitchInfo()
    {
        if (AppEnvironment.IsSafeMode) return _mockGpu;
        if (!Capabilities.HasGpuSwitch || !Capabilities.HasDiscreteGpu) return null;
        if (!DchuProtocol.TryPackage(21, null, out var o)) return null;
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
        if (hardware == 0) return false;
        var payload = new byte[2];
        payload[1] = (byte)hardware;
        bool ok = DchuProtocol.TryPackage(22, payload, out _);
        if (!ok) AppEnvironment.Log($"GPU mode {mode} command failed");
        return ok;
    }
}
