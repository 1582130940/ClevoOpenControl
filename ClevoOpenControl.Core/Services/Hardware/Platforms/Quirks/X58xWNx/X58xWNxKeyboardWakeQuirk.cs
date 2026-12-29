// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Clevo X58xWNx keyboard MCU wake quirk. Re-sending the saved keyboard idle-off timer
/// command (cmd121/sub24) reprograms the timeout and wakes the lighting controller from idle
/// sleep: HID feature writes alone are ignored while the MCU is asleep, so the keyboard stays
/// dark until this command is sent again (observed on X58xWNx).
/// </summary>
internal static class X58xWNxKeyboardWakeQuirk
{
    /// <summary>Timer payload: seconds in the high bits, 0xFF marker in the low byte; 0 disables.</summary>
    internal static uint TimerCommand(bool enabled, int seconds) =>
        enabled ? ((uint)seconds << 8) | 255u : 0u;

    internal static bool Reapply(bool enabled, int seconds, Func<int, int, uint, bool> setSubCommand) =>
        setSubCommand(DchuConstants.Commands.FanControl, DchuConstants.SubCommands.KeyboardSleepTimer,
            TimerCommand(enabled, seconds));
}
