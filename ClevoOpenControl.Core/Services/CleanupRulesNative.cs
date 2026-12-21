// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Text;

namespace ClevoOpenControl.Services;

/// <summary>
/// P/Invoke surface for the pure Control Center cleanup matching rules in the Rust core
/// (native/crates/coc-core). Process/registry/file operations stay managed.
/// </summary>
internal static class CleanupRulesNative
{
    private const string Library = "coc_native";
    private const uint ExpectedAbiVersion = 21;

    static CleanupRulesNative()
    {
        uint version = AbiVersion();
        if (version != ExpectedAbiVersion)
            throw new InvalidOperationException($"coc_native ABI mismatch: expected {ExpectedAbiVersion}, got {version}.");
    }

    [DllImport(Library, EntryPoint = "coc_abi_version", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint AbiVersion();

    [DllImport(Library, EntryPoint = "coc_cleanup_is_cc_process_name", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int IsCcProcessNameNative(byte* text, int length);

    [DllImport(Library, EntryPoint = "coc_cleanup_is_keep_process_name", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int IsKeepProcessNameNative(byte* text, int length);

    [DllImport(Library, EntryPoint = "coc_cleanup_is_cc_tree_path", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int IsCcTreePathNative(byte* text, int length);

    [DllImport(Library, EntryPoint = "coc_cleanup_is_product_name", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int IsProductNameNative(byte* text, int length);

    [DllImport(Library, EntryPoint = "coc_cleanup_is_uninstall_entry", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int IsUninstallEntryNative(byte* display, int displayLength,
        byte* publisher, int publisherLength);

    [DllImport(Library, EntryPoint = "coc_cleanup_looks_like_install_dir", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int LooksLikeInstallDirNative(byte* fullPath, int fullLength,
        byte* programFiles, int programFilesLength, byte* programFilesX86, int programFilesX86Length);

    [DllImport(Library, EntryPoint = "coc_cleanup_build_uninstall", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int BuildUninstallNative(byte* quiet, int quietLength,
        byte* uninstall, int uninstallLength, byte* productCode, int productLength, int isMsi,
        byte* outExe, int exeCapacity, out int outExeLength,
        byte* outArgs, int argsCapacity, out int outArgsLength);

    private enum TextRule
    {
        CcProcessName,
        KeepProcessName,
        CcTreePath,
        ProductName,
    }

    private static unsafe bool Evaluate(string? text, TextRule rule)
    {
        if (text is null) return false;
        int maxBytes = Encoding.UTF8.GetMaxByteCount(text.Length);
        if (maxBytes <= 1024)
        {
            byte* buffer = stackalloc byte[maxBytes];
            int length = Encoding.UTF8.GetBytes(text, new Span<byte>(buffer, maxBytes));
            return rule switch
            {
                TextRule.CcProcessName => IsCcProcessNameNative(buffer, length) == 1,
                TextRule.KeepProcessName => IsKeepProcessNameNative(buffer, length) == 1,
                TextRule.CcTreePath => IsCcTreePathNative(buffer, length) == 1,
                _ => IsProductNameNative(buffer, length) == 1,
            };
        }
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        fixed (byte* ptr = bytes)
        {
            return rule switch
            {
                TextRule.CcProcessName => IsCcProcessNameNative(ptr, bytes.Length) == 1,
                TextRule.KeepProcessName => IsKeepProcessNameNative(ptr, bytes.Length) == 1,
                TextRule.CcTreePath => IsCcTreePathNative(ptr, bytes.Length) == 1,
                _ => IsProductNameNative(ptr, bytes.Length) == 1,
            };
        }
    }

    internal static bool IsCcProcessName(string? name) => Evaluate(name, TextRule.CcProcessName);

    internal static bool IsKeepProcessName(string? name) => Evaluate(name, TextRule.KeepProcessName);

    internal static bool IsCcTreePath(string? path) => Evaluate(path, TextRule.CcTreePath);

    internal static bool IsControlCenterProductName(string? name) => Evaluate(name, TextRule.ProductName);

    // Classify incomplete registrations for diagnostics only. A hint never grants ownership.
    internal static bool IsControlCenterDisplayCandidate(string display) =>
        IsControlCenterProductName(display) || IsControlCenterProductName("Clevo " + display.Trim());

    internal static bool IsControlCenterEntry(string display, string publisher)
    {
        byte[] displayBytes = Encoding.UTF8.GetBytes(display);
        byte[] publisherBytes = Encoding.UTF8.GetBytes(publisher);
        unsafe
        {
            fixed (byte* displayPtr = displayBytes)
            fixed (byte* publisherPtr = publisherBytes)
            {
                return IsUninstallEntryNative(displayPtr, displayBytes.Length,
                    publisherPtr, publisherBytes.Length) == 1;
            }
        }
    }

    internal static bool LooksLikeCcInstallDir(string fullPath, string programFiles, string programFilesX86)
    {
        byte[] fullBytes = Encoding.UTF8.GetBytes(fullPath);
        byte[] pfBytes = Encoding.UTF8.GetBytes(programFiles);
        byte[] pfxBytes = Encoding.UTF8.GetBytes(programFilesX86);
        unsafe
        {
            fixed (byte* fullPtr = fullBytes)
            fixed (byte* pfPtr = pfBytes)
            fixed (byte* pfxPtr = pfxBytes)
            {
                return LooksLikeInstallDirNative(fullPtr, fullBytes.Length,
                    pfPtr, pfBytes.Length, pfxPtr, pfxBytes.Length) == 1;
            }
        }
    }

    internal static (string Exe, string Args) BuildUninstallCommand(string? quietUninstall,
        string? uninstall, string? productCode, bool isMsi)
    {
        // Never hand MSI free-form registry commands to the native command builder.
        // The machine product/owner has already been verified by the cleanup service.
        if (isMsi)
        {
            if (!CcCleanupService.IsValidProductCode(productCode)) return (string.Empty, string.Empty);
            quietUninstall = uninstall = null;
        }
        else productCode = null;
        byte[] quietBytes = Encoding.UTF8.GetBytes(quietUninstall ?? string.Empty);
        byte[] uninstallBytes = Encoding.UTF8.GetBytes(uninstall ?? string.Empty);
        byte[] productBytes = Encoding.UTF8.GetBytes(productCode ?? string.Empty);
        int capacity = 1024;
        for (int attempt = 0; attempt < 12; attempt++)
        {
            var exeBuffer = new byte[capacity];
            var argsBuffer = new byte[capacity];
            int result, exeLength, argsLength;
            unsafe
            {
                fixed (byte* quietPtr = quietBytes)
                fixed (byte* uninstallPtr = uninstallBytes)
                fixed (byte* productPtr = productBytes)
                fixed (byte* exePtr = exeBuffer)
                fixed (byte* argsPtr = argsBuffer)
                {
                    result = BuildUninstallNative(quietPtr, quietBytes.Length,
                        uninstallPtr, uninstallBytes.Length, productPtr, productBytes.Length,
                        isMsi ? 1 : 0, exePtr, exeBuffer.Length, out exeLength,
                        argsPtr, argsBuffer.Length, out argsLength);
                }
            }
            if (result == 0 && exeLength >= 0 && argsLength >= 0 &&
                exeLength <= exeBuffer.Length && argsLength <= argsBuffer.Length)
            {
                return (Encoding.UTF8.GetString(exeBuffer, 0, exeLength),
                    Encoding.UTF8.GetString(argsBuffer, 0, argsLength));
            }
            int required = Math.Max(Math.Max(exeLength, argsLength), capacity);
            if (required >= 1024 * 1024) break;
            capacity = required * 2;
        }
        return (string.Empty, string.Empty);
    }
}
