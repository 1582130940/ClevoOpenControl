// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Views;

using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace ClevoOpenControl;

public partial class MainWindow : FluentWindow, IShellWindow
{
    public Window OwnerWindow => this;
    // Pages are created on first navigation; keeping all nine XAML trees alive from startup
    // wastes tens of MB when the app runs in the tray or the user stays on one page.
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
    private WindowState _lastNonMinimizedState = WindowState.Normal;
    private bool _fittedOnLoad;
    private Size? _autoFitSize;
    private double _preferredHeight = 936;
    private const double DefaultWidth = 1123;
    private const double TitleBarHeight = 48;
    private const double MinimumContentHeight = 582;

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        if (e.ChangedButton == MouseButton.Left && Keyboard.FocusedElement is TextBox editor &&
            Window.GetWindow(editor) == this && !editor.IsMouseOver)
        {
            // Let the original click reach the new control. A bare panel does not take focus by itself.
            if (!PageHost.Focus()) Keyboard.ClearFocus();
        }
    }

    public MainWindow()
    {
        InitializeComponent();
        PageHost.Focusable = true;
        PageHost.IsTabStop = false;
        PageHost.FocusVisualStyle = null;
        // Keep the minimum size fitted to the current work area (small laptop panels may be
        // shorter than the default minimum); on normal desktops it stays at the XAML bounds.
        var workArea = SystemParameters.WorkArea;
        double maxWidth = Math.Max(640, workArea.Width - 24);
        double maxHeight = Math.Max(480, workArea.Height - 24);
        MinWidth = Math.Min(MinWidth, maxWidth);
        MinHeight = Math.Min(MinHeight, maxHeight);
        Width = Math.Min(Width, maxWidth);
        Height = Math.Min(Height, maxHeight);
        _ccWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _ccWatchTimer.Tick += (_, _) => RefreshCcWarningState();
        Loaded += (_, _) =>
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
        Closed += (_, _) => _ccWatchTimer.Stop();
        if (Application.Current is { } application)
            application.SessionEnding += (_, _) => (application as App)?.RequestExit();
        IsVisibleChanged += (_, _) => UpdateCcWatchTimer();
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized) _lastNonMinimizedState = WindowState;
            UpdateWindowStateVisuals();
            UpdateCcWatchTimer();
        };
        ThemeService.ThemeApplied += (_, _) => UpdateThemeVisuals();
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
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(ApplyCapabilities); return; }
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
        // Translated text can wrap differently, even on a detached dashboard. Retire the
        // old fit before any pending telemetry/notice refresh; only startup/reset starts a new one.
        _autoFitSize = null;
        var loc = AppServices.Loc;
        var caps = AppServices.Hardware.Capabilities;
        UpdateModelDisplay(caps.Model);
        TitleAppName.Text = loc["App.Name"];
        TitleAltName.Text = loc["Title.AltName"];
        TitleVersion.Text = AppEnvironment.VersionDisplay;
        Title = AppEnvironment.AppName;
        CcWarningButton.ToolTip = loc["CcWarning.Tip"];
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
        NavDashboard.ToolTip = loc["Nav.Dashboard"];
        NavCooling.ToolTip = loc["Nav.Cooling"];
        NavPower.ToolTip = loc["Nav.Power"];
        NavLighting.ToolTip = loc["Nav.Lighting"];
        NavTemperature.ToolTip = loc["Nav.Temperature"];
        NavBattery.ToolTip = loc["Nav.Battery"];
        NavMisc.ToolTip = loc["Nav.Misc"];
        NavSettings.ToolTip = loc["Nav.Settings"];
        NavAbout.ToolTip = loc["Nav.About"];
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
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => ShowUpdateAvailable(version, title, url)));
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
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(HideUpdateBanner));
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
    // Custom WPF title bar
    // -----------------------------------------------------------------
    private void UpdateModelDisplay(string? model)
    {
        var loc = AppServices.Loc;
        bool known = !string.IsNullOrWhiteSpace(model);
        ModelText.Text = known ? model! : loc["Common.Unknown"];
        ModelPill.ToolTip = known ? $"{loc["SysInfo.Tooltip"]} · {model}" : loc["SysInfo.Tooltip"];
    }

    private void ModelPill_Click(object sender, RoutedEventArgs e)
    {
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

    // -----------------------------------------------------------------
    // Theme switch (title bar) and Control Center warning indicator
    // -----------------------------------------------------------------
    /// <summary>Cycles System -> Dark -> Light -> System on each click.</summary>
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
        ThemeButton.ToolTip = string.Format(loc["Theme.SwitchTooltip"], label);
    }

    private bool _ccWatchRunning;

    private void UpdateCcWatchTimer()
    {
        if (AppEnvironment.IsSafeMode) { _ccWatchTimer.Stop(); return; }
        bool visible = IsVisible && WindowState != WindowState.Minimized;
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
            // Process enumeration can take tens of milliseconds; keep it off the UI thread so
            // animations and input stay smooth while the periodic watcher runs.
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
            CcWarningButton.ToolTip = AppServices.Loc[error is null ? "CcWarning.Tip" : "CcWarning.ScanFailed"];
            CcWarningButton.Visibility = running.Count > 0 || error is not null ? Visibility.Visible : Visibility.Collapsed;
            _dashboardPage?.SetCcWarning(running.Count > 0, running.ToArray(), shield, error);
            RefreshContentHeight();
        }
        catch (Exception ex) { AppEnvironment.Log("CC process scan failed", ex); }
        finally { _ccWatchRunning = false; }
    }

    private void CcWarningButton_Click(object sender, RoutedEventArgs e)
    {
        var item = NavList.Items.OfType<ListBoxItem>().FirstOrDefault(i => (string?)i.Tag == "settings");
        if (item is not null) NavList.SelectedItem = item;
        else Navigate("settings");
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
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
        var item = NavList.Items.OfType<ListBoxItem>().FirstOrDefault(i => (string?)i.Tag == tag);
        if (item is not null && !ReferenceEquals(NavList.SelectedItem, item)) NavList.SelectedItem = item;
    }

    private bool _awaitingTelemetryFit;

    private static bool HasUsageReading(TelemetrySnapshot snapshot) =>
        snapshot.CpuUsagePercent is not null || snapshot.MemoryUsagePercent is not null;

    private void OnTelemetryUpdated(object? sender, TelemetrySnapshot snapshot)
    {
        Dispatcher.BeginInvoke(() =>
        {
            // Consume the startup sample even off-page; don't defer a resize until navigation back.
            bool firstReading = _awaitingTelemetryFit && HasUsageReading(snapshot);
            if (firstReading) _awaitingTelemetryFit = false;

            // Only the visible page needs a refresh; other pages catch up in OnNavigatedTo.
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
        // The first time the main window is opened in a session, and always right after an
        // update/install, restore the default size and center it so no stale or off-screen
        // placement is carried over. Normal tray restores keep the last normal/maximized state.
        bool reset = resetPlacement || !_placementRestored;
        if (reset)
        {
            _placementRestored = true;
            ResetWindowPlacement();
        }
        Show();
        if (!reset)
        {
            WindowState target = _lastNonMinimizedState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
            if (WindowState != target) WindowState = target;
        }
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    /// <summary>Restores the default window size and centers it on the current monitor.</summary>
    public void ResetWindowPlacement()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(ResetWindowPlacement); return; }
        if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
        _lastNonMinimizedState = WindowState.Normal;
        var workArea = SystemParameters.WorkArea;
        double maxWidth = Math.Max(640, workArea.Width - 24);
        double maxHeight = Math.Max(480, workArea.Height - 24);
        MinWidth = Math.Min(MinWidth, maxWidth);
        MinHeight = Math.Min(MinHeight, maxHeight);
        Width = Math.Clamp(DefaultWidth, MinWidth, maxWidth);
        ApplyPreferredHeight(force: true);
        Height = Math.Clamp(_preferredHeight, MinHeight, maxHeight);
        Left = workArea.Left + Math.Max(0, (workArea.Width - Width) / 2);
        Top = workArea.Top + Math.Max(0, (workArea.Height - Height) / 2);
        if (IsVisible) CenterOnCurrentMonitor();
    }

    // -----------------------------------------------------------------
    // Content-fitted window height (dashboard reflects this machine's
    // supported features, so machines with fewer controls get a shorter window)
    // -----------------------------------------------------------------
    private double MeasureDashboardHeight(double windowWidth)
    {
        double sidebar = SidebarColumn?.Width.Value ?? 220;
        double pageWidth = Math.Max(400, windowWidth - sidebar);
        try
        {
            double pageHeight = _dashboardPage is null ? double.NaN : _dashboardPage.MeasureNaturalHeight(pageWidth);
            if (double.IsFinite(pageHeight) && pageHeight >= 120)
                return Math.Ceiling(TitleBarHeight + pageHeight);
        }
        catch { /* fall back to the previous height */ }
        return _preferredHeight;
    }

    /// <summary>Fits the window to the current dashboard content and updates the minimum height.</summary>
    public void ApplyPreferredHeight(bool force = false)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => ApplyPreferredHeight(force)); return; }
        if (WindowState != WindowState.Normal || _dashboardPage is null || !ReferenceEquals(PageHost.Content, _dashboardPage)) return;
        // Only startup/reset can fit before Show. For later updates the same dashboard must
        // still be visible at the last automatic size (allow for rounding at fractional DPI).
        if (!force && (!_fittedOnLoad || !_dashboardPage.IsVisible || _autoFitSize is not Size fitted ||
                       Math.Abs(Width - fitted.Width) > 1 || Math.Abs(Height - fitted.Height) > 1)) return;

        double workHeight = SystemParameters.WorkArea.Height;
        double maxHeight = Math.Max(480, workHeight - 24);
        double width = ActualWidth > 10 ? ActualWidth : Math.Clamp(Width, 640, Math.Max(640, SystemParameters.WorkArea.Width - 24));
        double preferred = Math.Min(MeasureDashboardHeight(width), maxHeight);
        _preferredHeight = Math.Max(MinimumContentHeight, preferred);
        MinHeight = Math.Min(_preferredHeight, maxHeight);
        Height = Math.Clamp(_preferredHeight, MinHeight, maxHeight);
        _autoFitSize = new Size(Width, Height);
    }

    /// <summary>Refreshes a still-automatic startup fit when telemetry or notices change.</summary>
    public void RefreshContentHeight() => ApplyPreferredHeight();

    public void RefreshSystemState()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(RefreshSystemState); return; }
        _dashboardPage?.RefreshSystemState();
    }

    internal void RefreshFanSelection()
    {
        if (PageHost.Content is DashboardPage dashboard) dashboard.RefreshFanSelection();
        else if (PageHost.Content is CoolingPage cooling) cooling.RefreshFanSelection();
    }

    public void OnPowerModeChangedExternally(PowerMode mode)
    {
        Dispatcher.BeginInvoke(() =>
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
            if (AppServices.Settings.Current.CloseToTray)
            {
                e.Cancel = true;
                Hide();
                AppServices.Tray?.ShowBalloon(AppServices.Loc["App.Name"], AppServices.Loc["Tray.Show"]);
                return;
            }
            e.Cancel = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (Application.Current is App app) app.RequestExit();
            }));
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
