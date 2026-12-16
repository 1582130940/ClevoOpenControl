// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Runtime.InteropServices;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Views;

using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace ClevoOpenControl;

public partial class MainWindow : FluentWindow
{
    private readonly DashboardPage _dashboardPage = new();
    private readonly CoolingPage _coolingPage = new();
    private readonly PowerPage _powerPage = new();
    private readonly LightingPage _lightingPage = new();
    private readonly BatteryPage _batteryPage = new();
    private readonly FnPage _fnPage = new();
    private readonly SettingsPage _settingsPage = new();
    private readonly AboutPage _aboutPage = new();
    private string _currentTag = "dashboard";
    private bool _initialized;
    private bool _reallyClose;

    private bool _initialCentered;

    public MainWindow()
    {
        InitializeComponent();
        var workArea = SystemParameters.WorkArea;
        Width = Math.Min(Width, Math.Max(MinWidth, workArea.Width - 24));
        Height = Math.Min(Height, Math.Max(MinHeight, workArea.Height - 24));
        Loaded += (_, _) =>
        {
            if (_initialCentered) return;
            _initialCentered = true;
            CenterOnCurrentMonitor();
        };
        StateChanged += (_, _) => UpdateWindowStateVisuals();
        LocalizationService.Instance.LanguageChanged += (_, _) => ApplyLanguage();
    }

    public void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        ApplyCapabilities();
        ApplyLanguage();
        UpdateWindowStateVisuals();
        TitleVersion.Text = AppEnvironment.VersionDisplay;
        Title = $"{AppEnvironment.AppName} {AppEnvironment.VersionDisplay}";
        ThemeService.Apply(AppServices.Settings.Current.Theme, this);

        AppServices.Telemetry.Updated += OnTelemetryUpdated;
        _dashboardPage.UpdateTelemetry(AppServices.Telemetry.Current);
        NavList.SelectedItem = NavDashboard;
        Navigate("dashboard");
    }

    private void ApplyCapabilities()
    {
        var caps = AppServices.Hardware.Capabilities;
        ModelText.Text = string.IsNullOrWhiteSpace(caps.Model) ? "Unknown" : caps.Model;
        NavCooling.Visibility = (caps.HasFanControl || caps.HasNoiselessMode) ? Visibility.Visible : Visibility.Collapsed;
        NavPower.Visibility = caps.HasPowerControls ? Visibility.Visible : Visibility.Collapsed;
        NavLighting.Visibility = (caps.HasKeyboardLed || caps.HasLightBar) ? Visibility.Visible : Visibility.Collapsed;
        NavBattery.Visibility = caps.HasBattery ? Visibility.Visible : Visibility.Collapsed;
        NavFn.Visibility = (caps.HasFnHotkeys || AppEnvironment.IsSafeMode) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        NavDashboardText.Text = loc["Nav.Dashboard"];
        NavCoolingText.Text = loc["Nav.Cooling"];
        NavPowerText.Text = loc["Nav.Power"];
        NavLightingText.Text = loc["Nav.Lighting"];
        NavBatteryText.Text = loc["Nav.Battery"];
        NavFnText.Text = loc["Nav.Fn"];
        NavSettingsText.Text = loc["Nav.Settings"];
        NavAboutText.Text = loc["Nav.About"];
        NavDashboard.ToolTip = loc["Nav.Dashboard"];
        NavCooling.ToolTip = loc["Nav.Cooling"];
        NavPower.ToolTip = loc["Nav.Power"];
        NavLighting.ToolTip = loc["Nav.Lighting"];
        NavBattery.ToolTip = loc["Nav.Battery"];
        NavFn.ToolTip = loc["Nav.Fn"];
        NavSettings.ToolTip = loc["Nav.Settings"];
        NavAbout.ToolTip = loc["Nav.About"];
        ModelPill.ToolTip = loc["SysInfo.Tooltip"];
        UpdateWindowStateVisuals();
        _dashboardPage.ApplyLanguage();
        _coolingPage.ApplyLanguage();
        _powerPage.ApplyLanguage();
        _lightingPage.ApplyLanguage();
        _batteryPage.ApplyLanguage();
        _fnPage.ApplyLanguage();
        _settingsPage.ApplyLanguage();
        _aboutPage.ApplyLanguage();
    }

    // -----------------------------------------------------------------
    // Custom WPF title bar
    // -----------------------------------------------------------------
    private void ModelPill_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        try
        {
            new SystemInfoWindow().ShowForOwner(this);
        }
        catch (Exception ex) { AppEnvironment.Log("System info window failed", ex); }
    }

    private void TitleBarHost_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { /* drag canceled */ }
        }
    }

    private void TitleBarHost_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        try
        {
            var point = PointToScreen(e.GetPosition(this));
            SystemCommands.ShowSystemMenu(this, point);
        }
        catch { }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
        AppEnvironment.TrimWorkingSet();
    }

    private void MaximizeButton_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void UpdateWindowStateVisuals()
    {
        bool maximized = WindowState == WindowState.Maximized;
        MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        var loc = AppServices.Loc;
        MinimizeButton.ToolTip = loc["Window.Minimize"];
        MaximizeButton.ToolTip = maximized ? loc["Window.Restore"] : loc["Window.Maximize"];
        CloseButton.ToolTip = loc["Window.Close"];
    }

    // -----------------------------------------------------------------
    // Sidebar navigation
    // -----------------------------------------------------------------
    private void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NavList.SelectedItem is ListBoxItem { Tag: string tag }) Navigate(tag);
    }

    private void Navigate(string tag)
    {
        _currentTag = tag;
        UserControl page = tag switch
        {
            "cooling" => _coolingPage,
            "power" => _powerPage,
            "lighting" => _lightingPage,
            "battery" => _batteryPage,
            "fn" => _fnPage,
            "settings" => _settingsPage,
            "about" => _aboutPage,
            _ => _dashboardPage,
        };
        PageHost.Content = page;
        switch (page)
        {
            case DashboardPage p: p.OnNavigatedTo(); break;
            case CoolingPage p: p.OnNavigatedTo(); break;
            case PowerPage p: p.OnNavigatedTo(); break;
            case LightingPage p: p.OnNavigatedTo(); break;
            case BatteryPage p: p.OnNavigatedTo(); break;
            case FnPage p: p.OnNavigatedTo(); break;
            case SettingsPage p: p.OnNavigatedTo(); break;
            case AboutPage p: p.OnNavigatedTo(); break;
        }
        var item = NavList.Items.OfType<ListBoxItem>().FirstOrDefault(i => (string?)i.Tag == tag);
        if (item is not null && !ReferenceEquals(NavList.SelectedItem, item)) NavList.SelectedItem = item;
    }

    private void OnTelemetryUpdated(object? sender, TelemetrySnapshot snapshot)
    {
        Dispatcher.BeginInvoke(() => _dashboardPage.UpdateTelemetry(snapshot));
    }

    public void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void OnPowerModeChangedExternally(PowerMode mode)
    {
        Dispatcher.BeginInvoke(() => _dashboardPage.RefreshPowerModeFromHardware(mode));
    }

    /// <summary>Centers the window in the work area of the monitor it is on, clamping to fit.</summary>
    private void CenterOnCurrentMonitor()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            if (monitor == IntPtr.Zero) return;
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(monitor, ref info)) return;
            if (!GetWindowRect(hwnd, out var rect)) return;
            int width = rect.Right - rect.Left;
            int height = rect.Bottom - rect.Top;
            int workLeft = info.rcWork.Left;
            int workTop = info.rcWork.Top;
            int workWidth = info.rcWork.Right - info.rcWork.Left;
            int workHeight = info.rcWork.Bottom - info.rcWork.Top;
            int maxWidth = Math.Max(640, workWidth - 24);
            int maxHeight = Math.Max(480, workHeight - 24);
            if (width > maxWidth || height > maxHeight)
            {
                width = Math.Min(width, maxWidth);
                height = Math.Min(height, maxHeight);
                SetWindowPos(hwnd, IntPtr.Zero, 0, 0, width, height, SwpNoMove | SwpNoZOrder | SwpNoActivate);
            }
            int left = workLeft + (workWidth - width) / 2;
            int top = workTop + (workHeight - height) / 2;
            SetWindowPos(hwnd, IntPtr.Zero, left, top, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
        }
        catch { }
    }

    private const uint MonitorDefaultToNearest = 2;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_reallyClose)
        {
            e.Cancel = true;
            Hide();
            AppServices.Tray?.ShowBalloon(AppEnvironment.AppName, AppServices.Loc["Tray.Show"]);
            AppEnvironment.TrimWorkingSet();
            return;
        }
        base.OnClosing(e);
    }

    public void CloseForExit()
    {
        _reallyClose = true;
        Close();
    }

    public void PrepareExit() => _reallyClose = true;
}
