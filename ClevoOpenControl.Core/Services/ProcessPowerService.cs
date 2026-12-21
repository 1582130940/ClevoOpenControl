// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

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

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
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

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetPriorityClass(IntPtr hProcess, uint priorityClass);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr hProcess, int processInformationClass,
        ref PROCESS_POWER_THROTTLING_STATE processInformation, int processInformationSize);
}
