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
        public ushort Group;
        public ulong Mask;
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
        if (topology.Count == 0)
            topology[0] = new TopologyAccumulator
            {
                EfficiencyClass = 0,
                CoreCount = Math.Max(1, Environment.ProcessorCount),
                Mask = 0,
                CpuIndex = -1,
            };

        var nominalByCpu = ReadNominalFrequencies();
        bool intel = CpuIdentity.IsIntel;
        int performanceTurbo = 0, efficiencyTurbo = 0;
        if (intel && msr is not null) msr.TryReadTurboRatioLimits(out performanceTurbo, out efficiencyTurbo);

        var ordered = topology.Values.OrderBy(t => t.EfficiencyClass).ToList();
        bool hybrid = ordered.Count > 1;
        var classes = new List<ProcessorCoreClassInfo>(ordered.Count);
        for (int i = 0; i < ordered.Count; i++)
        {
            var t = ordered[i];
            bool isPerformance = hybrid && i == ordered.Count - 1;
            bool isEfficiency = hybrid && i == 0;
            int nominal = NominalForClass(t, nominalByCpu);
            int max = 0;
            if (intel)
            {
                if (!hybrid) max = performanceTurbo;
                else if (isPerformance) max = performanceTurbo;
                else if (isEfficiency) max = efficiencyTurbo;
            }
            // Never substitute the nominal/base clock for the real turbo ceiling: applying
            // a cap at the nominal frequency would aggressively throttle the CPU. Unknown
            // maximums stay 0 and HasMaxFrequencyControl stays false.
            if (max > 0 && nominal > 0 && max < nominal) max = nominal;
            classes.Add(new ProcessorCoreClassInfo
            {
                EfficiencyClass = t.EfficiencyClass,
                CoreCount = t.CoreCount,
                NominalMhz = nominal,
                MaxMhz = max,
                IsPerformanceClass = isPerformance,
                IsEfficiencyClass = isEfficiency,
            });
        }

        return classes
            .OrderByDescending(c => c.IsPerformanceClass)
            .ThenByDescending(c => c.EfficiencyClass)
            .ToList();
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
                    if (size <= 0 || offset + size > length) break;
                    if (relationship == 0 && size >= 48)
                    {
                        int efficiencyClass = Marshal.ReadByte(buffer, offset + 9);
                        int groupCount = (ushort)Marshal.ReadInt16(buffer, offset + 30);
                        ulong mask = groupCount > 0 ? (ulong)Marshal.ReadInt64(buffer, offset + 32) : 0;
                        ushort group = groupCount > 0 ? (ushort)Marshal.ReadInt16(buffer, offset + 40) : (ushort)0;
                        if (!result.TryGetValue(efficiencyClass, out var acc))
                        {
                            acc = new TopologyAccumulator
                            {
                                EfficiencyClass = efficiencyClass,
                                Group = group,
                                Mask = mask,
                            };
                            if (mask != 0)
                            {
                                int bit = BitOperations.TrailingZeroCount(mask);
                                acc.CpuIndex = group == 0 ? bit : -1;
                            }
                            result[efficiencyClass] = acc;
                        }
                        acc.CoreCount++;
                    }
                    offset += size;
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        catch { }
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

    private static int NominalForClass(TopologyAccumulator topology, Dictionary<int, int> nominalByCpu)
    {
        if (topology.CpuIndex >= 0 && nominalByCpu.TryGetValue(topology.CpuIndex, out var nominal) && nominal > 0)
            return nominal;
        return nominalByCpu.Count > 0 ? nominalByCpu.Values.Max() : 0;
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
