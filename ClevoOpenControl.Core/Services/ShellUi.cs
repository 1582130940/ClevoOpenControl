// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services.Hardware;
using static ClevoOpenControl.Services.ShellNative;

namespace ClevoOpenControl.Services;

/// <summary>
/// One STA Win32 message thread hosting the background shell's tray icon, native popup menu,
/// OSD layered window and low-level lock-key hook. Shell services call its thread-safe
/// methods, which marshal work through a posted queue so message handling never blocks.
/// </summary>
internal sealed class ShellUi : IDisposable
{
    private const int MenuOpen = 1;
    private const int MenuExit = 2;
    private const int MenuModeBase = 100;
    private const int TrayIconId = 1;

    private static readonly object ClassGate = new();
    private static readonly Dictionary<IntPtr, ShellUi> Instances = new();
    private static WndProc? _sharedProc;
    private static string? _className;

    private readonly ConcurrentQueue<Action> _queue = new();
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly Thread _thread;
    private IntPtr _hwnd;
    private IntPtr _icon;
    private bool _ownsIcon;
    private bool _iconAdded;
    private bool _disposed;
    private volatile bool _osdEnabled = true;
    private uint _taskbarCreatedMessage;
    private ShellOsd? _osd;
    private IntPtr _hook;
    private HookProc? _hookProc;
    private readonly object _hookGate = new();
    private LockKeyStates _lockState;
    private string _tip = AppEnvironment.AppName;
    private List<(PowerMode Mode, string Label)> _powerModes = new();
    private PowerMode? _currentMode;

    public event Action? OpenRequested;
    public event Action<PowerMode>? PowerModeRequested;
    public event Action? ExitRequested;

    /// <summary>True once the message thread has created the tray window and added the icon.</summary>
    public bool IsReady { get; private set; }

    public ShellUi()
    {
        _thread = new Thread(ThreadMain)
        {
            IsBackground = true,
            Name = "ClevoOpenControl.ShellUi",
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
    }

    private void ThreadMain()
    {
        try
        {
            _hwnd = CreateTrayWindow();
            if (_hwnd != IntPtr.Zero)
            {
                lock (Instances) Instances[_hwnd] = this;
                _lockState = HardwareService.GetLockKeyStates();
                _taskbarCreatedMessage = RegisterWindowMessageW("TaskbarCreated");
                _icon = LoadTrayIcon(out _ownsIcon);
                _osd = new ShellOsd();
                AddTrayIcon();
                InstallLockHook();
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Shell UI initialization failed", ex);
        }
        IsReady = _hwnd != IntPtr.Zero && _iconAdded;
        _ready.Set();
        if (_hwnd == IntPtr.Zero) return;
        while (GetMessageW(out MSG msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    private static IntPtr CreateTrayWindow()
    {
        lock (ClassGate)
        {
            if (_className is null)
            {
                _sharedProc = TrayProc;
                IntPtr instance = GetModuleHandleW(null);
                string name = "ClevoOpenControl.ShellTray." + Environment.ProcessId;
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_sharedProc),
                    hInstance = instance,
                    lpszClassName = name,
                };
                if (RegisterClassExW(ref wc) == 0) return IntPtr.Zero;
                _className = name;
            }
            return CreateWindowExW(0, _className, "ClevoOpenControl.ShellTray", WsPopup, 0, 0, 0, 0,
                IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
        }
    }

    private static IntPtr TrayProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        ShellUi? ui;
        lock (Instances) Instances.TryGetValue(hwnd, out ui);
        if (ui is not null)
        {
            try
            {
                if (ui.HandleMessage(hwnd, msg, wParam, lParam)) return IntPtr.Zero;
            }
            catch (Exception ex) { AppEnvironment.Log("Shell tray message failed", ex); }
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private IntPtr LoadTrayIcon(out bool owns)
    {
        owns = false;
        try
        {
            string path = Path.Combine(AppEnvironment.BaseDirectory, "Assets", "app.ico");
            if (File.Exists(path))
            {
                IntPtr loaded = LoadImageW(IntPtr.Zero, path, ImageIcon, 0, 0, LrLoadFromFile | LrDefaultSize);
                if (loaded != IntPtr.Zero)
                {
                    owns = true;
                    return loaded;
                }
            }
        }
        catch { }
        return LoadIconW(IntPtr.Zero, new IntPtr(IdiApplication));
    }

    private NOTIFYICONDATAW CreateIconData(uint flags)
    {
        return new NOTIFYICONDATAW
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = TrayIconId,
            uFlags = flags,
            uCallbackMessage = (uint)WmTrayIcon,
            hIcon = _icon,
            szTip = Truncate(_tip, 127),
            szInfo = string.Empty,
            szInfoTitle = string.Empty,
        };
    }

    private static string Truncate(string text, int max) =>
        string.IsNullOrEmpty(text) ? string.Empty : text.Length <= max ? text : text[..max];

    private void AddTrayIcon()
    {
        if (_hwnd == IntPtr.Zero || _iconAdded) return;
        var data = CreateIconData(NifMessage | NifIcon | NifTip);
        _iconAdded = Shell_NotifyIconW(NimAdd, ref data);
    }

    private void RemoveTrayIcon()
    {
        if (!_iconAdded || _hwnd == IntPtr.Zero) return;
        var data = CreateIconData(0);
        Shell_NotifyIconW(NimDelete, ref data);
        _iconAdded = false;
    }

    private void ModifyTrayIcon()
    {
        if (_hwnd == IntPtr.Zero) return;
        if (!_iconAdded)
        {
            AddTrayIcon();
            return;
        }
        var data = CreateIconData(NifTip);
        Shell_NotifyIconW(NimModify, ref data);
    }

    private void InstallLockHook()
    {
        if (_hwnd == IntPtr.Zero) return;
        _hookProc = HookCallback;
        _hook = SetWindowsHookExW(WhKeyboardLl, _hookProc, GetModuleHandleW(null), 0);
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            int msg = wParam.ToInt32();
            if (nCode >= 0 && (msg == WmKeyUp || msg == WmSysKeyUp))
            {
                var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                if ((info.flags & LlkhfInjected) == 0 && info.vkCode is 0x14 or 0x90 or 0x91)
                {
                    int vk = (int)info.vkCode;
                    int bits = ToggleLockState(vk);
                    if (_osdEnabled && _osd is { Hwnd: var osdHwnd } && osdHwnd != IntPtr.Zero)
                        PostMessageW(osdHwnd, (uint)WmLockKey, new IntPtr(vk), new IntPtr(bits));
                }
            }
        }
        catch { }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private int ToggleLockState(int vk)
    {
        lock (_hookGate)
        {
            _lockState = _lockState.Toggle(vk);
            return (_lockState.Caps ? 1 : 0) | (_lockState.Num ? 2 : 0) | (_lockState.Scroll ? 4 : 0);
        }
    }

    private bool HandleMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (_taskbarCreatedMessage != 0 && msg == _taskbarCreatedMessage)
        {
            _iconAdded = false;
            AddTrayIcon();
            return true;
        }
        if (msg == WmTrayIcon)
        {
            int evt = (int)lParam & 0xFFFF;
            if (evt is NinSelect or WmLButtonUp or WmLButtonDblClk or NinKeysSelect)
            {
                RaiseOpen();
                return true;
            }
            if (evt is WmRButtonUp or WmContextMenu)
            {
                ShowMenu();
                return true;
            }
            return true;
        }
        if (msg == WmShellAction)
        {
            while (_queue.TryDequeue(out var action))
            {
                try { action(); }
                catch (Exception ex) { AppEnvironment.Log("Shell UI action failed", ex); }
            }
            return true;
        }
        if (msg == WmDestroy)
        {
            return false;
        }
        return false;
    }

    private void RaiseOpen()
    {
        var handler = OpenRequested;
        if (handler is not null) Task.Run(handler);
    }

    private void ShowMenu()
    {
        if (_hwnd == IntPtr.Zero) return;
        GetCursorPos(out var point);
        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        try
        {
            var loc = LocalizationService.Instance;
            AppendMenuW(menu, MfString, new UIntPtr((uint)MenuOpen), loc["Tray.Show"]);
            if (_powerModes.Count > 0)
                AppendMenuW(menu, MfSeparator, UIntPtr.Zero, null);
            for (int i = 0; i < _powerModes.Count; i++)
            {
                var (mode, label) = _powerModes[i];
                uint flags = MfString | (mode == _currentMode ? MfChecked : 0);
                AppendMenuW(menu, flags, new UIntPtr((uint)(MenuModeBase + (int)mode)), label);
            }
            AppendMenuW(menu, MfSeparator, UIntPtr.Zero, null);
            AppendMenuW(menu, MfString, new UIntPtr((uint)MenuExit), loc["Tray.Exit"]);
            SetForegroundWindow(_hwnd);
            int command = TrackPopupMenuEx(menu, TpmReturnCmd | TpmRightButton, point.X, point.Y, _hwnd, IntPtr.Zero);
            PostMessageW(_hwnd, (uint)WmNull, IntPtr.Zero, IntPtr.Zero);
            if (command == MenuOpen)
            {
                RaiseOpen();
            }
            else if (command == MenuExit)
            {
                var handler = ExitRequested;
                if (handler is not null) Task.Run(handler);
            }
            else if (command >= MenuModeBase)
            {
                var mode = (PowerMode)(command - MenuModeBase);
                var handler = PowerModeRequested;
                if (handler is not null) Task.Run(() => handler(mode));
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private void Post(Action action)
    {
        if (_disposed) return;
        _queue.Enqueue(action);
        if (_hwnd != IntPtr.Zero) PostMessageW(_hwnd, (uint)WmShellAction, IntPtr.Zero, IntPtr.Zero);
    }

    public void SetTrayText(string title, string status)
    {
        Post(() =>
        {
            _tip = string.IsNullOrWhiteSpace(status) ? title : title + "\n" + status;
            ModifyTrayIcon();
        });
    }

    public void ShowBalloon(string title, string message)
    {
        Post(() =>
        {
            if (_hwnd == IntPtr.Zero || !_iconAdded) return;
            var data = CreateIconData(NifInfo);
            data.szInfoTitle = Truncate(title, 63);
            data.szInfo = Truncate(message, 255);
            data.dwInfoFlags = NiifInfo;
            Shell_NotifyIconW(NimModify, ref data);
        });
    }

    public void ShowOsd(string title, string subtitle, ShellOsdGlyph glyph, bool disabled) =>
        Post(() => _osd?.Show(title, subtitle, glyph, disabled));

    public void ConfigureOsd(bool enabled, int opacityPercent, int durationMs)
    {
        _osdEnabled = enabled;
        Post(() => _osd?.Configure(enabled, opacityPercent, durationMs));
    }

    public void SetPowerModes(IReadOnlyList<(PowerMode Mode, string Label)> modes, PowerMode? current)
    {
        var copy = new List<(PowerMode, string)>(modes);
        Post(() =>
        {
            _powerModes = copy;
            _currentMode = current;
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        IntPtr hwnd = _hwnd;
        if (hwnd != IntPtr.Zero)
        {
            var done = new ManualResetEventSlim(false);
            _queue.Enqueue(() =>
            {
                try { ShutdownUi(); }
                finally { done.Set(); }
            });
            PostMessageW(hwnd, (uint)WmShellAction, IntPtr.Zero, IntPtr.Zero);
            done.Wait(1500);
        }
        _thread.Join(1500);
    }

    private void ShutdownUi()
    {
        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
        RemoveTrayIcon();
        _osd?.Dispose();
        _osd = null;
        if (_icon != IntPtr.Zero && _ownsIcon)
        {
            DestroyIcon(_icon);
            _ownsIcon = false;
        }
        DestroyWindow(_hwnd);
        _hwnd = IntPtr.Zero;
        PostQuitMessage(0);
    }

}
