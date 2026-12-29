// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Threading;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// DCHU battery charge channel wiring: FlexiCharger packages 30/31, legacy integer 119
/// with command 118, and read-only buffer 17. The startup probe chooses one channel and
/// writes never switch channels after a malformed response or transport failure.
/// </summary>
internal static class DchuChargeBackend
{
    private static readonly BatteryChargeProtocol Protocol = new(
        hasPackageChannel: () => DchuProtocol.HasPackageChannel,
        read30: () => DchuProtocol.TryPackage(DchuConstants.Packages.ChargeRead, null, out var packet) ? packet : null,
        read119: () => DchuProtocol.TryGetInteger(DchuConstants.Commands.ChargeLegacy, out var packed) ? packed : null,
        read17: () => DchuProtocol.TryGetBuffer(DchuConstants.Packages.ChargeLegacyRead, out var buffer) ? buffer : null,
        write31: payload => DchuProtocol.TryPackage(DchuConstants.Packages.ChargeWrite, payload, out _),
        write118: (sub, value) => DchuProtocol.SetSubCommand(DchuConstants.Commands.ChargeLegacyWrite, sub, value),
        waitForUpdate: () => Thread.Sleep(30));

    internal static ChargeChannel Probe(out ChargeModeInfo? info) => Protocol.Probe(out info);

    internal static ChargeModeInfo? Read(ChargeChannel channel) => Protocol.Read(channel);

    internal static ChargeApplyResult Apply(ChargeChannel channel, BatteryChargeMode mode, int start, int stop,
        ChargeModeInfo? current, CancellationToken cancellationToken) =>
        Protocol.Apply(channel, mode, start, stop, current, cancellationToken);
}
