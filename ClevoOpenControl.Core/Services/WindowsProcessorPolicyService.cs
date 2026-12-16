// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services;

/// <summary>
/// CPU frequency, HWP EPP and idle-state controls through the active Windows power scheme.
/// The signed PawnIO IntelMSR module only permits RAPL/PL MSR access, so these three features
/// use Windows' documented processor power policies instead of raw MSR writes:
/// SpeedStep = Processor performance state range (PROCTHROTTLEMIN/MAX),
/// Speed Shift EPP = PERFEPP, C1E/idle states = IDLEDISABLE.
/// </summary>
public static class WindowsProcessorPolicyService
{
    private static readonly Guid SubProcessor = new("54533251-82be-4824-96c1-47b60b740d00");
    private static readonly Guid ProcThrottleMin = new("893dee8e-2bef-41e0-89c6-b55d0929964c");
    private static readonly Guid ProcThrottleMax = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
    private static readonly Guid PerfEpp = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");
    private static readonly Guid IdleDisable = new("5d76a2ca-e8c0-402f-a133-2158492d58ad");

    private static readonly object MockGate = new();
    private static bool _mockSpeedStep = true;
    private static int _mockEpp = 50;
    private static bool _mockC1E = true;

    public const int EppMin = 0;
    public const int EppMax = 100;
    public const int ProcessorStateMin = 5;
    public const int ProcessorStateMax = 100;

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

    /// <summary>Read-only capability probe for the three hidden processor policy settings.</summary>
    public static void Probe(out bool speedStep, out bool speedShift, out bool c1e)
    {
        speedStep = speedShift = c1e = false;
        if (AppEnvironment.IsSafeMode)
        {
            speedStep = speedShift = c1e = true;
            return;
        }
        if (TryReadPair(ProcThrottleMin, out _, out _) && TryReadPair(ProcThrottleMax, out _, out _)) speedStep = true;
        speedShift = TryReadPair(PerfEpp, out _, out _);
        c1e = TryReadPair(IdleDisable, out _, out _);
    }

    public static bool TryReadSpeedStep(out bool enabled)
    {
        enabled = true;
        if (AppEnvironment.IsSafeMode)
        {
            lock (MockGate) { enabled = _mockSpeedStep; return true; }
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
    public static bool SetSpeedStep(bool enabled)
    {
        if (AppEnvironment.IsSafeMode)
        {
            lock (MockGate) { _mockSpeedStep = enabled; return true; }
        }
        uint min = (uint)(enabled ? ProcessorStateMin : ProcessorStateMax);
        uint max = ProcessorStateMax;
        bool a = TryWritePair(ProcThrottleMin, min, min);
        bool b = TryWritePair(ProcThrottleMax, max, max);
        return a && b;
    }

    public static bool TryReadSpeedShiftEpp(out int ac, out int dc)
    {
        ac = dc = 0;
        if (AppEnvironment.IsSafeMode)
        {
            lock (MockGate) { ac = dc = _mockEpp; return true; }
        }
        if (!TryReadPair(PerfEpp, out var acRaw, out var dcRaw)) return false;
        if (acRaw > EppMax || dcRaw > EppMax) return false;
        ac = (int)acRaw;
        dc = (int)dcRaw;
        return true;
    }

    public static bool SetSpeedShiftEpp(int value)
    {
        value = Math.Clamp(value, EppMin, EppMax);
        if (AppEnvironment.IsSafeMode)
        {
            lock (MockGate) { _mockEpp = value; return true; }
        }
        return TryWritePair(PerfEpp, (uint)value, (uint)value);
    }

    public static bool TryReadC1E(out bool enabled)
    {
        enabled = true;
        if (AppEnvironment.IsSafeMode)
        {
            lock (MockGate) { enabled = _mockC1E; return true; }
        }
        if (!TryReadPair(IdleDisable, out var ac, out var dc)) return false;
        enabled = ac == 0 && dc == 0;
        return true;
    }

    /// <summary>IDLEDISABLE 0 = idle states enabled (C1E on), 1 = processor idle disabled.</summary>
    public static bool SetC1E(bool enabled)
    {
        if (AppEnvironment.IsSafeMode)
        {
            lock (MockGate) { _mockC1E = enabled; return true; }
        }
        uint value = enabled ? 0u : 1u;
        return TryWritePair(IdleDisable, value, value);
    }
}
