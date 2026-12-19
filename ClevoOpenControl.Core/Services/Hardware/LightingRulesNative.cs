// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// P/Invoke surface for the pure keyboard and light bar protocol rules in the Rust core
/// (native/crates/coc-core). HID/DCHU transport stays managed.
/// </summary>
internal static class LightingRulesNative
{
    private const string Library = "coc_native";
    private const uint ExpectedAbiVersion = 20;
    internal const int PerKeyMatrixSize = 384;
    internal const int MultiZonePayloadSize = 37;

    static LightingRulesNative()
    {
        uint version = AbiVersion();
        if (version != ExpectedAbiVersion)
            throw new InvalidOperationException($"coc_native ABI mismatch: expected {ExpectedAbiVersion}, got {version}.");
    }

    [DllImport(Library, EntryPoint = "coc_abi_version", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint AbiVersion();

    [DllImport(Library, EntryPoint = "coc_lighting_per_key_matrix_offset", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int PerKeyMatrixOffsetNative(int ledIndex);

    [DllImport(Library, EntryPoint = "coc_lighting_per_key_brightness_raw", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int PerKeyBrightnessRawNative(int brightness);

    [DllImport(Library, EntryPoint = "coc_lighting_per_key_matrix", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int PerKeyMatrixNative(int* colors, int count, byte* output, int length);

    [DllImport(Library, EntryPoint = "coc_lighting_legacy_effect_from_byte", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int LegacyEffectFromByteNative(byte value);

    [DllImport(Library, EntryPoint = "coc_lighting_legacy_effect_to_byte", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int LegacyEffectToByteNative(int effect);

    [DllImport(Library, EntryPoint = "coc_lighting_legacy_brightness", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int LegacyBrightnessNative(int brightness, int type38);

    [DllImport(Library, EntryPoint = "coc_lighting_legacy_effect_packet", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint LegacyEffectPacketNative(int effect, int speed);

    [DllImport(Library, EntryPoint = "coc_lighting_legacy_zone_packet", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint LegacyZonePacketNative(byte subCommand, int rgb, int fullBlueRange);

    [DllImport(Library, EntryPoint = "coc_lighting_multizone_effect", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int MultizoneEffectNative(int effect);

    [DllImport(Library, EntryPoint = "coc_lighting_multizone_payload", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int MultizonePayloadNative(int effect, int speed, int brightness, int enabled,
        int zoneCount, int* colors, byte* output, int length);

    [DllImport(Library, EntryPoint = "coc_lighting_lightbar_palette", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int LightBarPaletteNative(int rgb);

    [DllImport(Library, EntryPoint = "coc_lighting_lightbar_effect_mode", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int LightBarEffectModeNative(int effect);

    [DllImport(Library, EntryPoint = "coc_lighting_lightbar_valid", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int LightBarValidNative(byte* state, int length);

    [DllImport(Library, EntryPoint = "coc_lighting_decode_scan", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int DecodeScanNative(uint rawScan, uint vkCode, uint flags);

    [DllImport(Library, EntryPoint = "coc_lighting_map_scan", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int MapScanNative(int scan);

    [DllImport(Library, EntryPoint = "coc_lighting_lightbar_palette_rgb", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int LightBarPaletteRgbNative(int id);

    [DllImport(Library, EntryPoint = "coc_lighting_hsv_hue_color", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int HsvHueColorNative(double hue);

    [DllImport(Library, EntryPoint = "coc_lighting_lightbar_plan", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int LightBarPlanNative(int firmwareMode, int brightness, int speed, int colorId,
        byte* existing, int existingLength, out int outMode, out int outBrightness, out int outSpeed, out int outColor,
        byte* outState, int stateCapacity, byte* outCommands, int commandsCapacity);

    internal static int PerKeyMatrixOffset(int ledIndex) => PerKeyMatrixOffsetNative(ledIndex);

    internal static int PerKeyBrightnessRaw(int brightness) => PerKeyBrightnessRawNative(brightness);

    internal static byte[] BuildPerKeyMatrix(int[] colors)
    {
        var matrix = new byte[PerKeyMatrixSize];
        int count = Math.Min(colors.Length, 120);
        unsafe
        {
            fixed (int* colorPtr = colors)
            fixed (byte* outPtr = matrix)
            {
                if (PerKeyMatrixNative(colorPtr, count, outPtr, matrix.Length) != 0)
                    throw new InvalidOperationException("coc_native per-key matrix encoding failed.");
            }
        }
        return matrix;
    }

    internal static KeyboardEffect LegacyEffectFromByte(byte value) =>
        (KeyboardEffect)LegacyEffectFromByteNative(value);

    internal static byte LegacyEffectToByte(KeyboardEffect effect) =>
        (byte)LegacyEffectToByteNative((int)effect);

    internal static byte LegacyBrightnessLevel(int brightness, bool type38) =>
        (byte)LegacyBrightnessNative(brightness, type38 ? 1 : 0);

    internal static uint LegacyEffectPacket(KeyboardEffect effect, int speed) =>
        LegacyEffectPacketNative((int)effect, speed);

    internal static uint LegacyZonePacket(byte subCommand, int rgb, bool fullBlueRange) =>
        LegacyZonePacketNative(subCommand, rgb, fullBlueRange ? 1 : 0);

    internal static int MultizoneEffect(KeyboardEffect effect) => MultizoneEffectNative((int)effect);

    internal static bool TryBuildMultizonePayload(KeyboardEffect effect, int speed, int brightness,
        bool enabled, int zoneCount, int[] zoneColors, out byte[] payload)
    {
        payload = new byte[MultiZonePayloadSize];
        if (zoneColors.Length < 6) return false;
        unsafe
        {
            fixed (int* colorPtr = zoneColors)
            fixed (byte* outPtr = payload)
            {
                return MultizonePayloadNative((int)effect, speed, brightness, enabled ? 1 : 0,
                    zoneCount, colorPtr, outPtr, payload.Length) == 0;
            }
        }
    }

    internal static int LightBarPaletteId(int rgb) => LightBarPaletteNative(rgb);

    internal static int LightBarEffectMode(LightBarEffect effect) => LightBarEffectModeNative((int)effect);

    internal static bool LightBarStateValid(byte[] state)
    {
        if (state.Length < 19) return false;
        unsafe
        {
            fixed (byte* ptr = state)
                return LightBarValidNative(ptr, state.Length) != 0;
        }
    }

    internal static int DecodeKeyboardScan(uint rawScan, uint vkCode, uint flags) =>
        DecodeScanNative(rawScan, vkCode, flags);

    internal static int MapScanKey(int scan) => MapScanNative(scan);

    internal static int LightBarPaletteRgb(int id) => LightBarPaletteRgbNative(id);

    internal static int HsvHueColor(double hue) => HsvHueColorNative(hue);

    internal static unsafe LightBarPlanResult BuildLightBarPlan(int firmwareMode, int brightness, int speed,
        int colorId, byte[]? existing)
    {
        const int StateLength = 19;
        const int CommandsLength = 13;
        var state = new byte[StateLength];
        byte[] existingBytes = existing ?? [];
        byte* commands = stackalloc byte[CommandsLength];
        int outMode, outBrightness, outSpeed, outColor;
        int count;
        fixed (byte* statePtr = state)
        fixed (byte* existingPtr = existingBytes)
        {
            count = LightBarPlanNative(firmwareMode, brightness, speed, colorId,
                existingPtr, existingBytes.Length,
                out outMode, out outBrightness, out outSpeed, out outColor,
                statePtr, StateLength, commands, CommandsLength);
        }
        if (count < 0 || count > 4)
            throw new InvalidOperationException("coc_native light bar plan failed.");
        var parsed = new byte[count][];
        for (int i = 0; i < count; i++)
        {
            int offset = 1 + i * 3;
            int len = commands[offset];
            if (len > 2)
                throw new InvalidOperationException("coc_native light bar command invalid.");
            var packet = new byte[len];
            for (int j = 0; j < len; j++) packet[j] = commands[offset + 1 + j];
            parsed[i] = packet;
        }
        return new LightBarPlanResult
        {
            FirmwareMode = outMode,
            Brightness = outBrightness,
            Speed = outSpeed,
            ColorId = outColor,
            State = state,
            Commands = parsed,
        };
    }
}

internal sealed class LightBarPlanResult
{
    public int FirmwareMode { get; init; }
    public int Brightness { get; init; }
    public int Speed { get; init; }
    public int ColorId { get; init; }
    public byte[] State { get; init; } = [];
    public byte[][] Commands { get; init; } = [];
}
