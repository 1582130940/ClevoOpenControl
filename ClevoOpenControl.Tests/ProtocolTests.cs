// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class ProtocolTests
{
    internal static void Run()
    {
        var scratch = new DchuProtocol.OutputScratch();
        var packet = new byte[256];
        var address = scratch.Reset();
        if (scratch.CopyPacket(packet)) throw new Exception("Untouched packet was accepted");
        Marshal.WriteByte(address, 0, 42);
        Marshal.WriteByte(address, 4095, 97);
        if (scratch.CopyPacket(packet)) throw new Exception("Missing mirrored byte");
        Marshal.WriteByte(address, 256, 42);
        if (!scratch.CopyPacket(packet) || packet[0] != 42 || scratch.Reset() != address ||
            Marshal.ReadByte(address, 4095) != 0xA5 || scratch.CopyPacket(packet))
            throw new Exception("Output buffer reuse exposed stale bytes");
        var cache = new DchuProtocol.FanSampleCache();
        cache.Store(100, packet);
        packet[0] = 0;
        if (!cache.TryCopy(174, packet) || packet[0] != 42 || cache.TryCopy(175, packet))
            throw new Exception("Fan sample expired too late or aliased a caller buffer");
        cache.Clear();
        if (cache.TryCopy(101, packet)) throw new Exception("Invalidated sample was reused");
        if (DchuProtocol.ValidWhiteReading(0, 0) || DchuProtocol.ValidWhiteReading(61, int.MinValue) ||
            !DchuProtocol.ValidWhiteReading(61, 0) || !DchuProtocol.ValidWhiteReading(5, 5) ||
            DchuProtocol.ValidWhiteReading(61, 6)) throw new Exception("Invalid white level readback");
        if (!DchuProtocolRulesNative.ValidateSetData(121, [1, 0, 0, 41], 4) ||
            !DchuProtocolRulesNative.ValidateSetData(121, [0, 0, 0, 41], 4) ||
            DchuProtocolRulesNative.ValidateSetData(121, [2, 0, 0, 41], 4) ||
            DchuProtocolRulesNative.ValidateSetData(121, [1, 1, 0, 41], 4))
            throw new Exception("Anti-dust command allow-list changed");
        if (!DchuProtocolRulesNative.ValidateSetData(19, [0, 0, 0, 0], 4) ||
            !DchuProtocolRulesNative.ValidateSetData(19, [1, 0, 0, 0], 4) ||
            DchuProtocolRulesNative.ValidateSetData(19, [2, 0, 0, 0], 4) ||
            DchuProtocolRulesNative.ValidateSetData(19, [1, 0, 0, 1], 4))
            throw new Exception("Airplane hotkey command allow-list changed");
        if (!DchuProtocolRulesNative.ValidateSetData(0x69, [0x0F, 0, 0, 0], 4) ||
            DchuProtocolRulesNative.ValidateSetData(0x69, [0x0F, 0, 0, 1], 4))
            throw new Exception("Manual fan release command allow-list changed");
        var ecVersion = new byte[256];
        ecVersion[0] = 1;
        ecVersion[1] = 1;
        ecVersion[6] = 222;
        var turboProbe = new byte[256];
        turboProbe[1] = 11;
        turboProbe[6] = 192;
        var rawEcWrite = new byte[256];
        rawEcWrite[0] = 1;
        rawEcWrite[1] = 2;
        rawEcWrite[6] = 0xC1;
        if (!DchuProtocolRulesNative.ValidatePackageInput(1, ecVersion) ||
            !DchuProtocolRulesNative.ValidatePackageInput(1, turboProbe) ||
            DchuProtocolRulesNative.ValidatePackageInput(1, rawEcWrite) ||
            DchuProtocolRulesNative.ValidatePackageInput(1, null))
            throw new Exception("Package 1 raw EC allow-list changed");
    }
}
