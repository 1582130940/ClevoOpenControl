// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Text;

namespace ClevoOpenControl.Services;

/// <summary>
/// P/Invoke surface for the pure release version and tag rules in the Rust core
/// (native/crates/coc-core). Network I/O and HTML decoding stay managed.
/// </summary>
internal static class UpdateRulesNative
{
    private const string Library = "coc_native";
    private const uint ExpectedAbiVersion = 21;

    static UpdateRulesNative()
    {
        uint version = AbiVersion();
        if (version != ExpectedAbiVersion)
            throw new InvalidOperationException($"coc_native ABI mismatch: expected {ExpectedAbiVersion}, got {version}.");
    }

    [DllImport(Library, EntryPoint = "coc_abi_version", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint AbiVersion();

    [DllImport(Library, EntryPoint = "coc_update_compare_versions", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int CompareVersionsNative(byte* a, int aLength, byte* b, int bLength);

    [DllImport(Library, EntryPoint = "coc_update_normalize_version", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int NormalizeVersionNative(byte* text, int length, byte* output, int capacity);

    [DllImport(Library, EntryPoint = "coc_update_extract_tag", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int ExtractTagNative(byte* url, int length, byte* output, int capacity, out int found);

    internal static int CompareVersions(string? a, string? b)
    {
        byte[] left = Encoding.UTF8.GetBytes(a ?? string.Empty);
        byte[] right = Encoding.UTF8.GetBytes(b ?? string.Empty);
        unsafe
        {
            fixed (byte* leftPtr = left)
            fixed (byte* rightPtr = right)
                return CompareVersionsNative(leftPtr, left.Length, rightPtr, right.Length);
        }
    }

    internal static string? NormalizeVersion(string? text)
    {
        if (text is null) return null;
        byte[] input = Encoding.UTF8.GetBytes(text);
        byte[] output = new byte[Math.Max(32, input.Length + 4)];
        int length;
        unsafe
        {
            fixed (byte* inputPtr = input)
            fixed (byte* outputPtr = output)
                length = NormalizeVersionNative(inputPtr, input.Length, outputPtr, output.Length);
        }
        if (length == 0) return null;
        if (length < 0) throw new InvalidOperationException("coc_native version normalization failed.");
        int actual = length - 1;
        return actual == 0 ? string.Empty : Encoding.UTF8.GetString(output, 0, actual);
    }

    internal static string? ExtractTag(string? url)
    {
        if (url is null) return null;
        byte[] input = Encoding.UTF8.GetBytes(url);
        byte[] output = new byte[Math.Max(32, input.Length + 4)];
        int length;
        int found;
        unsafe
        {
            fixed (byte* inputPtr = input)
            fixed (byte* outputPtr = output)
                length = ExtractTagNative(inputPtr, input.Length, outputPtr, output.Length, out found);
        }
        if (found == 0 || length < 0) return null;
        string raw = length == 0 ? string.Empty : Encoding.UTF8.GetString(output, 0, length);
        return Uri.UnescapeDataString(raw);
    }
}
