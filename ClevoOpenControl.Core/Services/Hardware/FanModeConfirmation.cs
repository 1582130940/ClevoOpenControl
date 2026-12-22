// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>Mode selection, persistent preferences and active cooling are separate outcomes.</summary>
public enum FanModeResult
{
    Rejected,
    Applied,
    Unconfirmed,
    SoftwareControl,
    DutyUnconfirmed,
    ModeNotSaved,
    SlotNotSaved,
    PreferenceNotSaved,
    ProfileChanged,
    CurveFailed,
    ActivationFailed,
    RestorePending,
    CurveFailedRestored,
    ActivationFailedRestored,
    RollbackFailed,
}

internal static class FanModeConfirmation
{
    internal const int PollCount = 9;

    // A zero bitmap immediately after 121/1 can be temporary. Wait for a real D7 indication;
    // never re-send a command just because a machine does not expose the bitmap.
    internal static FanModeResult Request(FanMode mode, Func<bool> send, Func<FanMode?> read,
        Action prime, Action<int> wait, out FanMode? last)
    {
        last = null;
        if (!send()) return FanModeResult.Rejected;
        bool mismatch = false;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (attempt != 0 && !send()) return FanModeResult.Rejected;
            for (int poll = 0; poll < PollCount; poll++)
            {
                if (poll != 0 || attempt != 0) wait(50);
                last = read();
                if (last is FanMode actual)
                {
                    if (FanRulesNative.IsModeAccepted((int)mode, (int)actual)) return FanModeResult.Applied;
                    mismatch = true;
                }
                else if (attempt == 0 && poll == 0)
                {
                    if (mode != FanMode.Custom) return FanModeResult.Unconfirmed;
                    prime();
                }
            }
            if (!mismatch) return FanModeResult.Unconfirmed;
        }
        return FanModeResult.Rejected;
    }

    // A failed transport may still have committed the byte. Re-read, never rewrite on a lagging read.
    internal static bool Store(byte value, Func<bool> write, Func<byte?> read, Action<int> wait)
    {
        bool sent = write();
        for (int poll = 0; poll < 3; poll++)
        {
            if (poll > 0) wait(25 * poll);
            if (read() == value) return true;
            if (!sent) break;
        }
        return false;
    }
}
