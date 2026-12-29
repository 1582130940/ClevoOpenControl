// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ClevoOpenControl.Services;

public sealed partial class FnHotkeyService
{
    private const uint RegisterEvent = 0x322404;
    private const uint ReadEvent = 0x322408;

    private static string[] InterfacePaths()
    {
        Guid id = new("86994c74-ad43-4812-b7e7-0c420b5c5fd7");
        if (CM_Get_Device_Interface_List_SizeW(out uint size, ref id, null, 0) != 0 || size is < 2 or > 65536)
            return [];
        var paths = new char[size];
        if (CM_Get_Device_Interface_ListW(ref id, null, paths, size, 0) != 0) return [];
        return new string(paths).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(IsBridgePath).ToArray();
    }

    internal static bool IsBridgePath(string path) =>
        path.StartsWith(AcpiInterfacePrefix(ClevoHardware.AcpiBridgeId), StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(AcpiInterfacePrefix(ClevoHardware.AcpiBridge1Id), StringComparison.OrdinalIgnoreCase);

    private static string AcpiInterfacePrefix(string deviceId) =>
        @"\\?\" + deviceId.Replace('\\', '#') + "#";

    internal static bool ValidNotification(bool ok, uint bytes) => ok && bytes is 4 or 8;

    private sealed class AcpiSource(string path) : IFnHotkeySource
    {
        private readonly AutoResetEvent _signal = new(false);
        private SafeFileHandle? _device;
        private ClaimWatcher? _claim;
        public bool IsDirect => true;
        public string StatusText => "ACPI events";

        public bool Register()
        {
            _device = CreateFileW(path, 0xC0000000, FileShare.None, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
            if (_device.IsInvalid) return false;
            if (!Arm()) return false;
            _claim = new ClaimWatcher();
            if (!_claim.Open())
            {
                _claim.Dispose();
                _claim = null;
            }
            return true;
        }

        // The register IOCTL takes an event handle. Unlike notification reads, a
        // successful registration may return no output at all. Re-arming after each
        // event and after a CCDCHUService claim keeps the single ACPI wait slot ours.
        private bool Arm()
        {
            if (_device is null || _device.IsInvalid) return false;
            IntPtr handle = _signal.SafeWaitHandle.DangerousGetHandle();
            var output = new byte[256];
            return Register(_device, RegisterEvent, ref handle, IntPtr.Size, output, output.Length,
                out uint returned, IntPtr.Zero) && returned <= output.Length;
        }

        public bool Pump(CancellationToken token, int timeout, Action<int> receive)
        {
            int result = WaitHandle.WaitAny([token.WaitHandle, _signal], timeout);
            if (result == 0) return true;
            if (result == WaitHandle.WaitTimeout)
            {
                if (!InterfacePaths().Contains(path, StringComparer.OrdinalIgnoreCase)) return false;
                if (_claim?.PollClaim() == true)
                {
                    // Give DCHUService.DoEventWork() time to finish its own wait IOCTL, then reclaim.
                    Thread.Sleep(300);
                    if (!Arm()) return false;
                }
                return true;
            }
            bool ok = Read(_device!, ReadEvent, IntPtr.Zero, 0, out long value, sizeof(long), out uint bytes, IntPtr.Zero);
            if (!ValidNotification(ok, bytes)) return false;
            receive(unchecked((int)value));
            // Re-arm immediately so rapid Fn keypresses are never missed.
            return Arm();
        }

        public void Dispose()
        {
            _claim?.Dispose();
            _device?.Dispose();
            _signal.Dispose();
        }

        [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
        private static extern bool Register(SafeFileHandle device, uint code, ref IntPtr handle, int inputSize,
            [Out] byte[] output, int capacity, out uint size, IntPtr overlapped);

        [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
        private static extern bool Read(SafeFileHandle device, uint code, IntPtr input, int length,
            out long data, int capacity, out uint size, IntPtr overlapped);
    }

    /// <summary>Future-only OutLog watcher for DCHUService taking over the ACPI wait slot.</summary>
    private sealed class ClaimWatcher : IDisposable
    {
        private IntPtr _handle;
        private uint _cursor;
        private byte[] _buffer = new byte[65536];

        public bool Open()
        {
            _handle = OpenEventLogW(null, LogName);
            if (_handle == IntPtr.Zero) return false;
            if (TryExtent(_handle, out _, out _cursor)) return true;
            CloseEventLog(_handle);
            _handle = IntPtr.Zero;
            return false;
        }

        public bool PollClaim()
        {
            if (_handle == IntPtr.Zero) return false;
            if (!TryExtent(_handle, out uint oldest, out uint end)) return false;
            if (_cursor < oldest || _cursor > end) _cursor = end;
            bool claimed = false;
            while (_cursor < end)
            {
                if (!ReadEventLogW(_handle, EventLogSeekRead | EventLogForwardsRead, _cursor, _buffer,
                    (uint)_buffer.Length, out uint read, out uint needed))
                {
                    if (Marshal.GetLastWin32Error() != 122 || needed <= _buffer.Length || needed > 1048576)
                        return claimed;
                    _buffer = new byte[needed];
                    continue;
                }
                uint before = _cursor;
                ParseRecords(_buffer, read, default, ref _cursor, _ => { }, () => claimed = true);
                if (_cursor <= before) break;
            }
            return claimed;
        }

        public void Dispose()
        {
            if (_handle == IntPtr.Zero) return;
            CloseEventLog(_handle);
            _handle = IntPtr.Zero;
        }
    }

    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_List_SizeW(out uint size, ref Guid id, string? instance, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_ListW(ref Guid id, string? instance, [Out] char[] buffer, uint size, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, uint attributes, IntPtr template);
}
