// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace ClevoOpenControl.Services;

public sealed class FnHotkeyEventArgs : EventArgs
{
    public int Code { get; init; }
    public int Data { get; init; }
    public int Raw { get; init; }
}

/// <summary>
/// Native read-only observer for Clevo Fn hotkey events written to the classic Windows "OutLog"
/// event log by the PowerBIOSServer_Out source. Each event inserts one string "Arg001^&lt;i32&gt;";
/// the low byte is the event code and the upper bits are data (arithmetic shift).
/// No PowerShell, WMI event subscription, or log writes are used.
/// </summary>
public sealed class FnHotkeyService : IDisposable
{
    private const string LogName = "OutLog";
    private const string SourceName = "PowerBIOSServer_Out";
    private const uint EventLogSeekRead = 0x0002;
    private const uint EventLogForwardsRead = 0x0004;

    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Thread? _thread;
    private bool _disposed;
    private DateTime _lastModeCycle = DateTime.MinValue;

    public event EventHandler<FnHotkeyEventArgs>? HotkeyReceived;
    public bool IsRunning { get; private set; }
    public string StatusText { get; private set; } = string.Empty;

    public static bool IsLogAvailable()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\EventLog\OutLog");
            return key is not null;
        }
        catch { return false; }
    }

    public bool Start()
    {
        lock (_gate)
        {
            if (_disposed || IsRunning) return IsRunning;
            if (AppEnvironment.IsSafeMode) { StatusText = "Safe mode"; return false; }
            if (!IsLogAvailable()) { StatusText = "OutLog not available"; return false; }
            var cts = new CancellationTokenSource();
            _cts = cts;
            var thread = new Thread(() => Run(cts.Token)) { IsBackground = true, Name = "ClevoFnHotkeys" };
            _thread = thread;
            IsRunning = true;
            thread.Start();
            return true;
        }
    }

    public void Stop()
    {
        Thread? thread;
        lock (_gate)
        {
            if (!IsRunning) return;
            try { _cts?.Cancel(); } catch { }
            thread = _thread;
            _thread = null;
            _cts = null;
            IsRunning = false;
        }
        try { if (thread is not null && thread.IsAlive) thread.Join(1500); } catch { }
    }

    private void Run(CancellationToken token)
    {
        IntPtr handle = IntPtr.Zero;
        try
        {
            handle = OpenEventLogW(null, LogName);
            if (handle == IntPtr.Zero)
            {
                StatusText = "OutLog open failed";
                AppEnvironment.Log("Fn hotkeys: OpenEventLog(OutLog) failed: " + Marshal.GetLastWin32Error());
                return;
            }
            uint cursor = 0;
            bool initialized = false;
            var buffer = new byte[65536];
            while (!token.IsCancellationRequested)
            {
                if (!TryExtent(handle, out var oldest, out var end))
                {
                    Thread.Sleep(500);
                    continue;
                }
                if (!initialized)
                {
                    cursor = end; // start at the current end: never replay pre-subscription records
                    initialized = true;
                }
                else if (cursor < oldest || cursor > end)
                {
                    // Log was cleared or wrapped; reset to current end without replaying.
                    cursor = end;
                }
                if (cursor < end)
                {
                    uint read = 0;
                    if (ReadEventLogW(handle, EventLogSeekRead | EventLogForwardsRead, cursor, buffer, (uint)buffer.Length, out read, out var needed))
                    {
                        ParseRecords(buffer, read, token, ref cursor);
                    }
                    else
                    {
                        int err = Marshal.GetLastWin32Error();
                        if (err == 38) // ERROR_HANDLE_EOF
                        {
                            cursor = end;
                        }
                        else if (err == 122 && needed > buffer.Length && needed <= 1024 * 1024)
                        {
                            buffer = new byte[needed];
                        }
                        else
                        {
                            AppEnvironment.Log($"Fn hotkeys: ReadEventLog failed ({err})");
                            initialized = false;
                            Thread.Sleep(500);
                        }
                    }
                }
                else
                {
                    Thread.Sleep(80);
                }
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Fn hotkeys: worker stopped", ex);
        }
        finally
        {
            if (handle != IntPtr.Zero) CloseEventLog(handle);
            IsRunning = false;
        }
    }

    private void ParseRecords(byte[] buffer, uint bytesRead, CancellationToken token, ref uint cursor)
    {
        int offset = 0;
        int length = (int)bytesRead;
        while (offset + 56 <= length && !token.IsCancellationRequested)
        {
            int recordLength = BitConverter.ToInt32(buffer, offset);
            if (recordLength < 64 || offset + recordLength > length) break;
            uint recordNumber = BitConverter.ToUInt32(buffer, offset + 8);
            if (recordNumber != cursor) { cursor = recordNumber; }
            int numStrings = BitConverter.ToUInt16(buffer, offset + 26);
            int stringOffset = BitConverter.ToInt32(buffer, offset + 36);
            if (stringOffset > 56 && offset + stringOffset < length)
            {
                if (TryReadWide(buffer, offset + 56, offset + recordLength, out var source) && source == SourceName &&
                    numStrings == 1)
                {
                    if (TryReadWide(buffer, offset + stringOffset, offset + recordLength, out var value) &&
                        value.StartsWith("Arg001^", StringComparison.Ordinal) &&
                        int.TryParse(value.AsSpan(7), out int raw) &&
                        raw.ToString() == value[7..])
                    {
                        int code = raw & 0xFF;
                        int data = raw >> 8;
                        cursor++;
                        Raise(code, data, raw);
                        offset += recordLength;
                        continue;
                    }
                }
            }
            cursor++;
            offset += recordLength;
        }
    }

    private void Raise(int code, int data, int raw)
    {
        var args = new FnHotkeyEventArgs { Code = code, Data = data, Raw = raw };
        try { HotkeyReceived?.Invoke(this, args); }
        catch (Exception ex) { AppEnvironment.Log($"Fn hotkey handler failed (code {code})", ex); }
    }

    private static bool TryReadWide(byte[] buffer, int start, int end, out string value)
    {
        value = string.Empty;
        if (start < 0 || start >= end) return false;
        int pos = start;
        while (pos + 1 < end)
        {
            char c = (char)(buffer[pos] | (buffer[pos + 1] << 8));
            pos += 2;
            if (c == '\0') { return true; }
            value += c;
            if (value.Length > 4096) return false;
        }
        return false;
    }

    private static bool TryExtent(IntPtr handle, out uint oldest, out uint end)
    {
        oldest = 0;
        end = 0;
        if (!GetNumberOfEventLogRecords(handle, out uint count))
        {
            count = 0;
        }
        if (count == 0)
        {
            if (!GetOldestEventLogRecord(handle, out oldest)) oldest = 1;
            end = oldest;
            return true;
        }
        if (!GetOldestEventLogRecord(handle, out oldest)) return false;
        end = oldest + count;
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenEventLogW(string? lpUNCServerName, string lpSourceName);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseEventLog(IntPtr hEventLog);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetNumberOfEventLogRecords(IntPtr hEventLog, out uint numberOfRecords);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetOldestEventLogRecord(IntPtr hEventLog, out uint oldestRecord);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ReadEventLogW(IntPtr hEventLog, uint dwReadFlags, uint dwRecordOffset,
        [Out] byte[] lpBuffer, uint nNumberOfBytesToRead, out uint pnBytesRead, out uint pnMinNumberOfBytesNeeded);
}
