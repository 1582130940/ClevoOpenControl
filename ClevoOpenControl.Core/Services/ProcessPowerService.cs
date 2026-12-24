// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services;

/// <summary>
/// Windows process power throttling (EcoQoS): lowers the process scheduling priority and
/// lets Windows park it on efficient cores while the main window is hidden or minimized.
/// </summary>
public static class ProcessPowerService
{
    internal static bool ShouldThrottle(bool foreground, bool scheduling, bool restoring) =>
        !foreground && !scheduling && !restoring;

    private const int ProcessPowerThrottling = 4;
    private const uint ProcessPowerThrottlingExecutionSpeed = 0x1;
    private const int ProcessMemoryPriorityClass = 0;
    private const uint MemoryPriorityNormal = 5;
    private const uint MemoryPriorityLow = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORY_PRIORITY_INFORMATION
    {
        public uint MemoryPriority;
    }

    private const uint NormalPriorityClass = 0x00000020;
    private const uint BelowNormalPriorityClass = 0x00004000;

    /// <summary>
    /// Applies background scheduling state: EcoQoS execution-speed throttling plus
    /// BelowNormal process priority while hidden; restores Normal priority when visible.
    /// </summary>
    public static void SetBackgroundMode(bool background)
    {
        try
        {
            SetPriorityClass(GetCurrentProcess(), background ? BelowNormalPriorityClass : NormalPriorityClass);
        }
        catch { }
        SetEcoQoS(background);
        try
        {
            var memory = new MEMORY_PRIORITY_INFORMATION { MemoryPriority = background ? MemoryPriorityLow : MemoryPriorityNormal };
            SetProcessInformationMemory(GetCurrentProcess(), ProcessMemoryPriorityClass, ref memory, Marshal.SizeOf<MEMORY_PRIORITY_INFORMATION>());
        }
        catch { }
    }

    public static void SetEcoQoS(bool enabled)
    {
        try
        {
            var state = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = 1,
                ControlMask = ProcessPowerThrottlingExecutionSpeed,
                StateMask = enabled ? ProcessPowerThrottlingExecutionSpeed : 0,
            };
            SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref state, Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
        }
        catch { }
    }

    /// <summary>
    /// Releases unused managed heap and trims the process working set while the window is
    /// hidden in the tray. Pages fault back in on demand when the window is shown again.
    /// </summary>
    public static void TrimWorkingSet()
    {
        try
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
        }
        catch { }
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr minimumWorkingSetSize, IntPtr maximumWorkingSetSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetPriorityClass(IntPtr hProcess, uint priorityClass);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr hProcess, int processInformationClass,
        ref PROCESS_POWER_THROTTLING_STATE processInformation, int processInformationSize);

    [DllImport("kernel32.dll", EntryPoint = "SetProcessInformation", SetLastError = true)]
    private static extern bool SetProcessInformationMemory(IntPtr hProcess, int processInformationClass,
        ref MEMORY_PRIORITY_INFORMATION processInformation, int processInformationSize);
}
