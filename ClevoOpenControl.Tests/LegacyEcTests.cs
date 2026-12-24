// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class LegacyEcTests
{
    internal static void Run()
    {
        if (LegacyEcRules.FanCount(null, 0) != 1 || LegacyEcRules.FanMask(null, 0) != 0x01 ||
            LegacyEcRules.FanCount(null, 1) != 2 || LegacyEcRules.FanMask(null, 1) != 0x03 ||
            LegacyEcRules.FanCount(null, 2) != 3 || LegacyEcRules.FanMask(null, 2) != 0x07 ||
            LegacyEcRules.FanCount(null, 5) != 3 || LegacyEcRules.FanMask(2, 2) != 0x03 ||
            LegacyEcRules.FanMask(3, 0) != 0x07 || LegacyEcRules.FanMask(4, 0) != 0x01)
            throw new Exception("Legacy EC fan channel count does not follow the detected adapters");

        var status = new ClevoEcStatus(54, 46, 300, 600, 0, 128, 64);
        var buffer = LegacyEcRules.BuildTelemetryBuffer(status);
        if (buffer.Length < 41 || buffer[18] != 54 || buffer[21] != 46 ||
            buffer[16] != 128 || buffer[19] != 64 || buffer[22] != 0 ||
            BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(2)) != 300 ||
            BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(4)) != 600)
            throw new Exception("Legacy EC telemetry buffer layout changed");
        if (!FanTelemetryNative.TryDecodeFanStatus(buffer, out var decoded) ||
            decoded.CpuTempC != 54 || decoded.GpuTempC != 46 ||
            decoded.Fan1Rpm <= 0 || decoded.Fan2Rpm <= 0 || decoded.Fan3Rpm != 0 ||
            decoded.Fan1Duty != 50 || decoded.Fan2Duty != 25)
            throw new Exception("Legacy EC telemetry did not decode through the shared fan decoder");

        if (!LegacyEcRules.FanDutyPacket(0, 100).SequenceEqual(new byte[] { 0x99, 1, 255 }) ||
            !LegacyEcRules.FanDutyPacket(1, 50).SequenceEqual(new byte[] { 0x99, 2, 128 }) ||
            !LegacyEcRules.FanDutyPacket(2, 0).SequenceEqual(new byte[] { 0x99, 3, 0 }) ||
            !LegacyEcRules.FanAutoPacket(1).SequenceEqual(new byte[] { 0x99, 0xFF, 2 }))
            throw new Exception("Legacy EC 0x99 fan command encoding changed");
        if (!LegacyEcRules.SupportsFanMode(FanMode.Auto) || !LegacyEcRules.SupportsFanMode(FanMode.Max) ||
            LegacyEcRules.SupportsFanMode(FanMode.Silent) || LegacyEcRules.SupportsFanMode(FanMode.MaxQ) ||
            LegacyEcRules.SupportsFanMode(FanMode.Custom))
            throw new Exception("Legacy EC must only allow Auto and Max fan modes");

        var caps = new HardwareCapabilities
        {
            IsClevoPlatform = true,
            HasLegacyClevoEc = true,
            HasFanControl = true,
            FanChannelMask = 3,
            AllowSoftwareFanCurve = false,
        };
        if (new FanLayout(caps) is not
            { IsLegacy: false, ManualMask: 3, FirmwareMask: 0, CurveMask: 0, IsSoftwareOnly: false, CanSchedule: false, IsIncomplete: false })
            throw new Exception("Legacy EC fan layout must not expose curves or scheduling");

        var environment = HardwareEnvironment.Evaluate(caps, null, null, null);
        if (!environment.AcpiComplete || environment.MissingAcpiIds.Count != 0 || environment.HadPreviousSnapshot)
            throw new Exception("Legacy EC platform must pass the DCHU bridge environment check");
        if (HardwareEnvironment.Evaluate(new HardwareCapabilities
            {
                IsClevoPlatform = true,
                HasLegacyClevoEc = true,
                AcpiQueryFailed = true,
            }, null, null, null).AcpiComplete)
            throw new Exception("Failed ACPI enumeration authorized legacy EC startup");

        if (ComponentHealth.Evaluate(caps, needsPawnIo: false).Count != 0)
            throw new Exception("Legacy EC platform asked for AcpiBridge/DCHU components");
        if (!ComponentHealth.Evaluate(caps, needsPawnIo: true).SequenceEqual(["Component.PawnIo"]))
            throw new Exception("PawnIO is required for legacy EC access");
    }
}
