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
/// at startup, after reconnect and after resume. No PowerShell, WMI subscription or log writes.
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
            if (!ClevoHardware.DeviceExists(ClevoHardware.AcpiBridgeId) &&
                !ClevoHardware.DeviceExists(ClevoHardware.AcpiBridge1Id))
            {
                StatusText = "Clevo ACPI bridge not detected";
                return false;
            }
            // BIOS Fn events are only delivered after cmd 0x46 (value 0) enables them. This
            // is a harmless idempotent write on the Clevo bridge; reissued after resume and
            // after the direct ACPI listener reconnects because firmware forgets it on sleep.
            try { DchuProtocol.TryEnableKeyEvents(); } catch { }
            // OutLog is only the fallback when the direct ACPI event device is unavailable
            // (for example while CCDCHUService holds it exclusively), so do not block the
            // direct listener when the OutLog key is absent after removing Control Center.
            var cts = new CancellationTokenSource();
            _cts = cts;
            var thread = new Thread(() => Run(cts.Token)) { IsBackground = true, Name = "ClevoFnHotkeys" };
            _thread = thread;
            IsRunning = true;
            thread.Start();
            return true;
        }
    }

    /// <summary>Re-registers the ACPI event handle after sleep and re-enables BIOS Fn events.</summary>
    public void Restart()
    {
        Stop();
        Start();
    }

    public void Stop()
    {
        Thread? thread;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            if (!IsRunning && _thread is null && _cts is null) return;
            try { _cts?.Cancel(); } catch { }
            thread = _thread;
            cts = _cts;
            _thread = null;
            _cts = null;
            IsRunning = false;
        }
        bool joined = thread is null;
        if (thread is not null)
        {
            try { thread.Join(1500); joined = !thread.IsAlive; } catch { joined = false; }
        }
        // A timed-out worker may still poll its token; keep the CTS alive until it exits.
        if (joined) { try { cts?.Dispose(); } catch { } }
    }

    private void Run(CancellationToken token)
    {
        // Prefer the ACPI bridge event device directly: the OEM DCHUService only mirrors
        // notifications into OutLog while its own event worker is alive, which is not
        // guaranteed (it opens the device exclusively and never retries on failure).
        // When DCHUService is alive it holds the device exclusively, our open fails and
        // the OutLog observer below takes over as before.
        if (TryRunAcpiDevice(token)) return;
        if (token.IsCancellationRequested) return;
        RunOutLog(token);
    }

    private const string AcpiDevicePath = @"\\?\ACPI#CLV0001#1#{86994c74-ad43-4812-b7e7-0c420b5c5fd7}";
    private const uint IoctlAcpiBiosWaitEvent = 3286020;
    private const uint IoctlAcpiBiosGetNotifyValue = 3286024;
    private const uint WaitObject0 = 0;
    private const uint WaitTimeout = 0x102;

    private bool TryRunAcpiDevice(CancellationToken token)
    {
        IntPtr device = IntPtr.Zero;
        IntPtr waitHandle = IntPtr.Zero;
        bool opened = false;
        try
        {
            device = CreateFileW(AcpiDevicePath, FileAccess.ReadWrite, FileShare.None,
                IntPtr.Zero, FileMode.Open, FileOptions.None, IntPtr.Zero);
            if (device == IntPtr.Zero || device == new IntPtr(-1))
            {
                StatusText = "OutLog fallback";
                return false;
            }
            opened = true;
            waitHandle = CreateEvent(IntPtr.Zero, true, false, null);
            if (waitHandle == IntPtr.Zero) return false;

            // Same readiness flag the OEM DCHUService writes while its event worker is active.
            try { DchuProtocol.WriteAppByte(1, 12, 1); } catch { }
            // Also re-arm Fn event delivery when the listener reconnects after sleep/device loss.
            try { DchuProtocol.TryEnableKeyEvents(); } catch { }

            var wait = new AcpiHsaWaitEvent { HsaEvent = waitHandle };
            uint returned = 0;
            DeviceIoControlWait(device, IoctlAcpiBiosWaitEvent, ref wait,
                Marshal.SizeOf<AcpiHsaWaitEvent>(), IntPtr.Zero, 256, out returned, IntPtr.Zero);

            StatusText = "ACPI events";
            while (!token.IsCancellationRequested)
            {
                uint waitResult = WaitForSingleObject(waitHandle, 250);
                if (waitResult == WaitTimeout) continue;
                if (waitResult != WaitObject0) break;
                ResetEvent(waitHandle);
                long value = 0;
                uint bytes = 0;
                if (!DeviceIoControlRead(device, IoctlAcpiBiosGetNotifyValue, IntPtr.Zero, 0,
                        ref value, sizeof(long), out bytes, IntPtr.Zero))
                    continue;
                int raw = unchecked((int)value);
                Raise(raw & 0xFF, raw >> 8, raw);
            }
            return true;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Fn hotkeys: ACPI event listener failed", ex);
            return false;
        }
        finally
        {
            if (opened)
            {
                try { DchuProtocol.WriteAppByte(1, 12, 0); } catch { }
            }
            if (waitHandle != IntPtr.Zero) CloseHandle(waitHandle);
            if (opened) CloseHandle(device);
        }
    }

    private void RunOutLog(CancellationToken token)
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
        if (length > buffer.Length) length = buffer.Length;
        while (length - offset >= 56 && !token.IsCancellationRequested)
        {
            int recordLength = BitConverter.ToInt32(buffer, offset);
            if (recordLength < 64 || recordLength > length - offset) break;
            uint recordNumber = BitConverter.ToUInt32(buffer, offset + 8);
            if (recordNumber != cursor) { cursor = recordNumber; }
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
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        Stop();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AcpiHsaWaitEvent
    {
        public IntPtr HsaEvent;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern IntPtr CreateFileW(string lpFileName, FileAccess dwDesiredAccess, FileShare dwShareMode,
        IntPtr lpSecurityAttributes, FileMode dwCreationDisposition, FileOptions dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateEvent(IntPtr lpEventAttributes, bool bManualReset, bool bInitialState, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ResetEvent(IntPtr hEvent);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "DeviceIoControl")]
    private static extern bool DeviceIoControlWait(IntPtr hDevice, uint dwIoControlCode,
        ref AcpiHsaWaitEvent lpInBuffer, int nInBufferSize, IntPtr lpOutBuffer, int nOutBufferSize,
        out uint lpBytesReturned, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "DeviceIoControl")]
    private static extern bool DeviceIoControlRead(IntPtr hDevice, uint dwIoControlCode,
        IntPtr lpInBuffer, int nInBufferSize, ref long lpOutBuffer, int nOutBufferSize,
        out uint lpBytesReturned, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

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
