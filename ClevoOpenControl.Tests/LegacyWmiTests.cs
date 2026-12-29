// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class LegacyWmiTests
{
    internal static void Run()
    {
        if (LegacyWmiRules.ToLegacyMode(FanMode.Auto) != 0 ||
            LegacyWmiRules.ToLegacyMode(FanMode.Max) != 1 ||
            LegacyWmiRules.ToLegacyMode(FanMode.Silent) != 3 ||
            LegacyWmiRules.ToLegacyMode(FanMode.MaxQ) != 5 ||
            LegacyWmiRules.ToLegacyMode(FanMode.Custom) != 6 ||
            LegacyWmiRules.FromLegacyMode(3) != FanMode.Silent ||
            LegacyWmiRules.FromLegacyMode(2) is not null ||
            LegacyWmiRules.FromLegacyMode(4) is not null)
            throw new Exception("Legacy CLEVO_GET fan mode mapping changed");

        if (LegacyWmiRules.ToLegacyPowerMode(PowerMode.Quiet) != 0 ||
            LegacyWmiRules.ToLegacyPowerMode(PowerMode.PowerSaving) != 1 ||
            LegacyWmiRules.ToLegacyPowerMode(PowerMode.Performance) != 2 ||
            LegacyWmiRules.ToLegacyPowerMode(PowerMode.Entertainment) != 3 ||
            LegacyWmiRules.SystemControlPacket(1, 6) != 0x01000006u ||
            LegacyWmiRules.SystemControlPacket(25, 3) != 0x19000003u)
            throw new Exception("Legacy SystemControlFunction packet mapping changed");

        if (LegacyWmiRules.ChargeThresholdPacket(70, 80) != 0x06005046u ||
            LegacyWmiRules.ChargeEnablePacket(true) != 0x05000001u ||
            LegacyWmiRules.ChargeEnablePacket(false) != 0x05000000u ||
            LegacyWmiRules.DecodeChargingStatus(1u | 70u << 8 | 80u << 16) is not
                { IsLegacy: true, Enabled: true, StartPercent: 70, StopPercent: 80 } charge ||
            !charge.AllowedStarts.Contains(70) || !charge.AllowedStops.Contains(80) ||
            LegacyWmiRules.DecodeChargingStatus(null) is not null ||
            LegacyWmiRules.DecodeChargingStatus(0) is not null ||
            LegacyWmiRules.DecodeChargingStatus(80u << 8 | 70u << 16) is not null ||
            LegacyWmiRules.DecodeChargingStatus(0x01000000u | 1u | 70u << 8 | 80u << 16) is not null)
            throw new Exception("Legacy CLEVO_GET charge protocol rules changed");

        if (LegacyWmiRules.DecodeKeyboardType(0x16) != 22 ||
            LegacyWmiRules.DecodeKeyboardType(0x26) != 38 ||
            LegacyWmiRules.DecodeKeyboardType(0x06) != 6 ||
            LegacyWmiRules.DecodeKeyboardType(0x02) != 2 ||
            LegacyWmiRules.DecodeKeyboardType(0x01) != 1)
            throw new Exception("Legacy keyboard type decoding changed");
        if (LegacyWmiRules.KeyboardTypeFromBiosFeatures(0x40000000u) != 1 ||
            LegacyWmiRules.KeyboardTypeFromBiosFeatures(0x00400000u) != 2 ||
            LegacyWmiRules.KeyboardTypeFromBiosFeatures(0x40400000u) != 2 ||
            LegacyWmiRules.KeyboardTypeFromBiosFeatures(0) != 0 ||
            LegacyWmiRules.WhiteBrightnessStepCount(0x4000u) != 5 ||
            LegacyWmiRules.WhiteBrightnessStepCount(0x8000u) != 2)
            throw new Exception("Legacy BIOS keyboard feature fallback changed");

        uint flags = 0x00000001u | 0x00000010u;
        if (!LegacyWmiRules.SupportsFanSpeed(flags) || !LegacyWmiRules.SupportsCustomFan(flags) ||
            LegacyWmiRules.FanLess(flags) || LegacyWmiRules.FanAbsent(flags) ||
            !LegacyWmiRules.FanLess(0x8000u) || !LegacyWmiRules.FanAbsent(0x10000u))
            throw new Exception("Legacy BIOS feature flags decoded incorrectly");

        if (CapabilityRules.Keyboard(1, false, false, false, true) != KeyboardBackend.WhiteOnly ||
            CapabilityRules.Keyboard(2, false, false, false, true) != KeyboardBackend.LegacyMultiZone ||
            CapabilityRules.Keyboard(6, false, false, false, true) != KeyboardBackend.LegacySingleZone ||
            CapabilityRules.Keyboard(22, false, false, false, true) != KeyboardBackend.LegacySingleZone ||
            CapabilityRules.Keyboard(38, false, false, false, true) != KeyboardBackend.LegacySingleZone ||
            CapabilityRules.Keyboard(7, false, true, true, true) != KeyboardBackend.None)
            throw new Exception("Legacy WMI keyboard backend gating changed");

        var caps = new HardwareCapabilities
        {
            IsClevoPlatform = true,
            HasLegacyClevoWmi = true,
            HasFanControl = true,
            FanChannelMask = 3,
            FanCurveChannelMask = 3,
            FanCurvePointCount = FanCurve.LegacyPointCount,
            HasLegacyFanTable = true,
            AllowSoftwareFanCurve = false,
        };
        if (new FanLayout(caps) is not
            { IsLegacy: true, ManualMask: 3, FirmwareMask: 3, CurveMask: 3, IsSoftwareOnly: false, CanSchedule: false })
            throw new Exception("Legacy WMI fan layout must not enable C1 software scheduling");

        var environment = HardwareEnvironment.Evaluate(caps, null, null, null);
        if (!environment.AcpiComplete || environment.MissingAcpiIds.Count != 0 || environment.HadPreviousSnapshot)
            throw new Exception("Legacy CLEVO_GET platform must pass the DCHU bridge environment check");
        if (HardwareEnvironment.Evaluate(new HardwareCapabilities
            {
                IsClevoPlatform = true,
                HasLegacyClevoWmi = true,
                AcpiQueryFailed = true,
            }, null, null, null).AcpiComplete)
            throw new Exception("Failed ACPI enumeration authorized legacy startup");

        if (ComponentHealth.Evaluate(caps, needsPawnIo: false).Count != 0)
            throw new Exception("Legacy CLEVO_GET platform asked for AcpiBridge/DCHU components");
        if (!ComponentHealth.Evaluate(caps, needsPawnIo: true).SequenceEqual(["Component.PawnIo"]))
            throw new Exception("PawnIO is still required for CPU telemetry on legacy platforms");

        var package13 = new byte[256];
        package13[12] = 2; // two fans
        package13[14] = 5; // MaxQ supported
        package13[15] = 0x16; // KB type 22
        new byte[] { 40, 64, 60, 128, 80, 192, 100, 255 }.CopyTo(package13, 16);
        new byte[] { 40, 64, 60, 128, 80, 192, 100, 255 }.CopyTo(package13, 24);
        if (!LegacyWmiRules.SupportsMaxQ(package13) || LegacyWmiRules.FanCount(package13, null) != 2 ||
            LegacyWmiRules.FanCount(new byte[256], 3) != 3 ||
            LegacyWmiRules.FanCount(new byte[256], null) != 0)
            throw new Exception("Legacy package 13 fan declaration changed");

        if (!LegacyFanNative.TryDecode(package13, out var current) ||
            !current.Present[0] || !current.Present[1] || current.Present[2] ||
            !current.TryBuildWmiPayload(out var payload) || payload.Length != LegacyFanNative.WmiPayloadLength)
            throw new Exception("Legacy CLEVO_GET package 13 decode or package 14 payload failed");
        if (payload[2] != 60 || payload[3] != 128 || payload[4] != 80 || payload[5] != 192 ||
            payload[6] != 60 || payload[7] != 128 || payload[8] != 80 || payload[9] != 192)
            throw new Exception("Legacy package 14 middle points are wrong");
        for (int fan = 0; fan < 2; fan++)
        {
            int slope = 14 + fan * 6;
            if (BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(slope)) != 51 ||
                BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(slope + 2)) != 51 ||
                BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(slope + 4)) != 51)
                throw new Exception("Legacy package 14 slopes do not match Control Center 2.0");
        }
        if (payload.AsSpan(10, 4).IndexOfAnyExcept((byte)0) >= 0 ||
            payload.AsSpan(26, 6).IndexOfAnyExcept((byte)0) >= 0)
            throw new Exception("Absent legacy fan channel was not left empty");

        // Package 14 carries all three slopes; a middle-point edit must refresh them.
        payload[3] = 64;
        payload[5] = 192;
        current.WriteWmiSlopes(payload, 0);
        if (BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(14)) != 0 ||
            BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(16)) != 102 ||
            BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(18)) != 51)
            throw new Exception("Legacy package 14 slope refresh is wrong");

        if (LegacyWmiRules.PackFanDuty(100, 50, 0) != (255u | (128u << 8)) ||
            LegacyWmiRules.PackFanDuty(10, 0, 100) != (51u | (255u << 16)) ||
            LegacyWmiRules.DecodeTachCounter(0) != 0 ||
            LegacyWmiRules.DecodeTachCounter(1000) != 2156 ||
            LegacyWmiRules.ToLegacyCpuPerformance(PowerMode.Performance) != 2 ||
            LegacyWmiRules.FromLegacyCpuPerformance(1) != PowerMode.PowerSaving ||
            LegacyWmiRules.FromLegacyCpuPerformance(9) is not null ||
            !LegacyWmiRules.DecodeLegacyToggle(1) ||
            LegacyWmiRules.DecodeLegacyToggle(0))
            throw new Exception("Legacy CLEVO_GET fan duty, tach, performance or toggle rules changed");
    }
}
