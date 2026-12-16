// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Threading;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Services;

/// <summary>
/// Internal display hotkey (Clevo event 215) helper: turns the panel off and watches the first
/// pointer activity. On the first mouse movement/click it sends the OEM wake request DCHU 94 = 1
/// (4-byte little-endian value) and stops; the first keyboard down only stops the watcher, matching
/// the original WakePanelUp_Hook helper. Runs a dedicated low-level hook message loop thread.
/// </summary>
public sealed class PanelWakeService : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WhMouseLl = 14;
    private const int WmKeyDown = 0x0100;
    private const int WmSysKeyDown = 0x0104;
    private const int WmQuit = 0x0012;
    private const int WmSysCommand = 0x0112;
    private const int ScMonitorPower = 0xF170;

    private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);
    private readonly object _gate = new();
    private Thread? _thread;
    private uint _threadId;
    private HookProc? _keyboardProc;
    private HookProc? _mouseProc;
    private IntPtr _keyboardHook;
    private IntPtr _mouseHook;
    private bool _stopped;

    public bool TurnOffAndWatch()
    {
        if (AppEnvironment.IsSafeMode) return false;
        StopWatcher();
        StartWatcher();
        try
        {
            PostMessageW(new IntPtr(0xFFFF), WmSysCommand, new IntPtr(ScMonitorPower), new IntPtr(2));
            return true;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Internal display power off failed", ex);
            return false;
        }
    }

    private void StartWatcher()
    {
        lock (_gate)
        {
            _stopped = false;
            var ready = new ManualResetEventSlim(false);
            var thread = new Thread(() =>
            {
                try
                {
                    _threadId = GetCurrentThreadId();
                    _keyboardProc = KeyboardHook;
                    _mouseProc = MouseHook;
                    _keyboardHook = SetWindowsHookEx(WhKeyboardLl, _keyboardProc, GetModuleHandle(null), 0);
                    _mouseHook = SetWindowsHookEx(WhMouseLl, _mouseProc, GetModuleHandle(null), 0);
                    PeekMessageW(out _, IntPtr.Zero, 0, 0, 0);
                    ready.Set();
                    while (!_stopped && GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
                    {
                        TranslateMessage(ref msg);
                        DispatchMessageW(ref msg);
                    }
                }
                catch (Exception ex)
                {
                    AppEnvironment.Log("Panel wake watcher failed", ex);
                    try { ready.Set(); } catch { }
                }
                finally
                {
                    if (_keyboardHook != IntPtr.Zero) { UnhookWindowsHookEx(_keyboardHook); _keyboardHook = IntPtr.Zero; }
                    if (_mouseHook != IntPtr.Zero) { UnhookWindowsHookEx(_mouseHook); _mouseHook = IntPtr.Zero; }
                    _threadId = 0;
                }
            })
            { IsBackground = true, Name = "ClevoPanelWake" };
            _thread = thread;
            thread.Start();
            ready.Wait(1500);
        }
    }

    private void StopWatcher()
    {
        Thread? thread;
        lock (_gate)
        {
            _stopped = true;
            uint id = _threadId;
            if (id != 0) PostThreadMessageW(id, WmQuit, IntPtr.Zero, IntPtr.Zero);
            thread = _thread;
            _thread = null;
        }
        try { if (thread is not null && thread.IsAlive) thread.Join(1000); } catch { }
    }

    private IntPtr KeyboardHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (wParam.ToInt32() == WmKeyDown || wParam.ToInt32() == WmSysKeyDown))
            StopWatcher();
        return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private IntPtr MouseHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            // First pointer activity after panel off: request OEM wake through DCHU command 94 = 1.
            try { DchuProtocol.SetSubCommand(94, 0, 1u); }
            catch (Exception ex) { AppEnvironment.Log("Panel wake request failed", ex); }
            StopWatcher();
        }
        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    public void Dispose() => StopWatcher();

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
        public uint lPrivate;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessageW(uint idThread, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool PeekMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref MSG lpMsg);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
