// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services;

/// <summary>
/// Processor power policies through the active Windows power scheme, available on both
/// Intel and AMD systems when Windows exposes the settings. No raw MSR writes are used:
/// P-state range = PROCTHROTTLEMIN/MAX, energy performance preference = PERFEPP and
/// maximum processor frequency = PROCFREQMAX/1/2 per processor power-efficiency class.
/// UI labels are vendor-aware; unsupported policies are hidden by the capability probe.
/// </summary>
public static class WindowsProcessorPolicyService
{
    private static readonly Guid SubProcessor = new("54533251-82be-4824-96c1-47b60b740d00");
    private static readonly Guid ProcThrottleMin = new("893dee8e-2bef-41e0-89c6-b55d0929964c");
    private static readonly Guid ProcThrottleMax = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
    private static readonly Guid PerfEpp = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");
    private static readonly Guid ProcMaxFreq = new("75b0ae3f-bce0-45a7-8c89-c9611c25e100");
    private static readonly Guid ProcMinCores = new("0cc5b647-c1df-4637-891a-dec35c318583");

    // Processor Power Efficiency Class 1 and 2 variants. On hybrid CPUs class 0 is the
    // efficiency class, class 1 the performance class and class 2 a higher tier if present.
    private static readonly Guid[] PerfEppByClass =
    [
        PerfEpp,
        new("36687f9e-e3a5-4dbf-b1dc-15eb381c6864"),
        new("36687f9e-e3a5-4dbf-b1dc-15eb381c6865"),
    ];
    private static readonly Guid[] ProcMaxFreqByClass =
    [
        ProcMaxFreq,
        new("75b0ae3f-bce0-45a7-8c89-c9611c25e101"),
        new("75b0ae3f-bce0-45a7-8c89-c9611c25e102"),
    ];

    private static readonly object MockGate = new();
    private static bool _mockPStates = true;
    private static int[] _mockEpp = [50, 50, 50];
    private static int[] _mockMaxFrequencyMhz = [0, 0, 0];
    private static bool _mockCoreUnpark;

    public const int EppDefaultMin = 0;
    public const int EppDefaultMax = 100;
    public const int ProcessorStateMin = 5;
    public const int ProcessorStateMax = 100;
    public const int MaxFrequencyMinMhz = 100;
    public const int MaxFrequencyCeilingMhz = 64000;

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

    private static bool TryGetActiveScheme(out Guid scheme)
    {
        scheme = Guid.Empty;
        if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) != 0 || ptr == IntPtr.Zero) return false;
        try
        {
            scheme = Marshal.PtrToStructure<Guid>(ptr);
            return scheme != Guid.Empty;
        }
        catch { return false; }
        finally { LocalFree(ptr); }
    }

    private static bool TryReadPair(Guid setting, out uint ac, out uint dc)
    {
        ac = dc = 0;
        if (AppEnvironment.IsSafeMode) return true;
        if (!TryGetActiveScheme(out var scheme)) return false;
        var sub = SubProcessor;
        var settingCopy = setting;
        uint r1 = PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref settingCopy, out ac);
        uint r2 = PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref settingCopy, out dc);
        return r1 == 0 && r2 == 0;
    }

    private static bool TryWritePair(Guid setting, uint ac, uint dc)
    {
        if (AppEnvironment.IsSafeMode) return true;
        if (!TryGetActiveScheme(out var scheme)) return false;
        var sub = SubProcessor;
        var settingCopy = setting;
        uint r1 = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref settingCopy, ac);
        uint r2 = PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref settingCopy, dc);
        // Activate the scheme again so the changed values are programmed immediately.
        uint r3 = PowerSetActiveScheme(IntPtr.Zero, ref scheme);
        return r1 == 0 && r2 == 0 && r3 == 0;
    }

    private static Guid? EppSettingForClass(int efficiencyClass) =>
        efficiencyClass is >= 0 and < 3 ? PerfEppByClass[efficiencyClass] : null;

    private static Guid? MaxFrequencySettingForClass(int efficiencyClass) =>
        efficiencyClass is >= 0 and < 3 ? ProcMaxFreqByClass[efficiencyClass] : null;

    private static int SnapToRange(int value, int min, int max, int increment)
    {
        if (increment <= 0) increment = 1;
        value = Math.Clamp(value, min, max);
        int steps = (int)Math.Round((value - min) / (double)increment, MidpointRounding.AwayFromZero);
        int snapped = min + steps * increment;
        if (snapped > max) snapped -= increment;
        return Math.Clamp(snapped, min, max);
    }

    /// <summary>Read-only capability probe for the hidden processor policy settings.</summary>
    public static void Probe(out bool pStates, out bool epp, out bool coreUnpark, out bool maxFrequency)
    {
        pStates = epp = coreUnpark = maxFrequency = false;
        if (AppEnvironment.IsSafeMode)
        {
            pStates = epp = coreUnpark = maxFrequency = true;
            return;
        }
        if (TryReadPair(ProcThrottleMin, out _, out _) && TryReadPair(ProcThrottleMax, out _, out _)) pStates = true;
        epp = TryReadPair(PerfEpp, out _, out _);
        coreUnpark = TryReadPair(ProcMinCores, out _, out _);
        maxFrequency = TryReadPair(ProcMaxFreq, out _, out _);
    }

    /// <summary>
    /// Reads whether all logical processors are kept unparked on AC and battery power
    /// (minimum unparked cores = 100%).
    /// </summary>
    public static bool TryReadCoreUnpark(out bool enabled)
    {
        enabled = false;
        if (AppEnvironment.IsSafeMode)
        {
            lock (MockGate) { enabled = _mockCoreUnpark; return true; }
        }
        if (!TryReadPair(ProcMinCores, out var ac, out var dc)) return false;
        enabled = ac >= 100 && dc >= 100;
        return true;
    }

    private static List<Guid> EnumerateSchemes()
    {
        var schemes = new List<Guid>();
        try
        {
            for (uint index = 0; index < 64; index++)
            {
                var buffer = new byte[16];
                uint size = 16;
                if (PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 16 /* ACCESS_SCHEME */, index, buffer, ref size) != 0)
                    break;
                var scheme = new Guid(buffer);
                if (scheme != Guid.Empty) schemes.Add(scheme);
            }
        }
        catch { }
        return schemes;
    }

    /// <summary>
    /// Keeps all processor cores awake on AC and battery power (100% minimum unparked cores)
    /// across every power scheme, or restores the Windows default (4%) on both.
    /// </summary>
    public static bool SetCoreUnpark(bool enabled)
    {
        if (AppEnvironment.IsSafeMode)
        {
            lock (MockGate) { _mockCoreUnpark = enabled; return true; }
        }
        var schemes = EnumerateSchemes();
        if (schemes.Count == 0 && TryGetActiveScheme(out var activeOnly)) schemes.Add(activeOnly);
        bool allOk = schemes.Count > 0;
        var sub = SubProcessor;
        var setting = ProcMinCores;
        uint value = enabled ? 100u : 4u;
        foreach (var scheme in schemes)
        {
            var schemeCopy = scheme;
            if (PowerWriteACValueIndex(IntPtr.Zero, ref schemeCopy, ref sub, ref setting, value) != 0 ||
                PowerWriteDCValueIndex(IntPtr.Zero, ref schemeCopy, ref sub, ref setting, value) != 0)
                allOk = false;
        }
        if (TryGetActiveScheme(out var active))
            PowerSetActiveScheme(IntPtr.Zero, ref active);
        return allOk && TryReadCoreUnpark(out var actual) && actual == enabled;
    }

    public static bool TryReadPStates(out bool enabled)
    {
        enabled = true;
        if (AppEnvironment.IsSafeMode)
        {
            lock (MockGate) { enabled = _mockPStates; return true; }
        }
        if (!TryReadPair(ProcThrottleMin, out var minAc, out var minDc) ||
            !TryReadPair(ProcThrottleMax, out var maxAc, out var maxDc)) return false;
        // Dynamic P-states are enabled when the minimum processor state is below 100%.
        enabled = (minAc < 100 && maxAc >= minAc) || (minDc < 100 && maxDc >= minDc);
        return true;
    }

    /// <summary>
    /// Enables dynamic P-states (min 5%, max 100%) or pins the CPU to 100% P-state.
    /// Uses the Windows processor power policy; no MSR write is performed.
    /// </summary>
    public static bool SetPStates(bool enabled)
    {
        if (AppEnvironment.IsSafeMode)
        {
            lock (MockGate) { _mockPStates = enabled; return true; }
        }
        uint min = (uint)(enabled ? ProcessorStateMin : ProcessorStateMax);
        uint max = ProcessorStateMax;
        bool a = TryWritePair(ProcThrottleMin, min, min);
        bool b = TryWritePair(ProcThrottleMax, max, max);
        return a && b && TryReadPStates(out var actual) && actual == enabled;
    }

    /// <summary>
    /// Reads the EPP range reported by Windows for the active power-plan setting.
    /// The value is a percentage; Windows maps 0..max onto the hardware HWP EPP register 0..255.
    /// </summary>
    public static bool TryGetEppRange(out int min, out int max, out int increment)
    {
        min = EppDefaultMin;
        max = EppDefaultMax;
        increment = 1;
        if (AppEnvironment.IsSafeMode) return true;
        var sub = SubProcessor;
        var setting = PerfEpp;
        if (PowerReadValueMin(IntPtr.Zero, ref sub, ref setting, out var low) != 0 ||
            PowerReadValueMax(IntPtr.Zero, ref sub, ref setting, out var high) != 0 ||
            PowerReadValueIncrement(IntPtr.Zero, ref sub, ref setting, out var step) != 0)
            return false;
        if (low > high || step == 0 || high > 10000) return false;
        min = (int)low;
        max = (int)high;
        increment = (int)step;
        return true;
    }

    public static bool HasEppSetting(int efficiencyClass)
    {
        if (EppSettingForClass(efficiencyClass) is not { } setting) return false;
        if (AppEnvironment.IsSafeMode) return true;
        return TryReadPair(setting, out _, out _);
    }

    public static bool HasMaxFrequencySetting(int efficiencyClass)
    {
        if (MaxFrequencySettingForClass(efficiencyClass) is not { } setting) return false;
        if (AppEnvironment.IsSafeMode) return true;
        return TryReadPair(setting, out _, out _);
    }

    public static bool TryReadEpp(int efficiencyClass, out int ac, out int dc)
    {
        ac = dc = 0;
        if (EppSettingForClass(efficiencyClass) is not { } setting) return false;
        if (AppEnvironment.IsSafeMode)
        {
            lock (MockGate)
            {
                ac = dc = _mockEpp[Math.Clamp(efficiencyClass, 0, 2)];
                return true;
            }
        }
        if (!TryReadPair(setting, out var acRaw, out var dcRaw)) return false;
        if (acRaw > 10000 || dcRaw > 10000) return false;
        ac = (int)acRaw;
        dc = (int)dcRaw;
        return true;
    }

    public static bool SetEpp(int efficiencyClass, int value)
    {
        if (EppSettingForClass(efficiencyClass) is not { } setting) return false;
        if (!TryGetEppRange(out var min, out var max, out var increment))
        {
            min = EppDefaultMin;
            max = EppDefaultMax;
            increment = 1;
        }
        value = SnapToRange(value, min, max, increment);
        if (AppEnvironment.IsSafeMode)
        {
            lock (MockGate)
            {
                int index = Math.Clamp(efficiencyClass, 0, 2);
                _mockEpp[index] = value;
                return true;
            }
        }
        if (!TryWritePair(setting, (uint)value, (uint)value)) return false;
        return TryReadPair(setting, out var ac, out var dc) && ac == (uint)value && dc == (uint)value;
    }

    /// <summary>
    /// Reads the configured maximum processor frequency for one efficiency class in MHz;
    /// 0 means unlimited.
    /// </summary>
    public static bool TryReadMaxFrequency(int efficiencyClass, out int acMhz, out int dcMhz)
    {
        acMhz = dcMhz = 0;
        if (MaxFrequencySettingForClass(efficiencyClass) is not { } setting) return false;
        if (AppEnvironment.IsSafeMode)
        {
            lock (MockGate)
            {
                acMhz = dcMhz = _mockMaxFrequencyMhz[Math.Clamp(efficiencyClass, 0, 2)];
                return true;
            }
        }
        if (!TryReadPair(setting, out var ac, out var dc)) return false;
        if (ac > MaxFrequencyCeilingMhz || dc > MaxFrequencyCeilingMhz) return false;
        acMhz = (int)ac;
        dcMhz = (int)dc;
        return true;
    }

    /// <summary>
    /// Sets PROCFREQMAX/1/2 for one efficiency class on the active Windows power plan for AC
    /// and battery. Zero means unlimited; other values are clamped to 100–64000 MHz.
    /// The write is verified by read-back.
    /// </summary>
    public static bool SetMaxFrequency(int efficiencyClass, int mhz)
    {
        if (MaxFrequencySettingForClass(efficiencyClass) is not { } setting) return false;
        if (mhz != 0) mhz = Math.Clamp(mhz, MaxFrequencyMinMhz, MaxFrequencyCeilingMhz);
        if (AppEnvironment.IsSafeMode)
        {
            lock (MockGate)
            {
                int index = Math.Clamp(efficiencyClass, 0, 2);
                _mockMaxFrequencyMhz[index] = mhz;
                return true;
            }
        }
        if (!TryWritePair(setting, (uint)mhz, (uint)mhz)) return false;
        return TryReadPair(setting, out var ac, out var dc) && ac == (uint)mhz && dc == (uint)mhz;
    }
}
