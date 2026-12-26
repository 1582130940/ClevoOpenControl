// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Models;

/// <summary>Toggle states of the Caps Lock, Num Lock and Scroll Lock keys.</summary>
public readonly record struct LockKeyStates(bool Caps, bool Num, bool Scroll)
{
    public const int CapsLockKey = 0x14;
    public const int NumLockKey = 0x90;
    public const int ScrollLockKey = 0x91;

    public LockKeyStates Toggle(int virtualKey) => virtualKey switch
    {
        CapsLockKey => this with { Caps = !Caps },
        NumLockKey => this with { Num = !Num },
        ScrollLockKey => this with { Scroll = !Scroll },
        _ => this,
    };
}
