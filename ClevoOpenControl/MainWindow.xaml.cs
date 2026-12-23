// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Views;

namespace ClevoOpenControl;

public partial class MainWindow : Window, IShellWindow
{
    public Window OwnerWindow => this;

    private DashboardPage? _dashboardPage;
    private CoolingPage? _coolingPage;
    private PowerPage? _powerPage;
    private LightingPage? _lightingPage;
    private TemperaturePage? _temperaturePage;
    private BatteryPage? _batteryPage;
    private MiscPage? _miscPage;
    private SettingsPage? _settingsPage;
    private AboutPage? _aboutPage;
    private DashboardPage Dashboard => Ensure(ref _dashboardPage);
    private CoolingPage Cooling => Ensure(ref _coolingPage);
    private PowerPage Power => Ensure(ref _powerPage);
    private LightingPage Lighting => Ensure(ref _lightingPage);
    private TemperaturePage Temperature => Ensure(ref _temperaturePage);
    private BatteryPage Battery => Ensure(ref _batteryPage);
    private MiscPage Misc => Ensure(ref _miscPage);
    private SettingsPage Settings => Ensure(ref _settingsPage);
    private AboutPage About => Ensure(ref _aboutPage);

    private static T Ensure<T>(ref T? field) where T : UserControl, new()
    {
        if (field is null)
        {
            var page = new T();
            switch (page)
            {
                case DashboardPage p: p.ApplyLanguage(); break;
                case CoolingPage p: p.ApplyLanguage(); break;
                case PowerPage p: p.ApplyLanguage(); break;
                case LightingPage p: p.ApplyLanguage(); break;
                case TemperaturePage p: p.ApplyLanguage(); break;
                case BatteryPage p: p.ApplyLanguage(); break;
                case MiscPage p: p.ApplyLanguage(); break;
                case SettingsPage p: p.ApplyLanguage(); break;
                case AboutPage p: p.ApplyLanguage(); break;
            }
            field = page;
        }
        return field;
    }

    private string _currentTag = "dashboard";
    private bool _initialized;
    private bool _reallyClose;
    private readonly DispatcherTimer _ccWatchTimer;
    private string _lastCcWarningKey = string.Empty;
    private string _updateVersion = string.Empty;
    private string _updateTitle = string.Empty;
    private string _updateUrl = AppEnvironment.ReleaseUrl;

    private bool _initialCentered;
    private bool _placementRestored;
    private bool _lastMaximized;
    private bool _fittedOnLoad;
    private Size? _autoFitSize;
    private double _preferredHeight = 936;
    private double _minWidth = 1061;
    private double _minHeight = 582;
    private long _lastTitleClickTicks;
    private Point _lastTitlePoint;
    private const double DefaultWidth = 1123;
    private const double DefaultHeight = 936;
    private const double TitleBarHeight = 48;
    private const double MinimumContentHeight = 582;

    public MainWindow()
    {
        InitializeComponent();
        PageHost.IsTabStop = false;
        WindowHelper.Configure(this, DefaultWidth, DefaultHeight, 1061, 582,
            resizable: true, showInTaskbar: true, showMinimize: true, center: true, backdrop: true, border: true);
        var workArea = WindowHelper.GetWorkArea(this);
        double maxWidth = Math.Max(640, workArea.Width - 24);
        double maxHeight = Math.Max(480, workArea.Height - 24);
        _minWidth = Math.Min(1061, maxWidth);
        _minHeight = Math.Min(582, maxHeight);
        WindowHelper.SetMinSize(this, _minWidth, _minHeight);
        WindowHelper.Resize(this, Math.Min(DefaultWidth, maxWidth), Math.Min(DefaultHeight, maxHeight));
        WindowHelper.CenterOnScreen(this);

        _ccWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _ccWatchTimer.Tick += (_, _) => RefreshCcWarningState();
        RootGrid.Loaded += (_, _) =>
        {
            if (!_fittedOnLoad)
            {
                _fittedOnLoad = true;
                ApplyPreferredHeight(force: true);
            }
            if (_initialCentered) return;
            _initialCentered = true;
            CenterOnCurrentMonitor();
        };
        Closed += (_, _) =>
        {
            _ccWatchTimer.Stop();
            LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
            SystemEventService.SessionEnding -= OnSessionEnding;
            AppWindow.Changed -= OnAppWindowChanged;
        };
        try
        {
            SystemEventService.EnsureStarted();
            SystemEventService.SessionEnding += OnSessionEnding;
        }
        catch { }
        AppWindow.Changed += OnAppWindowChanged;
        AppWindow.Closing += OnAppWindowClosing;
        ThemeService.ThemeApplied += (_, _) => UpdateThemeVisuals();
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => ApplyLanguage();

    private void OnSessionEnding(object? sender, EventArgs e) =>
        UiThread.Post(() => (Application.Current as App)?.RequestExit());

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!args.DidVisibilityChange && !args.DidPresenterChange) return;
        if (!WindowHelper.IsMinimized(this)) _lastMaximized = WindowHelper.IsMaximized(this);
        UpdateWindowStateVisuals();
        UpdateCcWatchTimer();
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_reallyClose) return;
        if (AppServices.Settings.Current.CloseToTray)
        {
            args.Cancel = true;
            WindowHelper.Hide(this);
            AppServices.Tray?.ShowBalloon(AppServices.Loc["App.Name"], AppServices.Loc["Tray.Show"]);
            return;
        }
        args.Cancel = true;
        UiThread.Post(() => (Application.Current as App)?.RequestExit());
    }

    public void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        ApplyCapabilities();
        ApplyLanguage();
        UpdateWindowStateVisuals();
        TitleVersion.Text = AppEnvironment.VersionDisplay;
        Title = AppEnvironment.AppName;
        ThemeService.Apply(AppServices.Settings.Current.Theme, this);
        UpdateThemeVisuals();
        UpdateCcWatchTimer();

        AppServices.Telemetry.Updated += OnTelemetryUpdated;
        AppServices.Hardware.CapabilitiesChanged -= OnHardwareCapabilitiesChanged;
        AppServices.Hardware.CapabilitiesChanged += OnHardwareCapabilitiesChanged;
        Closed += (_, _) => AppServices.Hardware.CapabilitiesChanged -= OnHardwareCapabilitiesChanged;
        var snapshot = AppServices.Telemetry.Current;
        Dashboard.UpdateTelemetry(snapshot);
        _awaitingTelemetryFit = !HasUsageReading(snapshot);
        NavList.SelectedItem = NavDashboard;
        if (PageHost.Content is null) Navigate("dashboard");
    }

    private void OnHardwareCapabilitiesChanged(object? sender, EventArgs e)
    {
        if (!UiThread.HasAccess) { UiThread.Post(ApplyCapabilities); return; }
        ApplyCapabilities();
    }

    private void ApplyCapabilities()
    {
        var caps = AppServices.Hardware.Capabilities;
        UpdateModelDisplay(caps.Model);
        NavCooling.Visibility = (caps.HasFanControl || caps.HasNoiselessMode) ? Visibility.Visible : Visibility.Collapsed;
        NavPower.Visibility = (caps.HasPowerControls || caps.HasPowerReadings || WindowsGraphicsSettingsService.IsSupported || caps.HasCoreUnparkControl)
            ? Visibility.Visible : Visibility.Collapsed;
        NavLighting.Visibility = (caps.HasKeyboardLed || caps.HasLightBar) ? Visibility.Visible : Visibility.Collapsed;
        bool hasTemperatures = caps.HasCpuTemperature || caps.HasGpuTemperature || caps.HasPchTemperature ||
                               caps.HasMemoryTemperature || caps.HasDiskTemperature ||
                               caps.HasDiscreteGpu || caps.HasIntegratedGpu || (caps.HasFanControl && (caps.HasCpuFan || caps.HasGpuFan));
        NavTemperature.Visibility = hasTemperatures ? Visibility.Visible : Visibility.Collapsed;
        NavBattery.Visibility = caps.HasBattery ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyLanguage()
    {
        _autoFitSize = null;
        var loc = AppServices.Loc;
        var caps = AppServices.Hardware.Capabilities;
        UpdateModelDisplay(caps.Model);
        TitleAppName.Text = loc["App.Name"];
        TitleAltName.Text = loc["Title.AltName"];
        TitleVersion.Text = AppEnvironment.VersionDisplay;
        Title = AppEnvironment.AppName;
        ToolTipService.SetToolTip(CcWarningButton, loc["CcWarning.Tip"]);
        UpdateThemeVisuals();
        NavDashboardText.Text = loc["Nav.Dashboard"];
        NavCoolingText.Text = loc["Nav.Cooling"];
        NavPowerText.Text = loc["Nav.Power"];
        NavLightingText.Text = loc["Nav.Lighting"];
        NavTemperatureText.Text = loc["Nav.Temperature"];
        NavBatteryText.Text = loc["Nav.Battery"];
        NavMiscText.Text = loc["Nav.Misc"];
        NavSettingsText.Text = loc["Nav.Settings"];
        NavAboutText.Text = loc["Nav.About"];
        ToolTipService.SetToolTip(NavDashboard, loc["Nav.Dashboard"]);
        ToolTipService.SetToolTip(NavCooling, loc["Nav.Cooling"]);
        ToolTipService.SetToolTip(NavPower, loc["Nav.Power"]);
        ToolTipService.SetToolTip(NavLighting, loc["Nav.Lighting"]);
        ToolTipService.SetToolTip(NavTemperature, loc["Nav.Temperature"]);
        ToolTipService.SetToolTip(NavBattery, loc["Nav.Battery"]);
        ToolTipService.SetToolTip(NavMisc, loc["Nav.Misc"]);
        ToolTipService.SetToolTip(NavSettings, loc["Nav.Settings"]);
        ToolTipService.SetToolTip(NavAbout, loc["Nav.About"]);
        UpdateWindowStateVisuals();
        _dashboardPage?.ApplyLanguage();
        _coolingPage?.ApplyLanguage();
        _powerPage?.ApplyLanguage();
        _lightingPage?.ApplyLanguage();
        _temperaturePage?.ApplyLanguage();
        _batteryPage?.ApplyLanguage();
        _miscPage?.ApplyLanguage();
        _settingsPage?.ApplyLanguage();
        _aboutPage?.ApplyLanguage();
        RefreshUpdateBannerText();
    }

    /// <summary>Shows the non-modal update banner above the current page.</summary>
    public void ShowUpdateAvailable(string version, string? title, string? url)
    {
        if (!UiThread.HasAccess)
        {
            UiThread.Post(() => ShowUpdateAvailable(version, title, url));
            return;
        }
        _updateVersion = version;
        _updateTitle = title ?? string.Empty;
        _updateUrl = AppEnvironment.ResolveReleaseUrl(url, null);
        RefreshUpdateBannerText();
        UpdateBanner.Visibility = Visibility.Visible;
        RefreshContentHeight();
    }

    public void HideUpdateBanner()
    {
        if (!UiThread.HasAccess)
        {
            UiThread.Post(HideUpdateBanner);
            return;
        }
        UpdateBanner.Visibility = Visibility.Collapsed;
        RefreshContentHeight();
    }

    private void RefreshUpdateBannerText()
    {
        if (UpdateBanner is null || string.IsNullOrWhiteSpace(_updateVersion)) return;
        var loc = AppServices.Loc;
        UpdateBannerTitle.Text = string.Format(loc["Update.Banner.Title"], _updateVersion);
        UpdateBannerMessage.Text = string.IsNullOrWhiteSpace(_updateTitle)
            ? loc["Update.Banner.Message"]
            : _updateTitle;
        UpdateBannerOpenButton.Content = loc["Update.Banner.Open"];
        UpdateBannerCloseButton.Content = loc["Update.Banner.Dismiss"];
    }

    private void UpdateBannerOpen_Click(object sender, RoutedEventArgs e) =>
        AppEnvironment.OpenUrl(_updateUrl);

    private void UpdateBannerClose_Click(object sender, RoutedEventArgs e)
    {
        UpdateBanner.Visibility = Visibility.Collapsed;
        RefreshContentHeight();
    }

    // -----------------------------------------------------------------
    // Custom title bar
    // -----------------------------------------------------------------
    private void UpdateModelDisplay(string? model)
    {
        var loc = AppServices.Loc;
        bool known = !string.IsNullOrWhiteSpace(model);
        ModelText.Text = known ? model! : loc["Common.Unknown"];
        ToolTipService.SetToolTip(ModelPill, known ? $"{loc["SysInfo.Tooltip"]} · {model}" : loc["SysInfo.Tooltip"]);
    }

    private void ModelPill_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            new SystemInfoWindow().ShowForOwner(this);
        }
        catch (Exception ex) { AppEnvironment.Log("System info window failed", ex); }
    }

    private void TitleBarHost_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource as DependencyObject)) return;
        var point = e.GetCurrentPoint(TitleBarHost);
        if (!point.Properties.IsLeftButtonPressed) return;
        long now = Environment.TickCount64;
        bool doubleClick = now - _lastTitleClickTicks < 400 &&
                           Math.Abs(point.Position.X - _lastTitlePoint.X) < 6 &&
                           Math.Abs(point.Position.Y - _lastTitlePoint.Y) < 6;
        _lastTitleClickTicks = doubleClick ? 0 : now;
        _lastTitlePoint = point.Position;
        if (doubleClick)
        {
            e.Handled = true;
            WindowHelper.ToggleMaximize(this);
            return;
        }
        e.Handled = true;
        WindowHelper.DragMove(this);
    }

    private void TitleBarHost_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource as DependencyObject)) return;
        e.Handled = true;
        WindowHelper.ShowSystemMenu(this);
    }

    private static bool IsInsideButton(DependencyObject? node)
    {
        while (node is not null)
        {
            if (node is ButtonBase) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    // -----------------------------------------------------------------
    // Theme switch (title bar) and Control Center warning indicator
    // -----------------------------------------------------------------
    private static ThemePreference NextTheme(ThemePreference current) => current switch
    {
        ThemePreference.System => ThemePreference.Dark,
        ThemePreference.Dark => ThemePreference.Light,
        _ => ThemePreference.System,
    };

    private void ThemeButton_Click(object sender, RoutedEventArgs e)
    {
        var next = NextTheme(AppServices.Settings.Current.Theme);
        if (!AppServices.Settings.Update(s => s.Theme = next))
        {
            FluentDialog.Warn(AppServices.Loc["Settings.SaveFailed"]);
            return;
        }
        ThemeService.Apply(next, this);
        UpdateThemeVisuals();
    }

    private void UpdateThemeVisuals()
    {
        if (ThemeButton is null) return;
        var loc = AppServices.Loc;
        var pref = AppServices.Settings.Current.Theme;
        ThemeButton.Content = pref switch
        {
            ThemePreference.Dark => "\uE708",
            ThemePreference.Light => "\uE706",
            _ => "\uE790",
        };
        string label = pref switch
        {
            ThemePreference.Dark => loc["Settings.Theme.Dark"],
            ThemePreference.Light => loc["Settings.Theme.Light"],
            _ => loc["Settings.Theme.System"],
        };
        ToolTipService.SetToolTip(ThemeButton, string.Format(loc["Theme.SwitchTooltip"], label));
    }

    private bool _ccWatchRunning;

    private void UpdateCcWatchTimer()
    {
        if (AppEnvironment.IsSafeMode) { _ccWatchTimer.Stop(); return; }
        bool visible = Visible && !WindowHelper.IsMinimized(this);
        if (visible)
        {
            if (!_ccWatchTimer.IsEnabled) _ccWatchTimer.Start();
            RefreshCcWarningState();
        }
        else _ccWatchTimer.Stop();
    }

    private async void RefreshCcWarningState()
    {
        if (AppEnvironment.IsSafeMode || _ccWatchRunning) return;
        _ccWatchRunning = true;
        try
        {
            var (running, error) = await Task.Run(() =>
            {
                var names = AppServices.CcCleanup.GetRunningCcProcessNames(out var result);
                return (names, result.Errors.Count == 0 ? null : string.Join("; ", result.Errors));
            });
            bool shield = AppServices.Settings.Current.CcShieldEnabled;
            string key = string.Join(",", running.OrderBy(n => n, StringComparer.OrdinalIgnoreCase)) + "|" + shield + "|" + error;
            if (key == _lastCcWarningKey) return;
            _lastCcWarningKey = key;
            if (error is not null) AppEnvironment.Log("CC process scan: " + error);
            ToolTipService.SetToolTip(CcWarningButton, AppServices.Loc[error is null ? "CcWarning.Tip" : "CcWarning.ScanFailed"]);
            CcWarningButton.Visibility = running.Count > 0 || error is not null ? Visibility.Visible : Visibility.Collapsed;
            _dashboardPage?.SetCcWarning(running.Count > 0, running.ToArray(), shield, error);
            RefreshContentHeight();
        }
        catch (Exception ex) { AppEnvironment.Log("CC process scan failed", ex); }
        finally { _ccWatchRunning = false; }
    }

    private ListBoxItem? FindNavItem(string tag)
    {
        foreach (var entry in NavList.Items)
            if (entry is ListBoxItem item && (string?)item.Tag == tag) return item;
        return null;
    }

    private void CcWarningButton_Click(object sender, RoutedEventArgs e)
    {
        var item = FindNavItem("settings");
        if (item is not null) NavList.SelectedItem = item;
        else Navigate("settings");
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowHelper.Minimize(this);

    private void MaximizeButton_Click(object sender, RoutedEventArgs e) => WindowHelper.ToggleMaximize(this);

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void UpdateWindowStateVisuals()
    {
        bool maximized = WindowHelper.IsMaximized(this);
        MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        var loc = AppServices.Loc;
        ToolTipService.SetToolTip(MinimizeButton, loc["Window.Minimize"]);
        ToolTipService.SetToolTip(MaximizeButton, maximized ? loc["Window.Restore"] : loc["Window.Maximize"]);
        ToolTipService.SetToolTip(CloseButton, loc["Window.Close"]);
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
            "cooling" => Cooling,
            "power" => Power,
            "lighting" => Lighting,
            "temperature" => Temperature,
            "battery" => Battery,
            "misc" => Misc,
            "settings" => Settings,
            "about" => About,
            _ => Dashboard,
        };
        PageHost.Content = page;
        switch (page)
        {
            case DashboardPage p: p.OnNavigatedTo(); break;
            case CoolingPage p: p.OnNavigatedTo(); break;
            case PowerPage p: p.OnNavigatedTo(); break;
            case LightingPage p: p.OnNavigatedTo(); break;
            case TemperaturePage p: p.OnNavigatedTo(); break;
            case BatteryPage p: p.OnNavigatedTo(); break;
            case MiscPage p: p.OnNavigatedTo(); break;
            case SettingsPage p: p.OnNavigatedTo(); break;
            case AboutPage p: p.OnNavigatedTo(); break;
        }
        var item = FindNavItem(tag);
        if (item is not null && !ReferenceEquals(NavList.SelectedItem, item)) NavList.SelectedItem = item;
    }

    private bool _awaitingTelemetryFit;

    private static bool HasUsageReading(TelemetrySnapshot snapshot) =>
        snapshot.CpuUsagePercent is not null || snapshot.MemoryUsagePercent is not null;

    private void OnTelemetryUpdated(object? sender, TelemetrySnapshot snapshot)
    {
        UiThread.Post(() =>
        {
            bool firstReading = _awaitingTelemetryFit && HasUsageReading(snapshot);
            if (firstReading) _awaitingTelemetryFit = false;

            if (ReferenceEquals(PageHost.Content, _dashboardPage))
            {
                _dashboardPage?.UpdateTelemetry(snapshot);
                if (firstReading) RefreshContentHeight();
            }
            else if (ReferenceEquals(PageHost.Content, _coolingPage))
            {
                _coolingPage?.ShowFanReadings(snapshot.FanReadings);
            }
            else if (ReferenceEquals(PageHost.Content, _temperaturePage))
            {
                _temperaturePage?.UpdateTelemetry(snapshot);
            }
        });
    }

    public void ShowFromTray(bool resetPlacement = false)
    {
        if (!_initialized) Initialize();
        bool reset = resetPlacement || !_placementRestored;
        if (reset)
        {
            _placementRestored = true;
            ResetWindowPlacement();
        }
        WindowHelper.Show(this);
        if (!reset)
            WindowHelper.SetMaximized(this, _lastMaximized);
        Activate();
    }

    /// <summary>Restores the default window size and centers it on the current monitor.</summary>
    public void ResetWindowPlacement()
    {
        if (!UiThread.HasAccess) { UiThread.Post(ResetWindowPlacement); return; }
        if (WindowHelper.IsMaximized(this)) WindowHelper.SetMaximized(this, false);
        _lastMaximized = false;
        var workArea = WindowHelper.GetWorkArea(this);
        double maxWidth = Math.Max(640, workArea.Width - 24);
        double maxHeight = Math.Max(480, workArea.Height - 24);
        _minWidth = Math.Min(1061, maxWidth);
        _minHeight = Math.Min(582, maxHeight);
        WindowHelper.SetMinSize(this, _minWidth, _minHeight);
        double width = Math.Clamp(DefaultWidth, _minWidth, maxWidth);
        WindowHelper.Resize(this, width, Math.Min(_preferredHeight, maxHeight));
        ApplyPreferredHeight(force: true);
        double height = Math.Clamp(_preferredHeight, _minHeight, maxHeight);
        WindowHelper.Resize(this, width, height);
        WindowHelper.CenterOnScreen(this, null, width, height);
        if (Visible) CenterOnCurrentMonitor();
    }

    // -----------------------------------------------------------------
    // Content-fitted window height
    // -----------------------------------------------------------------
    private double MeasureDashboardHeight(double windowWidth)
    {
        double sidebar = SidebarColumn is not null ? SidebarColumn.Width.Value : 88;
        double pageWidth = Math.Max(400, windowWidth - sidebar);
        try
        {
            double pageHeight = _dashboardPage is null ? double.NaN : _dashboardPage.MeasureNaturalHeight(pageWidth);
            if (double.IsFinite(pageHeight) && pageHeight >= 120)
                return Math.Ceiling(TitleBarHeight + pageHeight);
        }
        catch { }
        return _preferredHeight;
    }

    /// <summary>Fits the window to the current dashboard content and updates the minimum height.</summary>
    public void ApplyPreferredHeight(bool force = false)
    {
        if (!UiThread.HasAccess) { UiThread.Post(() => ApplyPreferredHeight(force)); return; }
        if (WindowHelper.IsMaximized(this) || _dashboardPage is null || !ReferenceEquals(PageHost.Content, _dashboardPage)) return;
        if (!force && (!_fittedOnLoad || _dashboardPage.Visibility != Visibility.Visible || !_dashboardPage.IsLoaded || _autoFitSize is not Size fitted))
            return;
        var current = WindowHelper.GetSize(this);
        if (!force && _autoFitSize is Size fittedSize &&
            (Math.Abs(current.Width - fittedSize.Width) > 1 || Math.Abs(current.Height - fittedSize.Height) > 1))
            return;

        var workArea = WindowHelper.GetWorkArea(this);
        double maxHeight = Math.Max(480, workArea.Height - 24);
        double width = RootGrid.ActualWidth > 10
            ? current.Width
            : Math.Clamp(current.Width, 640, Math.Max(640, workArea.Width - 24));
        double preferred = Math.Min(MeasureDashboardHeight(width), maxHeight);
        _preferredHeight = Math.Max(MinimumContentHeight, preferred);
        _minHeight = Math.Min(_preferredHeight, maxHeight);
        WindowHelper.SetMinSize(this, _minWidth, _minHeight);
        double height = Math.Clamp(_preferredHeight, _minHeight, maxHeight);
        WindowHelper.Resize(this, current.Width, height);
        _autoFitSize = new Size(current.Width, height);
    }

    public void RefreshContentHeight() => ApplyPreferredHeight();

    public void RefreshSystemState()
    {
        if (!UiThread.HasAccess) { UiThread.Post(RefreshSystemState); return; }
        _dashboardPage?.RefreshSystemState();
    }

    internal void RefreshFanSelection()
    {
        if (PageHost.Content is DashboardPage dashboard) dashboard.RefreshFanSelection();
        else if (PageHost.Content is CoolingPage cooling) cooling.RefreshFanSelection();
    }

    public void OnPowerModeChangedExternally(PowerMode mode)
    {
        UiThread.Post(() =>
        {
            _dashboardPage?.RefreshPowerModeFromHardware(mode);
            _coolingPage?.OnPowerModeChangedExternally();
        });
    }

    /// <summary>Centers the window in the work area of the monitor it is on, clamping to fit.</summary>
    private void CenterOnCurrentMonitor()
    {
        try
        {
            var workArea = WindowHelper.GetWorkArea(this);
            var size = WindowHelper.GetSize(this);
            double width = Math.Min(size.Width, Math.Max(640, workArea.Width - 24));
            double height = Math.Min(size.Height, Math.Max(480, workArea.Height - 24));
            if (Math.Abs(width - size.Width) > 1 || Math.Abs(height - size.Height) > 1)
                WindowHelper.Resize(this, width, height);
            WindowHelper.CenterOnScreen(this, null, width, height);
        }
        catch { }
    }

    public void CloseForExit()
    {
        _reallyClose = true;
        Close();
    }

    public void PrepareExit() => _reallyClose = true;
}
