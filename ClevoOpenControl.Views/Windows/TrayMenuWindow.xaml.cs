// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using Windows.System;
using Windows.UI.Core;

namespace ClevoOpenControl.Views;

public partial class TrayMenuWindow : Window
{
    public event EventHandler<PowerMode>? PowerModeRequested;
    public event EventHandler? ShowRequested;
    public event EventHandler? ExitRequested;

    private const uint MonitorDefaultToNearest = WindowsNative.MonitorDefaultToNearest;
    private const int MdtEffectiveDpi = WindowsNative.MdtEffectiveDpi;
    private const uint SwpNoZOrder = WindowsNative.SwpNoZOrder;
    private const uint SwpNoActivate = WindowsNative.SwpNoActivate;
    private const double MenuWidth = 233;
    private const double MenuBaseHeight = 140;
    private const double ModeRowHeight = 36;
    private const double ModeDividerHeight = 9;

    private int _anchorX;
    private int _anchorY;
    private bool _placed;
    private bool _placing;
    private bool _closing;
    private double _menuWidth = MenuWidth;
    private double _menuHeight = MenuBaseHeight;
    private Action? _afterClose;
    private XamlRoot? _xamlRoot;
    private double _lastRasterizationScale = 1.0;

    public TrayMenuWindow()
    {
        InitializeComponent();
        WindowHelper.Configure(this, MenuWidth, MenuBaseHeight, 0, 0,
            resizable: false, showInTaskbar: false, showMinimize: false, center: false, backdrop: false, border: false);
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = true;
        MenuContent.IsTabStop = true;
        MenuContent.PowerModeRequested += (_, mode) =>
            CloseThen(() => PowerModeRequested?.Invoke(this, mode));
        MenuContent.ShowRequested += (_, _) =>
            CloseThen(() => ShowRequested?.Invoke(this, EventArgs.Empty));
        MenuContent.ExitRequested += (_, _) =>
            CloseThen(() => ExitRequested?.Invoke(this, EventArgs.Empty));
        Activated += OnActivated;
        AppWindow.Closing += (_, _) => _closing = true;
        Closed += (_, _) =>
        {
            if (_xamlRoot is not null) _xamlRoot.Changed -= OnXamlRootChanged;
            _xamlRoot = null;
            var afterClose = _afterClose;
            _afterClose = null;
            if (afterClose is not null)
                DispatcherQueue.TryEnqueue(() =>
                {
                    try { afterClose(); }
                    catch (Exception ex) { AppEnvironment.Log("Tray menu action failed", ex); }
                });
        };
    }

    /// <summary>
    /// Runs a menu action only after the popup window has actually closed, so the popup
    /// cannot keep foreground/activation away from the main window or another dialog.
    /// </summary>
    private void CloseThen(Action action)
    {
        if (_closing) return;
        _closing = true;
        _afterClose = action;
        Close();
    }

    private void OnActivated(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState == WindowActivationState.Deactivated && !_closing)
        {
            _closing = true;
            Close();
        }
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
        MenuContent.Measure(new Windows.Foundation.Size(MenuWidth, double.PositiveInfinity));
        var desired = MenuContent.DesiredSize;
        _menuWidth = Math.Max(MenuWidth, desired.Width > 0 ? Math.Ceiling(desired.Width) : MenuWidth);
        _menuHeight = desired.Height > 0 ? Math.Ceiling(desired.Height) : MenuBaseHeight;
        WindowHelper.Resize(this, _menuWidth, _menuHeight);
        // Position both before and immediately after Show: WinUI can re-apply its stored
        // placement during Show, so the post-show call guarantees the tray anchor frame.
        PlaceAtAnchor();
        WindowHelper.Show(this);
        PlaceAtAnchor();
        MenuContent.Focus(FocusState.Programmatic);
        if (!_closing && modes.Count > 0) _ = ReadCurrentModeAsync();
    }

    private static bool IsTrayMode(PowerMode mode) =>
        mode is PowerMode.Quiet or PowerMode.Performance or PowerMode.Entertainment or PowerMode.PowerSaving;

    private async Task ReadCurrentModeAsync()
    {
        try
        {
            var mode = await Task.Run(() => AppServices.Hardware.TryGetPowerMode(out var value) ? (PowerMode?)value : null);
            if (!_closing && WindowHelper.IsShown(this)) MenuContent.SetCurrentMode(mode, AppServices.Loc);
        }
        catch (Exception ex) { AppEnvironment.Log("Tray mode query failed", ex); }
    }

    private void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        _xamlRoot = RootGrid.XamlRoot;
        if (_xamlRoot is null) return;
        _lastRasterizationScale = _xamlRoot.RasterizationScale;
        _xamlRoot.Changed += OnXamlRootChanged;
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (_closing) return;
        double scale = sender.RasterizationScale;
        if (Math.Abs(scale - _lastRasterizationScale) < 0.001) return;
        _lastRasterizationScale = scale;
        if (_placed) UiThread.Post(PlaceAtAnchor);
    }

    private void PlaceAtAnchor()
    {
        if (_placing || _closing) return;
        _placing = true;
        try
        {
            IntPtr hwnd = WindowHelper.GetHwnd(this);
            if (hwnd == IntPtr.Zero) return;

            double widthDip = _menuWidth;
            double heightDip = _menuHeight;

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
                var area = WindowHelper.GetWorkArea(this);
                double windowScale = WindowHelper.GetScale(this);
                work = new RECT
                {
                    Left = (int)Math.Round(area.X * windowScale),
                    Top = (int)Math.Round(area.Y * windowScale),
                    Right = (int)Math.Round((area.X + area.Width) * windowScale),
                    Bottom = (int)Math.Round((area.Y + area.Height) * windowScale),
                };
            }

            double scale = 1.0;
            if (monitor != IntPtr.Zero &&
                GetDpiForMonitor(monitor, MdtEffectiveDpi, out uint dpiX, out _) == 0 && dpiX > 0)
                scale = dpiX / 96.0;

            int widthPx = (int)Math.Ceiling(Math.Max(1, widthDip) * scale);
            int heightPx = (int)Math.Ceiling(Math.Max(1, heightDip) * scale);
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
            WindowHelper.ApplyBorderlessRegion(this);
            _placed = true;
        }
        finally
        {
            _placing = false;
        }
    }

    private void RootGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_closing) return;
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            _closing = true;
            Close();
        }
        else if (!IsModifierDown(VirtualKey.Control) && !IsModifierDown(VirtualKey.Menu) && !IsModifierDown(VirtualKey.Shift) &&
                 !IsModifierDown(VirtualKey.LeftWindows) && !IsModifierDown(VirtualKey.RightWindows))
        {
            var target = MenuContent.NavigationTarget(e.Key, FocusManager.GetFocusedElement());
            if (target is not null) e.Handled = target.Focus(FocusState.Programmatic);
        }
    }

    private static bool IsModifierDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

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
