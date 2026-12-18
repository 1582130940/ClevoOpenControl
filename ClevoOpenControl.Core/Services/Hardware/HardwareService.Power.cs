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
        if (!CpuIdentity.IsIntel) return false;
        if (!Msr.TryReadRapPowerLimits(out pl1, out pl2, out pl1Seconds, out pl2Seconds)) return false;
        if (pl1 is < PowerLimitMinWatts or > 1000 || pl2 is < PowerLimitMinWatts or > 1000) return false;
        return true;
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
        if (pl1 < PowerLimitMinWatts || pl1 > PowerLimitMaxWatts ||
            pl2 < PowerLimitMinWatts || pl2 > PowerLimitMaxWatts || pl1 > pl2) return false;
        if (plTime.HasValue)
        {
            if (!float.IsFinite(plTime.Value) || plTime.Value < 1f || plTime.Value > 128f) return false;
            plTime = Math.Clamp(plTime.Value, 1f, 128f);
        }
        if (AppEnvironment.IsSafeMode)
        {
            _settings.Current.Pl1Watts = pl1;
            _settings.Current.Pl2Watts = pl2;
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
        {
            verified = verify[0] == 1 &&
                       BitConverter.ToInt32(verify, 1) == pl1 &&
                       BitConverter.ToInt32(verify, 5) == pl2 &&
                       (!plTime.HasValue || Math.Abs(BitConverter.ToSingle(verify, 9) - plTime.Value) <= 0.01f);
        }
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
        return WindowsProcessorPolicyService.TryReadEpp(out ac, out dc);
    }

    public bool SetEpp(int value)
    {
        if (!Capabilities.HasEppControl) return false;
        return WindowsProcessorPolicyService.SetEpp(value);
    }

    // ---------------------------------------------------------------------
    // GPU board power limit (NVIDIA nvidia-smi)
    // ---------------------------------------------------------------------
    public bool TryGetGpuPowerLimit(out GpuPowerLimitInfo info)
    {
        info = new GpuPowerLimitInfo { CurrentW = 175, MinW = 5, MaxW = 175, DefaultW = 150, EnforcedW = 175 };
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasGpuPowerLimit || !Capabilities.HasNvidiaGpu) return false;
        return Os.TryGetNvidiaPowerLimits(out info);
    }

    public bool SetGpuPowerLimit(double watts)
    {
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasGpuPowerLimit || !Capabilities.HasNvidiaGpu) return false;
        if (!double.IsFinite(watts) || watts <= 0) return false;
        if (!Os.TryGetNvidiaPowerLimits(out var info)) return false;
        if (info.MaxW - info.MinW < 0.5) return false;
        if (watts < info.MinW - 0.5 || watts > info.MaxW + 0.5) return false;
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
        byte hardware = mode switch
        {
            GpuMode.Integrated => 1,
            GpuMode.Discrete => 2,
            GpuMode.Hybrid => 3,
            GpuMode.Dynamic => 4,
            _ => 0,
        };
        if (hardware == 0) return false;
        var payload = new byte[2];
        payload[1] = hardware;
        bool ok = DchuProtocol.TryPackage(22, payload, out _);
        if (!ok) AppEnvironment.Log($"GPU mode {mode} command failed");
        return ok;
    }
}
