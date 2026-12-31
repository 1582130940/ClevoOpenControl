// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class FanSchedulerTests
{
    internal static void Run()
    {
        PhysicalSlotsAndSoftwareCurves();
        LegacyEndpointsAndFloor();
        ThermalProtection();
        MissingAndExpiredSamples();
    }

    private static FanLayout Layout(int manual, int firmware = 0, bool legacy = false) => new(new HardwareCapabilities
    {
        HasFanControl = true,
        FanChannelMask = manual,
        FanCurveChannelMask = firmware,
        FanCurvePointCount = firmware == 0 ? 0 : legacy ? FanCurve.LegacyPointCount : FanCurve.PointCount,
        HasLegacyFanTable = legacy,
    });

    private static FanCurve Ramp(int offset) => new(Enumerable.Range(0, FanCurve.PointCount)
        .Select(i => new FanCurvePoint { Temperature = 30 + i * 7, Duty = 20 + offset + i * 4 }).ToList());

    private static FanStatus Sample() => new()
    {
        CpuTemperatureC = 30,
        GpuTemperatureC = 37,
        Gpu2TemperatureC = 44,
        SysTemperatureC = 51,
    };

    private static void Expect(int[]? duties, params int[] expected)
    {
        if (duties is null || !duties.SequenceEqual(expected))
            throw new Exception($"Expected compact fan duties [{string.Join(",", expected)}], got [{string.Join(",", duties ?? [])}]");
    }

    private static void PhysicalSlotsAndSoftwareCurves()
    {
        var curves = new Dictionary<int, FanCurve> { [3] = Ramp(30), [1] = Ramp(10), [2] = Ramp(20), [0] = Ramp(0) };
        if (FanSchedulerRules.Create(Layout(0), curves, null) is not null)
            throw new Exception("An empty manual mask cannot start a schedule");
        var dense = new Dictionary<int, FanCurve> { [0] = Ramp(0), [1] = Ramp(10) };
        if (FanSchedulerRules.Create(Layout(0b0101), dense, null) is not null)
            throw new Exception("A GPU1 curve must not silently replace a missing GPU2 curve");
        int[] expected = [20, 34, 48, 62];
        for (int mask = 1; mask < 16; mask++)
        {
            var layout = Layout(mask);
            var rules = FanSchedulerRules.Create(layout, curves, null);
            if (!layout.IsSoftwareOnly || rules is null) throw new Exception("Missing firmware tables must allow local curves");
            Expect(rules.Evaluate(Sample(), false, 0, crossFanAssist: false), Enumerable.Range(0, 4)
                .Where(slot => (mask & (1 << slot)) != 0).Select(slot => expected[slot]).ToArray());
        }

        Expect(FanSchedulerRules.Create(Layout(3), curves, null)!.Evaluate(Sample(), false, 0, 10), 30, 44);
        Expect(FanSchedulerRules.Create(Layout(3), curves, null)!.Evaluate(Sample(), false, 0, 95), 100, 100);
        Expect(FanSchedulerRules.Create(Layout(3), curves, null)!.Evaluate(Sample(), false, 0, -5), 20, 34);

        // A partial firmware mask is not the list of channels that receive manual packets.
        if (FanSchedulerRules.Create(Layout(0b0101, 1), curves, null) is not null ||
            FanSchedulerRules.Create(Layout(0b1101, 0b0101), curves, null) is not null)
            throw new Exception("Incomplete firmware tables cannot receive automatic defaults");
        var sparse = FanSchedulerRules.Create(Layout(0b1101, 0b1101), curves, null)!;
        curves[2].Points[2].Duty = 99;
        Expect(sparse.Evaluate(Sample(), false, 100, crossFanAssist: false), 20, 48, 62);
        var warmer = Sample();
        warmer.Gpu2TemperatureC = 80;
        var next = sparse.Evaluate(warmer, false, 1100, crossFanAssist: false);
        if (next is not [20, > 48, 62]) throw new Exception("GPU2 filtering must not change CPU or SYS duty");
    }

    private static void LegacyEndpointsAndFloor()
    {
        var layout = Layout(0b0101, 0b0101, legacy: true);
        var saved = new Dictionary<int, FanCurve>
        {
            [0] = new(FanCurve.CreateLegacyDefaultPoints()),
            [2] = new(FanCurve.CreateLegacyDefaultPoints()),
        };
        var live = saved.ToDictionary(pair => pair.Key, pair => pair.Value.Clone());
        live[0].Points[0].Duty = 0;
        live[2].Points[0] = new() { Temperature = 44, Duty = 33 };
        saved[2].Points[1].Duty = 52;
        if (FanSchedulerRules.Create(layout, saved, null) is not null)
            throw new Exception("Classic tables must not fall back to saved endpoints");
        var rules = FanSchedulerRules.Create(layout, saved, live)!;
        Expect(rules.Evaluate(Sample(), false, 0), 20, 33);
        var middle = Sample();
        middle.Gpu2TemperatureC = 60;
        Expect(FanSchedulerRules.Create(layout, saved, live)!.Evaluate(middle, false, 0, crossFanAssist: false), 20, 52);
        if (saved[0].Points[0].Duty != 50 || live[2].Points[1].Duty != 60)
            throw new Exception("Endpoint merging modified a source curve");
        live[2].Points[3].Temperature = 79;
        if (FanSchedulerRules.Create(layout, saved, live) is not null)
            throw new Exception("T3 must be below the live EC endpoint");
    }

    private static void ThermalProtection()
    {
        var curves = Enumerable.Range(0, 4).ToDictionary(slot => slot, _ => Ramp(0));
        var rules = FanSchedulerRules.Create(Layout(15), curves, null)!;
        var sample = Sample();
        Expect(rules.Evaluate(sample, false, 0), 20, 24, 28, 32);
        sample.SysTemperatureC = 86;
        Expect(rules.Evaluate(sample, false, 100), 80, 80, 80, 80);
        sample.SysTemperatureC = 40;
        sample.Gpu2TemperatureC = FanCurve.ThermalFullDutyC;
        Expect(rules.Evaluate(sample, false, 200), 100, 100, 100, 100);
        sample.SysTemperatureC = null;
        if (rules.Evaluate(sample, false, 300) is not null || rules.HasFreshSample(300))
            throw new Exception("Incomplete hot samples must trigger immediate firmware fallback");
    }

    private static void MissingAndExpiredSamples()
    {
        var curves = Enumerable.Range(0, 4).ToDictionary(slot => slot, _ => Ramp(0));
        var rules = FanSchedulerRules.Create(Layout(0b1101), curves, null)!;
        var sample = Sample();
        sample.Gpu2TemperatureC = null;
        if (rules.Evaluate(sample, false, 0) is not null || rules.HasFreshSample(0))
            throw new Exception("GPU1 must not stand in for a missing GPU2 reading");
        sample.Gpu2TemperatureC = 44;
        Expect(rules.Evaluate(sample, false, 1000), 20, 28, 32);
        sample.SysTemperatureC = double.NaN;
        if (rules.Evaluate(sample, false, 3000) is not null || !rules.HasFreshSample(4999) ||
            rules.HasFreshSample(5000) || rules.HasFreshSample(999))
            throw new Exception("Invalid sensor data must not renew the last complete sample");

        if (!FanSchedulerRules.TrySleepState([GpuPowerState.Disabled, GpuPowerState.D3Sleep], out bool allSleeping) ||
            !allSleeping || FanSchedulerRules.TrySleepState([GpuPowerState.Active, GpuPowerState.D3Sleep], out _) ||
            FanSchedulerRules.TrySleepState([GpuPowerState.D3Sleep, GpuPowerState.Unknown], out _))
            throw new Exception("Ambiguous GPU ownership must return to firmware");
        var dual = FanSchedulerRules.Create(Layout(7), curves, null)!;
        sample = Sample();
        sample.GpuTemperatureC = sample.Gpu2TemperatureC = 95;
        Expect(dual.Evaluate(sample, true, 0), 20, 20, 20);
        sample.Gpu2TemperatureC = null;
        Expect(dual.Evaluate(sample, true, 1000), 20, 20, 20);
        var sleeping = FanSchedulerRules.Create(Layout(3), curves, null)!;
        sample = Sample();
        sample.GpuTemperatureC = 97;
        Expect(sleeping.Evaluate(sample, true, 0), 20, 20);
        sample.GpuTemperatureC = null;
        if (sleeping.Evaluate(sample, false, 1000) is not null)
            throw new Exception("An awake GPU with no temperature cannot receive a guessed duty");

        // A present awake GPU without a usable temperature must hold its fan at full duty
        // rather than falling back to a low curve or releasing control.
        var guarded = FanSchedulerRules.Create(Layout(3), curves, null)!;
        sample = Sample();
        sample.GpuTemperatureC = null;
        Expect(guarded.Evaluate(sample, false, 0, guardMissingGpu: true, crossFanAssist: false), 20, 100);
        Expect(FanSchedulerRules.Create(Layout(3), curves, null)!.Evaluate(sample, false, 0, guardMissingGpu: true, crossFanAssist: true), 90, 100);
        sample.GpuTemperatureC = 37;
        Expect(guarded.Evaluate(sample, false, 1000, guardMissingGpu: true), 20, 24);
        sample.CpuTemperatureC = null;
        if (guarded.Evaluate(sample, false, 2000, guardMissingGpu: true) is not null)
            throw new Exception("A missing CPU reading must still stop the schedule");
        sample.CpuTemperatureC = 30;
        sample.GpuTemperatureC = null;
        var sleepingGuard = FanSchedulerRules.Create(Layout(3), curves, null)!;
        Expect(sleepingGuard.Evaluate(sample, true, 0, guardMissingGpu: true), 20, 20);

        int[] boosted = [100, 30];
        FanSchedulerRules.ApplyCrossFanAssist(boosted, 85);
        Expect(boosted, 100, 90);
        int[] quiet = [45, 25];
        FanSchedulerRules.ApplyCrossFanAssist(quiet, 60);
        Expect(quiet, 45, 25);
        int[] warm = [65, 25];
        FanSchedulerRules.ApplyCrossFanAssist(warm, 82);
        Expect(warm, 65, 55);
    }
}
