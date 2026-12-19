// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services;

/// <summary>
/// P/Invoke surface for the pure internal display mode rules in the Rust core
/// (native/crates/coc-core). Display API enumeration and mode changes stay managed.
/// </summary>
internal static class DisplayRulesNative
{
    private const string Library = "coc_native";
    private const uint ExpectedAbiVersion = 21;

    [StructLayout(LayoutKind.Sequential)]
    internal struct ModeCandidate
    {
        public int Width;
        public int Height;
        public int RefreshRate;
        public uint BitsPerPel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMode
    {
        public int Width;
        public int Height;
        public int RefreshRate;
    }

    static DisplayRulesNative()
    {
        uint version = AbiVersion();
        if (version != ExpectedAbiVersion)
            throw new InvalidOperationException($"coc_native ABI mismatch: expected {ExpectedAbiVersion}, got {version}.");
    }

    [DllImport(Library, EntryPoint = "coc_abi_version", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint AbiVersion();

    [DllImport(Library, EntryPoint = "coc_display_mode_allowed", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int ModeAllowedNative(int width, int height, int refreshRate, uint bitsPerPel);

    [DllImport(Library, EntryPoint = "coc_display_is_internal_target", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int IsInternalTargetNative(uint outputTechnology, uint flags);

    [DllImport(Library, EntryPoint = "coc_display_select_modes", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int SelectModesNative(ModeCandidate* input, int count, NativeMode* output, int capacity);

    internal static bool ModeAllowed(int width, int height, int refreshRate, uint bitsPerPel) =>
        ModeAllowedNative(width, height, refreshRate, bitsPerPel) != 0;

    internal static bool IsInternalTarget(uint outputTechnology, uint flags) =>
        IsInternalTargetNative(outputTechnology, flags) != 0;

    internal static DisplayModeOption[] SelectModes(IReadOnlyList<ModeCandidate> candidates)
    {
        if (candidates.Count == 0) return [];
        ModeCandidate[] input = candidates as ModeCandidate[] ?? [.. candidates];
        var output = new NativeMode[input.Length];
        int count;
        unsafe
        {
            fixed (ModeCandidate* inputPtr = input)
            fixed (NativeMode* outputPtr = output)
                count = SelectModesNative(inputPtr, input.Length, outputPtr, output.Length);
        }
        if (count < 0 || count > output.Length)
            throw new InvalidOperationException("coc_native display mode selection failed.");
        var result = new DisplayModeOption[count];
        for (int i = 0; i < count; i++)
            result[i] = new DisplayModeOption(output[i].Width, output[i].Height, output[i].RefreshRate);
        return result;
    }
}
