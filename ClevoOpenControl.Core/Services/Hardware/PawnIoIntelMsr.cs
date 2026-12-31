// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>Power domains exposed by Intel RAPL; unsupported domains stay null.</summary>
public readonly record struct CpuRapPowerSample(double? PackageW, double? IaW, double? GtW, double? DramW);

/// <summary>
/// Read-only CPU thermal and RAPL package power telemetry through the signed PawnIO IntelMSR module.
/// Uses MSR_IA32_PACKAGE_THERM_STATUS (0x1B1), MSR_IA32_THERM_STATUS (0x19C), MSR_IA32_TEMPERATURE_TARGET (0x1A2),
/// MSR_RAPL_POWER_UNIT (0x606), MSR_PKG_POWER_LIMIT (0x610), MSR_PKG_ENERGY_STATUS (0x611),
/// PP0/PP1/DRAM energy counters (0x639/0x641/0x619) and MSR_VR_CURRENT_CONFIG (0x601) for PL4.
/// </summary>
public sealed class PawnIoIntelMsr : IDisposable
{
    private const uint MsrPerfStatus = 0x198;
    private const uint MsrThermStatus = 0x19C;
    private const uint MsrTempTarget = 0x1A2;
    private const uint MsrPackageThermStatus = 0x1B1;
    private const uint MsrRapPowerUnit = 0x606;
    private const uint MsrPkgPowerLimit = 0x610;
    private const uint MsrPkgEnergyStatus = 0x611;
    private const uint MsrPp0EnergyStatus = 0x639;
    private const uint MsrPp1EnergyStatus = 0x641;
    private const uint MsrDramEnergyStatus = 0x619;
    private const uint MsrVrCurrentConfig = 0x601;
    private const uint MsrTurboRatioLimit = 0x1AD;
    private const uint MsrSecondaryTurboRatioLimit = 0x650;
    private const uint MsrPerfLimitReasons = 0x64F;
    private const uint MsrGtPerfLimitReasons = 0x6B0;
    private const uint MsrRingPerfLimitReasons = 0x6B1;

    private sealed class EnergyDomain
    {
        public bool Unsupported;
        public bool HasSample;
        public double LastEnergyJ;
        public double LastSeconds;
        public double LastWatts;
    }

    private readonly EnergyDomain _pp0 = new();
    private readonly EnergyDomain _pp1 = new();
    private readonly EnergyDomain _dram = new();

    private readonly object _gate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private PawnIoDevice? _device;
    private bool _initAttempted;
    private double _energyUnit;
    private bool _hasEnergyUnit;
    private bool _hasEnergySample;
    private double _lastEnergyJ;
    private double _lastEnergySeconds;
    private double _lastPowerWatts;

    public bool TryInitialize()
    {
        lock (_gate)
        {
            if (_initAttempted) return _device is not null;
            _initAttempted = true;
            if (AppEnvironment.IsSafeMode) return false;
            if (!CpuIdentity.IsIntel) return false;
            var device = PawnIoDevice.TryLoadModule("IntelMSR.bin", out var error);
            if (device is null)
            {
                AppEnvironment.Log("CPU MSR telemetry: " + error);
                return false;
            }
            _device = device;
            return true;
        }
    }

    private bool TryReadMsrLocked(uint index, out ulong value)
    {
        value = 0;
        if (_device is null) return false;
        try
        {
            if (!_device.TryExecute("ioctl_read_msr", [(ulong)index], 1, out var result)) return false;
            value = result[0];
            return value != ulong.MaxValue;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"CPU MSR 0x{index:X} read failed", ex);
            return false;
        }
    }

    /// <summary>Reads CPU package temperature from Intel thermal MSRs.</summary>
    public bool TryReadCpuTemperature(out double temperatureC)
    {
        temperatureC = 0;
        if (AppEnvironment.IsSafeMode) return false;
        lock (_gate)
        {
            if (_device is null && !TryInitialize()) return false;
            if (_device is null) return false;

            int target = 100;
            if (TryReadMsrLocked(MsrTempTarget, out var targetMsr))
            {
                int t = (int)((targetMsr >> 16) & 0xFF);
                if (t is >= 60 and <= 125) target = t;
            }

            bool valid = false;
            int readout = 0;
            if (TryReadMsrLocked(MsrPackageThermStatus, out var pkg) && (pkg & (1UL << 31)) != 0)
            {
                readout = (int)((pkg >> 16) & 0xFF);
                valid = readout > 0;
            }
            if (!valid && TryReadMsrLocked(MsrThermStatus, out var therm) && (therm & (1UL << 31)) != 0)
            {
                readout = (int)((therm >> 16) & 0xFF);
                valid = readout > 0;
            }
            if (!valid) return false;
            double temp = target - readout;
            if (temp is < 5 or > 115) return false;
            temperatureC = temp;
            return true;
        }
    }

    /// <summary>
    /// Reads the current CPU core voltage from IA32_PERF_STATUS (bits 47:32, 1/8192 V units).
    /// </summary>
    public bool TryReadCpuVoltage(out double volts)
    {
        volts = 0;
        if (AppEnvironment.IsSafeMode) return false;
        lock (_gate)
        {
            if (_device is null && !TryInitialize()) return false;
            if (_device is null) return false;
            if (!TryReadMsrLocked(MsrPerfStatus, out var perf)) return false;
            uint vid = (uint)((perf >> 32) & 0xFFFF);
            if (vid == 0) return false;
            double value = vid / 8192.0;
            if (value is < 0.3 or > 2.5) return false;
            volts = value;
            return true;
        }
    }

    /// <summary>
    /// Reads the fused turbo ratio limits from MSR_TURBO_RATIO_LIMIT (0x1AD, P-cores) and
    /// MSR_SECONDARY_TURBO_RATIO_LIMIT (0x650, E-cores). Each 8-bit field is a 100 MHz
    /// ratio; the highest field is the single-core turbo limit. Read-only.
    /// </summary>
    public bool TryReadTurboRatioLimits(out int performanceMhz, out int efficiencyMhz)
    {
        performanceMhz = 0;
        efficiencyMhz = 0;
        if (AppEnvironment.IsSafeMode || !CpuIdentity.IsIntel) return false;
        lock (_gate)
        {
            if (_device is null && !TryInitialize()) return false;
            if (_device is null) return false;
            if (TryReadMsrLocked(MsrTurboRatioLimit, out var pLimit))
                performanceMhz = HighestRatioMhz(pLimit);
            if (TryReadMsrLocked(MsrSecondaryTurboRatioLimit, out var eLimit))
                efficiencyMhz = HighestRatioMhz(eLimit);
            return performanceMhz > 0 || efficiencyMhz > 0;
        }
    }

    private static int HighestRatioMhz(ulong value)
    {
        int best = 0;
        for (int i = 0; i < 8; i++)
        {
            int ratio = (int)((value >> (i * 8)) & 0xFF);
            if (ratio > best) best = ratio;
        }
        if (best is < 10 or > 100) return 0;
        return best * 100;
    }

    /// <summary>
    /// Reads the per-physical-core digital temperature readout (MSR 0x19C) by pinning the
    /// calling thread to one logical CPU per physical core. NaN marks a core whose readout
    /// was unavailable. Returns false when no core could be read.
    /// </summary>
    public bool TryReadCpuCoreTemperatures(out double[] coreTemperatures)
    {
        coreTemperatures = [];
        if (AppEnvironment.IsSafeMode) return false;
        lock (_gate)
        {
            if (_device is null && !TryInitialize()) return false;
            if (_device is null) return false;

            int target = 100;
            if (TryReadMsrLocked(MsrTempTarget, out var targetMsr))
            {
                int t = (int)((targetMsr >> 16) & 0xFF);
                if (t is >= 60 and <= 125) target = t;
            }

            var masks = GetPhysicalCoreMasks();
            if (masks.Count == 0) masks.Add(0); // single fallback read on the current CPU
            var temps = new double[masks.Count];
            int valid = 0;
            IntPtr thread = GetCurrentThread();
            for (int i = 0; i < masks.Count; i++)
            {
                temps[i] = double.NaN;
                IntPtr previous = IntPtr.Zero;
                bool pinned = false;
                if (masks[i] != 0)
                {
                    ulong mask = unchecked((ulong)masks[i]);
                    int bit = BitOperations.TrailingZeroCount(mask);
                    if (bit >= 0 && bit < 64)
                    {
                        previous = SetThreadAffinityMask(thread, new IntPtr(unchecked((long)(1UL << bit))));
                        pinned = previous != IntPtr.Zero;
                    }
                }
                try
                {
                    if (TryReadMsrLocked(MsrThermStatus, out var therm) && (therm & (1UL << 31)) != 0)
                    {
                        int readout = (int)((therm >> 16) & 0xFF);
                        if (readout > 0)
                        {
                            double temp = target - readout;
                            if (temp is >= 5 and <= 115)
                            {
                                temps[i] = temp;
                                valid++;
                            }
                        }
                    }
                }
                finally
                {
                    if (pinned) SetThreadAffinityMask(thread, previous);
                }
            }
            if (valid == 0) return false;
            coreTemperatures = temps;
            return true;
        }
    }

    private static List<long> GetPhysicalCoreMasks()
    {
        var result = new List<long>();
        try
        {
            uint length = 0;
            GetLogicalProcessorInformation(IntPtr.Zero, ref length);
            if (length == 0) return result;
            IntPtr buffer = Marshal.AllocHGlobal((int)length);
            try
            {
                if (!GetLogicalProcessorInformation(buffer, ref length)) return result;
                int size = Marshal.SizeOf<SystemLogicalProcessorInformation>();
                int count = (int)(length / (uint)size);
                for (int i = 0; i < count; i++)
                {
                    var info = Marshal.PtrToStructure<SystemLogicalProcessorInformation>(
                        IntPtr.Add(buffer, i * size));
                    if (info.Relationship != 0) continue; // RelationProcessorCore
                    ulong mask = info.ProcessorMask.ToUInt64();
                    if (mask != 0) result.Add(unchecked((long)mask));
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        catch { }
        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemLogicalProcessorInformation
    {
        public UIntPtr ProcessorMask;
        public int Relationship;
        public IntPtr Union1;
        public IntPtr Union2;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetLogicalProcessorInformation(IntPtr buffer, ref uint returnedLength);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr SetThreadAffinityMask(IntPtr thread, IntPtr affinityMask);

    private bool TryReadEnergyLocked(out double joules, out double unit)
    {
        joules = 0;
        unit = _energyUnit;
        if (!_hasEnergyUnit)
        {
            if (!TryReadMsrLocked(MsrRapPowerUnit, out var unitMsr)) return false;
            int exp = (int)((unitMsr >> 8) & 0x1F);
            if (exp > 24) return false;
            _energyUnit = unit = Math.Pow(2, -exp);
            _hasEnergyUnit = true;
        }
        if (!TryReadMsrLocked(MsrPkgEnergyStatus, out var energy)) return false;
        uint counter = (uint)(energy & 0xFFFFFFFF);
        if (counter == 0 && !_hasEnergySample) return false;
        joules = counter * unit;
        return true;
    }

    /// <summary>
    /// Reads the live package RAPL PL1/PL2 limits and time windows from MSR 0x610.
    /// Power fields are bits 0-14 / 32-46, time windows are bits 17-23 / 49-55,
    /// scaled by the power and time units in MSR_RAPL_POWER_UNIT (0x606).
    /// </summary>
    public bool TryReadRapPowerLimits(out double pl1W, out double pl2W, out double pl1Seconds, out double pl2Seconds)
    {
        pl1W = pl2W = pl1Seconds = pl2Seconds = 0;
        if (AppEnvironment.IsSafeMode) return false;
        lock (_gate)
        {
            if (_device is null && !TryInitialize()) return false;
            if (_device is null) return false;
            if (!TryReadMsrLocked(MsrRapPowerUnit, out var unitMsr)) return false;
            int powerExp = (int)(unitMsr & 0x0F);
            if (powerExp > 15) return false;
            double powerUnit = Math.Pow(2, -powerExp);
            int timeExp = (int)((unitMsr >> 16) & 0x1F);
            if (timeExp > 24) return false;
            double timeUnit = Math.Pow(2, -timeExp);
            if (!TryReadMsrLocked(MsrPkgPowerLimit, out var limitMsr)) return false;
            int pl1Raw = (int)(limitMsr & 0x7FFF);
            int pl2Raw = (int)((limitMsr >> 32) & 0x7FFF);
            if (pl1Raw <= 0 && pl2Raw <= 0) return false;
            double p1 = pl1Raw * powerUnit;
            double p2 = pl2Raw * powerUnit;
            if (p1 is < 1 or > 1000 || p2 is < 1 or > 1000) return false;
            // Time windows are 7-bit fields encoded as 2^Y * (1 + F/4) * time_unit,
            // where F is bits 6:5 and Y is bits 4:0 of the field (Intel SDM Vol. 3B 14.9.3).
            int t1Raw = (int)((limitMsr >> 17) & 0x7F);
            int t2Raw = (int)((limitMsr >> 49) & 0x7F);
            static double DecodeTimeWindow(int raw, double unit)
            {
                if (raw <= 0) return 0;
                int y = raw & 0x1F;
                int f = (raw >> 5) & 0x03;
                return Math.Pow(2, y) * (1.0 + f / 4.0) * unit;
            }
            double t1 = DecodeTimeWindow(t1Raw, timeUnit);
            double t2 = DecodeTimeWindow(t2Raw, timeUnit);
            // An out-of-range or unset window must not discard the readable PL1/PL2 limits.
            if (double.IsNaN(t1) || double.IsInfinity(t1) || t1 < 0 || t1 > 1000) t1 = 0;
            if (double.IsNaN(t2) || double.IsInfinity(t2) || t2 < 0 || t2 > 1000) t2 = 0;
            pl1W = p1;
            pl2W = p2;
            pl1Seconds = t1;
            pl2Seconds = t2;
            return true;
        }
    }

    public bool TryReadRapPowerLimits(out double pl1W, out double pl2W) =>
        TryReadRapPowerLimits(out pl1W, out pl2W, out _, out _);

    /// <summary>
    /// Reads the firmware-managed PL4 peak power limit from MSR_VR_CURRENT_CONFIG (0x601),
    /// bits 12:0, scaled by the power unit in MSR_RAPL_POWER_UNIT (0x606). Read-only.
    /// </summary>
    public bool TryReadRapPl4PowerLimit(out double pl4W)
    {
        pl4W = 0;
        if (AppEnvironment.IsSafeMode) return false;
        lock (_gate)
        {
            if (_device is null && !TryInitialize()) return false;
            if (_device is null) return false;
            if (!TryReadMsrLocked(MsrRapPowerUnit, out var unitMsr)) return false;
            int powerExp = (int)(unitMsr & 0x0F);
            if (powerExp > 15) return false;
            double powerUnit = Math.Pow(2, -powerExp);
            if (!TryReadMsrLocked(MsrVrCurrentConfig, out var pl4Msr)) return false;
            int pl4Raw = (int)(pl4Msr & 0x1FFF);
            if (pl4Raw <= 0) return false;
            double watts = pl4Raw * powerUnit;
            if (watts is < 1 or > 1000) return false;
            pl4W = watts;
            return true;
        }
    }

    /// <summary>Checks whether the RAPL power unit and package energy counter are readable.</summary>
    public bool TryProbePackageEnergy()
    {
        if (AppEnvironment.IsSafeMode) return false;
        lock (_gate)
        {
            if (_device is null && !TryInitialize()) return false;
            if (_device is null) return false;
            return TryReadEnergyLocked(out _, out _);
        }
    }

    /// <summary>
    /// Computes average package power from the 32-bit RAPL energy counter since the previous call.
    /// The first call establishes the baseline and returns false.
    /// </summary>
    public bool TryReadPackagePower(out double watts)
    {
        watts = 0;
        if (AppEnvironment.IsSafeMode) return false;
        lock (_gate)
        {
            if (_device is null && !TryInitialize()) return false;
            if (_device is null) return false;
            if (!TryReadEnergyLocked(out var energy, out var unit)) return false;
            double now = _clock.Elapsed.TotalSeconds;
            if (!_hasEnergySample)
            {
                _hasEnergySample = true;
                _lastEnergyJ = energy;
                _lastEnergySeconds = now;
                return false;
            }
            double dt = now - _lastEnergySeconds;
            if (dt < 0.2)
            {
                // Telemetry and the tray-status timer poll on independent schedules. Do not
                // consume a partial baseline sample for a second caller: return the last valid
                // reading instead so both callers see a stable power value.
                if (_lastPowerWatts > 0)
                {
                    watts = _lastPowerWatts;
                    return true;
                }
                return false;
            }
            double de = energy - _lastEnergyJ;
            if (de < 0) de += Math.Pow(2, 32) * unit; // 32-bit counter wrap
            _lastEnergyJ = energy;
            _lastEnergySeconds = now;
            if (!double.IsFinite(de) || de < 0) return false;
            double w = de / dt;
            if (!double.IsFinite(w) || w is < 0 or >= SensorPlausibility.MaxCpuPackagePowerW) return false;
            _lastPowerWatts = w;
            watts = w;
            return true;
        }
    }

    /// <summary>
    /// Reads package and RAPL domain power counters in one pass. Domains not implemented
    /// by the CPU return null; the 32-bit energy counters are averaged over the poll interval.
    /// </summary>
    public bool TryReadPowerDomains(out CpuRapPowerSample sample)
    {
        sample = default;
        if (AppEnvironment.IsSafeMode) return false;
        lock (_gate)
        {
            if (_device is null && !TryInitialize()) return false;
            if (_device is null) return false;
            double? package = TryReadPackagePower(out var packageW) ? packageW : null;
            if (!_hasEnergyUnit) return false;
            double unit = _energyUnit;
            double now = _clock.Elapsed.TotalSeconds;
            double? ia = ReadDomainPowerLocked(_pp0, MsrPp0EnergyStatus, unit, now);
            double? gt = ReadDomainPowerLocked(_pp1, MsrPp1EnergyStatus, unit, now);
            double? dram = ReadDomainPowerLocked(_dram, MsrDramEnergyStatus, unit, now);
            sample = new CpuRapPowerSample(package, ia, gt, dram);
            return package.HasValue || ia.HasValue || gt.HasValue || dram.HasValue;
        }
    }

    private double? ReadDomainPowerLocked(EnergyDomain domain, uint msr, double unit, double now)
    {
        if (domain.Unsupported) return null;
        if (!TryReadMsrLocked(msr, out var raw))
        {
            domain.Unsupported = true;
            return null;
        }
        uint counter = (uint)(raw & 0xFFFFFFFF);
        if (counter == 0 && !domain.HasSample) return null;
        double energy = counter * unit;
        if (!domain.HasSample)
        {
            domain.HasSample = true;
            domain.LastEnergyJ = energy;
            domain.LastSeconds = now;
            return null;
        }
        double dt = now - domain.LastSeconds;
        if (dt < 0.2) return domain.LastWatts > 0 ? domain.LastWatts : null;
        double de = energy - domain.LastEnergyJ;
        if (de < 0) de += Math.Pow(2, 32) * unit;
        domain.LastEnergyJ = energy;
        domain.LastSeconds = now;
        if (!double.IsFinite(de) || de < 0) return null;
        double watts = de / dt;
        if (!double.IsFinite(watts) || watts is < 0 or >= SensorPlausibility.MaxCpuPackagePowerW) return null;
        domain.LastWatts = watts;
        return watts;
    }

    /// <summary>
    /// Reads live (non-sticky) performance limit reasons from Intel MSRs 0x64F (CORE),
    /// 0x6B0 (GT/iGPU), 0x6B1 (RING), 0x19C/0x1B1 (thermal/power status) and 0x1A2
    /// (PROCHOT activation temperature = TjMax - TCC offset). Read-only; no MSR writes.
    /// </summary>
    public bool TryReadLimitReasons(
        out uint coreActive,
        out uint ringActive,
        out uint gtActive,
        out bool hasGt,
        out bool pkgThermal,
        out bool pkgPower,
        out int? prochotTempC)
    {
        coreActive = 0;
        ringActive = 0;
        gtActive = 0;
        hasGt = false;
        pkgThermal = false;
        pkgPower = false;
        prochotTempC = null;
        if (AppEnvironment.IsSafeMode || !CpuIdentity.IsIntel) return false;
        lock (_gate)
        {
            if (_device is null && !TryInitialize()) return false;
            bool coreOk = TryReadMsrLocked(MsrPerfLimitReasons, out ulong coreRaw);
            bool ringOk = TryReadMsrLocked(MsrRingPerfLimitReasons, out ulong ringRaw);
            bool gtOk = TryReadMsrLocked(MsrGtPerfLimitReasons, out ulong gtRaw);
            bool pkgOk = TryReadMsrLocked(MsrPackageThermStatus, out ulong pkgRaw);
            bool thermOk = TryReadMsrLocked(MsrThermStatus, out ulong thermRaw);
            if (!coreOk && !ringOk && !gtOk && !pkgOk && !thermOk) return false;
            if (coreOk) coreActive = (uint)(coreRaw & 0xFFFFUL);
            // MSR_RING_PERF_LIMIT_REASONS (0x6B1) only defines bits 0, 1, 6, 7, 8, 10, 11.
            if (ringOk) ringActive = (uint)(ringRaw & 0x0DC3UL);
            if (gtOk)
            {
                hasGt = true;
                gtActive = (uint)(gtRaw & 0x0DC3UL);
            }
            if (pkgOk)
            {
                pkgThermal = (pkgRaw & 1UL) != 0;
                pkgPower = (pkgRaw & (1UL << 10)) != 0;
            }
            if (thermOk)
            {
                if ((thermRaw & 1UL) != 0) pkgThermal = true;
                if ((thermRaw & (1UL << 2)) != 0) coreActive |= 0x0001u; // Active PROCHOT#
            }
            if (TryReadMsrLocked(MsrTempTarget, out ulong targetRaw))
            {
                int tjMax = (int)((targetRaw >> 16) & 0xFF);
                int tccOffset = (int)((targetRaw >> 24) & 0x3F);
                int trigger = tjMax - tccOffset;
                if (tjMax is >= 60 and <= 125 && trigger is >= 50 and <= 125)
                    prochotTempC = trigger;
            }
            return true;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _device?.Dispose();
            _device = null;
        }
    }
}
