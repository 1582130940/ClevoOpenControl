// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services;

/// <summary>
/// Thin native process-power layer (EcoQoS, priority and working-set trimming). Policy
/// decisions live in <see cref="RuntimePolicy"/>; lifecycle orchestration lives in
/// <c>AppRuntimeController</c>. The Win32 calls live in native/crates/coc-win32.
/// </summary>
public static class ProcessPowerService
{
    /// <summary>
    /// Applies efficiency scheduling state: EcoQoS execution-speed throttling plus
    /// BelowNormal process priority and very low memory priority while inactive; restores
    /// Normal priority and memory priority when COC is active.
    /// </summary>
    public static void SetBackgroundMode(bool background)
    {
        try
        {
            SystemNative.SetProcessBackground(background ? 1 : 0);
        }
        catch { }
    }

    /// <summary>
    /// Releases unused managed heap with a non-blocking collection and trims the process
    /// working set while hidden or idle. Never blocks the UI thread with a compacting GC.
    /// Pages fault back in on demand when the window is used again.
    /// </summary>
    public static void TrimWorkingSet()
    {
        try
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false, compacting: false);
            SystemNative.TrimProcessWorkingSet();
        }
        catch { }
    }
}
