// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class PcieAspmTests
{
    internal static async Task Run()
    {
        Check(CapabilityRules.PcieAspm(true, 0x200, false) && CapabilityRules.PcieAspm(true, 0, true) &&
              !CapabilityRules.PcieAspm(false, 0x200, true) && !CapabilityRules.PcieAspm(true, 0x1FF, false),
            "PCIe ASPM must require DCHU and WMI 96 bit 9 or page 7 byte 16 bit 3");
        Mapping();
        PreviewAndTransaction();
        await HardwareMapping();
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Mapping()
    {
        Check(WindowsPcieAspmService.ValueFor(PcieAspmPreference.Auto, PowerMode.Quiet) == 2 &&
              WindowsPcieAspmService.ValueFor(PcieAspmPreference.Auto, PowerMode.PowerSaving) == 2 &&
              WindowsPcieAspmService.ValueFor(PcieAspmPreference.Auto, PowerMode.Performance) == 1 &&
              WindowsPcieAspmService.ValueFor(PcieAspmPreference.Auto, PowerMode.Entertainment) == 1 &&
              WindowsPcieAspmService.ValueFor(PcieAspmPreference.Auto, null) == 1 &&
              WindowsPcieAspmService.ValueFor(PcieAspmPreference.Off, PowerMode.Quiet) == 0 &&
              WindowsPcieAspmService.ValueFor(PcieAspmPreference.Moderate, PowerMode.Quiet) == 1 &&
              WindowsPcieAspmService.ValueFor(PcieAspmPreference.Maximum, PowerMode.Performance) == 2,
            "ASPM mapping must be Performance/Entertainment 1, Quiet/Power saving 2, default 1, Off 0");
    }

    private sealed class AspmPlan : IProcessorPolicyStore
    {
        internal readonly Guid Scheme = Guid.NewGuid();
        internal int Ac, Dc;
        internal int FailWrite;
        internal int Writes;
        internal int Activations;

        public Guid ActiveScheme() => Scheme;

        public int? Read(Guid scheme, Guid setting, bool ac) => scheme == Scheme ? (ac ? Ac : Dc) : null;

        public bool Write(Guid scheme, Guid setting, bool ac, int value)
        {
            Writes++;
            if (scheme != Scheme) return false;
            if (ac) Ac = value;
            else Dc = value;
            return FailWrite == 0 || (ac ? 1 : 2) != FailWrite;
        }

        public bool Activate(Guid scheme)
        {
            Activations++;
            return scheme == Scheme;
        }

        public ProcessorPolicyRange? Range(Guid setting, ProcessorPolicyKind kind, int classMaxMhz) => null;
    }

    private static void PreviewAndTransaction()
    {
        Check(AppEnvironment.IsSafeMode, "Offline tests must use safe mode");
        Check(WindowsPcieAspmService.Apply(WindowsPcieAspmService.Maximum).Success &&
              WindowsPcieAspmService.Read() is { Readable: true, Ac: 2, Dc: 2 },
            "The safe-mode ASPM preview must store both AC and DC indices");
        Check(WindowsPcieAspmService.Apply(WindowsPcieAspmService.Off).Success &&
              WindowsPcieAspmService.Read() is { Readable: true, Ac: 0, Dc: 0 } &&
              WindowsPcieAspmService.Apply(3).Status == PowerWriteStatus.NotWritten &&
              WindowsPcieAspmService.Apply(-1).Status == PowerWriteStatus.NotWritten,
            "ASPM writes must accept only 0..2 and allow Off");

        var setting = Guid.NewGuid();
        var plan = new AspmPlan();
        var result = ProcessorPolicyTransaction.Apply(plan, plan.Scheme,
            [new(plan.Scheme, setting, "ASPM", 2, 2, 0, 0, MaxIndex: 2)], null, "PCIe ASPM");
        Check(result.Success && plan is { Ac: 2, Dc: 2, Writes: 2, Activations: 1 },
            "ASPM must verify and activate the active plan after writing AC and DC");
        plan = new AspmPlan { Dc = 1, FailWrite = 2 };
        result = ProcessorPolicyTransaction.Apply(plan, plan.Scheme,
            [new(plan.Scheme, setting, "ASPM", 2, 2, 0, 1, MaxIndex: 2)], null, "PCIe ASPM");
        Check(result.Status == PowerWriteStatus.Restored && plan is { Ac: 0, Dc: 1 },
            "A failed ASPM DC write must restore the previous AC index");
    }

    private static async Task HardwareMapping()
    {
        var settings = new SettingsService();
        using var hardware = new HardwareService(settings);
        await hardware.InitializeAsync();
        Check(hardware.Capabilities.HasPcieAspmControl && hardware.TryReadPcieAspm(out var initial) && initial.Readable,
            "Safe mode must preview the firmware-declared PCIe ASPM capability");
        Check(hardware.SetPowerMode(PowerMode.Quiet) &&
              hardware.TryReadPcieAspm(out var quiet) && quiet is { Ac: 2, Dc: 2 } &&
              hardware.SetPowerMode(PowerMode.PowerSaving) &&
              hardware.TryReadPcieAspm(out var saving) && saving is { Ac: 2, Dc: 2 } &&
              hardware.SetPowerMode(PowerMode.Performance) &&
              hardware.TryReadPcieAspm(out var performance) && performance is { Ac: 1, Dc: 1 } &&
              hardware.SetPowerMode(PowerMode.Entertainment) &&
              hardware.TryReadPcieAspm(out var entertainment) && entertainment is { Ac: 1, Dc: 1 },
            "Auto ASPM must follow Quiet/Power saving 2 and Performance/Entertainment 1");
        Check(settings.Update(s => s.PcieAspm = PcieAspmPreference.Off) &&
              hardware.ApplyPcieAspm(PcieAspmPreference.Off).Success &&
              hardware.SetPowerMode(PowerMode.Quiet) &&
              hardware.TryReadPcieAspm(out var off) && off is { Ac: 0, Dc: 0 },
            "The Off preference must keep ASPM at 0 across power modes");
        Check(settings.Update(s => s.PcieAspm = PcieAspmPreference.Auto),
            "Could not restore the Auto preference");
        hardware.ApplyPcieAspmOnStartup();
        Check(hardware.TryReadPcieAspm(out var startup) && startup.Ac == 2 && startup.Dc == 2,
            "Startup must apply the current power mode mapping");
    }
}
