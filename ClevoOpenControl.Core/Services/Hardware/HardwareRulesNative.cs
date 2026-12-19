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
    private const uint ExpectedAbiVersion = 13;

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
}
