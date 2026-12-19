// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using System.Windows.Interop;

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
/// Native Shell_NotifyIcon tray host. Replaces the WinForms NotifyIcon so the app does not
/// load System.Windows.Forms/System.Drawing (saves significant memory for a tray utility).
/// Left double-click shows the window; right-click raises MenuRequested for the WPF menu.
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

    private readonly HwndSource _source;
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
        var parameters = new HwndSourceParameters("ClevoOpenControl.Tray")
        {
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0,
            WindowStyle = 0,
            ExtendedWindowStyle = 0,
        };
        // Keep a hidden top-level window rather than HWND_MESSAGE so the TaskbarCreated broadcast
        // after an Explorer restart still reaches the tray icon.
        _source = new HwndSource(parameters);
        _hwnd = _source.Handle;
        _source.AddHook(WndProc);
        _taskbarCreatedMessage = RegisterWindowMessageW("TaskbarCreated");

        _hIcon = LoadAppIcon(out _ownsIcon);
        AddIcon();
        RefreshTexts();
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
    }

    private static IntPtr LoadAppIcon(out bool ownsIcon)
    {
        ownsIcon = false;
        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                if (ExtractIconExW(exe, 0, out _, out var small, 1) > 0 && small != IntPtr.Zero)
                {
                    ownsIcon = true;
                    return small;
                }
            }
        }
        catch { }
        return LoadIconW(IntPtr.Zero, new IntPtr(32512)); // shared system icon, do not destroy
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
        string title = $"{LocalizationService.Instance["App.Name"]} {AppEnvironment.VersionOnly}";
        _tip = string.IsNullOrEmpty(_status) ? title : $"{title}" + "\n" + _status;
        var data = CreateData(NifTip);
        ModifyIcon(NifTip, data);
    }

    /// <summary>Sets the status lines shown under the app title/version in the tray tooltip.</summary>
    public void SetStatus(string? status)
    {
        if (_disposed) return;
        status ??= string.Empty;
        if (!_source.Dispatcher.CheckAccess())
        {
            _source.Dispatcher.BeginInvoke(new Action(() => SetStatus(status)));
            return;
        }
        if (_disposed || string.Equals(_status, status, StringComparison.Ordinal)) return;
        _status = status;
        RefreshTexts();
    }

    public void ShowBalloon(string title, string message)
    {
        if (_disposed || !_added) return;
        var data = CreateData(NifInfo);
        data.szInfoTitle = Truncate(title, 63);
        data.szInfo = Truncate(message, 255);
        data.dwInfoFlags = NiifInfo;
        data.uTimeoutOrVersion = 2500;
        ModifyIcon(NifInfo, data);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreatedMessage != 0 && (uint)msg == _taskbarCreatedMessage)
        {
            _added = false;
            AddIcon();
            RefreshTexts();
            handled = true;
            return IntPtr.Zero;
        }
        if (msg != WmTrayIcon) return IntPtr.Zero;
        switch ((int)lParam)
        {
            case WmLButtonDblClk:
                ShowRequested?.Invoke(this, EventArgs.Empty);
                handled = true;
                break;
            case WmRButtonUp:
                GetCursorPos(out var pt);
                MenuRequested?.Invoke(this, new TrayMenuEventArgs(pt.X, pt.Y));
                handled = true;
                break;
            case NinBalloonUserClick:
                ShowRequested?.Invoke(this, EventArgs.Empty);
                handled = true;
                break;
        }
        return IntPtr.Zero;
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
        try { _source.RemoveHook(WndProc); _source.Dispose(); } catch { }
        try { if (_ownsIcon && _hIcon != IntPtr.Zero) DestroyIcon(_hIcon); } catch { }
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
}
