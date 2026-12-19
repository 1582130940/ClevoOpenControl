// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services;

/// <summary>Native Service Control Manager helper used instead of spawning sc.exe.</summary>
internal static class ServiceControl
{
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceStop = 0x0002;
    private const uint ServiceDelete = 0x00010000;
    private const uint ServiceControlStop = 0x00000001;
    private const int ServiceStopped = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    /// <summary>
    /// Stops (best effort, waiting up to 5 s) and deletes a service. Returns 0 on success,
    /// 1060 when the service does not exist, or the Win32 error code from the failed call.
    /// </summary>
    internal static int StopAndDelete(string serviceName)
    {
        if (string.IsNullOrWhiteSpace(serviceName)) return 87; // ERROR_INVALID_PARAMETER
        IntPtr scm = OpenSCManagerW(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero) return Marshal.GetLastWin32Error();
        try
        {
            IntPtr service = OpenServiceW(scm, serviceName, ServiceStop | ServiceQueryStatus | ServiceDelete);
            if (service == IntPtr.Zero) return Marshal.GetLastWin32Error();
            try
            {
                if (ControlService(service, ServiceControlStop, out var status))
                {
                    var watch = Stopwatch.StartNew();
                    while (watch.ElapsedMilliseconds < 5000)
                    {
                        if (!QueryServiceStatus(service, out status) || status.dwCurrentState == ServiceStopped)
                            break;
                        Thread.Sleep(100);
                    }
                }
                if (!DeleteService(service)) return Marshal.GetLastWin32Error();
                return 0;
            }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(scm); }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string? machineName, string? databaseName, uint access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenServiceW(IntPtr scManager, string serviceName, uint access);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(IntPtr service, uint control, out SERVICE_STATUS status);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatus(IntPtr service, out SERVICE_STATUS status);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DeleteService(IntPtr service);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
