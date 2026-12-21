// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers;
using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>One wildcard PDH query for all instances of a counter.</summary>
internal sealed class PdhCounterQuery : IDisposable
{
    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhFmtNoCap100 = 0x00008000;
    internal const uint Format = PdhFmtDouble | PdhFmtNoCap100;
    private const uint PdhMoreData = 0x800007D2;
    private const uint PdhCStatusValidData = 0;
    private const uint PdhCStatusNewData = 1;
    private const uint MaxBufferSize = 64 * 1024 * 1024;
    private readonly string _path;
    private readonly bool _requiresBaseline;
    private readonly object _gate = new();
    private IntPtr _query;
    private IntPtr _counter;
    private long _retryAtMs;
    private long? _collectedAtMs;
    private bool _disposed;

    public PdhCounterQuery(string categoryName, string counterName)
    {
        _path = $@"\{categoryName}(*)\{counterName}";
        // These gauges are usable immediately. Rate counters need two collections.
        _requiresBaseline = (categoryName, counterName) is not
            (("Processor Information", "Processor Frequency") or ("GPU Adapter Memory", "Dedicated Usage"));
    }

    internal const int MinimumIntervalMs = 220;
    internal enum CollectionStep { Skip, Prime, Format }

    internal static bool IsValidValue(uint status, double value) =>
        (status is PdhCStatusValidData or PdhCStatusNewData) && double.IsFinite(value) && value >= 0;

    internal CollectionStep NextStep(long? previousMs, long nowMs)
    {
        if (!_requiresBaseline) return CollectionStep.Format;
        if (!previousMs.HasValue || nowMs - previousMs.Value > 30_000) return CollectionStep.Prime;
        return nowMs - previousMs.Value < MinimumIntervalMs ? CollectionStep.Skip : CollectionStep.Format;
    }

    /// <summary>Returns false during warm-up or when no valid sample is available. Never waits for a second tick.</summary>
    public bool Read(Action<string, double> visitor) => Read(visitor, out _);

    internal bool Read(Action<string, double> visitor, out bool warmingUp)
    {
        warmingUp = false;
        lock (_gate)
        {
            if (_disposed || AppEnvironment.IsSafeMode || visitor is null || Environment.TickCount64 < _retryAtMs)
                return false;
            try
            {
                if (_query == IntPtr.Zero && !OpenLocked()) return FailLocked(30_000);
                var step = NextStep(_collectedAtMs, Environment.TickCount64);
                // A too-early caller must not move the baseline or delay another consumer's retry.
                if (step != CollectionStep.Skip)
                {
                    if (PdhCollectQueryData(_query) != 0) return FailLocked(5_000);
                    _collectedAtMs = Environment.TickCount64;
                }
                warmingUp = step != CollectionStep.Format;
                return !warmingUp && EnumerateLocked(visitor);
            }
            catch { return FailLocked(5_000); }
        }
    }

    private bool OpenLocked()
    {
        if (PdhOpenQueryW(null, IntPtr.Zero, out var query) != 0 || query == IntPtr.Zero) return false;
        _query = query;
        return PdhAddEnglishCounterW(query, _path, IntPtr.Zero, out _counter) == 0 && _counter != IntPtr.Zero;
    }

    private bool FailLocked(int delayMs)
    {
        CloseLocked();
        _retryAtMs = Environment.TickCount64 + delayMs;
        return false;
    }

    private unsafe bool EnumerateLocked(Action<string, double> visitor)
    {
        // Instances can appear between the size probe and the read. Retry once with a fresh size.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            uint size = 0;
            uint status = PdhGetFormattedCounterArrayW(_counter, Format, ref size, out _, IntPtr.Zero);
            if (status is not (0 or PdhMoreData) || size is 0 or > MaxBufferSize) return false;
            var storage = ArrayPool<byte>.Shared.Rent((int)size);
            try
            {
                fixed (byte* buffer = storage)
                {
                    uint capacity = size;
                    status = PdhGetFormattedCounterArrayW(_counter, Format, ref size, out uint count, (IntPtr)buffer);
                    if (status == PdhMoreData) continue;
                    if (status != 0 || size > capacity || (long)count * sizeof(PdhFmtItem) > size) return false;
                    var bytes = storage.AsSpan(0, (int)size);
                    int itemsSize = (int)count * sizeof(PdhFmtItem);
                    bool any = false;
                    foreach (var item in MemoryMarshal.Cast<byte, PdhFmtItem>(bytes[..itemsSize]))
                    {
                        if (!IsValidValue(item.Value.CStatus, item.Value.DoubleValue)) continue;
                        // PDH places the UTF-16 instance strings after the item table in this buffer.
                        long offset = item.Name.ToInt64() - ((IntPtr)buffer).ToInt64();
                        if (offset < itemsSize || offset >= bytes.Length || (offset & 1) != 0) continue;
                        var text = MemoryMarshal.Cast<byte, char>(bytes[(int)offset..]);
                        int length = text.IndexOf('\0');
                        if (length <= 0) continue;
                        visitor(new string(text[..length]), item.Value.DoubleValue);
                        any = true;
                    }
                    return any;
                }
            }
            finally { ArrayPool<byte>.Shared.Return(storage); }
        }
        return false;
    }

    private void CloseLocked()
    {
        if (_query != IntPtr.Zero)
        {
            try { PdhCloseQuery(_query); } catch { }
        }
        _query = _counter = IntPtr.Zero;
        _collectedAtMs = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            CloseLocked();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValue
    {
        public uint CStatus;
        public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtItem
    {
        public IntPtr Name;
        public PdhFmtCounterValue Value;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize,
        out uint itemCount, IntPtr buffer);
}
