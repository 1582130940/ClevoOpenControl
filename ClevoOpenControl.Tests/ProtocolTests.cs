// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using ClevoOpenControl.Models;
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
        if (!DchuProtocolRulesNative.ValidateSetData(121, [1, 0, 0, 0x1E], 4) ||
            !DchuProtocolRulesNative.ValidateSetData(121, [0, 0, 0, 0x1E], 4) ||
            DchuProtocolRulesNative.ValidateSetData(121, [2, 0, 0, 0x1E], 4) ||
            DchuProtocolRulesNative.ValidateSetData(121, [1, 1, 0, 0x1E], 4) ||
            !DchuProtocolRulesNative.ValidateSetData(103, [1, 0, 0, 0xF7], 4) ||
            !DchuProtocolRulesNative.ValidateSetData(103, [0, 0, 0, 0xF7], 4) ||
            DchuProtocolRulesNative.ValidateSetData(103, [2, 0, 0, 0xF7], 4) ||
            !DchuProtocolRulesNative.ValidateSetData(104, [10, 20, 20, 0], 4) ||
            DchuProtocolRulesNative.ValidateSetData(104, [10, 20, 20, 1], 4) ||
            DchuProtocolRulesNative.ValidateSetData(104, [10, 20, 20], 3) ||
            !DchuProtocolRulesNative.ValidateSetData(0x69, [0x0F, 0, 0, 0], 4) ||
            DchuProtocolRulesNative.ValidateSetData(0x69, [0x0F, 0, 0, 1], 4))
            throw new Exception("Boot light and integer fan command allow-lists changed");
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
        if (DchuIntegerFanCodec.PercentToRaw(20) != 51 || DchuIntegerFanCodec.PercentToRaw(100) != 255 ||
            DchuIntegerFanCodec.RawToPercent(51) != 20 || DchuIntegerFanCodec.RawToPercent(255) != 100 ||
            !DchuIntegerFanCodec.TryDecodeInfo(50 << 16 | 128, out int duty, out int temp) || duty != 128 || temp != 50 ||
            DchuIntegerFanCodec.TryDecodeInfo(0, out _, out _) ||
            !DchuIntegerFanCodec.BuildDutyPayload(100, 20).SequenceEqual(new byte[] { 255, 51, 255, 0 }))
            throw new Exception("Legacy DCHU integer fan codec changed");

        var rpmBuf = new byte[DchuConstants.PacketSize];
        DchuIntegerFanCodec.WritePackedRpmPeriods(rpmBuf, (0x0258 << 16) | 0x01F4);
        if (rpmBuf[2] != 0x01 || rpmBuf[3] != 0xF4 || rpmBuf[4] != 0x02 || rpmBuf[5] != 0x58)
            throw new Exception("Legacy DCHU integer fan RPM packing changed");

        if (!DchuProtocolRulesNative.IsAllowedGetInteger(DchuConstants.Commands.CameraState) ||
            !DchuProtocolRulesNative.IsAllowedGetInteger(DchuConstants.Commands.LegacyFanRpm) ||
            !DchuProtocolRulesNative.ValidateSetData(DchuConstants.Commands.EnergyStar, [0, 0, 0, 0], 4) ||
            !DchuProtocolRulesNative.ValidateSetData(DchuConstants.Commands.EnergyStar, [2, 0, 0, 0], 4) ||
            DchuProtocolRulesNative.ValidateSetData(DchuConstants.Commands.EnergyStar, [3, 0, 0, 0], 4))
            throw new Exception("DCHU protocol allow-list for camera/RPM/EnergyStar changed");

        if (HardwareService.EnergyStarValue(PowerMode.Performance, false) != 0u ||
            HardwareService.EnergyStarValue(PowerMode.PowerSaving, false) != 1u ||
            HardwareService.EnergyStarValue(PowerMode.Quiet, false) != 2u ||
            HardwareService.EnergyStarValue(PowerMode.Quiet, true) != 1u ||
            HardwareService.EnergyStarValue(PowerMode.Entertainment, false) != 2u)
            throw new Exception("EnergyStar power-mode mapping changed");

        var dsmIn = DchuAcpiBridge.BuildDsmInput(0x79, [0x02, 0x00, 0x00, 0x19]);
        if (dsmIn.Length != 0x420 || dsmIn[0x14] != (byte)'_' || dsmIn[0x18] != 0x79 ||
            dsmIn[0x1C] != 0x04 || dsmIn[0x1D] != 0x01 || dsmIn[0x1E] != 0x02 || dsmIn[0x22] != 0x02 || dsmIn[0x25] != 0x19)
            throw new Exception("AcpiBridge DSM input layout changed");

        var intOut = new byte[20];
        intOut[8] = 1;
        intOut[14] = 4;
        intOut[16] = 1;
        if (!DchuAcpiBridge.TryParseAcpiInteger(intOut, intOut.Length, out uint acpiInt) || acpiInt != 1u)
            throw new Exception("AcpiBridge integer output parser failed");

        var writeAppIn = DchuAcpiBridge.BuildWriteSettingsInput(1, 6, [1]);
        if (writeAppIn is null || writeAppIn.Length != 0x1008 || writeAppIn[0] != 1 || writeAppIn[4] != 6 || writeAppIn[5] != 1 || writeAppIn[8] != 1)
            throw new Exception("AcpiBridge AppSettings write layout changed");
    }
}
