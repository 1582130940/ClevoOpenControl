// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services;

public sealed record ProcessorSwitchReading(Guid Scheme, int? MinAc, int? MinDc, int? MaxAc, int? MaxDc,
    int? UnparkAc, int? UnparkDc)
{
    // Even two dynamic ranges (or two parking percentages below 100) can differ.
    // Never collapse different plan values into an apparent common switch position.
    public bool CanChangeDynamic => Scheme != Guid.Empty && ValidRange(MinAc, MaxAc) && ValidRange(MinDc, MaxDc);
    public bool DynamicMixed => CanChangeDynamic && (MinAc != MinDc || MaxAc != MaxDc);
    public bool? Dynamic => CanChangeDynamic && !DynamicMixed ? MinAc < MaxAc : null;

    public bool CanChangeUnpark => Scheme != Guid.Empty && UnparkAc is >= 0 and <= 100 && UnparkDc is >= 0 and <= 100;
    public bool UnparkMixed => CanChangeUnpark && UnparkAc != UnparkDc;
    public bool? Unpark => CanChangeUnpark && !UnparkMixed ? UnparkAc == 100 : null;

    private static bool ValidRange(int? min, int? max) => min >= 0 && max <= 100 && min <= max;
}

/// <summary>Windows processor policy indices, not hardware MSR switches or measured clocks.</summary>
public static class WindowsProcessorPolicyService
{
    private static readonly Guid SubProcessor = new("54533251-82be-4824-96c1-47b60b740d00");
    private static readonly Guid ProcThrottleMin = new("893dee8e-2bef-41e0-89c6-b55d0929964c");
    private static readonly Guid ProcThrottleMax = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
    private static readonly Guid ProcMinCores = new("0cc5b647-c1df-4637-891a-dec35c318583");
    private static readonly Guid[] PerfEppByClass =
    [
        new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863"),
        new("36687f9e-e3a5-4dbf-b1dc-15eb381c6864"),
        new("36687f9e-e3a5-4dbf-b1dc-15eb381c6865"),
    ];
    private static readonly Guid[] ProcMaxFreqByClass =
    [
        new("75b0ae3f-bce0-45a7-8c89-c9611c25e100"),
        new("75b0ae3f-bce0-45a7-8c89-c9611c25e101"),
        new("75b0ae3f-bce0-45a7-8c89-c9611c25e102"),
    ];

    public const int EppDefaultMin = 0;
    public const int EppDefaultMax = 100;
    public const int ProcessorStateMin = 5;
    public const int ProcessorStateMax = 100;
    public const int MaxFrequencyMinMhz = 100;
    public const int MaxFrequencyCeilingMhz = 64000;

    // PowerSetActiveScheme is process-external state. Serialize our readers and
    // writers, and still check the scheme and original values inside a transaction.
    private static readonly object PolicyGate = new();
    private static readonly NativeStore Windows = new();
    private static readonly PreviewStore Preview = new();
    private static IProcessorPolicyStore Store => AppEnvironment.IsSafeMode ? Preview : Windows;

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid,
        ref Guid powerSettingGuid, out uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid,
        ref Guid powerSettingGuid, out uint dcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid,
        ref Guid powerSettingGuid, uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid,
        ref Guid powerSettingGuid, uint dcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadValueMin(IntPtr rootPowerKey, ref Guid subGroupGuid, ref Guid powerSettingGuid,
        out uint valueMinimum);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadValueMax(IntPtr rootPowerKey, ref Guid subGroupGuid, ref Guid powerSettingGuid,
        out uint valueMaximum);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadValueIncrement(IntPtr rootPowerKey, ref Guid subGroupGuid, ref Guid powerSettingGuid,
        out uint valueIncrement);

    [DllImport("powrprof.dll")]
    private static extern uint PowerEnumerate(IntPtr rootPowerKey, IntPtr schemeGuid, IntPtr subGroupGuid,
        uint accessFlags, uint index, byte[] buffer, ref uint bufferSize);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private sealed class NativeStore : IProcessorPolicyStore
    {
        public Guid ActiveScheme()
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) != 0 || ptr == IntPtr.Zero) return Guid.Empty;
            try { return Marshal.PtrToStructure<Guid>(ptr); }
            finally { LocalFree(ptr); }
        }

        public int? Read(Guid scheme, Guid setting, bool ac)
        {
            var sub = SubProcessor;
            uint value;
            uint error = ac ? PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out value)
                            : PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out value);
            return error == 0 && value <= int.MaxValue ? (int)value : null;
        }

        public bool Write(Guid scheme, Guid setting, bool ac, int value)
        {
            var sub = SubProcessor;
            return ac ? PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, (uint)value) == 0
                      : PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, (uint)value) == 0;
        }

        public bool Activate(Guid scheme) => PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0;

        public ProcessorPolicyRange? Range(Guid setting, ProcessorPolicyKind kind, int classMaxMhz)
        {
            var sub = SubProcessor;
            if (PowerReadValueMin(IntPtr.Zero, ref sub, ref setting, out var low) != 0 ||
                PowerReadValueMax(IntPtr.Zero, ref sub, ref setting, out var high) != 0 ||
                PowerReadValueIncrement(IntPtr.Zero, ref sub, ref setting, out var step) != 0) return null;
            return ProcessorPolicyRange.Create(kind, low, high, step, classMaxMhz);
        }
    }

    private sealed class PreviewStore : IProcessorPolicyStore
    {
        private readonly Dictionary<(Guid Setting, bool Ac), int> _values = [];
        private readonly Guid _scheme = Guid.NewGuid();
        public Guid ActiveScheme() => _scheme;
        public bool Activate(Guid scheme) => scheme == _scheme;
        public int? Read(Guid scheme, Guid setting, bool ac)
        {
            if (scheme != _scheme) return null;
            if (_values.TryGetValue((setting, ac), out int value)) return value;
            if (setting == ProcThrottleMin) return ProcessorStateMin;
            if (setting == ProcThrottleMax) return ProcessorStateMax;
            if (setting == ProcMinCores) return 4;
            return PerfEppByClass.Contains(setting) ? (ac ? 50 : 75) : 0;
        }
        public bool Write(Guid scheme, Guid setting, bool ac, int value)
        {
            if (scheme != _scheme) return false;
            _values[(setting, ac)] = value;
            return true;
        }
        public ProcessorPolicyRange? Range(Guid setting, ProcessorPolicyKind kind, int classMaxMhz) =>
            ProcessorPolicyRange.Create(kind, 0, (uint)(kind == ProcessorPolicyKind.Epp ? EppDefaultMax : MaxFrequencyCeilingMhz),
                1, classMaxMhz);
    }

    private static Guid Setting(ProcessorPolicyKind kind, int id) => (kind, id) switch
    {
        (ProcessorPolicyKind.Epp, >= 0 and < 3) => PerfEppByClass[id],
        (ProcessorPolicyKind.MaxFrequency, >= 0 and < 3) => ProcMaxFreqByClass[id],
        _ => Guid.Empty,
    };

    private static bool HasPair(IProcessorPolicyStore store, Guid scheme, Guid setting) =>
        scheme != Guid.Empty && setting != Guid.Empty && store.Read(scheme, setting, true).HasValue &&
        store.Read(scheme, setting, false).HasValue;

    public static void Probe(out bool pStates, out bool epp, out bool coreUnpark, out bool maxFrequency)
    {
        lock (PolicyGate)
        {
            var store = Store;
            var scheme = store.ActiveScheme();
            pStates = HasPair(store, scheme, ProcThrottleMin) && HasPair(store, scheme, ProcThrottleMax);
            epp = PerfEppByClass.Any(setting => HasPair(store, scheme, setting));
            coreUnpark = HasPair(store, scheme, ProcMinCores);
            maxFrequency = ProcMaxFreqByClass.Any(setting => HasPair(store, scheme, setting));
        }
    }

    public static ProcessorSwitchReading ReadSwitches(bool pStates, bool coreUnpark)
    {
        lock (PolicyGate)
        {
            var store = Store;
            var scheme = store.ActiveScheme();
            int? Read(bool supported, Guid setting, bool ac) => supported && scheme != Guid.Empty &&
                store.Read(scheme, setting, ac) is int value && value is >= 0 and <= 100 ? value : null;
            var state = new ProcessorSwitchReading(scheme, Read(pStates, ProcThrottleMin, true),
                Read(pStates, ProcThrottleMin, false), Read(pStates, ProcThrottleMax, true),
                Read(pStates, ProcThrottleMax, false), Read(coreUnpark, ProcMinCores, true), Read(coreUnpark, ProcMinCores, false));
            return store.ActiveScheme() == scheme ? state : new(Guid.Empty, null, null, null, null, null, null);
        }
    }

    public static bool TryReadPStates(out bool enabled)
    {
        var value = ReadSwitches(true, false).Dynamic;
        enabled = value == true;
        return value.HasValue;
    }

    public static bool TryReadCoreUnpark(out bool enabled)
    {
        var value = ReadSwitches(false, true).Unpark;
        enabled = value == true;
        return value.HasValue;
    }

    public static bool SetPStates(bool enabled) => ApplyPStates(enabled).Success;

    public static PowerWriteResult ApplyPStates(bool enabled, ProcessorSwitchReading? expected = null)
    {
        lock (PolicyGate) return ApplyPStates(enabled, expected ?? ReadSwitches(true, false), Store);
    }

    internal static PowerWriteResult ApplyPStates(bool enabled, ProcessorSwitchReading expected, IProcessorPolicyStore store)
    {
        if (!expected.CanChangeDynamic) return new(PowerWriteStatus.NotWritten);
        int min = enabled ? ProcessorStateMin : ProcessorStateMax;
        // Raise the maximum before the minimum, including on a restricted plan.
        return Commit(store, expected.Scheme,
        [
            new(expected.Scheme, ProcThrottleMax, "PROCTHROTTLEMAX", ProcessorStateMax, ProcessorStateMax, expected.MaxAc, expected.MaxDc),
            new(expected.Scheme, ProcThrottleMin, "PROCTHROTTLEMIN", min, min, expected.MinAc, expected.MinDc),
        ]);
    }

    private static List<Guid> EnumerateSchemes()
    {
        var schemes = new List<Guid>();
        for (uint index = 0; index <= 64; index++)
        {
            var buffer = new byte[16];
            uint size = 16;
            uint status = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 16 /* ACCESS_SCHEME */, index, buffer, ref size);
            if (status == 259 /* ERROR_NO_MORE_ITEMS */) return schemes;
            if (status != 0 || size != 16) break;
            schemes.Add(new Guid(buffer));
        }
        return []; // Never apply to a truncated list of schemes.
    }

    public static bool SetCoreUnpark(bool enabled) => ApplyCoreUnpark(enabled, ReadSwitches(false, true)).Success;

    public static PowerWriteResult ApplyCoreUnpark(bool enabled, ProcessorSwitchReading expected)
    {
        lock (PolicyGate)
        {
            if (!expected.CanChangeUnpark) return new(PowerWriteStatus.NotWritten);
            return ApplyCoreUnpark(enabled, expected, Store, AppEnvironment.IsSafeMode ? [expected.Scheme] : EnumerateSchemes());
        }
    }

    internal static PowerWriteResult ApplyCoreUnpark(bool enabled, ProcessorSwitchReading expected,
        IProcessorPolicyStore store, IReadOnlyList<Guid> schemes)
    {
        var active = expected.Scheme;
        if (!expected.CanChangeUnpark || !schemes.Contains(active)) return new(PowerWriteStatus.NotWritten);
        int value = enabled ? 100 : 4;
        return Commit(store, active, schemes.Select(s => new PolicyWrite(s, ProcMinCores, $"CPMINCORES {s}", value, value,
            s == active ? expected.UnparkAc : null, s == active ? expected.UnparkDc : null)).ToArray());
    }

    public static bool TryGetEppRange(out int min, out int max, out int increment) =>
        TryGetEppRange(0, out min, out max, out increment);

    public static bool TryGetEppRange(int efficiencyClass, out int min, out int max, out int increment)
    {
        lock (PolicyGate)
        {
            var setting = Setting(ProcessorPolicyKind.Epp, efficiencyClass);
            var range = setting == Guid.Empty ? null : Store.Range(setting, ProcessorPolicyKind.Epp, 0);
            min = range?.Min ?? EppDefaultMin;
            max = range?.Max ?? EppDefaultMax;
            increment = range?.Step ?? 1;
            return range.HasValue;
        }
    }

    public static bool HasEppSetting(int efficiencyClass) => TryReadEpp(efficiencyClass, out _, out _);
    public static bool HasMaxFrequencySetting(int efficiencyClass) => TryReadMaxFrequency(efficiencyClass, out _, out _);

    public static bool TryReadEpp(int efficiencyClass, out int ac, out int dc) =>
        TryRead(ProcessorPolicyKind.Epp, efficiencyClass, out ac, out dc);

    public static bool TryReadMaxFrequency(int efficiencyClass, out int acMhz, out int dcMhz) =>
        TryRead(ProcessorPolicyKind.MaxFrequency, efficiencyClass, out acMhz, out dcMhz);

    private static bool TryRead(ProcessorPolicyKind kind, int id, out int ac, out int dc)
    {
        lock (PolicyGate)
        {
            var store = Store;
            var row = Read(store, store.ActiveScheme(), kind, id, MaxFrequencyCeilingMhz);
            ac = row.Ac ?? 0;
            dc = row.Dc ?? 0;
            return row.Ac.HasValue && row.Dc.HasValue && store.ActiveScheme() == row.Scheme;
        }
    }

    private static ProcessorPolicyReading Read(IProcessorPolicyStore store, Guid scheme, ProcessorPolicyKind kind, int id, int maxMhz)
    {
        var setting = Setting(kind, id);
        if (scheme == Guid.Empty || setting == Guid.Empty) return new(scheme, kind, id, null, null, null);
        int ceiling = kind == ProcessorPolicyKind.Epp ? 10_000 : MaxFrequencyCeilingMhz;
        int? Value(bool ac)
        {
            try { return store.Read(scheme, setting, ac) is int v && v >= 0 && v <= ceiling ? v : null; }
            catch (Exception ex)
            {
                if (ReferenceEquals(store, Windows)) AppEnvironment.Log($"Unable to read {kind} {id}", ex);
                return null;
            }
        }
        // A missing range or an unreadable half-pair disables this row only.
        ProcessorPolicyRange? range = null;
        try { range = store.Range(setting, kind, maxMhz); }
        catch (Exception ex)
        {
            if (ReferenceEquals(store, Windows)) AppEnvironment.Log($"Unable to read {kind} {id} range", ex);
        }
        return new(scheme, kind, id, Value(true), Value(false), range);
    }

    internal static IReadOnlyList<ProcessorPolicyReading> ReadPolicies(HardwareCapabilities caps,
        IProcessorPolicyStore? source = null)
    {
        lock (PolicyGate)
        {
            var store = source ?? Store;
            var scheme = store.ActiveScheme();
            var rows = new List<ProcessorPolicyReading>();
            if (!caps.HasEppControl && !caps.HasMaxFrequencyControl) return rows;
            if (caps.ProcessorClasses.Count == 0 && caps.HasEppControl)
                rows.Add(Read(store, scheme, ProcessorPolicyKind.Epp, 0, 0));
            foreach (var cls in caps.ProcessorClasses.DistinctBy(c => c.EfficiencyClass))
            {
                if (caps.HasEppControl) rows.Add(Read(store, scheme, ProcessorPolicyKind.Epp, cls.EfficiencyClass, 0));
                if (caps.HasMaxFrequencyControl)
                    rows.Add(Read(store, scheme, ProcessorPolicyKind.MaxFrequency, cls.EfficiencyClass, cls.MaxMhz));
            }
            return store.ActiveScheme() == scheme ? rows : rows.Select(r => r with
            { Scheme = Guid.Empty, Ac = null, Dc = null, Range = null }).ToArray();
        }
    }

    internal static PowerWriteResult ApplyPolicies(HardwareCapabilities caps, IReadOnlyList<ProcessorPolicyChange> changes,
        IProcessorPolicyStore? source = null)
    {
        lock (PolicyGate)
        {
            var store = source ?? Store;
            if (changes.Count == 0 || changes[0].Original is not { } first) return new(PowerWriteStatus.NotWritten);
            var pairs = new List<PolicyWrite>(changes.Count);
            foreach (var (row, ac, dc) in changes)
            {
                if (row is null || !row.Editable || row.Scheme != first.Scheme) return new(PowerWriteStatus.NotWritten);
                var cls = caps.ProcessorClasses.FirstOrDefault(c => c.EfficiencyClass == row.EfficiencyClass);
                bool epp = row.Kind == ProcessorPolicyKind.Epp;
                var setting = Setting(row.Kind, row.EfficiencyClass);
                string name = $"{(epp ? "PERFEPP" : "PROCFREQMAX")} {row.EfficiencyClass}";
                bool supported = epp ? caps.HasEppControl && (cls != null || (caps.ProcessorClasses.Count == 0 && row.EfficiencyClass == 0))
                    : caps.HasMaxFrequencyControl && cls is { MaxMhz: > 0 };
                if (!supported || setting == Guid.Empty || !row.Accepts(ac, dc)) return new(PowerWriteStatus.NotWritten, name);
                ProcessorPolicyRange? currentRange;
                try { currentRange = store.Range(setting, row.Kind, epp ? 0 : cls!.MaxMhz); }
                catch (Exception ex) { return new(PowerWriteStatus.NotWritten, $"{name} ({ex.GetType().Name})"); }
                if (!currentRange.HasValue) return new(PowerWriteStatus.NotWritten, name);
                if (currentRange != row.Range) return new(PowerWriteStatus.Stale, name);
                pairs.Add(new(row.Scheme, setting, name, ac, dc, row.Ac, row.Dc));
            }
            return Commit(store, first.Scheme, pairs);
        }
    }

    public static bool SetEpp(int efficiencyClass, int value) => SetEpp(efficiencyClass, value, value);
    public static bool SetEpp(int efficiencyClass, int ac, int dc) => SetPair(ProcessorPolicyKind.Epp, efficiencyClass, ac, dc);
    public static bool SetMaxFrequency(int efficiencyClass, int mhz) => SetMaxFrequency(efficiencyClass, mhz, mhz);
    public static bool SetMaxFrequency(int efficiencyClass, int acMhz, int dcMhz) =>
        SetPair(ProcessorPolicyKind.MaxFrequency, efficiencyClass, acMhz, dcMhz);

    private static bool SetPair(ProcessorPolicyKind kind, int id, int ac, int dc)
    {
        lock (PolicyGate)
        {
            var store = Store;
            var row = Read(store, store.ActiveScheme(), kind, id, MaxFrequencyCeilingMhz);
            return row.Accepts(ac, dc) && Commit(store, row.Scheme,
                [new(row.Scheme, Setting(kind, id), $"{kind} {id}", ac, dc, row.Ac, row.Dc)]).Success;
        }
    }

    private static PowerWriteResult Commit(IProcessorPolicyStore store, Guid active, IReadOnlyList<PolicyWrite> writes)
    {
        var result = ProcessorPolicyTransaction.Apply(store, active, writes);
        if (!result.Success && ReferenceEquals(store, Windows))
            AppEnvironment.Log($"Windows processor policy write: {result.Status} at {result.Target}; plan={active}");
        return result;
    }
}
