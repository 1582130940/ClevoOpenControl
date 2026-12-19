// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services.Hardware;

public static partial class DchuProtocol
{
    // Pure allow-lists, range checks and fan-table validation live in the Rust core
    // (native/crates/coc-protocol); these wrappers keep the existing call sites intact.
    private static bool ValidateAppRange(int page, int offset, int length) =>
        DchuProtocolRulesNative.ValidateAppRange(page, offset, length);

    private static bool ValidateLinearRange(int address, int length) =>
        DchuProtocolRulesNative.ValidateLinearRange(address, length);

    private static bool ValidateSetData(int cmd, byte[] payload, int length) =>
        DchuProtocolRulesNative.ValidateSetData(cmd, payload, length);

    private static bool IsAllowedPackage(int subCommand) =>
        DchuProtocolRulesNative.IsAllowedPackage(subCommand);

    private static bool IsMutatingPackage(int subCommand) =>
        DchuProtocolRulesNative.IsMutatingPackage(subCommand);

    private static int PackageDuplicateWindow(int subCommand) =>
        DchuProtocolRulesNative.PackageDuplicateWindow(subCommand);

    private static bool ValidateFanTablePair(byte[] data) =>
        DchuProtocolRulesNative.ValidateFanTablePair(data);

    private static bool ValidatePackageInput(int subCommand, byte[]? input) =>
        DchuProtocolRulesNative.ValidatePackageInput(subCommand, input);

    private static bool IsEcVersionRequest(byte[] payload) =>
        DchuProtocolRulesNative.IsEcVersionRequest(payload);
}
