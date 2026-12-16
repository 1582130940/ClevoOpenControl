// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services;

/// <summary>
/// Shared idle-time source for keyboard/light-bar sleep behaviour. The keyboard idle-off timer
/// counts system input inactivity; the light bar has no timer of its own and follows the keyboard.
/// </summary>
public static class LightingIdleState
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    /// <summary>Time elapsed since the last keyboard or mouse input.</summary>
    public static TimeSpan GetIdleTime()
    {
        try
        {
            var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
            if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
            uint now = unchecked((uint)Environment.TickCount);
            uint idleMs = unchecked(now - info.dwTime);
            return TimeSpan.FromMilliseconds(idleMs);
        }
        catch
        {
            return TimeSpan.Zero;
        }
    }

    /// <summary>True when the system has been idle for at least <paramref name="seconds"/>.</summary>
    public static bool IsIdle(int seconds) => seconds > 0 && GetIdleTime().TotalSeconds >= seconds;
}
