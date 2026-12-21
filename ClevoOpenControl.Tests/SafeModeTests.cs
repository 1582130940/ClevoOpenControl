// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class SafeModeTests
{
    internal static void Run()
    {
        if (!AppEnvironment.IsSafeMode) throw new Exception("Offline tests must use safe mode");
        if (DchuProtocol.TryGetBuffer(12, out _) || DchuProtocol.TryPrimeRead() ||
            DchuProtocol.TryEnableKeyEvents() || DchuProtocol.LoadedPath is not null)
            throw new Exception("Safe mode must not load a DCHU transport");
    }
}
