// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace ClevoOpenControl;

/// <summary>All managed bindings use the same library and require the same C ABI.</summary>
internal static class NativeRuntime
{
    internal const string Library = "coc_native";
    internal const uint ExpectedAbiVersion = 22;

    [DllImport(Library, EntryPoint = "coc_abi_version", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint AbiVersion();

    // The CLR runs the explicit type initializer once, even when several wrappers start in parallel.
    static NativeRuntime() => CheckVersion(AbiVersion());

    internal static void EnsureCompatible() { }

    internal static void CheckVersion(uint version)
    {
        if (version != ExpectedAbiVersion)
            throw new InvalidOperationException($"{Library} ABI mismatch: expected {ExpectedAbiVersion}, got {version}.");
    }
}
