// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Views;

public partial class TrayMenuWindow : Window
{
    public event EventHandler<PowerMode>? PowerModeRequested;
    public event EventHandler? ShowRequested;
    public event EventHandler? ExitRequested;

    private const uint MonitorDefaultToNearest = 2;
    private const int MdtEffectiveDpi = 0;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    private int _anchorX;
    private int _anchorY;
    private bool _placed;
    private bool _placing;
    private bool _closing;

    public TrayMenuWindow()
    {
        InitializeComponent();
        MenuContent.PowerModeRequested += (_, mode) =>
        {
            if (_closing) return;
            Close();
            PowerModeRequested?.Invoke(this, mode);
        };
        MenuContent.ShowRequested += (_, _) =>
        {
            if (_closing) return;
            Close();
            ShowRequested?.Invoke(this, EventArgs.Empty);
        };
        MenuContent.ExitRequested += (_, _) =>
        {
            if (_closing) return;
            Close();
            ExitRequested?.Invoke(this, EventArgs.Empty);
        };
        Deactivated += OnDeactivated;
        DpiChanged += OnDpiChanged;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _closing = true;
        base.OnClosing(e);
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        if (!_closing) Close();
    }

    /// <summary>
    /// Places the popup next to the tray icon on the monitor that owns the click point and
    /// scales it using that monitor's DPI. Using the physical cursor position avoids falling
    /// back to the primary work area after switching displays or changing display settings.
    /// </summary>
    public void ShowAt(double screenX, double screenY)
    {
        var hardware = AppServices.Hardware;
        var caps = hardware.Capabilities;
        var modes = caps.CanSwitchPowerMode ? hardware.GetAvailablePowerModes() : [];
        MenuContent.Populate(AppServices.Loc, caps.Model, AppEnvironment.VersionOnly, modes);
        _anchorX = (int)Math.Round(screenX);
        _anchorY = (int)Math.Round(screenY);
        // Show hidden for a frame, position on the target monitor, then reveal to avoid flashing
        // at the previous/default location.
        Opacity = 0;
        Show();
        UpdateLayout();
        PlaceAtAnchor();
        Opacity = 1;
        Activate();
        Focus();
        if (!_closing && modes.Count > 0) _ = ReadCurrentModeAsync();
    }

    private async Task ReadCurrentModeAsync()
    {
        try
        {
            var mode = await Task.Run(() => AppServices.Hardware.TryGetPowerMode(out var value) ? (PowerMode?)value : null);
            if (!_closing && IsVisible) MenuContent.SetCurrentMode(mode, AppServices.Loc);
        }
        catch (Exception ex) { AppEnvironment.Log("Tray mode query failed", ex); }
    }

    private void OnDpiChanged(object? sender, DpiChangedEventArgs e)
    {
        if (!_placed) return;
        Dispatcher.BeginInvoke(PlaceAtAnchor, DispatcherPriority.Loaded);
    }

    private void PlaceAtAnchor()
    {
        if (_placing || _closing) return;
        _placing = true;
        try
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            var anchor = new POINT { X = _anchorX, Y = _anchorY };
            IntPtr monitor = MonitorFromPoint(anchor, MonitorDefaultToNearest);
            var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            RECT work;
            if (monitor != IntPtr.Zero && GetMonitorInfoW(monitor, ref monitorInfo))
            {
                work = monitorInfo.rcWork;
            }
            else
            {
                work = new RECT
                {
                    Left = 0,
                    Top = 0,
                    Right = (int)Math.Ceiling(SystemParameters.PrimaryScreenWidth),
                    Bottom = (int)Math.Ceiling(SystemParameters.PrimaryScreenHeight),
                };
            }

            double scale = 1.0;
            if (monitor != IntPtr.Zero &&
                GetDpiForMonitor(monitor, MdtEffectiveDpi, out uint dpiX, out _) == 0 && dpiX > 0)
                scale = dpiX / 96.0;

            int widthPx = (int)Math.Ceiling(Math.Max(1, ActualWidth) * scale);
            int heightPx = (int)Math.Ceiling(Math.Max(1, ActualHeight) * scale);
            int offset = (int)Math.Round(12 * scale);
            int gap = (int)Math.Round(8 * scale);

            int x = _anchorX - widthPx + offset;
            int y = _anchorY - heightPx - gap;
            if (y < work.Top) y = _anchorY + offset;

            int maxX = Math.Max(work.Left, work.Right - widthPx);
            int maxY = Math.Max(work.Top, work.Bottom - heightPx);
            x = Math.Clamp(x, work.Left, maxX);
            y = Math.Clamp(y, work.Top, maxY);

            SetWindowPos(hwnd, IntPtr.Zero, x, y, widthPx, heightPx, SwpNoZOrder | SwpNoActivate);
            _placed = true;
        }
        finally
        {
            _placing = false;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_closing) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = MenuContent.NavigationTarget(e.Key, Keyboard.FocusedElement)?.Focus() == true;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
}
