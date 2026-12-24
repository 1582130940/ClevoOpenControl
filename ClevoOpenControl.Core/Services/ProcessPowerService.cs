// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services;

/// <summary>
/// Windows process power throttling (EcoQoS): lowers the process scheduling priority and
/// lets Windows park it on efficient cores while the main window is hidden or minimized.
/// The Win32 calls live in native/crates/coc-win32.
/// </summary>
public static class ProcessPowerService
{
    internal static bool ShouldThrottle(bool foreground, bool scheduling, bool restoring) =>
        !foreground && !scheduling && !restoring;

    /// <summary>
    /// Applies background scheduling state: EcoQoS execution-speed throttling plus
    /// BelowNormal process priority while hidden; restores Normal priority when visible.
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
    /// Releases unused managed heap and trims the process working set while the window is
    /// hidden in the tray. Pages fault back in on demand when the window is shown again.
    /// </summary>
    public static void TrimWorkingSet()
    {
        try
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            SystemNative.TrimProcessWorkingSet();
        }
        catch { }
    }
}
