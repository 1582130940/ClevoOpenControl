// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Text;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// P/Invoke surface for the pure ACPI bridge identity and component-health rules in the Rust
/// core (native/crates/coc-core). Registry and device probing stay managed.
/// </summary>
internal static class HardwareRulesNative
{
    private const string Library = "coc_native";
    private const uint ExpectedAbiVersion = 18;

    [StructLayout(LayoutKind.Sequential)]
    internal struct EnvironmentResult
    {
        public int AcpiComplete;
        public int MissingMask;
        public int CurrentMask;
        public int PreviousMask;
        public int PreviouslyComplete;
        public int HadSnapshot;
        public int ModelChanged;
        public int BoardChanged;
    }

    static HardwareRulesNative()
    {
        uint version = AbiVersion();
        if (version != ExpectedAbiVersion)
            throw new InvalidOperationException($"coc_native ABI mismatch: expected {ExpectedAbiVersion}, got {version}.");
    }

    [DllImport(Library, EntryPoint = "coc_abi_version", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint AbiVersion();

    [DllImport(Library, EntryPoint = "coc_hw_core_id_index", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int CoreIdIndexNative(byte* text, int length);

    [DllImport(Library, EntryPoint = "coc_hw_core_mask_from_signature", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int CoreMaskFromSignatureNative(byte* text, int length);

    [DllImport(Library, EntryPoint = "coc_hw_build_core_signature", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int BuildCoreSignatureNative(int mask, byte* output, int capacity);

    [DllImport(Library, EntryPoint = "coc_hw_evaluate_environment", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int EvaluateEnvironmentNative(int currentMask, int previousMask, int hadPreviousModel,
        int hadPreviousBoard, int modelChanged, int boardChanged, out EnvironmentResult result);

    [DllImport(Library, EntryPoint = "coc_hw_missing_components", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int MissingComponentsNative(int acpiMissing, int acpiBad, int hasCcdchuService,
        int needsPawnIo, int hasPawnIo, int hasDchu);

    [DllImport(Library, EntryPoint = "coc_hw_decode_keyboard_settings", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int DecodeKeyboardSettingsNative(byte* packet, int length,
        out int fnLock, out int winLock, out int swapWinFn);

    [DllImport(Library, EntryPoint = "coc_hw_build_keyboard_request", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int BuildKeyboardRequestNative(int winLock, int swapWinFn, int fnLock,
        int live3, int live4, byte* target, int targetCapacity, byte* request, int requestCapacity);

    internal static int CoreIdIndex(string? id)
    {
        if (id is null) return -1;
        byte[] input = Encoding.UTF8.GetBytes(id);
        unsafe
        {
            fixed (byte* ptr = input)
                return CoreIdIndexNative(ptr, input.Length);
        }
    }

    internal static int CoreMaskFromSignature(string? signature)
    {
        if (string.IsNullOrEmpty(signature)) return 0;
        byte[] input = Encoding.UTF8.GetBytes(signature);
        unsafe
        {
            fixed (byte* ptr = input)
                return CoreMaskFromSignatureNative(ptr, input.Length);
        }
    }

    internal static string BuildCoreSignature(int mask)
    {
        byte[] output = new byte[64];
        int length;
        unsafe
        {
            fixed (byte* ptr = output)
                length = BuildCoreSignatureNative(mask, ptr, output.Length);
        }
        return length <= 0 ? string.Empty : Encoding.UTF8.GetString(output, 0, length);
    }

    internal static EnvironmentResult EvaluateEnvironment(int currentMask, int previousMask,
        bool hadPreviousModel, bool hadPreviousBoard, bool modelChanged, bool boardChanged)
    {
        EvaluateEnvironmentNative(currentMask, previousMask, hadPreviousModel ? 1 : 0,
            hadPreviousBoard ? 1 : 0, modelChanged ? 1 : 0, boardChanged ? 1 : 0, out var result);
        return result;
    }

    internal static int MissingComponents(bool acpiMissing, bool acpiBad, bool hasCcdchuService,
        bool needsPawnIo, bool hasPawnIo, bool hasDchu) =>
        MissingComponentsNative(acpiMissing ? 1 : 0, acpiBad ? 1 : 0, hasCcdchuService ? 1 : 0,
            needsPawnIo ? 1 : 0, hasPawnIo ? 1 : 0, hasDchu ? 1 : 0);

    internal static bool TryDecodeKeyboardSettings(byte[] packet, out bool fnLock, out bool winLock, out bool swapWinFn)
    {
        fnLock = winLock = swapWinFn = false;
        if (packet.Length == 0) return false;
        int ok, fn, win, swap;
        unsafe
        {
            fixed (byte* ptr = packet)
                ok = DecodeKeyboardSettingsNative(ptr, packet.Length, out fn, out win, out swap);
        }
        if (ok == 0) return false;
        fnLock = fn != 0;
        winLock = win != 0;
        swapWinFn = swap != 0;
        return true;
    }

    internal static bool BuildKeyboardRequest(bool winLock, bool swapWinFn, bool fnLock, byte live3, byte live4,
        out byte[] target, out byte[] request)
    {
        target = new byte[3];
        request = new byte[6];
        int ok;
        unsafe
        {
            fixed (byte* targetPtr = target)
            fixed (byte* requestPtr = request)
            {
                ok = BuildKeyboardRequestNative(winLock ? 1 : 0, swapWinFn ? 1 : 0, fnLock ? 1 : 0,
                    live3, live4, targetPtr, target.Length, requestPtr, request.Length);
            }
        }
        return ok != 0;
    }
}
