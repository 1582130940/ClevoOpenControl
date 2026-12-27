// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace ClevoOpenControl.Services;

/// <summary>
/// Keeps a zero-size visible tool window in the UI process. Task Manager groups child
/// processes under an application only while the parent owns a visible top-level window;
/// when the main window is closed to the tray, this invisible anchor keeps the UI process
/// classified as the application so its resident core service child stays grouped under it.
/// The window uses tool-window and no-activate styles so it never appears on screen, in the
/// taskbar or in the task switcher.
/// </summary>
internal static class ProcessGroupAnchor
{
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsVisible = 0x10000000;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const int SwShowNoActivate = 4;

    private static readonly object Gate = new();
    private static IntPtr _hwnd;
    private static Thread? _thread;
    private static WndProc? _wndProc;

    /// <summary>Creates the anchor window once for the current process and returns immediately.</summary>
    public static void Ensure()
    {
        lock (Gate)
        {
            if (_hwnd != IntPtr.Zero) return;
            // Do not dispose this event: the message-loop thread may signal it after a
            // startup timeout, and an ObjectDisposedException on that thread would crash
            // the process. One event per process lifetime is negligible.
            var ready = new ManualResetEventSlim(false);
            _thread = new Thread(() => MessageLoop(ready))
            {
                IsBackground = true,
                Name = "ClevoOpenControl.ProcessGroupAnchor",
            };
            _thread.Start();
            // Wait briefly for the window so the grouping anchor exists before the core
            // service child is launched.
            ready.Wait(2000);
        }
    }

    private static void MessageLoop(ManualResetEventSlim ready)
    {
        try
        {
            _wndProc = WindowProc;
            IntPtr hInstance = GetModuleHandleW(null);
            string className = "ClevoOpenControl.ProcessGroupAnchor." + Environment.ProcessId;
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = hInstance,
                lpszClassName = className,
            };
            RegisterClassExW(ref wc);
            _hwnd = CreateWindowExW(WsExToolWindow | WsExNoActivate, className, "Clevo Open Control",
                WsPopup | WsVisible, -30000, -30000, 0, 0, IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
            if (_hwnd != IntPtr.Zero) ShowWindow(_hwnd, SwShowNoActivate);
            ready.Set();
            if (_hwnd == IntPtr.Zero) return;
            while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        catch
        {
            // Grouping is best-effort; never fail application startup for the anchor.
        }
        finally
        {
            ready.Set();
        }
    }

    private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam) =>
        DefWindowProcW(hwnd, msg, wParam, lParam);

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
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int x;
        public int y;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(int exStyle, string className, string windowName, int style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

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
