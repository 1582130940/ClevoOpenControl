// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// P/Invoke surface for the pure fan mode and fan command rules in the Rust core
/// (native/crates/coc-core). EC/DCHU transport stays managed.
/// </summary>
internal static class FanRulesNative
{
    private const string Library = "coc_native";
    private const uint ExpectedAbiVersion = 13;

    static FanRulesNative()
    {
        uint version = AbiVersion();
        if (version != ExpectedAbiVersion)
            throw new InvalidOperationException($"coc_native ABI mismatch: expected {ExpectedAbiVersion}, got {version}.");
    }

    [DllImport(Library, EntryPoint = "coc_abi_version", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint AbiVersion();

    [DllImport(Library, EntryPoint = "coc_fan_rule_mode_allowed", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int ModeAllowedNative(int powerMode, int fanMode);

    [DllImport(Library, EntryPoint = "coc_fan_rule_decode_mode_bits", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int DecodeModeBitsNative(byte bits);

    [DllImport(Library, EntryPoint = "coc_fan_rule_mode_accepted", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int ModeAcceptedNative(int wanted, int live);

    [DllImport(Library, EntryPoint = "coc_fan_rule_mode_from_slot", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int ModeFromSlotNative(int value);

    [DllImport(Library, EntryPoint = "coc_fan_rule_mode_slot_value", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int ModeSlotValueNative(int fanMode);

    [DllImport(Library, EntryPoint = "coc_fan_rule_slot_index", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int SlotIndexNative(int powerMode);

    [DllImport(Library, EntryPoint = "coc_fan_rule_slot_mask", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int SlotMaskNative(int channelMask, int fanCount);

    [DllImport(Library, EntryPoint = "coc_fan_rule_percent_raw", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int PercentRawNative(int percent);

    [DllImport(Library, EntryPoint = "coc_fan_rule_duty_packet", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int DutyPacketNative(int slot, int percent, byte* output, int length);

    [DllImport(Library, EntryPoint = "coc_fan_rule_rpm_from_counter", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int RpmFromCounterNative(int counter);

    internal static bool IsModeAllowed(int powerMode, int fanMode) => ModeAllowedNative(powerMode, fanMode) != 0;

    internal static int DecodeModeBits(byte bits) => DecodeModeBitsNative(bits);

    internal static bool IsModeAccepted(int wanted, int live) => ModeAcceptedNative(wanted, live) != 0;

    internal static int ModeFromSlot(int value) => ModeFromSlotNative(value);

    internal static int ModeSlotValue(int fanMode) => ModeSlotValueNative(fanMode);

    internal static int SlotIndex(int powerMode) => SlotIndexNative(powerMode);

    internal static int SlotMask(int channelMask, int fanCount) => SlotMaskNative(channelMask, fanCount);

    internal static int PercentToRaw(int percent) => PercentRawNative(percent);

    internal static byte[] ManualDutyPacket(int slot, int percent)
    {
        var packet = new byte[256];
        unsafe
        {
            fixed (byte* ptr = packet)
            {
                if (DutyPacketNative(slot, percent, ptr, 7) != 0)
                    throw new InvalidOperationException("coc_native fan duty packet encoding failed.");
            }
        }
        return packet;
    }

    internal static int RpmFromCounter(int counter) => RpmFromCounterNative(counter);
}
