// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services;

public readonly record struct PcieAspmReading(Guid Scheme, int? Ac, int? Dc)
{
    public bool Readable => Scheme != Guid.Empty && Ac.HasValue && Dc.HasValue;
}

/// <summary>PCIe link state power management (ASPM) in the active Windows power plan.</summary>
public static class WindowsPcieAspmService
{
    private static readonly Guid SubPcie = new("501a4d13-42af-4429-9fd1-a8218c268e20");
    private static readonly Guid SettingAspm = new("ee12f906-d277-404b-b6da-e5fa1a576df5");
    private static readonly Guid PreviewScheme = new("00000000-0000-0000-0000-000000000001");
    public const int Off = 0;
    public const int Moderate = 1;
    public const int Maximum = 2;
    private static int _previewAc;
    private static int _previewDc;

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

    public static int ValueFor(PcieAspmPreference preference, PowerMode? mode) => preference switch
    {
        PcieAspmPreference.Off => Off,
        PcieAspmPreference.Moderate => Moderate,
        PcieAspmPreference.Maximum => Maximum,
        // Auto follows the power mode; the fallback/default value is 1 (moderate).
        _ => mode is PowerMode.Quiet or PowerMode.PowerSaving ? Maximum : Moderate,
    };

    public static PcieAspmReading Read()
    {
        lock (WindowsProcessorPolicyService.PolicyGate)
        {
            if (AppEnvironment.IsSafeMode) return new(PreviewScheme, _previewAc, _previewDc);
            var scheme = ActiveScheme();
            if (scheme == Guid.Empty) return default;
            return new(scheme, ReadIndex(scheme, ac: true), ReadIndex(scheme, ac: false));
        }
    }

    public static PowerWriteResult Apply(int value)
    {
        if (value is < Off or > Maximum) return new(PowerWriteStatus.NotWritten, "ASPM");
        lock (WindowsProcessorPolicyService.PolicyGate)
        {
            if (AppEnvironment.IsSafeMode)
            {
                _previewAc = _previewDc = value;
                return new(PowerWriteStatus.Verified);
            }
            var scheme = ActiveScheme();
            if (scheme == Guid.Empty) return new(PowerWriteStatus.NotWritten, "ASPM");
            if (ReadIndex(scheme, ac: true) is not int ac || ReadIndex(scheme, ac: false) is not int dc)
                return new(PowerWriteStatus.NotWritten, "ASPM");
            var result = ProcessorPolicyTransaction.Apply(new Store(), scheme,
                [new(scheme, SettingAspm, "ASPM", value, value, ac, dc, MaxIndex: Maximum)],
                message => AppEnvironment.Log(message), "PCIe ASPM");
            if (!result.Success)
                AppEnvironment.Log($"PCIe ASPM write: {result.Status} at {result.Target}; value={value}");
            return result;
        }
    }

    private static Guid ActiveScheme()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) != 0 || ptr == IntPtr.Zero) return Guid.Empty;
        try { return Marshal.PtrToStructure<Guid>(ptr); }
        finally { LocalFree(ptr); }
    }

    private static int? ReadIndex(Guid scheme, bool ac)
    {
        var sub = SubPcie;
        var setting = SettingAspm;
        uint value;
        uint status = ac
            ? PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out value)
            : PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out value);
        return status == 0 && value <= Maximum ? (int)value : null;
    }

    private sealed class Store : IProcessorPolicyStore
    {
        public Guid ActiveScheme() => WindowsPcieAspmService.ActiveScheme();

        public int? Read(Guid scheme, Guid setting, bool ac) => ReadIndex(scheme, ac);

        public bool Write(Guid scheme, Guid setting, bool ac, int value)
        {
            var sub = SubPcie;
            var set = SettingAspm;
            return ac ? PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, (uint)value) == 0
                      : PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, (uint)value) == 0;
        }

        public bool Activate(Guid scheme) => PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0;

        public ProcessorPolicyRange? Range(Guid setting, ProcessorPolicyKind kind, int classMaxMhz) => null;
    }
}
