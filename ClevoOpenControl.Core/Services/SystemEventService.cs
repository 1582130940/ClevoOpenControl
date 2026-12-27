// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace ClevoOpenControl.Services;

/// <summary>
/// Bridges Windows power, display, preference and session notifications to the UI. The COC
/// Core Service hosts the primary hidden message window and delivers events over its
/// authenticated event stream; the in-process hidden window stays as a fallback (safe mode,
/// startup failure or core outage) and its events are suppressed while the core stream is
/// active.
/// </summary>
public static class SystemEventService
{
    private const uint WmQueryEndSession = 0x0011;
    private const uint WmEndSession = 0x0016;
    private const uint WmSettingChange = 0x001A;
    private const uint WmDisplayChange = 0x007E;
    private const uint WmPowerBroadcast = 0x0218;
    private const int PbtApmsuspend = 0x0004;
    private const int PbtApmresumesuspend = 0x0007;
    private const int PbtApmresumeautomatic = 0x0012;
    // Hidden popup tool windows receive broadcast power/session messages (message-only
    // windows do not) without appearing in the taskbar, Alt+Tab or task switchers.
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    private static readonly object Gate = new();
    private static bool _started;
    private static Thread? _thread;
    private static IntPtr _hwnd;
    private static WndProc? _wndProc;

    public static event EventHandler<bool>? PowerModeChanged;
    public static event EventHandler? DisplaySettingsChanged;
    public static event EventHandler? SessionEnding;
    public static event EventHandler? UserPreferenceChanged;

    public static void EnsureStarted()
    {
        lock (Gate)
        {
            if (_started) return;
            _started = true;
            if (!AppEnvironment.IsSafeMode)
            {
                CoreServiceClient.SystemEventReceived -= OnCoreSystemEvent;
                CoreServiceClient.SystemEventReceived += OnCoreSystemEvent;
                CoreServiceClient.EnsureEventStream();
            }
            // Keep the local hidden window ready for the period when the core service is
            // unavailable (safe mode, startup failure or reconnect); its events are
            // suppressed while the core service's event stream is active.
            _thread = new Thread(MessageLoop)
            {
                IsBackground = true,
                Name = "ClevoOpenControl.SystemEvents",
            };
            _thread.Start();
        }
    }

    private static void OnCoreSystemEvent(object? sender, CoreSystemEventArgs e)
    {
        switch (e.Kind)
        {
            case "power": RaisePowerModeChanged(e.Arg != 0, local: false); break;
            case "display": RaiseDisplaySettingsChanged(local: false); break;
            case "preference": RaiseUserPreferenceChanged(local: false); break;
            case "session": RaiseSessionEnding(local: false); break;
        }
    }

    private static void MessageLoop()
    {
        _wndProc = WindowProc;
        IntPtr hInstance = GetModuleHandleW(null);
        string className = "ClevoOpenControl.SystemEvents." + Environment.ProcessId;
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = hInstance,
            lpszClassName = className,
        };
        RegisterClassExW(ref wc);
        _hwnd = CreateWindowExW(WsExToolWindow | WsExNoActivate, className, string.Empty, WsPopup,
            0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero) return;
        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            switch (msg)
            {
                case WmPowerBroadcast:
                    int code = wParam.ToInt32();
                    if (code == PbtApmsuspend) RaisePowerModeChanged(false, local: true);
                    else if (code is PbtApmresumesuspend or PbtApmresumeautomatic) RaisePowerModeChanged(true, local: true);
                    break;
                case WmDisplayChange:
                    RaiseDisplaySettingsChanged(local: true);
                    break;
                case WmSettingChange:
                    RaiseUserPreferenceChanged(local: true);
                    break;
                case WmQueryEndSession:
                    RaiseSessionEnding(local: true);
                    return new IntPtr(1);
                case WmEndSession:
                    if (wParam != IntPtr.Zero) RaiseSessionEnding(local: true);
                    break;
            }
        }
        catch { }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private static bool SuppressLocal => CoreServiceClient.IsActive && CoreServiceClient.EventStreamConnected;

    private static void RaisePowerModeChanged(bool resume, bool local)
    {
        if (local && SuppressLocal) return;
        try { PowerModeChanged?.Invoke(null, resume); } catch { }
    }

    private static void RaiseDisplaySettingsChanged(bool local)
    {
        if (local && SuppressLocal) return;
        try { DisplaySettingsChanged?.Invoke(null, EventArgs.Empty); } catch { }
    }

    private static void RaiseUserPreferenceChanged(bool local)
    {
        if (local && SuppressLocal) return;
        try { UserPreferenceChanged?.Invoke(null, EventArgs.Empty); } catch { }
    }

    private static void RaiseSessionEnding(bool local)
    {
        if (local && SuppressLocal) return;
        try { SessionEnding?.Invoke(null, EventArgs.Empty); } catch { }
    }

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(int exStyle, string className, string windowName, int style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetMessageW(out MSG msg, IntPtr hwnd, uint min, uint max);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG msg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DispatchMessageW(ref MSG msg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? moduleName);
}
