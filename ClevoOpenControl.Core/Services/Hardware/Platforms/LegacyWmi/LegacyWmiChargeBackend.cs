// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Threading;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Legacy CLEVO_GET charge limits used by Control Center 2.0 era AMI/Insyde platforms.
/// GetChargingStatus returns enabled | start &lt;&lt; 8 | stop &lt;&lt; 16; TalkECTime sub 0x06
/// writes thresholds and sub 0x05 writes the enable flag, each replying 118 on success.
/// </summary>
internal static class LegacyWmiChargeBackend
{
    private static readonly BatteryChargeProtocol Protocol = new(
        hasPackageChannel: () => false,
        read30: () => null,
        read119: () => null,
        read17: () => null,
        write31: _ => false,
        write118: (_, _) => false,
        waitForUpdate: () => Thread.Sleep(30),
        hasLegacyWmiReader: () =>
            ClevoWmiService.HasMethod("GetChargingStatus") && ClevoWmiService.HasMethod("TalkECTime"),
        readLegacyWmi: () => ClevoWmiService.TryReadChargingStatus(out uint raw) ? raw : null,
        talkLegacyWmi: packet =>
        {
            if (!ClevoWmiService.TryTalkEcTime(packet, out uint reply) || reply != LegacyWmiRules.ChargeReplyOk)
                return null;
            // Keep the EC settle windows observed on legacy firmware before the next command/read.
            Thread.Sleep(packet >> 24 == 0x06 ? 150 : 250);
            return reply;
        },
        waitLegacyWmiUpdate: () => Thread.Sleep(30));

    internal static ChargeChannel Probe(out ChargeModeInfo? info) => Protocol.Probe(out info);

    internal static ChargeModeInfo? Read(ChargeChannel channel) => Protocol.Read(channel);

    internal static ChargeApplyResult Apply(ChargeChannel channel, BatteryChargeMode mode, int start, int stop,
        ChargeModeInfo? current, CancellationToken cancellationToken) =>
        Protocol.Apply(channel, mode, start, stop, current, cancellationToken);
}
