// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using ClevoOpenControl.Services.Hardware;
using Microsoft.Win32;

namespace ClevoOpenControl.Services;

public sealed class FnHotkeyEventArgs : EventArgs
{
    public int Code { get; init; }
    public int Data { get; init; }
    public int Raw { get; init; }
}

/// <summary>
/// Native observer for Clevo Fn hotkey events. It opens the ACPI\CLV0001 event device directly
/// and falls back to the classic Windows "OutLog" event log written by PowerBIOSServer_Out.
/// The OutLog record is one string "Arg001^&lt;i32&gt;"; the low byte is the event code and the
/// upper bits are data (arithmetic shift). BIOS event delivery is enabled through DCHU 0x46
/// at startup, after reconnect, after resume and every 60 s while the ACPI listener stays
/// attached (other EC commands can clear it). No PowerShell, WMI subscription or log writes.
/// </summary>
public sealed partial class FnHotkeyService : AutoListener<FnHotkeyEventArgs>
{
    private const string LogName = "OutLog";
    private const string SourceName = "PowerBIOSServer_Out";
    private const uint EventLogSeekRead = 0x0002;
    private const uint EventLogForwardsRead = 0x0004;

    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Thread? _thread;
    private bool _disposed;

    public FnHotkeyService(Func<bool>? canStart = null) : base(canStart) { }

    public event EventHandler<FnHotkeyEventArgs>? HotkeyReceived
    {
        add => AddSubscriber(value);
        remove => RemoveSubscriber(value);
    }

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

    private bool StartThread()
    {
        lock (_gate)
        {
            if (_disposed || AppEnvironment.IsSafeMode) return false;
            if (_thread is not null) return !_cts!.IsCancellationRequested;
            var cts = _cts = new CancellationTokenSource();
            _thread = new Thread(() => Run(cts)) { IsBackground = true, Name = "ClevoFnHotkeys" };
            _thread.Start();
            return true;
        }
    }

    private void StopThread()
    {
        Thread? thread;
        lock (_gate)
        {
            _cts?.Cancel();
            thread = _thread;
        }
        if (thread != Thread.CurrentThread) thread?.Join(1500);
    }

    private bool _coreMode;

    protected override bool StartCore()
    {
        // When the core service is hosting the listener, subscribe to its event stream
        // instead of opening ACPI/event-log handles in the UI process.
        if (CoreServiceClient.IsActive)
        {
            _coreMode = true;
            CoreServiceClient.FnHotkeyReceived -= OnCoreHotkey;
            CoreServiceClient.FnHotkeyReceived += OnCoreHotkey;
            if (CoreServiceClient.StartHotkeySubscription())
            {
                // The core listener persists across client attach/detach and restarts itself on
                // resume; restarting it here would drop events while the other process still runs.
                IsRunning = true;
                StatusText = "Core service";
                if (CoreServiceClient.TryGetHotkeyStatus(out bool running, out string status))
                {
                    IsRunning = running;
                    if (!string.IsNullOrWhiteSpace(status)) StatusText = status;
                }
                return true;
            }
            CoreServiceClient.FnHotkeyReceived -= OnCoreHotkey;
            _coreMode = false;
            if (!CoreServiceClient.EverActive) return false;
        }
        if (CoreServiceClient.EverActive)
        {
            // Keep the listener armed across a transient core-service disconnect so the
            // watchdog automatically sends hotkeys.start and opens the event stream on reconnect.
            _coreMode = true;
            CoreServiceClient.FnHotkeyReceived -= OnCoreHotkey;
            CoreServiceClient.FnHotkeyReceived += OnCoreHotkey;
            CoreServiceClient.RememberHotkeySubscription();
            IsRunning = false;
            StatusText = "Core service reconnecting";
            return true;
        }
        _coreMode = false;
        try { return StartThread(); }
        catch (Exception ex)
        {
            AppEnvironment.Log("Fn hotkey listener start failed", ex);
            return false;
        }
    }

    protected override void StopCore()
    {
        if (_coreMode)
        {
            CoreServiceClient.FnHotkeyReceived -= OnCoreHotkey;
            CoreServiceClient.StopHotkeySubscription();
            _coreMode = false;
            IsRunning = false;
            StatusText = string.Empty;
            return;
        }
        StopThread();
    }

    private void OnCoreHotkey(object? sender, FnHotkeyEventArgs e) => Raise(e.Code, e.Data, e.Raw);

    protected override void DisposeCore() => _disposed = true;

    private void Run(CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            using var connection = new FnHotkeyConnection(DchuProtocol.TryEnableKeyEvents,
                value => DchuProtocol.WriteAppByte(1, 12, value));
            int failures = 0;
            long retry = 0;
            long reenableAt = 0;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (connection.Source?.IsDirect != true && Environment.TickCount64 >= retry)
                    {
                        foreach (string path in InterfacePaths())
                            if (connection.TryAttach(new AcpiSource(path), token)) break;
                        retry = Environment.TickCount64 + FnHotkeyConnection.BackoffMs(failures++);
                    }
                    if (connection.Source is null && IsLogAvailable())
                        connection.TryAttach(new LogSource(), token);
                    var source = connection.Source;
                    IsRunning = source is not null;
                    StatusText = source?.StatusText ?? "Fn events unavailable";
                    if (connection.EnableFailed) StatusText += " (BIOS enable failed)";
                    if (source is null)
                    {
                        reenableAt = 0;
                        token.WaitHandle.WaitOne(FnHotkeyConnection.BackoffMs(failures));
                        continue;
                    }
                    if (source.IsDirect)
                    {
                        long now = Environment.TickCount64;
                        if (reenableAt == 0) reenableAt = now + FnHotkeyConnection.ReenableIntervalMs;
                        else if (now >= reenableAt)
                        {
                            connection.Reenable();
                            reenableAt = now + FnHotkeyConnection.ReenableIntervalMs;
                        }
                    }
                    else reenableAt = 0;
                    int timeout = source.IsDirect ? 30000 : (int)Math.Clamp(retry - Environment.TickCount64, 1, 2000);
                    if (source.Pump(token, timeout, raw =>
                    {
                        if (!token.IsCancellationRequested) Raise(raw & 0xFF, raw >> 8, raw);
                    }))
                    {
                        if (source.IsDirect) failures = 0;
                        continue;
                    }
                    connection.Disconnect(bridgeLost: source.IsDirect && !InterfacePaths().Any());
                }
                catch (Exception ex)
                {
                    AppEnvironment.Log("Fn event subscription failed", ex);
                    connection.Disconnect();
                }
                IsRunning = false;
                StatusText = "Fn events reconnecting";
                token.WaitHandle.WaitOne(250);
            }
        }
        catch (Exception ex) { AppEnvironment.Log("Fn listener stopped", ex); }
        finally
        {
            lock (_gate)
            {
                IsRunning = false;
                _thread = null;
                _cts = null;
                cts.Dispose();
            }
        }
    }

    private sealed class LogSource : IFnHotkeySource
    {
        private readonly AutoResetEvent _changed = new(false);
        private IntPtr _handle;
        private uint _cursor;
        private byte[] _buffer = new byte[65536];
        private bool _notify;
        public bool IsDirect => false;
        public string StatusText => "OutLog fallback";

        public bool Register()
        {
            _handle = OpenEventLogW(null, LogName);
            if (_handle == IntPtr.Zero) return false;
            _notify = NotifyChangeEventLog(_handle, _changed.SafeWaitHandle);
            return TryExtent(_handle, out _, out _cursor);
        }

        public bool Pump(CancellationToken token, int timeout, Action<int> receive)
        {
            if (WaitHandle.WaitAny([token.WaitHandle, _changed], _notify ? timeout : Math.Min(timeout, 500)) == 0) return true;
            if (!TryExtent(_handle, out uint oldest, out uint end)) return false;
            if (_cursor < oldest || _cursor > end) _cursor = end;
            while (_cursor < end && !token.IsCancellationRequested)
            {
                if (!ReadEventLogW(_handle, EventLogSeekRead | EventLogForwardsRead, _cursor, _buffer,
                    (uint)_buffer.Length, out uint read, out uint needed))
                {
                    if (Marshal.GetLastWin32Error() != 122 || needed <= _buffer.Length || needed > 1048576) return false;
                    _buffer = new byte[needed];
                    continue;
                }
                uint before = _cursor;
                ParseRecords(_buffer, read, token, ref _cursor, receive);
                if (_cursor <= before) return false;
            }
            return true;
        }

        public void Dispose()
        {
            if (_handle != IntPtr.Zero) CloseEventLog(_handle);
            _changed.Dispose();
        }
    }

    internal static void ParseRecords(byte[] buffer, uint bytesRead, CancellationToken token, ref uint cursor, Action<int> receive)
    {
        int offset = 0;
        int length = (int)bytesRead;
        if (length > buffer.Length) length = buffer.Length;
        while (length - offset >= 56 && !token.IsCancellationRequested)
        {
            int recordLength = BitConverter.ToInt32(buffer, offset);
            if (recordLength < 64 || recordLength > length - offset) break;
            uint recordNumber = BitConverter.ToUInt32(buffer, offset + 8);
            if (recordNumber < cursor) break;
            cursor = recordNumber;
            int numStrings = BitConverter.ToUInt16(buffer, offset + 26);
            int stringOffset = BitConverter.ToInt32(buffer, offset + 36);
            if (stringOffset > 56 && stringOffset < recordLength)
            {
                if (TryReadWide(buffer, offset + 56, offset + recordLength, out var source) && source == SourceName &&
                    numStrings == 1)
                {
                    if (TryReadWide(buffer, offset + stringOffset, offset + recordLength, out var value) &&
                        value.StartsWith("Arg001^", StringComparison.Ordinal) &&
                        int.TryParse(value.AsSpan(7), out int raw) &&
                        raw.ToString() == value[7..])
                    {
                        cursor++;
                        receive(raw);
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
        try { RaiseEvent(args); }
        catch (Exception ex) { AppEnvironment.Log($"Fn hotkey handler failed (code {code})", ex); }
    }

    private static bool TryReadWide(byte[] buffer, int start, int end, out string value)
    {
        value = string.Empty;
        if (start < 0 || start >= end) return false;
        int pos = start;
        while (pos + 1 < end)
        {
            if (buffer[pos] == 0 && buffer[pos + 1] == 0)
            {
                value = Encoding.Unicode.GetString(buffer, start, pos - start);
                return true;
            }
            pos += 2;
            if (pos - start > 8192) return false;
        }
        return false;
    }

    private static bool TryExtent(IntPtr handle, out uint oldest, out uint end)
    {
        oldest = 0;
        end = 0;
        if (!GetNumberOfEventLogRecords(handle, out uint count)) return false;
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

    // Dispose is inherited from AutoListener; the base stops the backend before DisposeCore runs.

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool NotifyChangeEventLog(IntPtr log, Microsoft.Win32.SafeHandles.SafeWaitHandle changed);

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
