// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Services;

namespace ClevoOpenControl.Tests;

internal static class NativeRuntimeTests
{
    internal static void Run()
    {
        NativeRuntime.EnsureCompatible();
        NativeRuntime.CheckVersion(NativeRuntime.ExpectedAbiVersion);
        foreach (uint version in new[] { 0u, NativeRuntime.ExpectedAbiVersion - 1, NativeRuntime.ExpectedAbiVersion + 1 })
        {
            try { NativeRuntime.CheckVersion(version); }
            catch (InvalidOperationException ex) when (ex.Message.Contains($"got {version}.", StringComparison.Ordinal))
            {
                continue;
            }
            throw new Exception($"An incompatible native ABI ({version}) was accepted");
        }
        if (SystemNative.GetIdleTimeMs() > uint.MaxValue)
            throw new Exception("Native idle time exceeded the 32-bit tick window");
        int ac = SystemNative.IsOnAcPower();
        if (ac < -1 || ac > 1)
            throw new Exception($"Native AC power state returned {ac}");
        if (LightingIdleState.GetIdleTime() < TimeSpan.Zero)
            throw new Exception("Idle time must not be negative");
    }
}
