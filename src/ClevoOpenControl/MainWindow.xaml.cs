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
    private readonly FanPage _fanPage = new();
    private readonly LightingPage _lightingPage = new();
    private readonly BatteryPage _batteryPage = new();
    private readonly SettingsPage _settingsPage = new();
    private readonly AboutPage _aboutPage = new();
    private string _currentTag = "dashboard";
    private bool _initialized;
    private bool _reallyClose;
    private bool _sidebarCollapsed;

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => FitToWorkArea();
        StateChanged += (_, _) => UpdateWindowStateVisuals();
        LocalizationService.Instance.LanguageChanged += (_, _) => ApplyLanguage();
    }

    public void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        _sidebarCollapsed = AppServices.Settings.Current.SidebarCollapsed;
        ApplyCapabilities();
        ApplyLanguage();
        ApplySidebarState();
        UpdateWindowStateVisuals();
        TitleVersion.Text = AppEnvironment.VersionDisplay;
        Title = $"{AppEnvironment.AppName} {AppEnvironment.VersionDisplay}";
        ThemeService.Apply(AppServices.Settings.Current.Theme, this);

        AppServices.Telemetry.Updated += OnTelemetryUpdated;
        _dashboardPage.UpdateTelemetry(AppServices.Telemetry.Current);
        Navigate("dashboard");
    }

    private void ApplyCapabilities()
    {
        var caps = AppServices.Hardware.Capabilities;
        ModelText.Text = string.IsNullOrWhiteSpace(caps.Model) ? "Unknown" : caps.Model;
        NavFan.Visibility = (caps.HasFanControl || caps.HasPl1Pl2) ? Visibility.Visible : Visibility.Collapsed;
        NavLighting.Visibility = (caps.HasKeyboardLed || caps.HasLightBar) ? Visibility.Visible : Visibility.Collapsed;
        NavBattery.Visibility = caps.HasBattery ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        NavDashboardText.Text = loc["Nav.Dashboard"];
        NavFanText.Text = loc["Nav.Fan"];
        NavLightingText.Text = loc["Nav.Lighting"];
        NavBatteryText.Text = loc["Nav.Battery"];
        NavSettingsText.Text = loc["Nav.Settings"];
        NavAboutText.Text = loc["Nav.About"];
        NavDashboard.ToolTip = loc["Nav.Dashboard"];
        NavFan.ToolTip = loc["Nav.Fan"];
        NavLighting.ToolTip = loc["Nav.Lighting"];
        NavBattery.ToolTip = loc["Nav.Battery"];
        NavSettings.ToolTip = loc["Nav.Settings"];
        NavAbout.ToolTip = loc["Nav.About"];
        SidebarToggleButton.ToolTip = loc["Nav.CollapseSidebar"];
        UpdateWindowStateVisuals();
        _dashboardPage.ApplyLanguage();
        _fanPage.ApplyLanguage();
        _lightingPage.ApplyLanguage();
        _batteryPage.ApplyLanguage();
        _settingsPage.ApplyLanguage();
        _aboutPage.ApplyLanguage();
    }

    // -----------------------------------------------------------------
    // Custom WPF title bar
    // -----------------------------------------------------------------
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

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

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
    private void SidebarToggleButton_Click(object sender, RoutedEventArgs e)
    {
        _sidebarCollapsed = !_sidebarCollapsed;
        AppServices.Settings.Current.SidebarCollapsed = _sidebarCollapsed;
        AppServices.Settings.Save();
        ApplySidebarState();
    }

    public void ApplySidebarState()
    {
        SidebarColumn.Width = new GridLength(_sidebarCollapsed ? 60 : 200);
        SidebarToggleIcon.Text = _sidebarCollapsed ? "\uE76C" : "\uE76B";
        SidebarToggleButton.HorizontalAlignment = _sidebarCollapsed ? HorizontalAlignment.Center : HorizontalAlignment.Right;

        var labelVisibility = _sidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;
        NavDashboardText.Visibility = labelVisibility;
        NavFanText.Visibility = labelVisibility;
        NavLightingText.Visibility = labelVisibility;
        NavBatteryText.Visibility = labelVisibility;
        NavSettingsText.Visibility = labelVisibility;
        NavAboutText.Visibility = labelVisibility;
        foreach (var item in new[] { NavDashboard, NavFan, NavLighting, NavBattery, NavSettings, NavAbout })
        {
            if (item.Content is StackPanel panel)
                panel.HorizontalAlignment = _sidebarCollapsed ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        }
    }

    private void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NavList.SelectedItem is ListBoxItem { Tag: string tag }) Navigate(tag);
    }

    private void Navigate(string tag)
    {
        _currentTag = tag;
        UserControl page = tag switch
        {
            "fan" => _fanPage,
            "lighting" => _lightingPage,
            "battery" => _batteryPage,
            "settings" => _settingsPage,
            "about" => _aboutPage,
            _ => _dashboardPage,
        };
        PageHost.Content = page;
        switch (page)
        {
            case DashboardPage p: p.OnNavigatedTo(); break;
            case FanPage p: p.OnNavigatedTo(); break;
            case LightingPage p: p.OnNavigatedTo(); break;
            case BatteryPage p: p.OnNavigatedTo(); break;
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

    private void FitToWorkArea()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var monitor = MonitorFromWindow(hwnd, 2); // MONITOR_DEFAULTTONEAREST
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return;
            uint dpi = GetDpiForWindow(hwnd);
            double scale = dpi > 0 ? dpi / 96.0 : 1.0;
            double workW = (info.rcWork.Right - info.rcWork.Left) / scale;
            double workH = (info.rcWork.Bottom - info.rcWork.Top) / scale;
            Width = Math.Min(Width, Math.Max(MinWidth, workW - 16));
            Height = Math.Min(Height, Math.Max(MinHeight, workH - 16));
            Left = info.rcWork.Left / scale + Math.Max(0, (workW - Width) / 2);
            Top = info.rcWork.Top / scale + Math.Max(0, (workH - Height) / 2);
        }
        catch { }
    }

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
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_reallyClose)
        {
            e.Cancel = true;
            Hide();
            AppServices.Tray?.ShowBalloon(AppEnvironment.AppName, AppServices.Loc["Tray.Show"]);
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
