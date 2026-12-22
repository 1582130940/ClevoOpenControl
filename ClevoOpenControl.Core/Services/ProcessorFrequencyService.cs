// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Numerics;
using System.Runtime.InteropServices;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Services;

/// <summary>
/// Detects Windows processor power-efficiency classes (for example E-cores and P-cores)
/// and their maximum frequencies. Nominal frequencies come from Windows and are informational
/// only; the maximum comes from the fused Intel turbo ratio limits read through the signed
/// PawnIO IntelMSR module. When the turbo limits cannot be read, MaxMhz stays 0 so the
/// caller hides the frequency cap instead of showing a misleading nominal ceiling.
/// </summary>
public static class ProcessorFrequencyService
{
    private sealed class TopologyAccumulator
    {
        public int EfficiencyClass;
        public int CoreCount;
        public int CpuIndex = -1;
    }

    public static List<ProcessorCoreClassInfo> SafeModeClasses() =>
    [
        new() { EfficiencyClass = 1, CoreCount = 8, NominalMhz = 2700, MaxMhz = 4900, IsPerformanceClass = true },
        new() { EfficiencyClass = 0, CoreCount = 16, NominalMhz = 2100, MaxMhz = 4300, IsEfficiencyClass = true },
    ];

    public static List<ProcessorCoreClassInfo> Probe(PawnIoIntelMsr? msr)
    {
        if (AppEnvironment.IsSafeMode) return SafeModeClasses();

        var topology = ReadTopology();
        // Environment.ProcessorCount counts logical processors, not physical cores.
        // A missing topology still permits the base Windows EPP policy, never a guessed class.
        if (topology.Count == 0) return [];

        var nominalByCpu = ReadNominalFrequencies();
        bool intel = CpuIdentity.IsIntel;
        int performanceTurbo = 0, efficiencyTurbo = 0;
        if (intel && msr is not null) msr.TryReadTurboRatioLimits(out performanceTurbo, out efficiencyTurbo);

        return DescribeClasses(topology.Values.Select(t => (t.EfficiencyClass, t.CoreCount,
            nominalByCpu.GetValueOrDefault(t.CpuIndex))), intel, performanceTurbo, efficiencyTurbo);
    }

    internal static List<ProcessorCoreClassInfo> DescribeClasses(
        IEnumerable<(int Id, int Cores, int Nominal)> topology, bool intel, int performanceTurbo, int efficiencyTurbo)
    {
        var ordered = topology.OrderByDescending(t => t.Id).ToArray();
        var classes = new List<ProcessorCoreClassInfo>(ordered.Length);
        bool hybrid = intel && ordered.Length > 1;
        foreach (var t in ordered)
        {
            bool performance = hybrid && t.Id == ordered[0].Id;
            bool efficiency = hybrid && t.Id == ordered[^1].Id;
            int ceiling = 0;
            if (intel && (ordered.Length == 1 || performance)) ceiling = performanceTurbo;
            else if (efficiency) ceiling = efficiencyTurbo;
            classes.Add(new ProcessorCoreClassInfo
            {
                EfficiencyClass = t.Id,
                CoreCount = t.Cores,
                NominalMhz = t.Nominal,
                MaxMhz = Math.Max(0, ceiling),
                IsPerformanceClass = performance,
                IsEfficiencyClass = efficiency,
            });
        }
        return classes;
    }

    private static SortedDictionary<int, TopologyAccumulator> ReadTopology()
    {
        var result = new SortedDictionary<int, TopologyAccumulator>();
        try
        {
            uint length = 0;
            GetLogicalProcessorInformationEx(0, IntPtr.Zero, ref length);
            if (length == 0 || length > 8 * 1024 * 1024) return result;
            IntPtr buffer = Marshal.AllocHGlobal((int)length);
            try
            {
                if (!GetLogicalProcessorInformationEx(0, buffer, ref length)) return result;
                int offset = 0;
                while (offset + 8 <= length)
                {
                    int relationship = Marshal.ReadInt32(buffer, offset);
                    int size = Marshal.ReadInt32(buffer, offset + 4);
                    if (size < 8 || size > length - offset || (relationship == 0 && size < 48)) return [];
                    if (relationship == 0)
                    {
                        int efficiencyClass = Marshal.ReadByte(buffer, offset + 9);
                        int groupCount = (ushort)Marshal.ReadInt16(buffer, offset + 30);
                        if (groupCount != 1) return [];
                        ulong mask = (ulong)Marshal.ReadInt64(buffer, offset + 32);
                        if (mask == 0) return [];
                        ushort group = (ushort)Marshal.ReadInt16(buffer, offset + 40);
                        if (!result.TryGetValue(efficiencyClass, out var acc))
                        {
                            acc = new TopologyAccumulator
                            {
                                EfficiencyClass = efficiencyClass,
                                CpuIndex = group == 0 ? BitOperations.TrailingZeroCount(mask) : -1,
                            };
                            result[efficiencyClass] = acc;
                        }
                        acc.CoreCount++;
                    }
                    offset += size;
                }
                if (offset != length) return [];
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        catch { return []; }
        return result;
    }

    private static Dictionary<int, int> ReadNominalFrequencies()
    {
        var result = new Dictionary<int, int>();
        try
        {
            // CallNtPowerInformation returns one entry per active system processor, not per
            // processor in the current process affinity mask.
            int count = GetActiveProcessorCount(0xFFFF /* ALL_PROCESSOR_GROUPS */);
            if (count <= 0) count = Math.Max(Environment.ProcessorCount, 64);
            var info = new ProcessorPowerInformation[count];
            uint size = (uint)(Marshal.SizeOf<ProcessorPowerInformation>() * count);
            if (CallNtPowerInformation(11 /* ProcessorInformation */, IntPtr.Zero, 0, info, size) != 0)
                return result;
            foreach (var item in info)
            {
                if (item.MaxMhz > 0) result[(int)item.Number] = (int)item.MaxMhz;
            }
        }
        catch { }
        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessorPowerInformation
    {
        public uint Number;
        public uint MaxMhz;
        public uint CurrentMhz;
        public uint MhzLimit;
        public uint MaxIdleState;
        public uint CurrentIdleState;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetLogicalProcessorInformationEx(int relationshipType, IntPtr buffer, ref uint returnedLength);

    [DllImport("kernel32.dll")]
    private static extern int GetActiveProcessorCount(ushort groupNumber);

    [DllImport("powrprof.dll")]
    private static extern uint CallNtPowerInformation(int informationLevel, IntPtr inputBuffer, uint inputBufferLength,
        [Out] ProcessorPowerInformation[] outputBuffer, uint outputBufferLength);
}
