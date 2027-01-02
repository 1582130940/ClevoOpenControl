// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class PowerTests
{
    internal static void Run()
    {
        ProfilePreflight();
        ProfileCommitAndRollback();
        ProfilePreferences();
        PolicyRanges();
        SwitchStates();
        ParkingPreferences();
        PartialClassSupport();
        PolicyPreflightAndRollback();
        GpuReadback();
        LimitReasonsFormatting();
    }

    private static void LimitReasonsFormatting()
    {
        var none = LimitReasonsSnapshot.FormatIntelReasons(0);
        Check(none.Count == 0, "Zero Intel limit mask must produce no labels");

        var intel = LimitReasonsSnapshot.FormatIntelReasons(0x0001u | 0x0400u | 0x0800u | 0x0100u, pkgThermal: true, pkgPower: true);
        Check(intel.SequenceEqual(["PROCHOT", "THERMAL", "PL1", "PL2", "EDP/OTHER"]),
            "Intel limit reason formatting mismatch: " + string.Join(", ", intel));

        var pkgPowerOnly = LimitReasonsSnapshot.FormatIntelReasons(0, pkgThermal: false, pkgPower: true);
        Check(pkgPowerOnly.SequenceEqual(["POWER"]), "Package power flag must surface when PL1/PL2 bits are clear");

        var turboAtten = LimitReasonsSnapshot.FormatIntelReasons(0x1000u | 0x2000u | 0x4000u);
        Check(turboAtten.SequenceEqual(["TURBO ATTEN"]),
            "Bit 12 (Max Turbo) and reserved bit 14 must be ignored; bit 13 must decode as TURBO ATTEN");

        var gt = LimitReasonsSnapshot.FormatIntelGtReasons(0x0400u | 0x1000u);
        Check(gt.SequenceEqual(["PL1"]), "GT limit reasons must decode PL1 and ignore non-throttle bits");

        var threeTier = ProcessorFrequencyService.DescribeClasses([(0, 2, 1000), (1, 8, 2000), (2, 6, 3000)], true, 5400, 4200);
        Check(threeTier.Count == 3 && threeTier[0].IsPerformanceClass && threeTier[1].IsEfficiencyClass && threeTier[2].IsEfficiencyClass,
            "Three-tier Intel topology must classify top tier as performance and lower tiers as efficiency");
        var amdHybrid = ProcessorFrequencyService.DescribeClasses([(0, 8, 2000), (1, 4, 3000)], false, 0, 0);
        Check(amdHybrid.Count == 2 && amdHybrid[0].IsPerformanceClass && amdHybrid[1].IsEfficiencyClass,
            "AMD hybrid topology must classify performance and efficiency tiers");

        // GpuIdle (0x01) and ApplicationsClocksSetting (0x02) are not throttling.
        Check(LimitReasonsSnapshot.FormatNvidiaReasons(0x03UL).Count == 0,
            "Idle/AppClock NVML bits must not report throttling");
        var gpu = LimitReasonsSnapshot.FormatNvidiaReasons(0x04UL | 0x08UL | 0x40UL | 0x80UL);
        Check(gpu.SequenceEqual(["PwrCap", "HW Thermal", "Power Brake"]),
            "NVIDIA throttle reason formatting mismatch (redundant HW Slowdown must be suppressed): " + string.Join(", ", gpu));
        var hwSlowdownOnly = LimitReasonsSnapshot.FormatNvidiaReasons(0x08UL);
        Check(hwSlowdownOnly.SequenceEqual(["HW Slowdown"]),
            "Standalone HW Slowdown must still be reported");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    // An in-memory page, deliberately returning a shared buffer to detect aliased backups.
    private sealed class Page
    {
        internal readonly byte[] Block = [0, .. BitConverter.GetBytes(45), .. BitConverter.GetBytes(80), .. BitConverter.GetBytes(9.5f)];
        internal readonly List<(int Offset, int Size)> Writes = [];
        internal int FailAt = -1;
        internal int IgnoreAt = -1;
        internal bool IgnoreRestore;
        internal bool LoseReadback;

        private bool Write(int offset, byte[] bytes)
        {
            Writes.Add((offset, bytes.Length));
            bool restore = bytes.Length == PowerLimitTransaction.Length;
            if (restore ? !IgnoreRestore : offset != IgnoreAt) bytes.CopyTo(Block, offset - PowerLimitTransaction.Start);
            return restore || offset != FailAt; // a write can change the field before failing
        }

        internal PowerWriteResult Save(float? time = 28, byte[]? expected = null, bool verify = true,
            Func<bool>? savePreference = null) =>
            PowerLimitTransaction.Save(55, 90, time, expected, () => LoseReadback && Writes.Count != 0 ? null : Block,
                Write, bytes => verify && bytes[0] == 1 && BitConverter.ToInt32(bytes, 1) == 55 &&
                    BitConverter.ToInt32(bytes, 5) == 90 && (!time.HasValue || BitConverter.ToSingle(bytes, 9) == time),
                savePreference ?? (() => true));
    }

    private static void ProfilePreflight()
    {
        int[] times = [1, 2, 3, 4, 5, 6, 7, 8, 10, 12, 14, 16, 20, 24, 28, 32, 40, 48, 56, 64, 80, 96, 112, 128];
        for (int t = 0; t <= 129; ++t)
            Check(PowerLimitTransaction.ValidRequest(1, 4095, t) == times.Contains(t), $"Unexpected PL1 time option: {t}");
        Check(PowerLimitTransaction.ValidRequest(4095, 4095, null) && !PowerLimitTransaction.ValidRequest(0, 1, 1) &&
            !PowerLimitTransaction.ValidRequest(1, 4096, 1) && !PowerLimitTransaction.ValidRequest(90, 55, 28) &&
            !PowerLimitTransaction.ValidRequest(55, 90, 28.5f) && !PowerLimitTransaction.ValidRequest(55, 90, float.NaN) &&
            !PowerLimitTransaction.ValidRequest(55, 90, float.PositiveInfinity), "Invalid PL tuple accepted");
        int writes = 0;
        PowerWriteResult Save(Func<byte[]?> read) => PowerLimitTransaction.Save(55, 90, 28, null, read,
            (_, _) => { writes++; return true; }, _ => true, () => { writes++; return true; });
        var invalid = new byte[13];
        invalid[0] = 2;
        Check(Save(() => null).Status == PowerWriteStatus.NotWritten &&
            Save(() => new byte[12]).Status == PowerWriteStatus.NotWritten &&
            Save(() => new byte[14]).Status == PowerWriteStatus.NotWritten &&
            Save(() => invalid).Status == PowerWriteStatus.NotWritten &&
            Save(() => throw new Exception()).Status == PowerWriteStatus.NotWritten && writes == 0,
            "A missing, malformed or unreadable rollback snapshot must block every PL write");
        var page = new Page();
        var stale = page.Block.ToArray();
        stale[12] ^= 1;
        Check(page.Save(expected: stale).Status == PowerWriteStatus.Stale && page.Writes.Count == 0,
            "An external change to an undisplayed page-6 byte was overwritten");
    }

    private static void ProfileCommitAndRollback()
    {
        var page = new Page();
        Check(page.Save().Success && page.Writes.SequenceEqual([(33, 4), (37, 4), (41, 4), (32, 1)]),
            "PL save flag must be last");
        page = new Page();
        var original = page.Block.ToArray();
        Check(page.Save(null).Success && page.Writes.SequenceEqual([(33, 4), (37, 4), (32, 1)]) &&
            page.Block.AsSpan(9).SequenceEqual(original.AsSpan(9)), "An unspecified window must preserve all four bytes");
        int[] offsets = [33, 37, 41, 32];
        for (int i = 0; i < offsets.Length; i++)
        {
            page = new Page { FailAt = offsets[i] };
            var result = page.Save();
            Check(!result.Success && result.Status == PowerWriteStatus.Restored && page.Block.SequenceEqual(original) &&
                page.Writes.Count == i + 2 && page.Writes[^1] == (32, 13) &&
                page.Writes.Take(i + 1).Select(w => w.Offset).SequenceEqual(offsets.Take(i + 1)),
                $"PL write continued or rollback failed after offset {offsets[i]}");
        }
        page = new Page { IgnoreAt = 37 };
        Check(page.Save().Status == PowerWriteStatus.Restored && page.Writes.SequenceEqual([(33, 4), (37, 4), (32, 13)]),
            "An acknowledged but ignored PL field must stop the commit");
        page = new Page();
        Check(page.Save(verify: false).Status == PowerWriteStatus.Restored && page.Block.SequenceEqual(original),
            "Failed final verification must restore the complete original block");
        page = new Page { FailAt = 37, IgnoreRestore = true };
        Check(page.Save().Status == PowerWriteStatus.Partial, "A successful rollback return code is not proof of restoration");
        page = new Page { LoseReadback = true };
        Check(page.Save().Status == PowerWriteStatus.Partial, "An unreadable rollback was reported as restored");
    }

    private static void ProfilePreferences()
    {
        var page = new Page();
        int saves = 0;
        bool verifiedBeforeSave = false;
        bool Persist()
        {
            saves++;
            verifiedBeforeSave = page.Writes.Count == 4 && page.Block[0] == 1 &&
                BitConverter.ToInt32(page.Block, 1) == 55 && BitConverter.ToInt32(page.Block, 5) == 90;
            return false;
        }
        Check(page.Save(verify: false, savePreference: Persist).Status == PowerWriteStatus.Restored && saves == 0,
            "Preferences were saved before final PL verification");
        page = new Page();
        var result = page.Save(savePreference: Persist);
        Check(result.Success && result.PreferenceNotSaved && saves == 1 && verifiedBeforeSave && page.Writes.Count == 4,
            "A failed preference save hid the verified PL result or rolled back the device");
        page = new Page();
        result = page.Save(savePreference: () => throw new InvalidOperationException());
        Check(result.Success && result.PreferenceNotSaved && page.Writes.Count == 4 && page.Block[0] == 1,
            "Preference exceptions must not enter the PL rollback path");
        Check(new Page().Save() is { Success: true, PreferenceNotSaved: false }, "Unexpected PL preference warning");
    }

    private static void PolicyRanges()
    {
        var epp = ProcessorPolicyRange.Create(ProcessorPolicyKind.Epp, 3, 100, 5, 0);
        Check(epp is { Min: 3, Max: 98, Step: 5 } && epp.Value.Contains(8) && !epp.Value.Contains(10),
            "EPP increment must be anchored at the plan minimum");
        var freq = ProcessorPolicyRange.Create(ProcessorPolicyKind.MaxFrequency, 0, uint.MaxValue, 125, 4380);
        Check(freq is { Min: 125, Max: 4375 } && freq.Value.Contains(0) && !freq.Value.Contains(100) &&
            !freq.Value.Contains(4380), "Frequency grid, per-class ceiling or unlimited value was lost");
        Check(ProcessorPolicyRange.Create(ProcessorPolicyKind.MaxFrequency, 5, 6000, 25, 4300) is
        { Min: 105, Max: 4280, AllowUnlimited: false } &&
            ProcessorPolicyRange.Create(ProcessorPolicyKind.MaxFrequency, 0, 6000, 1, 0) is null &&
            ProcessorPolicyRange.Create(ProcessorPolicyKind.Epp, 0, 100, 0, 0) is null,
            "Missing or incompatible policy metadata enabled a write");
        var unlimited = ProcessorPolicyRange.Create(ProcessorPolicyKind.MaxFrequency, 0, 64000, 1, 4300)!.Value;
        Check(unlimited.ValueAt(0) == 0 && unlimited.ValueAt(1) == 100 && unlimited.PositionOf(99) is null &&
            unlimited.ValueAt(unlimited.LastPosition) == 4300, "Unlimited must be separate from the first legal frequency");
        foreach (var range in new[] { epp!.Value, freq!.Value, unlimited,
                     ProcessorPolicyRange.Create(ProcessorPolicyKind.MaxFrequency, 5, 6000, 25, 4300)!.Value })
        {
            for (int i = 0; i <= range.LastPosition; ++i)
            {
                int value = range.ValueAt(i);
                Check(range.Contains(value) && range.PositionOf(value) == i, "Slider position lost its class grid");
            }
            Check(range.PositionOf(range.Max + 1) is null && range.PositionOf(range.Min - 1) is null,
                "Out-of-range text was silently rounded into a legal position");
        }
    }

    private static void SwitchStates()
    {
        Guid minimum = new("893dee8e-2bef-41e0-89c6-b55d0929964c");
        Guid maximum = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
        Guid parking = new("0cc5b647-c1df-4637-891a-dec35c318583");
        Guid parking1 = new("0cc5b647-c1df-4637-891a-dec35c318584");
        foreach (bool enable in new[] { true, false })
        {
            var plan = new Plan();
            var mixed = new ProcessorSwitchReading(plan.Scheme, 100, 5, 100, 80, []);
            plan.Values[(minimum, true)] = 100;
            plan.Values[(minimum, false)] = 5;
            plan.Values[(maximum, true)] = 100;
            plan.Values[(maximum, false)] = 80;
            Check(mixed is { Dynamic: null, DynamicMixed: true, CanChangeDynamic: true } &&
                (mixed with { MinAc = 5 }).DynamicMixed &&
                (mixed with { MinAc = 5, MaxDc = 100 }).DynamicPreset == true &&
                (mixed with { MinDc = 100, MaxDc = 100 }).DynamicPreset == false &&
                (mixed with { MinAc = 20, MinDc = 20, MaxDc = 100 }).DynamicPreset is null,
                "Mixed or custom ranges must not be advertised as the On/Off presets");
            Check(!WindowsProcessorPolicyService.ApplyPStates(enable, mixed with { MaxDc = null }, plan).Success &&
                !(mixed with { MaxAc = 99 }).CanChangeDynamic &&
                WindowsProcessorPolicyService.ApplyPStates(enable, mixed with { MinDc = 10 }, plan).Status == PowerWriteStatus.Stale &&
                plan.Writes.Count == 0, "Invalid, incomplete or stale ranges became writable");
            Check(WindowsProcessorPolicyService.ApplyPStates(enable, mixed, plan).Success, "Cannot resolve a mixed range");
            foreach (bool ac in new[] { true, false })
                Check(plan.Values[(minimum, ac)] == (enable ? 5 : 100) && plan.Values[(maximum, ac)] == 100,
                    "Dynamic switch did not apply both AC and DC");

            var caps = Classes();
            caps.HasCoreUnparkControl = true;
            plan.Values[(parking, true)] = plan.Values[(parking, false)] = 4;
            plan.Values[(parking1, true)] = 10;
            plan.Values[(parking1, false)] = 30;
            var rows = WindowsProcessorPolicyService.ReadSwitches(caps, plan).Parking;
            Check(rows is [{ EfficiencyClass: 1, Mixed: true, Preset: null }, { EfficiencyClass: 0, Preset: null, Ac: 4 }] &&
                plan.Activations == 1, "Parking classes or legacy percentages were lost on read");
            var row = rows[0];
            plan.Values[(parking1, false)] = 60; // New DC baseline between page load and click.
            plan.OtherValues[(parking1, true)] = 20;
            plan.OtherValues[(parking1, false)] = 70;
            PowerWriteResult Apply(CoreParkingReading reading) => WindowsProcessorPolicyService.ApplyCoreUnpark(
                enable, plan.Scheme, reading, plan, [plan.Scheme, plan.OtherScheme]);
            Check(!Apply(row with { Dc = null }).Success && !Apply(row with { Ac = 101 }).Success &&
                !Apply(row with { EfficiencyClass = 2 }).Success, "An invalid parking policy became writable");
            plan.Switched = true;
            Check(Apply(row).Status == PowerWriteStatus.Stale, "An active-plan change went unnoticed");
            plan.Switched = false;
            Check(Apply(row).Success && plan.Activations == 2, "A stale page blocked a new explicit switch action");
            foreach (bool ac in new[] { true, false })
                Check(plan.Values[(parking, ac)] == 4 && plan.Values[(parking1, ac)] == (enable ? 100 : 0) &&
                    plan.OtherValues[(parking1, ac)] == (enable ? 100 : 0), "Parking change crossed classes or skipped a plan");
            Check(WindowsProcessorPolicyService.ReadSwitches(caps, plan).Parking[0].Preset == enable,
                "Exact 0/100 parking presets were not recognized");
            plan.Values.Remove((parking1, false));
            Check(WindowsProcessorPolicyService.ReadSwitches(caps, plan).Parking is [{ Editable: false }, { Editable: true }],
                "A missing battery index disabled the other class or allowed a partial write");
            caps.ProcessorClasses = [new() { EfficiencyClass = 0 }];
            Check(WindowsProcessorPolicyService.ReadSwitches(caps, plan).Parking is [{ EfficiencyClass: 0 }] &&
                !WindowsProcessorPolicyService.ApplyCoreUnpark(enable, plan.Scheme, row, caps, new SettingsService()).Success,
                "A hidden Windows setting created a second class on a homogeneous processor");
            plan.OtherValues[(parking, true)] = 50;
            int before = plan.Writes.Count;
            Check(!Apply(rows[1]).Success && plan.Writes.Count == before, "A later incomplete plan allowed partial changes");
            plan.OtherValues[(parking, false)] = 75;
            plan.AfterWrite = _ => { plan.Values[(parking, false)] = 33; return true; };
            Check(Apply(rows[1]).Status == PowerWriteStatus.Partial && plan.Values[(parking, true)] == 4 &&
                plan.Values[(parking, false)] == 33 && plan.OtherValues[(parking, true)] == 50,
                "Rollback must restore our own AC write without replacing a concurrent DC edit");
        }
    }

    private static void ParkingPreferences()
    {
        Guid e = new("0cc5b647-c1df-4637-891a-dec35c318583");
        Guid p = new("0cc5b647-c1df-4637-891a-dec35c318584");
        var caps = new HardwareCapabilities
        {
            HasCoreUnparkControl = true,
            CpuVendor = CpuVendor.Intel,
            CpuName = "Example CPU",
            ProcessorClasses = ProcessorFrequencyService.DescribeClasses([(0, 16, 1800), (1, 8, 2400)], true, 4900, 4300),
        };
        var plan = new Plan();
        Guid[] schemes = [plan.Scheme, plan.OtherScheme];
        foreach (var values in new[] { plan.Values, plan.OtherValues })
        {
            values[(e, true)] = 100;
            values[(e, false)] = 10;
            values[(p, true)] = values[(p, false)] = 42;
        }
        var install = Guid.NewGuid();
        var service = new SettingsService();
        string json = "";
        bool Save(CoreParkingPreference preference) => service.TryCommit(s =>
        {
            s.CoreParking = preference;
            return true;
        }, text => json = text);
        PowerWriteResult Choose(int id, bool on, bool failSave = false) => WindowsProcessorPolicyService.ApplyCoreUnpark(
            on, plan.Scheme, WindowsProcessorPolicyService.ReadSwitches(caps, plan).Parking.Single(row => row.EfficiencyClass == id),
            plan, schemes, failSave ? _ => false : Save, service.Current.CoreParking,
            WindowsProcessorPolicyService.ParkingTopology(caps), install);
        PowerWriteResult? Restore(CoreParkingPreference? preference) =>
            WindowsProcessorPolicyService.RestoreCoreParking(caps, preference, install, plan, schemes);
        Check(Restore(SettingsService.ParseProfile("{}").CoreParking) is null && plan.Writes.Count == 0,
            "A Windows mixed pair was adopted as an app preference");
        plan.IgnoreWrite = 1;
        Check(!Choose(0, true).Success && json == "", "An unverified switch was saved for replay");
        plan.IgnoreWrite = 0;
        Check(Choose(0, true).Success && SettingsService.ParseProfile(json).CoreParking is { Class0: true, Class1: null },
            "The first switch changed an untouched class");
        var saved = SettingsService.ParseProfile(json).CoreParking!;
        plan.Values[(e, false)] = 10;
        plan.Writes.Clear();
        Check(Restore(saved) is null && plan.Writes.Count == 0, "An ordinary launch overrode a manual change");
        install = Guid.NewGuid();
        Check(Restore(saved) is { Success: true } && plan.Writes is [var write] && write == (e, false, 100) &&
            plan.Values[(p, false)] == 42, "An update did not repair just the changed E-core battery value");
        Check(Choose(1, false).Success && SettingsService.ParseProfile(json).CoreParking is { Class0: true, Class1: false },
            "Off was not saved independently of the first class");
        saved = SettingsService.ParseProfile(json).CoreParking!;
        install = Guid.NewGuid();
        plan.Writes.Clear();
        int activations = plan.Activations;
        Check(Restore(saved) is { Success: true } && plan.Writes.Count == 0 && plan.Activations == activations,
            "A matching plan was rewritten or reactivated");
        plan.OtherValues[(p, true)] = 55;
        caps.ProcessorClasses.Reverse();
        Check(Restore(saved) is { Success: true } && plan.OtherValues[(p, true)] == 0,
            "Same-version reinstall lost the Off choice or depended on class order");
        plan.Writes.Clear();
        caps.ProcessorClasses[0].CoreCount++;
        Check(Restore(saved) is null && plan.Writes.Count == 0, "Preferences crossed processor topologies");
        caps.ProcessorClasses[0].CoreCount--;
        Check(Choose(0, false, failSave: true) is { Success: true, PreferenceNotSaved: true } &&
            service.Current.CoreParking == saved, "Failed preference save was hidden or published");
    }

    private static readonly Guid Epp0 = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");
    private static readonly Guid Epp1 = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6864");
    private static readonly Guid Epp2 = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6865");
    private static readonly Guid Freq0 = new("75b0ae3f-bce0-45a7-8c89-c9611c25e100");
    private static readonly Guid Freq1 = new("75b0ae3f-bce0-45a7-8c89-c9611c25e101");

    private sealed class Plan : IProcessorPolicyStore
    {
        internal readonly Guid Scheme = Guid.NewGuid();
        internal readonly Guid OtherScheme = Guid.NewGuid();
        internal readonly Dictionary<(Guid, bool), int> OtherValues = [];
        internal bool Switched;
        internal uint Step = 5;
        internal int Activations;
        internal int IgnoreWrite;
        internal Func<int, bool>? AfterWrite;
        internal Func<int, bool>? OnActivate;
        internal readonly List<(Guid Setting, bool Ac, int Value)> Writes = [];
        internal readonly Dictionary<(Guid, bool), int> Values = new()
        {
            [(Epp0, true)] = 10,
            [(Epp0, false)] = 80,
            [(Epp1, true)] = 20,
            [(Epp1, false)] = 70,
            [(Epp2, true)] = 50,
            [(Freq0, true)] = 4000,
            [(Freq0, false)] = 3000,
            [(Freq1, true)] = 0,
            [(Freq1, false)] = 3500,
        };
        public Guid ActiveScheme() => Switched ? Guid.Empty : Scheme;
        private Dictionary<(Guid, bool), int>? For(Guid scheme) =>
            scheme == Scheme ? Values : scheme == OtherScheme ? OtherValues : null;
        public int? Read(Guid scheme, Guid setting, bool ac) =>
            For(scheme) is { } values && values.TryGetValue((setting, ac), out int value) ? value : null;
        public bool Write(Guid scheme, Guid setting, bool ac, int value)
        {
            if (For(scheme) is not { } values) return false;
            Writes.Add((setting, ac, value));
            if (Writes.Count != IgnoreWrite) values[(setting, ac)] = value;
            return AfterWrite?.Invoke(Writes.Count) ?? true;
        }
        public bool Activate(Guid scheme)
        {
            ++Activations;
            return scheme == Scheme && (OnActivate?.Invoke(Activations) ?? true);
        }
        public ProcessorPolicyRange? Range(Guid setting, ProcessorPolicyKind kind, int classMaxMhz) =>
            kind == ProcessorPolicyKind.Epp ? ProcessorPolicyRange.Create(kind, 0, 100, setting == Epp1 ? Step : 1u, 0)
                : ProcessorPolicyRange.Create(kind, 0, 64000, 100, classMaxMhz);
    }

    private static HardwareCapabilities Classes() => new()
    {
        HasEppControl = true,
        HasMaxFrequencyControl = true,
        ProcessorClasses = [new() { EfficiencyClass = 0, MaxMhz = 4300 }, new() { EfficiencyClass = 1, MaxMhz = 4900 },
            new() { EfficiencyClass = 2, MaxMhz = 0 }],
    };

    // Exercise the transaction with identical requests too, including a class with a lower ceiling.
    private static ProcessorPolicyChange[] SameValues(IReadOnlyList<ProcessorPolicyReading> rows,
        ProcessorPolicyKind kind, int ac, int dc) => rows.Where(r => r.Kind == kind && r.Editable)
            .Select(r => new ProcessorPolicyChange(r, ac, dc)).ToArray();

    private static void PartialClassSupport()
    {
        var plan = new Plan();
        var caps = Classes();
        var rows = WindowsProcessorPolicyService.ReadPolicies(caps, plan);
        var half = rows.Single(r => r.Kind == ProcessorPolicyKind.Epp && r.EfficiencyClass == 2);
        Check(half.Ac == 50 && half.Dc is null && !half.Editable && rows.Count(r => r.Editable) == 4,
            "A missing DC index must not invent zero or disable unrelated classes");
        var changes = SameValues(rows, ProcessorPolicyKind.Epp, 35, 65);
        Check(changes.Length == 2 && WindowsProcessorPolicyService.ApplyPolicies(caps, changes, plan).Success &&
            plan.Writes.SequenceEqual([(Epp0, true, 35), (Epp0, false, 65), (Epp1, true, 35), (Epp1, false, 65)]) &&
            plan.Activations == 1, "EPP AC/DC sync did not use exactly the editable classes");
        var freq = rows.Single(r => r.Kind == ProcessorPolicyKind.MaxFrequency && r.EfficiencyClass == 1);
        Check(WindowsProcessorPolicyService.ApplyPolicies(caps, [new(freq, 4800, 3500)], plan).Success &&
            plan.Writes.Count == 5 && plan.Writes[^1] == (Freq1, true, 4800) && plan.Values[(Freq0, true)] == 4000,
            "Single-class frequency edit overwrote a different class or DC");
        rows = WindowsProcessorPolicyService.ReadPolicies(caps, plan);
        changes = SameValues(rows, ProcessorPolicyKind.MaxFrequency, 4800, 0);
        Check(changes.Length == 2 && !WindowsProcessorPolicyService.ApplyPolicies(caps, changes, plan).Success &&
            plan.Writes.Count == 5, "Sync silently skipped the class whose maximum was lower");
        changes = SameValues(rows, ProcessorPolicyKind.MaxFrequency, 4000, 0);
        Check(WindowsProcessorPolicyService.ApplyPolicies(caps, changes, plan).Success && plan.Values[(Freq0, false)] == 0 &&
            plan.Values[(Freq1, true)] == 4000 && plan.Values[(Freq1, false)] == 0, "Frequency sync lost the DC unlimited value");
    }

    private static void PolicyPreflightAndRollback()
    {
        var caps = Classes();
        var plan = new Plan();
        var rows = WindowsProcessorPolicyService.ReadPolicies(caps, plan);
        var changes = SameValues(rows, ProcessorPolicyKind.Epp, 30, 60);
        PowerWriteResult Apply() => WindowsProcessorPolicyService.ApplyPolicies(caps, changes, plan);
        plan.Values.Remove((Epp1, false));
        Check(Apply().Status == PowerWriteStatus.NotWritten && plan.Writes.Count == 0, "Preflight skipped the last DC index");
        plan.Values[(Epp1, false)] = 75;
        Check(Apply().Status == PowerWriteStatus.Stale && plan.Writes.Count == 0, "Stale policy edit overwrote another writer");
        plan.Values[(Epp1, false)] = 70;
        plan.Step = 10;
        Check(Apply().Status == PowerWriteStatus.Stale && plan.Writes.Count == 0, "Range change was ignored");
        plan.Step = 5;
        plan.Switched = true;
        Check(Apply().Status == PowerWriteStatus.Stale && plan.Writes.Count == 0, "Inactive scheme was modified");

        PowerWriteResult Attempt(Plan fresh)
        {
            plan = fresh;
            changes = SameValues(WindowsProcessorPolicyService.ReadPolicies(caps, plan),
                ProcessorPolicyKind.Epp, 30, 60);
            return Apply();
        }
        var result = Attempt(new Plan { AfterWrite = n => n != 2 });
        Check(result.Status == PowerWriteStatus.Restored && result.Target == "PERFEPP 0 DC" &&
            plan.Writes.SequenceEqual([(Epp0, true, 30), (Epp0, false, 60), (Epp0, false, 80), (Epp0, true, 10)]) &&
            plan.Activations == 0, "Failed DC update continued forward or did not roll back in reverse order");
        Check(Attempt(new Plan { IgnoreWrite = 1 }).Status == PowerWriteStatus.Restored && plan.Writes.Count == 1,
            "Ignored AC write did not stop the transaction");
        Check(Attempt(new Plan { AfterWrite = n => n != 2, IgnoreWrite = 3 }).Status == PowerWriteStatus.Partial,
            "Unverified policy rollback masqueraded as restoration");
        Check(Attempt(new Plan { AfterWrite = n => n == 1 ? throw new Exception() : true }).Status == PowerWriteStatus.Restored,
            "A transport exception bypassed rollback");
        Check(Attempt(new Plan { OnActivate = n => n != 1 }).Status == PowerWriteStatus.Restored && plan.Activations == 2,
            "Activation failure was reported as success or the old values were not reactivated");
        Check(Attempt(new Plan { OnActivate = _ => false }).Status == PowerWriteStatus.Partial,
            "Failed rollback activation was ignored");
        result = Attempt(new Plan { AfterWrite = _ => { plan.Switched = true; return true; } });
        Check(!result.Success && plan.Activations == 0 && plan.Values[(Epp0, true)] == 10,
            "A scheme switch during a write reactivated the old plan");
        result = Attempt(new Plan { OnActivate = _ => { plan.Values[(Epp0, true)] = 77; return true; } });
        Check(result.Status == PowerWriteStatus.Partial && plan.Values[(Epp0, true)] == 77,
            "Post-activation readback missed a third-party edit or rollback overwrote it");
    }

    private static void GpuReadback()
    {
        var limit = new GpuPowerLimitInfo { RequestedW = 150, EnforcedW = 130, CurrentW = 130 };
        Check(HardwareService.GpuLimitConfirmed(true, 150, limit) && !HardwareService.GpuLimitConfirmed(true, 130, limit) &&
            !HardwareService.GpuLimitConfirmed(false, 150, limit) && !HardwareService.GpuLimitConfirmed(true, 150.01, limit) &&
            !HardwareService.GpuLimitConfirmed(true, 150, null), "GPU request verification used an unrelated ceiling or failed command");

        var enforcedOnly = new GpuPowerLimitInfo { RequestedW = null, EnforcedW = 175, CurrentW = 175, MinW = 5, MaxW = 175 };
        Check(HardwareService.GpuLimitConfirmed(true, 175, enforcedOnly) && enforcedOnly.IsConfigurable &&
              enforcedOnly.ActiveW == 175 && !enforcedOnly.HasDistinctRequest,
            "An enforced-only read-back must verify 175 W and stay configurable");

        var stale = new GpuPowerLimitInfo
        {
            RequestedW = 150, EnforcedW = 175, CurrentW = 175, DefaultW = 150, MinW = 5, MaxW = 175,
        };
        Check(stale.ActiveW == 175 && stale.HasDistinctRequest && stale.CanReset &&
              stale.DiffersFromCurrent(150) && !stale.DiffersFromCurrent(175) &&
              HardwareService.GpuLimitConfirmed(true, 150, stale) && !HardwareService.GpuLimitConfirmed(true, 175, stale),
            "Current 175 W with a stale 150 W request must display 175, hide nothing, and confirm against the request");

        var locked = new GpuPowerLimitInfo { CurrentW = 150, DefaultW = 150, MinW = 150, MaxW = 150 };
        Check(!locked.IsConfigurable && !locked.HasDistinctRequest && !locked.CanReset,
            "A locked min == max range must not be treated as configurable dynamic TDP");

        var unsupported = new GpuPowerLimitInfo
        {
            CurrentW = 150, DefaultW = 150, MinW = 5, MaxW = 175, SupportsSoftwareLimit = false,
        };
        Check(!unsupported.IsConfigurable,
            "A device whose driver has no software power-limit interface must not show the GPU power-limit card");

        var clamped = new GpuPowerLimitInfo { CurrentW = 190, DefaultW = 150, MinW = 5, MaxW = 175 };
        Check(clamped.ActiveW == 175, "Displayed active limit must stay inside the writable range");

        var reset = new GpuPowerLimitInfo
        {
            RequestedW = 150, EnforcedW = 150, CurrentW = 150, DefaultW = 150, MinW = 5, MaxW = 175,
        };
        Check(reset.ActiveW == 150 && !reset.CanReset && !reset.HasDistinctRequest &&
              reset.DiffersFromCurrent(175),
            "Resetting the software request to 150 W must report 150 W as current even when the driver keeps power.limit N/A");

        Check(OsHardwareProvider.NvidiaSmiReportedFailure("Changing power management limit is not supported for GPU: X") &&
              OsHardwareProvider.NvidiaSmiReportedFailure("Adaptive TGP mode is not supported for GPU X.\nTreating as warning and moving on.") &&
              !OsHardwareProvider.NvidiaSmiReportedFailure("Power limit for GPU 00000000:01:00.0 was set to 175.00 W from 150.00 W."),
            "nvidia-smi warning output with exit code 0 must not be treated as a successful power limit write");
    }
}
