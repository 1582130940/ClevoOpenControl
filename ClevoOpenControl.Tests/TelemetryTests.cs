// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class TelemetryTests
{
    internal static void Run()
    {
        PdhFormattingAndWarmup();
        var caps = new HardwareCapabilities { HasDiscreteGpu = true };
        var sample = new TelemetrySnapshot { CpuUsagePercent = 0, CpuFrequencyMhz = 2100, GpuPowerState = GpuPowerState.D3Sleep };
        if (TelemetryService.NeedsCounterWarmup(caps, sample)) throw new Exception("Sleeping GPU must not trigger a new poll");
        caps.HasNpu = true;
        if (!TelemetryService.NeedsCounterWarmup(caps, sample)) throw new Exception("NPU warmup depends on GPU sleep");
        sample.NpuUsagePercent = 0;
        if (TelemetryService.NeedsCounterWarmup(caps, sample)) throw new Exception("Idle counters are valid samples");
        CpuAndCapacity();
        SharedEngines();
        SleepingGpuAndFans();
        BatteryReadings();
        LhmExpiryAndBackoff();
        GpuPowerPlausibility();
        CadencePolicy();
    }

    private static void CadencePolicy()
    {
        if (TelemetryCadence.FanSampleMs > 500 || TelemetryCadence.CpuFastMs > 500 ||
            TelemetryCadence.NvmlMs > 1_000 || TelemetryCadence.GpuCounterMs > 1_000 ||
            TelemetryCadence.BatteryMs < 5_000 || TelemetryCadence.NpuUsageMs < 5_000 ||
            TelemetryCadence.MemorySpdMs < 5_000 || TelemetryCadence.DiskTemperatureMs < 10_000 ||
            TelemetryCadence.LhmSampleMs < 2_000 || TelemetryCadence.TrayIntervalMs < 3_000 ||
            TelemetryCadence.PowerRegisterPollMs < 3_000 || TelemetryCadence.SystemStatePollMs < 3_000)
            throw new Exception("Telemetry cadence must keep fast channels fresh and slow channels cached");
    }

    private static void GpuPowerPlausibility()
    {
        if (TelemetryService.NormalizeGpuPowerW(593, "NVIDIA GeForce RTX 3070 Laptop GPU") is not null ||
            TelemetryService.NormalizeGpuPowerW(255.4, "NVIDIA GeForce RTX 3070 Laptop GPU") != 255.4 ||
            TelemetryService.NormalizeGpuPowerW(500, "NVIDIA GeForce RTX 4090 Laptop GPU") != 500 ||
            TelemetryService.NormalizeGpuPowerW(500.1, "NVIDIA GeForce RTX 4090 Laptop GPU") is not null ||
            TelemetryService.NormalizeGpuPowerW(900, "NVIDIA GeForce RTX 4090") != 900 ||
            TelemetryService.NormalizeGpuPowerW(2000.1, "NVIDIA GeForce RTX 4090") is not null ||
            TelemetryService.NormalizeGpuPowerW(0, "NVIDIA GeForce RTX 4090 Laptop GPU") is not null ||
            TelemetryService.NormalizeGpuPowerW(double.NaN, "NVIDIA GeForce RTX 4090") is not null ||
            TelemetryService.NormalizeGpuPowerW(null, "NVIDIA GeForce RTX 4090") is not null)
            throw new Exception("GPU power readings must reject wake artefacts and out-of-range values");
    }

    private static void PdhFormattingAndWarmup()
    {
        if (PdhCounterQuery.Format != (0x200u | 0x8000u) ||
            !PdhCounterQuery.IsValidValue(0, 0) || !PdhCounterQuery.IsValidValue(1, 175) ||
            PdhCounterQuery.IsValidValue(2, 50) || PdhCounterQuery.IsValidValue(0xC0000BC6, 0) ||
            PdhCounterQuery.IsValidValue(0, -1) || PdhCounterQuery.IsValidValue(1, double.NaN) ||
            PdhCounterQuery.IsValidValue(0, double.PositiveInfinity))
            throw new Exception("PDH must accept valid/new finite nonnegative doubles without capping turbo");

        // No native handles are opened: only the collection decision is evaluated.
        using var engine = new PdhCounterQuery("GPU Engine", "Utilization Percentage");
        using var performance = new PdhCounterQuery("Processor Information", "% Processor Performance");
        using var frequency = new PdhCounterQuery("Processor Information", "Processor Frequency");
        using var memory = new PdhCounterQuery("GPU Adapter Memory", "Dedicated Usage");
        if (engine.NextStep(null, 100) != PdhCounterQuery.CollectionStep.Prime ||
            engine.NextStep(100, 319) != PdhCounterQuery.CollectionStep.Skip ||
            engine.NextStep(100, 320) != PdhCounterQuery.CollectionStep.Format ||
            performance.NextStep(null, 0) != PdhCounterQuery.CollectionStep.Prime ||
            performance.NextStep(100, 30_101) != PdhCounterQuery.CollectionStep.Prime ||
            frequency.NextStep(null, 0) != PdhCounterQuery.CollectionStep.Format ||
            memory.NextStep(null, 0) != PdhCounterQuery.CollectionStep.Format)
            throw new Exception("PDH rate counters must prime without waiting; gauges are immediately usable");
    }

    private static void CpuAndCapacity()
    {
        if (OsHardwareProvider.CalculateCpuUsagePercent(0, 0, 0) is not null ||
            OsHardwareProvider.CalculateCpuUsagePercent(101, 100, 0) is not null ||
            OsHardwareProvider.CalculateCpuUsagePercent(0, 10, -1) is not null ||
            OsHardwareProvider.CalculateCpuUsagePercent(100, 100, 0) != 0 ||
            OsHardwareProvider.CalculateCpuUsagePercent(50, 80, 20) != 50 ||
            OsHardwareProvider.CalculateCpuUsagePercent(0, 60, 40) != 100)
            throw new Exception("CPU deltas must distinguish no interval from a real idle interval");
        if (OsHardwareProvider.EstimateCpuFrequencyMhz(175, 2400) != 4200 ||
            OsHardwareProvider.EstimateCpuFrequencyMhz(100, 0) is not null ||
            OsHardwareProvider.EstimateCpuFrequencyMhz(double.NaN, 2400) is not null)
            throw new Exception("Invalid nominal clock or capped CPU performance ratio");

        const ulong gb = 1UL << 30;
        if (OsHardwareProvider.TryCalculateCapacity(0, 0, out _, out _, out _) ||
            OsHardwareProvider.TryCalculateCapacity(gb, 2 * gb, out _, out _, out _) ||
            !OsHardwareProvider.TryCalculateCapacity(gb, gb, out var used, out var total, out var percent) ||
            used != 0 || total != 1 || percent != 0 ||
            !OsHardwareProvider.TryCalculateCapacity(4 * gb, gb, out used, out total, out percent) ||
            used != 3 || total != 4 || percent != 75)
            throw new Exception("Capacity values must describe a single valid snapshot");
    }

    private static void SharedEngines()
    {
        List<(string Name, double Value)> engines = [("gpu", 14), ("npu", 0), ("gpu", 70)];
        if (GpuPerfCounterSampler.FindMaximum(engines, name => name == "gpu") != 70 ||
            GpuPerfCounterSampler.FindMaximum(engines, name => name == "npu") != 0 ||
            GpuPerfCounterSampler.FindMaximum(engines, name => name == "missing") is not null ||
            engines.Count != 3)
            throw new Exception("Per-device filters must not consume shared instances or invent zero usage");
        var idleGpu = new NvmlClient.NvmlSample { PowerW = 0 };
        if (default(NvmlClient.NvmlSample).HasAny || !idleGpu.HasAny)
            throw new Exception("A real zero-watt reading is not a missing NVIDIA sample");
    }

    private static void SleepingGpuAndFans()
    {
        var caps = new HardwareCapabilities
        {
            HasFanControl = true,
            HasCpuFan = true,
            HasGpuFan = true,
            HasSystemFan = true,
            FanChannelMask = 11,
            HasGpuTemperature = true,
            HasDiscreteGpu = true,
            HasNpu = true,
        };
        var fans = new FanStatus { ReportedMask = 15, HasRpm = true, Fan1Rpm = 0, Fan2Rpm = 1200, Fan4Rpm = 900, GpuTemperatureC = 68 };
        var annotated = fans.Clone();
        annotated.CpuTemperatureC = 99;
        if (fans.CpuTemperatureC is not null)
            throw new Exception("Caller annotation leaked into the shared fan sample");
        var previous = new TelemetrySnapshot
        {
            GpuName = "dGPU",
            NpuName = "NPU",
            GpuPowerState = GpuPowerState.Active,
            GpuUsagePercent = 30,
            GpuTemperatureC = 61,
            GpuClockMhz = 1500,
            GpuMemoryClockMhz = 1200,
            GpuMemoryClockEffectiveMhz = 9600,
            GpuMemoryTemperatureC = 65,
            GpuPowerW = 20,
            GpuMemoryUsedMb = 800,
            GpuMemoryTotalMb = 4096,
            GpuFanRpm = 1000,
            NpuUsagePercent = 12,
            DiskTotalGb = 128,
            CpuCoreTemperaturesC = [55],
        };
        foreach (var state in new[] { GpuPowerState.D3Sleep, GpuPowerState.Disabled })
        {
            var snap = TelemetryService.NewSnapshot(previous, state);
            snap.NpuUsagePercent = 0;
            TelemetryService.ApplyFanStatus(snap, caps, fans);
            if (snap.FanChannels.Count != 2 || snap.FanChannels.Any(c => c.Role is FanChannelRole.Gpu or FanChannelRole.Gpu2) ||
                snap.GpuPowerState != state || snap.GpuName != "dGPU" || snap.GpuUsagePercent.HasValue ||
                snap.GpuTemperatureC.HasValue || snap.GpuClockMhz.HasValue || snap.GpuMemoryClockMhz.HasValue ||
                snap.GpuMemoryClockEffectiveMhz.HasValue || snap.GpuMemoryTemperatureC.HasValue ||
                snap.GpuPowerW.HasValue || snap.GpuMemoryUsedMb.HasValue || snap.GpuMemoryTotalMb.HasValue ||
                snap.GpuFanRpm.HasValue || snap.CpuFanRpm != 0 || snap.SystemFanRpm != 900 ||
                snap.NpuName != "NPU" || snap.NpuUsagePercent != 0 || snap.DiskTotalGb.HasValue ||
                snap.CpuCoreTemperaturesC.Count != 0 || previous.GpuTemperatureC != 61)
                throw new Exception("Sleep must suppress stale GPU and EC data, not independent NPU/CPU/system readings");
        }

        var awake = TelemetryService.NewSnapshot(previous, GpuPowerState.Active);
        TelemetryService.ApplyFanStatus(awake, caps, null);
        if (awake.CpuFanRpm.HasValue || awake.GpuFanRpm.HasValue || awake.SystemFanRpm.HasValue ||
            awake.GpuTemperatureC.HasValue || awake.FanChannels.Count != 0)
            throw new Exception("Failed fan reads must not report stopped fans");
        TelemetryService.ApplyFanStatus(awake, caps, fans);
        if (awake.CpuFanRpm != 0 || awake.GpuFanRpm != 1200 || awake.GpuTemperatureC != 68 ||
            awake.FanChannels.Count != 3 ||
            awake.FanChannels.First(c => c.Slot == 0) is not { Role: FanChannelRole.Cpu, Rpm: 0, Duty: 0 } ||
            awake.FanChannels.First(c => c.Slot == 1) is not { Role: FanChannelRole.Gpu, Rpm: 1200 } ||
            awake.FanChannels.First(c => c.Slot == 3) is not { Role: FanChannelRole.System, Rpm: 900 })
            throw new Exception("Valid EC readings were not used on wake");
        caps.FanChannelMask = 13;
        fans.Fan3Rpm = 710;
        awake.GpuTemperatureC = 54;
        TelemetryService.ApplyFanStatus(awake, caps, fans);
        var sparse = TelemetryService.NewSnapshot(previous, GpuPowerState.Active);
        TelemetryService.ApplyFanStatus(sparse, caps, new() { ReportedMask = 1, HasRpm = true, Fan1Rpm = 1000 });
        if (sparse.CpuFanRpm != 1000 || sparse.GpuFanRpm.HasValue || sparse.SystemFanRpm.HasValue ||
            sparse.FanChannels.Count != 1 || sparse.FanChannels[0].Slot != 0)
            throw new Exception("A missing channel became a stopped fan");
        if (awake.GpuFanRpm != 710 || awake.GpuTemperatureC != 54)
            throw new Exception("Sparse fan masks or vendor temperature precedence were lost");
    }

    private static void BatteryReadings()
    {
        var snap = new TelemetrySnapshot();
        TelemetryService.ApplyBattery(snap, new BatteryDetailedInfo { Percent = 0, ChargeRateW = 0, VoltageV = 15 });
        if (snap.BatteryPercent != 0 || snap.BatteryChargeW != 0 || snap.BatteryVoltageV != 15)
            throw new Exception("Valid zero battery metrics were discarded");
        TelemetryService.ApplyBattery(snap, new BatteryDetailedInfo { DischargeRateW = 3 });
        if (snap.BatteryPercent.HasValue || snap.BatteryChargeW.HasValue || snap.BatteryDischargeW != 3)
            throw new Exception("A missing battery percentage must not become 0%");
        TelemetryService.ApplyBattery(snap, null);
        if (snap.BatteryDischargeW.HasValue || snap.BatteryVoltageV.HasValue || snap.BatteryStatus != "—")
            throw new Exception("Battery refresh failure left stale readings");
    }

    private static void LhmExpiryAndBackoff()
    {
        var cache = new LhmSnapshotCache();
        var sample = new LhmSnapshot { Cpu = new LhmCpuSample { PackageTempC = 44 } };
        static LhmSnapshot? Unexpected() => throw new Exception("LHM cache/cooldown was bypassed");
        int reads = 0;
        if (cache.GetOrRefresh(0, true, () => { reads++; return sample; }) != sample ||
            cache.GetOrRefresh(4_999, true, Unexpected) != sample ||
            cache.GetOrRefresh(5_000, false, () => { reads++; return null; }) is not null)
            throw new Exception("LHM reused an expired sample or bypassed its expiry");
        if (reads != 2) throw new Exception("LHM cache refreshed a live sample early");
        if (cache.GetOrRefresh(124_999, false, Unexpected) is not null ||
            cache.GetOrRefresh(125_000, true, () => { reads++; return new LhmSnapshot(); }) is not null ||
            cache.GetOrRefresh(135_000, true, Unexpected) is not null ||
            cache.GetOrRefresh(245_000, true, () => { reads++; return sample; }) != sample)
            throw new Exception("Missing and empty LHM snapshots must both trigger a bounded retry delay");
        cache.Reset();
        if (cache.GetOrRefresh(245_001, false, () => { reads++; return sample; }) != sample)
            throw new Exception("Wake invalidation reused a pre-sleep LHM reading");
        cache.Reset();
        var cpuOnly = new LhmSnapshot { Cpu = new LhmCpuSample { PackageTempC = 50 } };
        if (cache.GetOrRefresh(245_002, false, () => { reads++; return cpuOnly; }) != cpuOnly ||
            cache.GetOrRefresh(245_003, false, Unexpected) != cpuOnly ||
            cache.GetOrRefresh(245_004, true, () => { reads++; return sample; }) != sample ||
            reads != 7)
            throw new Exception("A GPU-less LHM snapshot must be reused only for GPU-less polls");
    }
}
