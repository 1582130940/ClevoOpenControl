// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// P/Invoke surface for the pure DCHU validation rules in the Rust core
/// (native/crates/coc-protocol). DLL loading and hardware calls remain managed.
/// </summary>
internal static class DchuProtocolRulesNative
{
    private const string Library = "coc_native";
    private const uint ExpectedAbiVersion = 12;

    [DllImport(Library, EntryPoint = "coc_abi_version", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint AbiVersion();

    static DchuProtocolRulesNative()
    {
        uint version = AbiVersion();
        if (version != ExpectedAbiVersion)
            throw new InvalidOperationException($"coc_native ABI mismatch: expected {ExpectedAbiVersion}, got {version}.");
    }

    [DllImport(Library, EntryPoint = "coc_dchu_validate_app_range", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int ValidateAppRangeNative(int page, int offset, int length);

    [DllImport(Library, EntryPoint = "coc_dchu_validate_linear_range", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int ValidateLinearRangeNative(int address, int length);

    [DllImport(Library, EntryPoint = "coc_dchu_validate_set_data", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int ValidateSetDataNative(int cmd, byte[] payload, int length);

    [DllImport(Library, EntryPoint = "coc_dchu_is_allowed_package", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int IsAllowedPackageNative(int subCommand);

    [DllImport(Library, EntryPoint = "coc_dchu_is_mutating_package", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int IsMutatingPackageNative(int subCommand);

    [DllImport(Library, EntryPoint = "coc_dchu_package_duplicate_window", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int PackageDuplicateWindowNative(int subCommand);

    [DllImport(Library, EntryPoint = "coc_dchu_validate_fan_table_pair", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int ValidateFanTablePairNative(byte[] data, int length);

    [DllImport(Library, EntryPoint = "coc_dchu_validate_package_input", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int ValidatePackageInputNative(int subCommand, byte[]? input, int length);

    [DllImport(Library, EntryPoint = "coc_dchu_is_ec_version_request", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int IsEcVersionRequestNative(byte[] payload, int length);

    [DllImport(Library, EntryPoint = "coc_dchu_hash_payload", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint HashPayloadNative(int seed, byte[] data, int length);

    internal static bool ValidateAppRange(int page, int offset, int length) =>
        ValidateAppRangeNative(page, offset, length) != 0;

    internal static bool ValidateLinearRange(int address, int length) =>
        ValidateLinearRangeNative(address, length) != 0;

    internal static bool ValidateSetData(int cmd, byte[] payload, int length)
    {
        if (payload is null || length != payload.Length) return false;
        return ValidateSetDataNative(cmd, payload, length) != 0;
    }

    internal static bool IsAllowedPackage(int subCommand) =>
        IsAllowedPackageNative(subCommand) != 0;

    internal static bool IsMutatingPackage(int subCommand) =>
        IsMutatingPackageNative(subCommand) != 0;

    internal static int PackageDuplicateWindow(int subCommand) =>
        PackageDuplicateWindowNative(subCommand);

    internal static bool ValidateFanTablePair(byte[] data)
    {
        if (data is null) return false;
        return ValidateFanTablePairNative(data, data.Length) != 0;
    }

    internal static bool ValidatePackageInput(int subCommand, byte[]? input) =>
        ValidatePackageInputNative(subCommand, input, input?.Length ?? 0) != 0;

    internal static bool IsEcVersionRequest(byte[] payload)
    {
        if (payload is null) return false;
        return IsEcVersionRequestNative(payload, payload.Length) != 0;
    }

    internal static uint HashPayload(int seed, byte[] data, int length)
    {
        if (data is null || length < 0 || length > data.Length) return 0;
        return HashPayloadNative(seed, data, length);
    }
}
