// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace ClevoOpenControl.Services;

public sealed class TrayMenuEventArgs : EventArgs
{
    public TrayMenuEventArgs(int screenX, int screenY)
    {
        ScreenX = screenX;
        ScreenY = screenY;
    }
    public int ScreenX { get; }
    public int ScreenY { get; }
}

/// <summary>
/// Native Shell_NotifyIcon tray host. Does not load System.Windows.Forms or System.Drawing.
/// </summary>
public sealed class TrayService : IDisposable
{
    private const int WmApp = 0x8000;
    private const int WmTrayIcon = WmApp + 1;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonUp = 0x0205;
    private const int NinBalloonUserClick = 0x0405;
    private const int NimAdd = 0x00000000;
    private const int NimModify = 0x00000001;
    private const int NimDelete = 0x00000002;
    private const int NifMessage = 0x00000001;
    private const int NifIcon = 0x00000002;
    private const int NifTip = 0x00000004;
    private const int NifInfo = 0x00000010;
    private const int NiifInfo = 0x00000001;
    private const int WsPopup = unchecked((int)0x80000000);

    private static readonly object WindowGate = new();
    private static readonly Dictionary<IntPtr, TrayService> Instances = new();
    private static WndProc? _sharedProc;
    private static string? _className;

    private readonly DispatcherQueue? _dispatcher;
    private readonly IntPtr _hwnd;
    private readonly uint _taskbarCreatedMessage;
    private readonly int _iconId = 1;
    private IntPtr _hIcon;
    private bool _ownsIcon;
    private bool _added;
    private bool _disposed;
    private string _tip = LocalizationService.Instance["App.Name"];
    private string _status = string.Empty;

    public event EventHandler? ShowRequested;
    public event EventHandler<TrayMenuEventArgs>? MenuRequested;

    public TrayService()
    {
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _hwnd = CreateHostWindow(this);
        _taskbarCreatedMessage = RegisterWindowMessageW("TaskbarCreated");
        _hIcon = LoadAppIcon(out _ownsIcon);
        AddIcon();
        RefreshTexts();
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
    }

    private static IntPtr CreateHostWindow(TrayService owner)
    {
        lock (WindowGate)
        {
            if (_className is null)
            {
                _sharedProc = WindowProc;
                IntPtr hInstance = GetModuleHandleW(null);
                string className = "ClevoOpenControl.Tray." + Environment.ProcessId;
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_sharedProc),
                    hInstance = hInstance,
                    lpszClassName = className,
                };
                RegisterClassExW(ref wc);
                _className = className;
            }
            IntPtr hwnd = CreateWindowExW(0, _className, "ClevoOpenControl.Tray", WsPopup, 0, 0, 0, 0,
                IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
            if (hwnd != IntPtr.Zero) Instances[hwnd] = owner;
            return hwnd;
        }
    }

    private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        TrayService? service;
        lock (WindowGate) Instances.TryGetValue(hwnd, out service);
        if (service is not null)
        {
            try { if (service.HandleMessage(msg, wParam, lParam)) return IntPtr.Zero; }
            catch (Exception ex) { AppEnvironment.Log("Tray message failed", ex); }
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void Dispatch(Action action)
    {
        void Run()
        {
            try { action(); }
            catch (Exception ex) { AppEnvironment.Log("Tray action failed", ex); }
        }
        if (_dispatcher is not null)
        {
            _dispatcher.TryEnqueue(Run);
            return;
        }
        Run();
    }

    private bool HandleMessage(uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (_taskbarCreatedMessage != 0 && msg == _taskbarCreatedMessage)
        {
            _added = false;
            AddIcon();
            RefreshTexts();
            return true;
        }
        if (msg != WmTrayIcon) return false;
        switch ((int)(lParam.ToInt64() & 0xFFFF))
        {
            case WmLButtonDblClk:
                Dispatch(() => ShowRequested?.Invoke(this, EventArgs.Empty));
                return true;
            case WmRButtonUp:
                GetCursorPos(out var pt);
                var args = new TrayMenuEventArgs(pt.X, pt.Y);
                Dispatch(() => MenuRequested?.Invoke(this, args));
                return true;
            case NinBalloonUserClick:
                Dispatch(() => ShowRequested?.Invoke(this, EventArgs.Empty));
                return true;
        }
        return false;
    }

    private static IntPtr LoadAppIcon(out bool ownsIcon)
    {
        ownsIcon = false;
        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                if (ExtractIconExW(exe, 0, out var large, out var small, 1) > 0)
                {
                    if (large != IntPtr.Zero) DestroyIcon(large);
                    if (small != IntPtr.Zero)
                    {
                        ownsIcon = true;
                        return small;
                    }
                }
            }
        }
        catch { }
        return LoadIconW(IntPtr.Zero, new IntPtr(32512));
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => RefreshTexts();

    private NOTIFYICONDATAW CreateData(int flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _hwnd,
        uID = _iconId,
        uFlags = flags,
        uCallbackMessage = WmTrayIcon,
        hIcon = _hIcon,
        szTip = Truncate(_tip, 127),
        szInfo = string.Empty,
        szInfoTitle = string.Empty,
    };

    private void AddIcon()
    {
        var data = CreateData(NifMessage | NifIcon | NifTip);
        _added = Shell_NotifyIconW(NimAdd, ref data);
    }

    private void ModifyIcon(int flags, NOTIFYICONDATAW data)
    {
        if (!_added) { AddIcon(); return; }
        data.hWnd = _hwnd;
        data.uID = _iconId;
        data.uFlags = flags;
        data.cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>();
        Shell_NotifyIconW(NimModify, ref data);
    }

    public void RefreshTexts()
    {
        if (_disposed) return;
        if (_dispatcher is not null && !_dispatcher.HasThreadAccess)
        {
            _dispatcher.TryEnqueue(RefreshTexts);
            return;
        }
        string title = $"{LocalizationService.Instance["App.Name"]} {AppEnvironment.VersionOnly}";
        _tip = string.IsNullOrEmpty(_status) ? title : $"{title}\n{_status}";
        var data = CreateData(NifTip);
        ModifyIcon(NifTip, data);
    }

    /// <summary>Sets the status lines shown under the app title/version in the tray tooltip.</summary>
    public void SetStatus(string? status)
    {
        if (_disposed) return;
        if (_dispatcher is not null && !_dispatcher.HasThreadAccess)
        {
            _dispatcher.TryEnqueue(() => SetStatus(status));
            return;
        }
        status ??= string.Empty;
        if (_disposed || string.Equals(_status, status, StringComparison.Ordinal)) return;
        _status = status;
        RefreshTexts();
    }

    public void ShowBalloon(string title, string message)
    {
        if (_disposed || !_added) return;
        if (_dispatcher is not null && !_dispatcher.HasThreadAccess)
        {
            _dispatcher.TryEnqueue(() => ShowBalloon(title, message));
            return;
        }
        var data = CreateData(NifInfo);
        data.szInfoTitle = Truncate(title, 63);
        data.szInfo = Truncate(message, 255);
        data.dwInfoFlags = NiifInfo;
        data.uTimeoutOrVersion = 2500;
        ModifyIcon(NifInfo, data);
    }

    private static string Truncate(string value, int max)
    {
        value ??= string.Empty;
        return value.Length <= max ? value : value[..max];
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        try
        {
            var data = CreateData(0);
            Shell_NotifyIconW(NimDelete, ref data);
        }
        catch { }
        lock (WindowGate)
        {
            if (_hwnd != IntPtr.Zero) Instances.Remove(_hwnd);
        }
        if (_hwnd != IntPtr.Zero) DestroyWindow(_hwnd);
        try { if (_ownsIcon && _hIcon != IntPtr.Zero) DestroyIcon(_hIcon); } catch { }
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

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public int uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(int dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string lpszFile, int nIconIndex, out IntPtr phiconLarge, out IntPtr phiconSmall, uint nIcons);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(int exStyle, string className, string windowName, int style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? moduleName);
}
