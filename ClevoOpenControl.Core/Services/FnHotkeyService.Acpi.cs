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
        public bool IsDirect => true;
        public string StatusText => "ACPI events";

        public bool Register()
        {
            _device = CreateFileW(path, 0xC0000000, FileShare.None, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
            if (_device.IsInvalid) return false;
            IntPtr handle = _signal.SafeWaitHandle.DangerousGetHandle();
            // The register IOCTL takes an event handle. Unlike notification reads, a
            // successful registration may return no output at all.
            var output = new byte[256];
            return Register(_device, RegisterEvent, ref handle, IntPtr.Size, output, output.Length,
                out uint returned, IntPtr.Zero) && returned <= output.Length;
        }

        public bool Pump(CancellationToken token, int timeout, Action<int> receive)
        {
            int result = WaitHandle.WaitAny([token.WaitHandle, _signal], timeout);
            if (result == 0) return true;
            if (result == WaitHandle.WaitTimeout)
                return InterfacePaths().Contains(path, StringComparer.OrdinalIgnoreCase);
            bool ok = Read(_device!, ReadEvent, IntPtr.Zero, 0, out long value, sizeof(long), out uint bytes, IntPtr.Zero);
            if (!ValidNotification(ok, bytes)) return false;
            receive(unchecked((int)value));
            return true;
        }

        public void Dispose()
        {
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

    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_List_SizeW(out uint size, ref Guid id, string? instance, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_ListW(ref Guid id, string? instance, [Out] char[] buffer, uint size, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, uint attributes, IntPtr template);
}
