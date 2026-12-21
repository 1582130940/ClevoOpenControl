// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// P/Invoke surface for the pure power limit and GPU switch rules in the Rust core
/// (native/crates/coc-core). DCHU/MSR/PawnIO transport stays managed.
/// </summary>
internal static class PowerRulesNative
{
    private const string Library = "coc_native";
    private const uint ExpectedAbiVersion = 21;

    [StructLayout(LayoutKind.Sequential)]
    internal struct PlState
    {
        public int Pl1;
        public int Pl2;
        public float Pl1Time;
        public float Pl2Time;
        public int Pl1Set;
        public int Pl2Set;
        public int Pl1TimeSet;
        public int Pl2TimeSet;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuSwitchState
    {
        public int Valid;
        public int CurrentMode;
        public int SupportsIntegrated;
        public int SupportsDiscrete;
        public int SupportsHybrid;
        public int SupportsDynamic;
    }

    static PowerRulesNative()
    {
        uint version = AbiVersion();
        if (version != ExpectedAbiVersion)
            throw new InvalidOperationException($"coc_native ABI mismatch: expected {ExpectedAbiVersion}, got {version}.");
    }

    [DllImport(Library, EntryPoint = "coc_abi_version", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint AbiVersion();

    [DllImport(Library, EntryPoint = "coc_power_decode_app_state", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int DecodeAppStateNative(byte* pl1, byte* pl2, byte* time, out PlState state);

    [DllImport(Library, EntryPoint = "coc_power_decode_package_reported", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int DecodePackageReportedNative(byte* package, int length, out PlState state);

    [DllImport(Library, EntryPoint = "coc_power_validate_pl_set", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int ValidatePlSetNative(int pl1, int pl2, int hasTime, float time);

    [DllImport(Library, EntryPoint = "coc_power_verify_pl_readback", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int VerifyPlReadbackNative(byte* block, int length, int pl1, int pl2, int hasTime, float time);

    [DllImport(Library, EntryPoint = "coc_power_plausible_live_pl", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int PlausibleLivePlNative(double pl1, double pl2);

    [DllImport(Library, EntryPoint = "coc_power_decode_gpu_switch", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int DecodeGpuSwitchNative(byte current, byte mask, out GpuSwitchState state);

    [DllImport(Library, EntryPoint = "coc_power_gpu_mode_hardware", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int GpuModeHardwareNative(int mode);

    [DllImport(Library, EntryPoint = "coc_power_gpu_mode_supported", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int GpuModeSupportedNative(int mode, int mask);

    [DllImport(Library, EntryPoint = "coc_power_validate_gpu_limit", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int ValidateGpuLimitNative(double watts, double minW, double maxW);

    [DllImport(Library, EntryPoint = "coc_power_available_modes", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int AvailableModesNative(int mask, int* modes, int capacity);

    [DllImport(Library, EntryPoint = "coc_power_cycle_mode", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int CycleModeNative(int current, int mask);

    [DllImport(Library, EntryPoint = "coc_power_mode_to_hardware", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int PowerModeToHardwareNative(int mode);

    [DllImport(Library, EntryPoint = "coc_power_mode_from_hardware", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int PowerModeFromHardwareNative(int value);

    internal static bool TryDecodeSavedBlock(byte[] block, out PlState state)
    {
        state = default;
        if (!PowerLimitTransaction.ValidSnapshot(block)) return false;
        // Uncommitted payload must not be displayed as a saved profile.
        if (block[0] == 0) return true;
        unsafe
        {
            fixed (byte* p = block)
                return DecodeAppStateNative(p + 1, p + 5, p + 9, out state) != 0;
        }
    }

    internal static bool TryDecodePackageReported(byte[] package, out PlState state)
    {
        state = default;
        if (package.Length < 221) return false; // Last field is the u16 window at offset 219.
        unsafe
        {
            fixed (byte* p = package)
                return DecodePackageReportedNative(p, package.Length, out state) != 0;
        }
    }

    internal static bool ValidatePlSet(int pl1, int pl2, float? plTime) =>
        ValidatePlSetNative(pl1, pl2, plTime.HasValue ? 1 : 0, plTime ?? 0f) != 0;

    internal static bool VerifyPlReadback(byte[] block, int pl1, int pl2, float? plTime)
    {
        if (block.Length != PowerLimitTransaction.Length) return false;
        unsafe
        {
            fixed (byte* p = block)
                return VerifyPlReadbackNative(p, block.Length, pl1, pl2, plTime.HasValue ? 1 : 0, plTime ?? 0f) != 0;
        }
    }

    internal static bool PlausibleLivePl(double pl1, double pl2) => PlausibleLivePlNative(pl1, pl2) != 0;

    internal static bool TryDecodeGpuSwitch(byte current, byte mask, out GpuSwitchState state)
    {
        int ok = DecodeGpuSwitchNative(current, mask, out state);
        return ok != 0 && state.Valid != 0;
    }

    internal static int GpuModeHardware(GpuMode mode) => GpuModeHardwareNative((int)mode);

    internal static bool IsGpuModeSupported(GpuMode mode, int mask) =>
        GpuModeSupportedNative((int)mode, mask) != 0;

    internal static bool ValidateGpuPowerLimit(double watts, double minW, double maxW) =>
        ValidateGpuLimitNative(watts, minW, maxW) != 0;

    internal static int[] AvailablePowerModes(int mask)
    {
        int[] buffer = new int[4];
        int count;
        unsafe
        {
            fixed (int* ptr = buffer)
                count = AvailableModesNative(mask, ptr, buffer.Length);
        }
        if (count < 0 || count > buffer.Length)
            throw new InvalidOperationException("coc_native power mode selection failed.");
        if (count == buffer.Length) return buffer;
        int[] result = new int[count];
        Array.Copy(buffer, result, count);
        return result;
    }

    internal static int CyclePowerMode(int current, int mask) => CycleModeNative(current, mask);

    internal static int PowerModeToHardware(int mode) => PowerModeToHardwareNative(mode);

    internal static int PowerModeFromHardware(int value) => PowerModeFromHardwareNative(value);
}
