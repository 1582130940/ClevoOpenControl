// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services;

/// <summary>
/// Shared idle-time source for keyboard/light-bar sleep behavior. The keyboard idle-off timer
/// counts system input inactivity; the light bar has no timer of its own and follows the keyboard.
/// </summary>
public static class LightingIdleState
{
    /// <summary>Time elapsed since the last keyboard or mouse input.</summary>
    public static TimeSpan GetIdleTime()
    {
        try
        {
            return TimeSpan.FromMilliseconds(SystemNative.GetIdleTimeMs());
        }
        catch
        {
            return TimeSpan.Zero;
        }
    }

    /// <summary>True when the system has been idle for at least <paramref name="seconds"/>.</summary>
    public static bool IsIdle(int seconds) => seconds > 0 && GetIdleTime().TotalSeconds >= seconds;
}
