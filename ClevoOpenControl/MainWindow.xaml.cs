// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;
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
    private HardwareInfoPage? _hardwareInfoPage;
    private SettingsPage? _settingsPage;
    private AboutPage? _aboutPage;
    private DashboardPage Dashboard => Ensure(ref _dashboardPage);
    private CoolingPage Cooling => Ensure(ref _coolingPage);
    private PowerPage Power => Ensure(ref _powerPage);
    private LightingPage Lighting => Ensure(ref _lightingPage);
    private TemperaturePage Temperature => Ensure(ref _temperaturePage);
    private BatteryPage Battery => Ensure(ref _batteryPage);
    private MiscPage Misc => Ensure(ref _miscPage);
    private HardwareInfoPage HardwareInfo => Ensure(ref _hardwareInfoPage);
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
                case HardwareInfoPage p: p.ApplyLanguage(); break;
                case SettingsPage p: p.ApplyLanguage(); break;
                case AboutPage p: p.ApplyLanguage(); break;
            }
            field = page;
        }
        return field;
    }

    private string _currentTag = "dashboard";
    private readonly HashSet<FrameworkElement> _pendingLanguagePages = new();
    private bool _initialized;
    private bool _reallyClose;
    private readonly UiPeriodicTimer _ccWatchTimer;
    private string _lastCcWarningKey = string.Empty;
    private string _updateVersion = string.Empty;
    private string _updateTitle = string.Empty;
    private string _updateUrl = AppEnvironment.ReleaseUrl;

    private bool _placementRestored;
    public bool IsClosed { get; private set; }
    private bool _lastMaximized;
    private Rect? _lastBounds;
    private double _lastScale = 1.0;
    private bool _reconcilingDisplay;
    private bool _displayReconcilePending;
    private UiOneShot? _deferredDisplayReconcile;
    private int _deferredDisplayRetries;
    private bool _fittedOnLoad;
    private Size? _autoFitSize;
    private double _preferredHeight = 720;
    private double _minWidth = 1061;
    private double _minHeight = 582;
    private const double DefaultWidth = 1123;
    private const double DefaultHeight = 720;
    private const double TitleBarHeight = UiLayout.WindowHeaderHeight;
    private const double MinimumContentHeight = 582;

    public MainWindow()
    {
        InitializeComponent();
        PageHost.IsTabStop = false;
        WindowHelper.Configure(this, DefaultWidth, DefaultHeight, 1061, 582,
            resizable: true, showInTaskbar: true, showMinimize: true, center: true, backdrop: true, border: true,
            titleBar: AppTitleBar);
        var workArea = WindowHelper.GetWorkArea(this);
        double maxWidth = Math.Max(640, workArea.Width - 24);
        double maxHeight = MaxWindowHeight(workArea);
        _minWidth = Math.Min(1061, maxWidth);
        _minHeight = Math.Min(582, maxHeight);
        WindowHelper.SetMinSize(this, _minWidth, _minHeight);
        WindowHelper.Resize(this, Math.Min(DefaultWidth, maxWidth), Math.Min(DefaultHeight, maxHeight));
        WindowHelper.CenterOnScreen(this);
        _lastScale = WindowHelper.GetScale(this);
        _lastBounds = WindowHelper.GetOuterBounds(this);

        _ccWatchTimer = new UiPeriodicTimer(TimeSpan.FromMilliseconds(TelemetryCadence.CcWatchMs), RefreshCcWarningState);
        Closed += (_, _) =>
        {
            IsClosed = true;
            _ccWatchTimer.Stop();
            _deferredDisplayReconcile?.Stop();
            LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
            ThemeService.ThemeApplied -= OnThemeApplied;
            try { SystemEventService.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { }
            try { AppServices.Hardware.CapabilitiesChanged -= OnHardwareCapabilitiesChanged; } catch { }
            try { AppServices.Telemetry.Updated -= OnTelemetryUpdated; } catch { }
            try { AppWindow.Changed -= OnAppWindowChanged; } catch { }
            try { AppWindow.Closing -= OnAppWindowClosing; } catch { }
        };
        AppWindow.Changed += OnAppWindowChanged;
        AppWindow.Closing += OnAppWindowClosing;
        SystemEventService.DisplaySettingsChanged += OnDisplaySettingsChanged;
        ThemeService.ThemeApplied += OnThemeApplied;
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
    }

    private void OnThemeApplied(object? sender, EventArgs e) => UpdateThemeVisuals();

    private void OnLanguageChanged(object? sender, EventArgs e) => ApplyLanguage();

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (IsClosed) return;
        ScheduleDisplayReconcile();
    }

    private void ScheduleDisplayReconcile()
    {
        if (_displayReconcilePending || IsClosed) return;
        _displayReconcilePending = true;
        _deferredDisplayRetries = 0;
        DispatcherQueue.TryEnqueue(ReconcileForDisplayChange);
    }

    /// <summary>
    /// Preserves the window's logical DIP size when Windows migrates an open window across
    /// displays with different DPIs (for example switching from a high-DPI internal panel to
    /// an external monitor), preventing Windows from keeping the old physical pixel size.
    /// </summary>
    private void ReconcileForDisplayChange()
    {
        _displayReconcilePending = false;
        if (IsClosed || !WindowHelper.IsWindowAlive(this)) return;
        _reconcilingDisplay = true;
        bool needDeferredFollowUp = false;
        try
        {
            double windowScale = WindowHelper.GetScale(this);
            double monitorScale = WindowHelper.GetMonitorScale(this);
            // If DisplaySettingsChanged fired before WM_DPICHANGED updated GetDpiForWindow,
            // wait briefly (up to 3 passes) so we reconcile once the window's DPI settles.
            needDeferredFollowUp = Math.Abs(windowScale - monitorScale) > 0.01 && _deferredDisplayRetries < 3;
            var workArea = WindowHelper.GetWorkArea(this);
            double maxWidth = Math.Max(640, workArea.Width - 24);
            double maxHeight = MaxWindowHeight(workArea);
            _minWidth = Math.Min(1061, maxWidth);
            _minHeight = Math.Min(582, maxHeight);
            WindowHelper.SetMinSize(this, _minWidth, _minHeight);

            if (!needDeferredFollowUp && !WindowHelper.IsMinimized(this) && !WindowHelper.IsMaximized(this) &&
                _lastBounds is Rect saved && saved.Width > 1 && saved.Height > 1)
            {
                double targetWidth = Math.Clamp(saved.Width, _minWidth, maxWidth);
                double targetHeight = Math.Clamp(saved.Height, _minHeight, maxHeight);
                var current = WindowHelper.GetOuterBounds(this);
                bool drifted = Math.Abs(current.Width - targetWidth) > 2 || Math.Abs(current.Height - targetHeight) > 2;
                if (drifted)
                {
                    bool wasAutoFitted = _autoFitSize is Size fitted &&
                        Math.Abs(saved.Width - fitted.Width) <= 2 && Math.Abs(saved.Height - fitted.Height) <= 2;
                    WindowHelper.Resize(this, targetWidth, targetHeight);
                    if (wasAutoFitted)
                    {
                        _autoFitSize = new Size(targetWidth, targetHeight);
                        ApplyPreferredHeight(force: true);
                    }
                    CenterOnCurrentMonitor();
                }
                _lastBounds = WindowHelper.GetOuterBounds(this);
                _lastScale = windowScale;
            }
            else if (!needDeferredFollowUp)
            {
                _lastScale = windowScale;
            }
        }
        finally
        {
            _reconcilingDisplay = false;
        }
        if (needDeferredFollowUp)
        {
            _deferredDisplayRetries++;
            _deferredDisplayReconcile?.Stop();
            _deferredDisplayReconcile = new UiOneShot(TimeSpan.FromMilliseconds(TelemetryCadence.DisplayReconcileDelayMs), ReconcileForDisplayChange);
            _deferredDisplayReconcile.Start();
        }
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if ((args.DidPositionChange || args.DidSizeChange) && !_reconcilingDisplay)
        {
            if (!WindowHelper.IsMinimized(this) && !WindowHelper.IsMaximized(this))
            {
                double windowScale = WindowHelper.GetScale(this);
                double monitorScale = WindowHelper.GetMonitorScale(this);
                if (Math.Abs(windowScale - _lastScale) > 0.01 || Math.Abs(monitorScale - _lastScale) > 0.01)
                {
                    // Do not overwrite _lastBounds with an unscaled intermediate size while
                    // moving to a different DPI; reconcile back to the saved DIP size instead.
                    ScheduleDisplayReconcile();
                }
                else
                {
                    _lastBounds = WindowHelper.GetOuterBounds(this);
                }
            }
        }
        if (!args.DidVisibilityChange && !args.DidPresenterChange) return;
        if (!WindowHelper.IsMinimized(this)) _lastMaximized = WindowHelper.IsMaximized(this);
        if (args.DidPresenterChange && !WindowHelper.IsMinimized(this))
            DispatcherQueue.TryEnqueue(() => WindowHelper.ClearCaptionHover(this));
        UpdateCcWatchTimer();
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_reallyClose) return;
        args.Cancel = true;
        // Defer until the closing event has returned before hiding or exiting.
        DispatcherQueue.TryEnqueue(RequestClose);
    }

    /// <summary>
    /// Handles the caption close button and system close requests alike. Window.Close() does
    /// not raise AppWindow.Closing, so the caption button must call this explicitly.
    /// </summary>
    private void RequestClose()
    {
        if (IsClosed) return;
        if (_reallyClose)
        {
            Close();
            return;
        }
        if (AppServices.Settings.Current.CloseToTray)
        {
            (Application.Current as App)?.MinimizeMainWindowToTray(this);
            return;
        }
        (Application.Current as App)?.RequestExit();
    }

    public void Initialize(string? initialTag = null)
    {
        if (_initialized) return;
        _initialized = true;
        ApplyCapabilities();
        ApplyLanguage();
        TitleVersion.Text = AppEnvironment.VersionDisplay;
        Title = AppEnvironment.AppName;
        ThemeService.Apply(AppServices.Settings.Current.Theme, this);
        UpdateThemeVisuals();
        UpdateCcWatchTimer();

        AppServices.Telemetry.Updated += OnTelemetryUpdated;
        AppServices.Hardware.CapabilitiesChanged -= OnHardwareCapabilitiesChanged;
        AppServices.Hardware.CapabilitiesChanged += OnHardwareCapabilitiesChanged;
        Closed += (_, _) => AppServices.Hardware.CapabilitiesChanged -= OnHardwareCapabilitiesChanged;
        string target = !string.IsNullOrEmpty(initialTag) && FindNavItem(initialTag) is not null ? initialTag : "dashboard";
        if (string.Equals(target, "dashboard", StringComparison.Ordinal))
            Dashboard.UpdateTelemetry(AppServices.Telemetry.Current);
        NavList.SelectedItem = FindNavItem(target) ?? NavDashboard;
        UpdateNavItemForegrounds();
        if (PageHost.Content is null) Navigate(target);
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
        NavCooling.Visibility = caps.HasCoolingControls ? Visibility.Visible : Visibility.Collapsed;
        NavPower.Visibility = (caps.HasPowerControls || caps.HasPowerReadings || WindowsGraphicsSettingsService.IsSupported || caps.HasCoreUnparkControl)
            ? Visibility.Visible : Visibility.Collapsed;
        NavLighting.Visibility = (caps.HasKeyboardLed || caps.HasLightBar) ? Visibility.Visible : Visibility.Collapsed;
        bool hasTemperatures = caps.HasCpuTemperature || caps.HasGpuTemperature || caps.HasPchTemperature ||
                               caps.HasMemoryTemperature || caps.HasDiskTemperature ||
                               caps.HasDiscreteGpu || caps.HasIntegratedGpu || (caps.HasFanControl && (caps.HasCpuFan || caps.HasGpuFan));
        NavTemperature.Visibility = hasTemperatures ? Visibility.Visible : Visibility.Collapsed;
        NavBattery.Visibility = caps.HasBattery ? Visibility.Visible : Visibility.Collapsed;
        if (_initialized && PageHost.Content is not null && FindNavItem(_currentTag) is null)
        {
            var dashboard = FindNavItem("dashboard");
            if (dashboard is not null) NavList.SelectedItem = dashboard;
            else Navigate("dashboard");
        }
    }

    private void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        var caps = AppServices.Hardware.Capabilities;
        UpdateModelDisplay(caps.Model);
        TitleAppName.Text = loc["App.Name"];
        AutomationProperties.SetName(AppTitleBar, loc["App.Name"]);
        TitleAltName.Text = loc["Title.AltName"];
        TitleVersion.Text = AppEnvironment.VersionDisplay;
        Title = AppEnvironment.AppName;
        ToolTipService.SetToolTip(CcWarningButton, loc["CcWarning.Tip"]);
        AutomationProperties.SetName(CcWarningButton, loc["CcWarning.Tip"]);
        UpdateThemeVisuals();
        NavDashboardText.Text = loc["Nav.Dashboard"];
        NavCoolingText.Text = loc["Nav.Cooling"];
        NavPowerText.Text = loc["Nav.Power"];
        NavLightingText.Text = loc["Nav.Lighting"];
        NavTemperatureText.Text = loc["Nav.Temperature"];
        NavBatteryText.Text = loc["Nav.Battery"];
        NavMiscText.Text = loc["Nav.Misc"];
        NavHardwareInfoText.Text = loc["Nav.HardwareInfo"];
        NavSettingsText.Text = loc["Nav.Settings"];
        NavAboutText.Text = loc["Nav.About"];
        AutomationProperties.SetName(NavDashboard, loc["Nav.Dashboard"]);
        AutomationProperties.SetName(NavCooling, loc["Nav.Cooling"]);
        AutomationProperties.SetName(NavPower, loc["Nav.Power"]);
        AutomationProperties.SetName(NavLighting, loc["Nav.Lighting"]);
        AutomationProperties.SetName(NavTemperature, loc["Nav.Temperature"]);
        AutomationProperties.SetName(NavBattery, loc["Nav.Battery"]);
        AutomationProperties.SetName(NavMisc, loc["Nav.Misc"]);
        AutomationProperties.SetName(NavHardwareInfo, loc["Nav.HardwareInfo"]);
        AutomationProperties.SetName(NavSettings, loc["Nav.Settings"]);
        AutomationProperties.SetName(NavAbout, loc["Nav.About"]);
        // Refresh only the visible page during a live language switch. Hidden pages can
        // re-read hardware or rebuild charts in ApplyLanguage; doing that for every cached
        // page blocked the UI thread long enough to show a busy cursor when the language
        // dropdown closed. They are updated when next navigated to.
        var visiblePage = PageHost.Content as FrameworkElement;
        foreach (var page in new FrameworkElement?[]
                 {
                     _dashboardPage, _coolingPage, _powerPage, _lightingPage,
                     _temperaturePage, _batteryPage, _miscPage, _hardwareInfoPage, _settingsPage, _aboutPage,
                 })
        {
            if (page is null) continue;
            if (ReferenceEquals(page, visiblePage)) _pendingLanguagePages.Remove(page);
            else _pendingLanguagePages.Add(page);
        }
        ApplyPageLanguage(visiblePage);
        if (visiblePage is not null) _pendingLanguagePages.Remove(visiblePage);
        _appliedPageFonts.Clear();
        UiFontService.ApplyToWindow(this);
        if (_initialized && visiblePage is DashboardPage && WindowHelper.IsShown(this) && !WindowHelper.IsMinimized(this))
            DispatcherQueue.TryEnqueue(() => ApplyPreferredHeight(force: true));
        RefreshUpdateBannerText();
    }

    private static void OnPageFontLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe) fe.Loaded -= OnPageFontLoaded;
        if (sender is DependencyObject page) UiFontService.ApplyToTree(page);
    }

    private static void ApplyPageLanguage(FrameworkElement? page)
    {
        switch (page)
        {
            case DashboardPage p: p.ApplyLanguage(); break;
            case CoolingPage p: p.ApplyLanguage(); break;
            case PowerPage p: p.ApplyLanguage(); break;
            case LightingPage p: p.ApplyLanguage(); break;
            case TemperaturePage p: p.ApplyLanguage(); break;
            case BatteryPage p: p.ApplyLanguage(); break;
            case MiscPage p: p.ApplyLanguage(); break;
            case HardwareInfoPage p: p.ApplyLanguage(); break;
            case SettingsPage p: p.ApplyLanguage(); break;
            case AboutPage p: p.ApplyLanguage(); break;
        }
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

    private SystemInfoWindow? _systemInfoWindow;

    private async void ModelPill_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_systemInfoWindow is { IsClosed: false } existing)
            {
                try { if (WindowHelper.IsShown(existing)) existing.Activate(); } catch { }
                return;
            }
            var dialog = new SystemInfoWindow();
            _systemInfoWindow = dialog;
            dialog.Closed += (_, _) => { if (ReferenceEquals(_systemInfoWindow, dialog)) _systemInfoWindow = null; };
            await dialog.ShowForOwnerAsync(this);
        }
        catch (Exception ex) { AppEnvironment.Log("System info window failed", ex); }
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
        ThemeIcon.Kind = pref switch
        {
            ThemePreference.Dark => VectorIconKind.ThemeDark,
            ThemePreference.Light => VectorIconKind.ThemeLight,
            _ => VectorIconKind.ThemeSystem,
        };
        string label = pref switch
        {
            ThemePreference.Dark => loc["Settings.Theme.Dark"],
            ThemePreference.Light => loc["Settings.Theme.Light"],
            _ => loc["Settings.Theme.System"],
        };
        string tip = string.Format(loc["Theme.SwitchTooltip"], label);
        ToolTipService.SetToolTip(ThemeButton, tip);
        AutomationProperties.SetName(ThemeButton, tip);
        UpdateNavItemForegrounds();
    }

    private void UpdateNavItemForegrounds()
    {
        if (NavList is null) return;
        Brush selected = ThemeResources.Brush(NavList, "AccentTextFillColorPrimaryBrush", ThemeResources.AccentColor(NavList));
        Brush normal = ThemeResources.SecondaryText(NavList);
        foreach (var entry in NavList.Items)
        {
            if (entry is not ListBoxItem item || item.Content is not Panel content) continue;
            Brush brush = ReferenceEquals(item, NavList.SelectedItem) ? selected : normal;
            foreach (var child in content.Children)
            {
                if (child is VectorIcon icon) icon.Foreground = brush;
                else if (child is TextBlock text) text.Foreground = brush;
            }
        }
    }

    private bool _ccWatchRunning;

    private void UpdateCcWatchTimer()
    {
        if (AppEnvironment.IsSafeMode) { _ccWatchTimer.Stop(); return; }
        bool visible = !IsClosed && WindowHelper.IsShown(this) && !WindowHelper.IsMinimized(this);
        if (visible)
        {
            if (!_ccWatchTimer.IsRunning) _ccWatchTimer.Start();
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
            if (entry is ListBoxItem item && (string?)item.Tag == tag && item.Visibility == Visibility.Visible)
                return item;
        return null;
    }

    private void CcWarningButton_Click(object sender, RoutedEventArgs e)
    {
        var item = FindNavItem("settings");
        if (item is not null) NavList.SelectedItem = item;
        else Navigate("settings");
    }

    // -----------------------------------------------------------------
    // Sidebar navigation
    // -----------------------------------------------------------------
    private void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NavList.SelectedItem is ListBoxItem { Tag: string tag }) Navigate(tag);
        UpdateNavItemForegrounds();
    }

    private void Navigate(string tag)
    {
        if (FindNavItem(tag) is null) tag = "dashboard";
        bool hadPage = PageHost.Content is not null;
        int previousIndex = NavIndex(_currentTag);
        int nextIndex = NavIndex(tag);
        _currentTag = tag;
        UserControl page = tag switch
        {
            "cooling" => Cooling,
            "power" => Power,
            "lighting" => Lighting,
            "temperature" => Temperature,
            "battery" => Battery,
            "misc" => Misc,
            "hwinfo" => HardwareInfo,
            "settings" => Settings,
            "about" => About,
            _ => Dashboard,
        };
        PageHost.Content = page;
        var currentFont = UiFontService.Current;
        if (!_appliedPageFonts.TryGetValue(page, out var appliedFont) || !ReferenceEquals(appliedFont, currentFont))
        {
            _appliedPageFonts[page] = currentFont;
            UiFontService.ApplyToTree(page);
            page.Loaded -= OnPageFontLoaded;
            page.Loaded += OnPageFontLoaded;
        }
        if (hadPage) _pageTransition.Play(page, nextIndex < previousIndex ? -1 : 1);
        else _pageTransition.Reset(page);
        if (page.FindName("PageScroll") is ScrollViewer pageScroll)
            pageScroll.ChangeView(null, 0d, null, true);
        if (_pendingLanguagePages.Remove(page))
        {
            ApplyPageLanguage(page);
            UiFontService.ApplyToTree(page);
        }
        switch (page)
        {
            case DashboardPage p: p.OnNavigatedTo(); break;
            case CoolingPage p: p.OnNavigatedTo(); break;
            case PowerPage p: p.OnNavigatedTo(); break;
            case LightingPage p: p.OnNavigatedTo(); break;
            case TemperaturePage p: p.OnNavigatedTo(); break;
            case BatteryPage p: p.OnNavigatedTo(); break;
            case MiscPage p: p.OnNavigatedTo(); break;
            case HardwareInfoPage p: p.OnNavigatedTo(); break;
            case SettingsPage p: p.OnNavigatedTo(); break;
            case AboutPage p: p.OnNavigatedTo(); break;
        }
        var item = FindNavItem(tag);
        if (item is not null && !ReferenceEquals(NavList.SelectedItem, item)) NavList.SelectedItem = item;
    }

    private int NavIndex(string? tag)
    {
        if (tag is null) return 0;
        for (int i = 0; i < NavList.Items.Count; i++)
            if (NavList.Items[i] is ListBoxItem item && (string?)item.Tag == tag) return i;
        return 0;
    }

    private readonly PageTransition _pageTransition = new();
    private readonly Dictionary<UserControl, Microsoft.UI.Xaml.Media.FontFamily> _appliedPageFonts = new();

    private void OnTelemetryUpdated(object? sender, TelemetrySnapshot snapshot)
    {
        // Hidden-window tray snapshots are lightweight and only update the tray tooltip.
        if (snapshot.IsBackground) return;
        UiThread.Post(() =>
        {
            if (ReferenceEquals(PageHost.Content, _dashboardPage))
            {
                _dashboardPage?.UpdateTelemetry(snapshot);
            }
            else if (ReferenceEquals(PageHost.Content, _coolingPage))
            {
                _coolingPage?.ShowFanReadings(snapshot);
            }
            else if (ReferenceEquals(PageHost.Content, _temperaturePage))
            {
                _temperaturePage?.UpdateTelemetry(snapshot);
            }
            else if (ReferenceEquals(PageHost.Content, _powerPage))
            {
                _powerPage?.UpdateTelemetry(snapshot);
            }
        });
    }

    public void ShowFromTray(bool resetPlacement = false, ShellWindowState? state = null)
    {
        if (IsClosed) return;
        if (AppServices.Runtime is { } runtime) runtime.RestoreForeground();
        else ProcessPowerService.SetBackgroundMode(false);
        string? initialTag = state is not null && !resetPlacement ? state.Tag : null;
        if (!_initialized) Initialize(initialTag);
        if (state is not null && !resetPlacement)
        {
            // The window was destroyed when closing to the tray; restore the saved page,
            // placement and maximized state on the fresh window.
            _placementRestored = true;
            _lastMaximized = state.Maximized;
            bool placed = state.Bounds.Width > 1 && state.Bounds.Height > 1;
            if (placed)
                WindowHelper.SetOuterBounds(this, state.Bounds, state.Scale);
            if (!string.IsNullOrEmpty(state.Tag) && !string.Equals(state.Tag, _currentTag, StringComparison.Ordinal))
            {
                Navigate(state.Tag);
                UpdateNavItemForegrounds();
            }
            WindowHelper.Show(this);
            _lastScale = WindowHelper.GetScale(this);
            if (placed)
            {
                var workArea = WindowHelper.GetWorkArea(this);
                double maxW = Math.Max(640, workArea.Width - 24);
                double maxH = MaxWindowHeight(workArea);
                _minWidth = Math.Min(1061, maxW);
                _minHeight = Math.Min(582, maxH);
                WindowHelper.SetMinSize(this, _minWidth, _minHeight);
                if (!_lastMaximized)
                {
                    // Guard against a deferred WM_DPICHANGED fired when the hidden window first shows.
                    double expectedW = Math.Clamp(state.Bounds.Width, _minWidth, maxW);
                    double expectedH = Math.Clamp(state.Bounds.Height, _minHeight, maxH);
                    var shown = WindowHelper.GetOuterBounds(this);
                    if (Math.Abs(shown.Width - expectedW) > 2 || Math.Abs(shown.Height - expectedH) > 2)
                        WindowHelper.SetOuterBounds(this, new Rect(state.Bounds.X, state.Bounds.Y, expectedW, expectedH), state.Scale);
                }
                _lastBounds = WindowHelper.GetOuterBounds(this);
                _lastScale = WindowHelper.GetScale(this);
            }
            if (_lastMaximized) WindowHelper.SetMaximized(this, true);
            return;
        }
        bool reset = resetPlacement || !_placementRestored;
        if (reset)
        {
            _placementRestored = true;
            ResetWindowPlacement();
        }
        WindowHelper.Show(this);
        if (!reset)
            WindowHelper.SetMaximized(this, _lastMaximized);
    }

    /// <summary>Captures the lightweight view state before the window is released.</summary>
    internal ShellWindowState CaptureShellState()
    {
        bool maximized = _lastMaximized || WindowHelper.IsMaximized(this);
        Rect bounds = _lastBounds ?? WindowHelper.GetOuterBounds(this);
        if (!maximized && WindowHelper.IsShown(this) && !WindowHelper.IsMinimized(this))
            bounds = WindowHelper.GetOuterBounds(this);
        return new ShellWindowState(_currentTag, maximized, bounds,
            !maximized && WindowHelper.IsShown(this) && !WindowHelper.IsMinimized(this)
                ? WindowHelper.GetScale(this)
                : _lastScale);
    }

    /// <summary>
    /// Releases the page visual trees and destroys the window while the UI process stays
    /// resident in the tray. Reopening recreates the window from the saved state.
    /// </summary>
    internal void CloseToTray()
    {
        if (IsClosed) return;
        _reallyClose = true;
        // Dropping the references lets WinUI release the page trees, charts and data grids
        // before the closed window is collected.
        PageHost.Content = null;
        _dashboardPage = null;
        _coolingPage = null;
        _powerPage = null;
        _lightingPage = null;
        _temperaturePage = null;
        _batteryPage = null;
        _miscPage = null;
        _hardwareInfoPage = null;
        _settingsPage = null;
        _aboutPage = null;
        _pendingLanguagePages.Clear();
        _appliedPageFonts.Clear();
        Close();
    }

    private static double MaxWindowHeight(Rect workArea) => Math.Max(240, workArea.Height - 24);

    /// <summary>Restores the default window size and centers it on the current monitor.</summary>
    public void ResetWindowPlacement()
    {
        if (!UiThread.HasAccess) { UiThread.Post(ResetWindowPlacement); return; }
        if (WindowHelper.IsMaximized(this)) WindowHelper.SetMaximized(this, false);
        _lastMaximized = false;
        var workArea = WindowHelper.GetWorkArea(this);
        double maxWidth = Math.Max(640, workArea.Width - 24);
        double maxHeight = MaxWindowHeight(workArea);
        _minWidth = Math.Min(1061, maxWidth);
        _minHeight = Math.Min(582, maxHeight);
        WindowHelper.SetMinSize(this, _minWidth, _minHeight);
        double width = Math.Clamp(DefaultWidth, _minWidth, maxWidth);
        WindowHelper.Resize(this, width, Math.Min(_preferredHeight, maxHeight));
        _fittedOnLoad = true;
        ApplyPreferredHeight(force: true);
        double height = Math.Clamp(_preferredHeight, _minHeight, maxHeight);
        WindowHelper.Resize(this, width, height);
        _autoFitSize = new Size(width, height);
        if (WindowHelper.IsShown(this)) CenterOnCurrentMonitor();
        else WindowHelper.CenterOnScreen(this, null, width, height);
        _lastScale = WindowHelper.GetScale(this);
        _lastBounds = WindowHelper.GetOuterBounds(this);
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
            {
                double bannerHeight = 0;
                if (UpdateBanner is { Visibility: Visibility.Visible })
                {
                    UpdateBanner.InvalidateMeasure();
                    UpdateBanner.Measure(new Size(Math.Max(200, windowWidth - sidebar), double.PositiveInfinity));
                    bannerHeight = UpdateBanner.DesiredSize.Height;
                    UpdateBanner.InvalidateMeasure();
                }
                return TitleBarHeight + bannerHeight + pageHeight;
            }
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
        double maxHeight = MaxWindowHeight(workArea);
        double clientWidth = WindowHelper.GetClientWidth(this);
        double width = clientWidth > 10
            ? clientWidth
            : Math.Clamp(current.Width, 640, Math.Max(640, workArea.Width - 24));
        // MeasureDashboardHeight returns the exact client-area height (title bar row + page).
        // ResizeClientHeight adds the measured non-client frame in pixels and rounds only the
        // client height up to the next pixel, so no fixed slack is needed at fractional DPI.
        double preferred = WindowHelper.ResizeClientHeight(this, MeasureDashboardHeight(width), MinimumContentHeight, maxHeight);
        if (preferred <= 0) preferred = Math.Min(MinimumContentHeight, maxHeight);
        _preferredHeight = Math.Clamp(preferred, MinimumContentHeight, maxHeight);
        _minHeight = Math.Min(_preferredHeight, maxHeight);
        WindowHelper.SetMinSize(this, _minWidth, _minHeight);
        _autoFitSize = new Size(current.Width, _preferredHeight);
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
            double height = Math.Min(size.Height, MaxWindowHeight(workArea));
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
