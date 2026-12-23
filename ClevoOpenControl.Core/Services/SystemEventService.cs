// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace ClevoOpenControl.Services;

/// <summary>
/// Hidden top-level message window that replaces Microsoft.Win32.SystemEvents after removing
/// the WindowsDesktop framework dependency. Events are raised on the message-loop thread.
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
            _thread = new Thread(MessageLoop)
            {
                IsBackground = true,
                Name = "ClevoOpenControl.SystemEvents",
            };
            _thread.Start();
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
        _hwnd = CreateWindowExW(0, className, "ClevoOpenControl", 0, 0, 0, 0, 0,
            IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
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
                    if (code == PbtApmsuspend) PowerModeChanged?.Invoke(null, false);
                    else if (code is PbtApmresumesuspend or PbtApmresumeautomatic) PowerModeChanged?.Invoke(null, true);
                    break;
                case WmDisplayChange:
                    DisplaySettingsChanged?.Invoke(null, EventArgs.Empty);
                    break;
                case WmSettingChange:
                    UserPreferenceChanged?.Invoke(null, EventArgs.Empty);
                    break;
                case WmQueryEndSession:
                    SessionEnding?.Invoke(null, EventArgs.Empty);
                    return new IntPtr(1);
                case WmEndSession:
                    if (wParam != IntPtr.Zero) SessionEnding?.Invoke(null, EventArgs.Empty);
                    break;
            }
        }
        catch { }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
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
