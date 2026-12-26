// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;
using ClevoOpenControl.Services.Hardware;
using LibreHardwareMonitor.Hardware;

namespace ClevoOpenControl.Tests;

internal static class MultiGpuTests
{
    internal static void Run()
    {
        SelectionRules();
        FanRows();
        LhmMatching();
    }

    private static void SelectionRules()
    {
        var readings = new List<GpuTelemetryReading>
        {
            new() { Id = "d1", Name = "NVIDIA GeForce RTX 2080", IsDiscrete = true, Vendor = GpuVendor.Nvidia },
            new() { Id = "d2", Name = "NVIDIA GeForce RTX 2080", IsDiscrete = true, Vendor = GpuVendor.Nvidia },
            new() { Id = "i1", Name = "Intel UHD Graphics", IsDiscrete = false, Vendor = GpuVendor.Intel },
        };
        if (GpuSelectionRules.Resolve(readings, "d2", "NVIDIA GeForce RTX 2080")?.Id != "d2" ||
            GpuSelectionRules.Resolve(readings, "missing", "Intel UHD Graphics")?.Id != "i1" ||
            GpuSelectionRules.Resolve(readings, null, null)?.Id != "d1" ||
            GpuSelectionRules.Resolve([], "d1", "x") is not null)
            throw new Exception("GPU selection must prefer the explicit adapter, then the primary match, then a discrete GPU");
    }

    private static void FanRows()
    {
        var caps = new HardwareCapabilities
        {
            HasFanControl = true,
            HasCpuFan = true,
            HasGpuFan = true,
            FanChannelMask = 0x07,
            HasGpuTemperature = true,
        };
        var fans = new FanStatus
        {
            ReportedMask = 0x07, HasRpm = true,
            Fan1Rpm = 1000, Fan2Rpm = 1200, Fan3Rpm = 1300,
            GpuTemperatureC = 60, Gpu2TemperatureC = 70,
        };
        var three = new TelemetrySnapshot { GpuPowerState = GpuPowerState.Active };
        TelemetryService.ApplyFanStatus(three, caps, fans);
        if (three.CpuFanRpm != 1000 || three.GpuFanRpm != 1200 || three.GpuFan2Rpm != 1300 ||
            three.SystemFanRpm is not null || three.GpuTemperatureC != 60 ||
            three.FanChannels.Select(c => (c.Slot, c.Role, c.Rpm)).ToArray() is not
                [(0, FanChannelRole.Cpu, 1000), (1, FanChannelRole.Gpu, 1200), (2, FanChannelRole.Gpu2, 1300)])
            throw new Exception("Three-fan systems must expose Fan 2 and Fan 3 separately");

        caps.FanChannelMask = 0x03;
        var two = new TelemetrySnapshot { GpuPowerState = GpuPowerState.Active };
        TelemetryService.ApplyFanStatus(two, caps, fans);
        if (two.GpuFanRpm != 1200 || two.GpuFan2Rpm is not null)
            throw new Exception("Two-fan systems must not invent a second GPU fan");

        caps.FanChannelMask = 0x01;
        caps.HasGpuFan = false;
        var single = new TelemetrySnapshot { GpuPowerState = GpuPowerState.Active };
        TelemetryService.ApplyFanStatus(single, caps, fans);
        if (single.CpuFanRpm != 1000 || single.GpuFanRpm is not null || single.GpuFan2Rpm is not null)
            throw new Exception("Single-fan and integrated systems must not show Fan 2 or Fan 3");

        caps.FanChannelMask = 0x0D;
        caps.HasGpuFan = true;
        var sparse = new TelemetrySnapshot { GpuPowerState = GpuPowerState.Active };
        TelemetryService.ApplyFanStatus(sparse, caps, fans);
        if (sparse.GpuFanRpm != 1300 || sparse.GpuFan2Rpm is not null)
            throw new Exception("A sparse GPU2-only mask must map to Fan 3");

        var sleeping = new TelemetrySnapshot { GpuPowerState = GpuPowerState.D3Sleep };
        TelemetryService.ApplyFanStatus(sleeping, caps, fans);
        if (sleeping.GpuFanRpm is not null || sleeping.GpuFan2Rpm is not null || sleeping.CpuFanRpm != 1000 ||
            sleeping.FanChannels.Count != 1 || sleeping.FanChannels[0].Slot != 0)
            throw new Exception("Sleeping GPU must suppress GPU fan rows without hiding CPU fan");
    }

    private static void LhmMatching()
    {
        var entries = new List<LhmGpuEntry>
        {
            new("NVIDIA GeForce RTX 2080", HardwareType.GpuNvidia, new LhmGpuSample()),
            new("NVIDIA GeForce RTX 2080", HardwareType.GpuNvidia, new LhmGpuSample()),
            new("Intel UHD Graphics", HardwareType.GpuIntel, new LhmGpuSample()),
        };
        var used = new HashSet<int>();
        int first = GpuSelectionRules.MatchLhmEntry(entries, used, "NVIDIA GeForce RTX 2080");
        used.Add(first);
        int second = GpuSelectionRules.MatchLhmEntry(entries, used, "NVIDIA GeForce RTX 2080");
        used.Add(second);
        int missing = GpuSelectionRules.MatchLhmEntry(entries, used, "NVIDIA GeForce RTX 2080");
        int intel = GpuSelectionRules.MatchLhmEntry(entries, used, "Intel UHD Graphics");
        if (first != 0 || second != 1 || missing != -1 || intel != 2)
            throw new Exception("LHM samples must match each GPU without reusing one adapter's sensors");
    }
}
