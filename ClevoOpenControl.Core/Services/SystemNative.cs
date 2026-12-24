// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services;

/// <summary>
/// P/Invoke surface for the documented Win32 process and system-state helpers in
/// native/crates/coc-win32. Hardware, driver, WMI and window code stays in C#.
/// </summary>
internal static class SystemNative
{
    private const string Library = NativeRuntime.Library;

    [DllImport(Library, EntryPoint = "coc_process_set_background", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int SetProcessBackground(int background);

    [DllImport(Library, EntryPoint = "coc_process_trim_working_set", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int TrimProcessWorkingSet();

    [DllImport(Library, EntryPoint = "coc_system_idle_time_ms", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern ulong GetIdleTimeMs();

    [DllImport(Library, EntryPoint = "coc_system_on_ac_power", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int IsOnAcPower();

    static SystemNative()
    {
        NativeRuntime.EnsureCompatible();
    }
}
