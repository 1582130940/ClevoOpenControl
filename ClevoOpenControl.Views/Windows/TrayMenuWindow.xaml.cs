// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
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

    private PowerMode _mode = PowerMode.Entertainment;
    private int _anchorX;
    private int _anchorY;
    private bool _placed;
    private bool _placing;
    private bool _closing;

    public TrayMenuWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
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

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        RefreshTexts();
        RefreshState();
    }

    /// <summary>
    /// Places the popup next to the tray icon on the monitor that owns the click point and
    /// scales it using that monitor's DPI. Using the physical cursor position avoids falling
    /// back to the primary work area after switching displays or changing display settings.
    /// </summary>
    public void ShowAt(double screenX, double screenY)
    {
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
    }

    private void OnDpiChanged(object? sender, DpiChangedEventArgs e)
    {
        if (!_placed) return;
        Dispatcher.BeginInvoke(PlaceAtAnchor, DispatcherPriority.Loaded);
    }

    private void PlaceAtAnchor()
    {
        if (_placing) return;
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

    private void RefreshTexts()
    {
        var loc = AppServices.Loc;
        var caps = AppServices.Hardware.Capabilities;
        HeaderTitle.Text = loc["App.Name"];
        HeaderVersion.Text = AppEnvironment.VersionOnly;
        HeaderModel.Text = string.IsNullOrWhiteSpace(caps.Model) ? loc["Common.Dash"] : caps.Model;
        ModeHeader.Text = loc["Tray.SwitchMode"];
        ShowText.Text = loc["Tray.Show"];
        ExitText.Text = loc["Tray.Exit"];
    }

    private void RefreshState()
    {
        try { _mode = AppServices.Hardware.GetPowerMode(); }
        catch { }
        BuildModeRows();
    }

    private void BuildModeRows()
    {
        ModePanel.Children.Clear();
        // Only list the power modes the firmware actually exposes (same list as F3 and the
        // dashboard selector); append the current mode if the capability packet is unreadable.
        var modes = AppServices.Hardware.GetAvailablePowerModes().ToList();
        if (modes.Count == 0 || !modes.Contains(_mode)) modes.Add(_mode);
        foreach (var mode in modes)
        {
            var captured = mode;
            var row = CreateRow(AppServices.Loc[$"Mode.{mode}"], _mode == mode);
            row.MouseLeftButtonUp += (_, _) =>
            {
                PowerModeRequested?.Invoke(this, captured);
                Close();
            };
            ModePanel.Children.Add(row);
        }
    }

    private Border CreateRow(string text, bool selected)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(19) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var check = new TextBlock
        {
            Text = "\uE73E",
            FontFamily = new FontFamily("Segoe Fluent Icons,Segoe MDL2 Assets"),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = selected ? 1 : 0,
        };
        check.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
        var label = new TextBlock
        {
            Text = text,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        Grid.SetColumn(label, 1);
        grid.Children.Add(check);
        grid.Children.Add(label);
        return new Border
        {
            Child = grid,
            CornerRadius = this.FindResource("ControlCornerRadius") is CornerRadius radius ? radius : new CornerRadius(4),
            Padding = new Thickness(8, 6, 8, 6),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Style = (Style)FindResource("TrayRowStyle"),
        };
    }

    private void ShowRow_Click(object sender, MouseButtonEventArgs e)
    {
        ShowRequested?.Invoke(this, EventArgs.Empty);
        Close();
    }

    private void ExitRow_Click(object sender, MouseButtonEventArgs e)
    {
        Close();
        ExitRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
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
