// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;

namespace ClevoOpenControl.Tests;

internal static class LockKeyStateTests
{
    internal static void Run()
    {
        var off = new LockKeyStates(false, false, false);
        if (off.Toggle(LockKeyStates.CapsLockKey) != new LockKeyStates(true, false, false) ||
            off.Toggle(LockKeyStates.NumLockKey) != new LockKeyStates(false, true, false) ||
            off.Toggle(LockKeyStates.ScrollLockKey) != new LockKeyStates(false, false, true) ||
            off.Toggle(0x0D) != off)
            throw new Exception("Lock key toggles must update only the matching indicator");
        var caps = off.Toggle(LockKeyStates.CapsLockKey);
        if (caps.Toggle(LockKeyStates.CapsLockKey) != off)
            throw new Exception("A second press must turn the lock key back off");
    }
}
