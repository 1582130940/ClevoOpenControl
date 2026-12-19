// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Text;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// P/Invoke surface for the pure GPU adapter name rules in the Rust core
/// (native/crates/coc-core). Device enumeration and telemetry stay managed.
/// </summary>
internal static class GpuRulesNative
{
    private const string Library = "coc_native";
    private const uint ExpectedAbiVersion = 21;
    private const int StackBufferLimit = 1024;

    private enum Rule
    {
        Virtual,
        Nvidia,
        Amd,
        Intel,
        Discrete,
    }

    static GpuRulesNative()
    {
        uint version = AbiVersion();
        if (version != ExpectedAbiVersion)
            throw new InvalidOperationException($"coc_native ABI mismatch: expected {ExpectedAbiVersion}, got {version}.");
    }

    [DllImport(Library, EntryPoint = "coc_abi_version", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint AbiVersion();

    [DllImport(Library, EntryPoint = "coc_gpu_is_virtual_name", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int IsVirtualNameNative(byte* text, int length);

    [DllImport(Library, EntryPoint = "coc_gpu_normalize_name", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int NormalizeNameNative(byte* text, int length, byte* output, int capacity);

    [DllImport(Library, EntryPoint = "coc_gpu_names_match", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int NamesMatchNative(byte* a, int aLength, byte* b, int bLength);

    [DllImport(Library, EntryPoint = "coc_gpu_is_nvidia_name", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int IsNvidiaNameNative(byte* text, int length);

    [DllImport(Library, EntryPoint = "coc_gpu_is_amd_name", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int IsAmdNameNative(byte* text, int length);

    [DllImport(Library, EntryPoint = "coc_gpu_is_intel_name", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int IsIntelNameNative(byte* text, int length);

    [DllImport(Library, EntryPoint = "coc_gpu_is_discrete_name", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int IsDiscreteNameNative(byte* text, int length);

    [DllImport(Library, EntryPoint = "coc_gpu_parse_pid", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int ParsePidNative(byte* text, int length);

    [DllImport(Library, EntryPoint = "coc_gpu_clamp_percent", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern double ClampPercentNative(double value);

    [DllImport(Library, EntryPoint = "coc_gpu_luid_token", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int LuidTokenNative(ulong luid, byte* output, int capacity);

    [DllImport(Library, EntryPoint = "coc_gpu_matches_luid", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int MatchesLuidNative(ulong luid, uint lowPart, int highPart);

    [DllImport(Library, EntryPoint = "coc_gpu_matches_perf_instance", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern unsafe int MatchesPerfInstanceNative(int hasLuid, ulong luid, int hasPhys, uint phys,
        byte* text, int length);

    private static unsafe bool Evaluate(string? name, Rule rule)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        int maxBytes = Encoding.UTF8.GetMaxByteCount(name.Length);
        if (maxBytes <= StackBufferLimit)
        {
            byte* buffer = stackalloc byte[maxBytes];
            int length = Encoding.UTF8.GetBytes(name, new Span<byte>(buffer, maxBytes));
            return rule switch
            {
                Rule.Virtual => IsVirtualNameNative(buffer, length) != 0,
                Rule.Nvidia => IsNvidiaNameNative(buffer, length) != 0,
                Rule.Amd => IsAmdNameNative(buffer, length) != 0,
                Rule.Intel => IsIntelNameNative(buffer, length) != 0,
                _ => IsDiscreteNameNative(buffer, length) != 0,
            };
        }
        byte[] bytes = Encoding.UTF8.GetBytes(name);
        fixed (byte* ptr = bytes)
        {
            return rule switch
            {
                Rule.Virtual => IsVirtualNameNative(ptr, bytes.Length) != 0,
                Rule.Nvidia => IsNvidiaNameNative(ptr, bytes.Length) != 0,
                Rule.Amd => IsAmdNameNative(ptr, bytes.Length) != 0,
                Rule.Intel => IsIntelNameNative(ptr, bytes.Length) != 0,
                _ => IsDiscreteNameNative(ptr, bytes.Length) != 0,
            };
        }
    }

    internal static bool IsVirtualGpuName(string? name) => Evaluate(name, Rule.Virtual);

    internal static bool IsNvidiaGpuName(string? name) => Evaluate(name, Rule.Nvidia);

    internal static bool IsAmdGpuName(string? name) => Evaluate(name, Rule.Amd);

    internal static bool IsIntelGpuName(string? name) => Evaluate(name, Rule.Intel);

    internal static bool IsDiscreteGpuName(string? name) => Evaluate(name, Rule.Discrete);

    internal static unsafe string NormalizeGpuName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        int maxBytes = Encoding.UTF8.GetMaxByteCount(name.Length);
        if (maxBytes <= StackBufferLimit)
        {
            byte* input = stackalloc byte[maxBytes];
            int inputLength = Encoding.UTF8.GetBytes(name, new Span<byte>(input, maxBytes));
            byte* output = stackalloc byte[maxBytes];
            int outputLength = NormalizeNameNative(input, inputLength, output, maxBytes);
            return outputLength <= 0
                ? string.Empty
                : Encoding.UTF8.GetString(new ReadOnlySpan<byte>(output, outputLength));
        }
        byte[] inputBytes = Encoding.UTF8.GetBytes(name);
        byte[] outputBytes = new byte[inputBytes.Length];
        int written;
        fixed (byte* inputPtr = inputBytes)
        fixed (byte* outputPtr = outputBytes)
            written = NormalizeNameNative(inputPtr, inputBytes.Length, outputPtr, outputBytes.Length);
        return written <= 0 ? string.Empty : Encoding.UTF8.GetString(outputBytes, 0, written);
    }

    internal static unsafe bool GpuNamesMatch(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        int maxA = Encoding.UTF8.GetMaxByteCount(a.Length);
        int maxB = Encoding.UTF8.GetMaxByteCount(b.Length);
        if (maxA <= StackBufferLimit && maxB <= StackBufferLimit)
        {
            byte* bufA = stackalloc byte[maxA];
            byte* bufB = stackalloc byte[maxB];
            int lenA = Encoding.UTF8.GetBytes(a, new Span<byte>(bufA, maxA));
            int lenB = Encoding.UTF8.GetBytes(b, new Span<byte>(bufB, maxB));
            return NamesMatchNative(bufA, lenA, bufB, lenB) != 0;
        }
        byte[] bytesA = Encoding.UTF8.GetBytes(a);
        byte[] bytesB = Encoding.UTF8.GetBytes(b);
        fixed (byte* ptrA = bytesA)
        fixed (byte* ptrB = bytesB)
            return NamesMatchNative(ptrA, bytesA.Length, ptrB, bytesB.Length) != 0;
    }

    internal static unsafe int ParsePerfCounterPid(string? instance)
    {
        if (string.IsNullOrEmpty(instance)) return 0;
        int maxBytes = Encoding.UTF8.GetMaxByteCount(instance.Length);
        if (maxBytes <= StackBufferLimit)
        {
            byte* buffer = stackalloc byte[maxBytes];
            int length = Encoding.UTF8.GetBytes(instance, new Span<byte>(buffer, maxBytes));
            return ParsePidNative(buffer, length);
        }
        byte[] bytes = Encoding.UTF8.GetBytes(instance);
        fixed (byte* ptr = bytes)
            return ParsePidNative(ptr, bytes.Length);
    }

    internal static double ClampPercent(double value) => ClampPercentNative(value);

    internal static unsafe string? LuidToken(ulong? luid)
    {
        if (luid is not { } value) return null;
        byte* buffer = stackalloc byte[32];
        int length = LuidTokenNative(value, buffer, 32);
        return length < 0 ? null : Encoding.UTF8.GetString(new ReadOnlySpan<byte>(buffer, length));
    }

    internal static bool MatchesLuid(ulong? luid, uint lowPart, int highPart) =>
        luid is { } value && MatchesLuidNative(value, lowPart, highPart) != 0;

    internal static unsafe bool MatchesPerfCounterInstance(ulong? luid, uint? physAddr, string? instance)
    {
        if (string.IsNullOrEmpty(instance)) return false;
        int hasLuid = luid.HasValue ? 1 : 0;
        ulong luidValue = luid ?? 0;
        int hasPhys = physAddr.HasValue ? 1 : 0;
        uint physValue = physAddr ?? 0;
        int maxBytes = Encoding.UTF8.GetMaxByteCount(instance.Length);
        if (maxBytes <= StackBufferLimit)
        {
            byte* buffer = stackalloc byte[maxBytes];
            int length = Encoding.UTF8.GetBytes(instance, new Span<byte>(buffer, maxBytes));
            return MatchesPerfInstanceNative(hasLuid, luidValue, hasPhys, physValue, buffer, length) != 0;
        }
        byte[] bytes = Encoding.UTF8.GetBytes(instance);
        fixed (byte* ptr = bytes)
            return MatchesPerfInstanceNative(hasLuid, luidValue, hasPhys, physValue, ptr, bytes.Length) != 0;
    }
}
