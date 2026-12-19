// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Thin PDH wrapper for wildcard multi-instance counters such as "GPU Engine" and
/// "GPU Adapter Memory". Replaces per-instance PerformanceCounter objects: one native query
/// covers all instances and stays fast after the first provider load.
/// </summary>
internal sealed class PdhCounterQuery : IDisposable
{
    private const uint PdhFmtDouble = 0x00008000;
    private const uint PdhMoreData = 0x800007D2;
    private const uint PdhCStatusValidData = 0;

    private readonly string _path;
    private readonly object _gate = new();
    private IntPtr _query;
    private IntPtr _counter;
    private bool _opened;
    private bool _primed;
    private bool _disposed;
    private DateTime _lastOpenFailureUtc = DateTime.MinValue;

    public PdhCounterQuery(string categoryName, string counterName)
    {
        _path = $@"\{categoryName}(*)\{counterName}";
    }

    /// <summary>Collects a new sample and visits every valid instance. Returns false on failure.</summary>
    public bool Read(Action<string, double> visitor)
    {
        lock (_gate)
        {
            if (_disposed || visitor is null) return false;
            try
            {
                if (!EnsureOpenLocked()) return false;
                if (!_primed)
                {
                    if (PdhCollectQueryData(_query) != 0) return false;
                    _primed = true;
                    // Rate counters need a second collection after a short interval.
                    Thread.Sleep(220);
                }
                if (PdhCollectQueryData(_query) != 0) return false;
                return EnumerateLocked(visitor);
            }
            catch { return false; }
        }
    }

    private bool EnsureOpenLocked()
    {
        if (_opened) return _query != IntPtr.Zero && _counter != IntPtr.Zero;
        if (DateTime.UtcNow - _lastOpenFailureUtc < TimeSpan.FromSeconds(30)) return false;
        if (PdhOpenQueryW(null, IntPtr.Zero, out var query) != 0 || query == IntPtr.Zero)
        {
            _lastOpenFailureUtc = DateTime.UtcNow;
            return false;
        }
        if (PdhAddEnglishCounterW(query, _path, IntPtr.Zero, out var counter) != 0 || counter == IntPtr.Zero)
        {
            PdhCloseQuery(query);
            _lastOpenFailureUtc = DateTime.UtcNow;
            return false;
        }
        _query = query;
        _counter = counter;
        _opened = true;
        return true;
    }

    private bool EnumerateLocked(Action<string, double> visitor)
    {
        uint size = 0;
        uint count = 0;
        uint status = PdhGetFormattedCounterArrayW(_counter, PdhFmtDouble, ref size, out count, IntPtr.Zero);
        if (status == 0 && size > 0)
        {
            // Some PDH builds return success with only a size; continue to the typed read.
        }
        else if (status != PdhMoreData || size == 0)
        {
            return status == 0;
        }
        if (size > 64u * 1024u * 1024u) return false;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            status = PdhGetFormattedCounterArrayW(_counter, PdhFmtDouble, ref size, out count, buffer);
            if (status != 0) return false;
            int itemSize = Marshal.SizeOf<PdhFmtItem>();
            if (itemSize <= 0 || (long)count * itemSize > size) return false;
            for (int i = 0; i < (int)count; i++)
            {
                var item = Marshal.PtrToStructure<PdhFmtItem>(buffer + i * itemSize);
                if (item.Name == IntPtr.Zero) continue;
                if (item.Value.CStatus != PdhCStatusValidData) continue;
                if (!double.IsFinite(item.Value.DoubleValue) || item.Value.DoubleValue < 0) continue;
                string name = Marshal.PtrToStringUni(item.Name) ?? string.Empty;
                if (name.Length == 0) continue;
                visitor(name, item.Value.DoubleValue);
            }
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_query != IntPtr.Zero)
            {
                try { PdhCloseQuery(_query); } catch { }
            }
            _query = IntPtr.Zero;
            _counter = IntPtr.Zero;
            _opened = false;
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

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize,
        out uint itemCount, IntPtr buffer);
}
