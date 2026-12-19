// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using ClevoOpenControl.Models;
using Microsoft.Win32;

namespace ClevoOpenControl.Services.Hardware;

public sealed partial class HardwareService
{
    // ---------------------------------------------------------------------
    // PL1 / PL2 / PL time
    //   page 6 offsets 33/37/41: values saved by Control Center (0 = never saved)
    //   package 18 offsets 8..15 / 219: DCHU-reported PL values (tracks live MSR/MMIO state on the reference machine)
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
        if (!PowerRulesNative.TryDecodeAppState(b1, b2, b3, out var state)) return false;
        pl1 = state.Pl1;
        pl2 = state.Pl2;
        pl1Time = state.Pl1Time;
        pl2Time = state.Pl2Time;
        pl1Set = state.Pl1Set != 0;
        pl2Set = state.Pl2Set != 0;
        pl1TimeSet = state.Pl1TimeSet != 0;
        pl2TimeSet = state.Pl2TimeSet != 0;
        return true;
    }

    /// <summary>
    /// Reads the DCHU-reported PL values from package 18: u32 LE at [8..11] and
    /// [12..15] auto-scaled from uW/mW/W, and the PL1 time window u16 LE at [219..220].
    /// On the reference machine these fields track the live MSR 0x610 limits, including
    /// values written through MSR or MMIO, so they are reported values rather than a static
    /// BIOS default. No separate PL2 time window is present in the package (pl2TimeSet is false).
    /// </summary>
    public bool TryReadDchuPowerReported(out int pl1, out int pl2, out float pl1Time, out float pl2Time,
        out bool pl1TimeSet, out bool pl2TimeSet)
    {
        pl1 = pl2 = 0;
        pl1Time = pl2Time = 0;
        pl1TimeSet = pl2TimeSet = false;
        if (AppEnvironment.IsSafeMode) { pl1 = 55; pl2 = 90; pl1Time = 28; pl1TimeSet = true; return true; }
        if (!DchuProtocol.TryGetBuffer(18, out var pkg) || pkg.Length < 221) return false;
        if (!PowerRulesNative.TryDecodePackageReported(pkg, out var state)) return false;
        pl1 = state.Pl1;
        pl2 = state.Pl2;
        pl1Time = state.Pl1Time;
        pl2Time = state.Pl2Time;
        pl1TimeSet = state.Pl1TimeSet != 0;
        pl2TimeSet = state.Pl2TimeSet != 0;
        return true;
    }

    /// <summary>
    /// Live package PL1/PL2 limits and time windows read from MSR 0x610 via PawnIO.
    /// Reflects the actual hardware registers rather than the cached DCHU values.
    /// </summary>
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

    public bool SetPl1Pl2(int pl1, int pl2, float? plTime = null)
    {
        lock (_hardwareWriteGate) { return SetPl1Pl2Core(pl1, pl2, plTime); }
    }

    private bool SetPl1Pl2Core(int pl1, int pl2, float? plTime = null)
    {
        if (!PowerRulesNative.ValidatePlSet(pl1, pl2, plTime)) return false;
        if (plTime.HasValue) plTime = Math.Clamp(plTime.Value, 1f, 128f);
        if (AppEnvironment.IsSafeMode)
        {
            _settings.Update(s => { s.Pl1Watts = pl1; s.Pl2Watts = pl2; });
            return true;
        }
        if (!Capabilities.HasPl1Pl2) return false;
        bool hadBefore = DchuProtocol.TryReadApp(6, 32, 13, out var before);
        // CC 4.0 CpuocViewModel writes Int32 PL1 at 6/33, Int32 PL2 at 6/37, float PL time at
        // 6/41, then flags the profile as saved at 6/32. The firmware applies the saved values;
        // verify each field by reading the whole block back.
        bool ok = DchuProtocol.TryWriteApp(6, 33, BitConverter.GetBytes(pl1));
        ok &= DchuProtocol.TryWriteApp(6, 37, BitConverter.GetBytes(pl2));
        if (plTime.HasValue) ok &= DchuProtocol.TryWriteApp(6, 41, BitConverter.GetBytes(plTime.Value));
        ok &= DchuProtocol.WriteAppByte(6, 32, 1);
        bool verified = false;
        if (ok && DchuProtocol.TryReadApp(6, 32, 13, out var verify))
            verified = PowerRulesNative.VerifyPlReadback(verify, pl1, pl2, plTime);
        if (!ok || !verified)
        {
            bool restored = false;
            if (hadBefore && before.Length == 13)
                restored = DchuProtocol.TryWriteApp(6, 32, before);
            AppEnvironment.Log($"PL1/PL2 write failed or read-back mismatch: PL1={pl1} PL2={pl2} ok={ok} verified={verified} rollback={(restored ? "ok" : "failed")}");
            return false;
        }
        return true;
    }

    // ---------------------------------------------------------------------
    // CPU power policy controls (Windows P-state range and EPP)
    // ---------------------------------------------------------------------
    public bool TryReadPStates(out bool enabled)
    {
        enabled = true;
        if (!Capabilities.HasPStateControl) return false;
        return WindowsProcessorPolicyService.TryReadPStates(out enabled);
    }

    public bool SetPStates(bool enabled)
    {
        if (!Capabilities.HasPStateControl) return false;
        return WindowsProcessorPolicyService.SetPStates(enabled);
    }

    public bool TryReadEpp(out int ac, out int dc)
    {
        ac = dc = 0;
        if (!Capabilities.HasEppControl) return false;
        return WindowsProcessorPolicyService.TryReadEpp(0, out ac, out dc);
    }

    public bool SetEpp(int value)
    {
        if (!Capabilities.HasEppControl) return false;
        var classes = Capabilities.ProcessorClasses;
        if (classes.Count == 0) return WindowsProcessorPolicyService.SetEpp(0, value);
        bool ok = true, wrote = false;
        foreach (var item in classes)
        {
            if (!WindowsProcessorPolicyService.HasEppSetting(item.EfficiencyClass)) continue;
            ok &= WindowsProcessorPolicyService.SetEpp(item.EfficiencyClass, value);
            wrote = true;
        }
        return wrote ? ok : WindowsProcessorPolicyService.SetEpp(0, value);
    }

    public bool TryReadMaxFrequency(int efficiencyClass, out int mhz)
    {
        mhz = 0;
        if (!Capabilities.HasMaxFrequencyControl) return false;
        return WindowsProcessorPolicyService.TryReadMaxFrequency(efficiencyClass, out mhz, out _);
    }

    public bool SetMaxFrequency(int efficiencyClass, int mhz)
    {
        if (!Capabilities.HasMaxFrequencyControl) return false;
        return WindowsProcessorPolicyService.SetMaxFrequency(efficiencyClass, mhz);
    }

    // ---------------------------------------------------------------------
    // GPU board power limit (NVIDIA nvidia-smi)
    // ---------------------------------------------------------------------
    public bool TryGetGpuPowerLimit(out GpuPowerLimitInfo info)
    {
        info = new GpuPowerLimitInfo { CurrentW = 175, MinW = 5, MaxW = 175, DefaultW = 150, EnforcedW = 175 };
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasGpuPowerLimit || !Capabilities.HasNvidiaGpu) return false;
        // Do not wake a sleeping or disabled dGPU just to read the board limit.
        if (Capabilities.HasDiscreteGpu &&
            DiscreteGpu.GetDiscretePowerState() is GpuPowerState.D3Sleep or GpuPowerState.Disabled)
            return false;
        return Os.TryGetNvidiaPowerLimits(out info);
    }

    public bool SetGpuPowerLimit(double watts)
    {
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasGpuPowerLimit || !Capabilities.HasNvidiaGpu) return false;
        if (!double.IsFinite(watts) || watts <= 0) return false;
        if (!Os.TryGetNvidiaPowerLimits(out var info)) return false;
        if (!PowerRulesNative.ValidateGpuPowerLimit(watts, info.MinW, info.MaxW)) return false;
        return Os.SetNvidiaPowerLimit(watts);
    }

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
