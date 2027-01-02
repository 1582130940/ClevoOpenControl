// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Views;

/// <summary>Common display contract for combo box items that share ModeDisplayTemplate.</summary>
public interface IDisplayOption
{
    string Display { get; set; }
}

public sealed class WindowsPowerModeOption : IDisplayOption
{
    public WindowsPowerMode Mode { get; init; }
    public string Display { get; set; } = string.Empty;
    public override string ToString() => Display;
}

public sealed class PowerModeOption : IDisplayOption
{
    public PowerMode Mode { get; init; }
    public string Display { get; set; } = string.Empty;
    public override string ToString() => Display;
}

public sealed class GpuModeOption : IDisplayOption
{
    public GpuMode Mode { get; init; }
    public string Display { get; set; } = string.Empty;
    public override string ToString() => Display;
}

public sealed class DisplayResolutionOption
{
    public int Width { get; init; }
    public int Height { get; init; }
    public override string ToString() => $"{Width} × {Height}";
}

public sealed class DisplayRefreshOption
{
    public int RefreshRate { get; init; }
    public override string ToString() => $"{RefreshRate} Hz";
}

public partial class DashboardPage : UserControl
{
    private bool _loading = true;
    private bool _initialized;
    private PowerMode? _powerMode;
    private FanMode? _displayedFan;
    private GpuSwitchInfo? _gpuInfo;
    private string? _selectedGpuId;
    private SystemInfoWindow? _displayInfoWindow;
    private readonly UiPeriodicTimer _lockTimer;
    private readonly UiDebounce _blueTimer;
    private readonly UiDebounce _brightnessTimer;
    private readonly UiDebounce _volumeTimer;
    private bool _suppressSliderWrites = true;
    private bool _suppressToggleEvents;
    private TelemetrySnapshot _snapshot = new();
    private (Ellipse Dot, TextBlock Label, TextBlock State)? _capsIndicator;
    private (Ellipse Dot, TextBlock Label, TextBlock State)? _numIndicator;
    private (Ellipse Dot, TextBlock Label, TextBlock State)? _scrollIndicator;
    private readonly Dictionary<ToggleSwitch, TextBlock> _toggleStatus = new();
    private readonly UiPeriodicTimer _statePollTimer;
    private readonly UiPeriodicTimer _gpuActivityTimer;
    private Window? _window;
    private bool _windowActive;
    private bool? _lastCapsLockState;
    private bool? _lastNumLockState;
    private bool? _lastScrollLockState;
    private int _statePolling;
    private int _systemStateGeneration;
    private int _gpuActivityRefreshing;
    private string _gpuActivityDotBrush = "TextFillColorTertiaryBrush";
    private int _dashboardColumns;
    private DisplayModeSnapshot? _displaySnapshot;
    private bool _displayModeLoading;
    private bool _displayModeCanApply;
    private Slider? _activeSlider;

    private bool IsPageVisible => IsLoaded && Visibility == Visibility.Visible && (_window is null || WindowHelper.IsShown(_window));

    private readonly List<PowerModeOption> _powerModeOptions =
    [
        new() { Mode = PowerMode.Quiet },
        new() { Mode = PowerMode.PowerSaving },
        new() { Mode = PowerMode.Entertainment },
        new() { Mode = PowerMode.Performance },
    ];

    private readonly List<WindowsPowerModeOption> _winPowerOptions =
    [
        new() { Mode = WindowsPowerMode.BestPowerEfficiency },
        new() { Mode = WindowsPowerMode.Balanced },
        new() { Mode = WindowsPowerMode.BestPerformance },
    ];

    public DashboardPage()
    {
        InitializeComponent();
        _lockTimer = new UiPeriodicTimer(TimeSpan.FromMilliseconds(TelemetryCadence.LockKeyPollMs), () => RefreshLockKeys());
        _blueTimer = new UiDebounce(TimeSpan.FromMilliseconds(TelemetryCadence.DeviceDebounceMs), ApplyBlueLight);
        _brightnessTimer = new UiDebounce(TimeSpan.FromMilliseconds(TelemetryCadence.DeviceDebounceMs), ApplyBrightness);
        _volumeTimer = new UiDebounce(TimeSpan.FromMilliseconds(TelemetryCadence.DeviceDebounceMs), ApplyVolume);
        _statePollTimer = new UiPeriodicTimer(TimeSpan.FromMilliseconds(TelemetryCadence.SystemStatePollMs),
            () => { _ = PollSystemStateAsync(); });
        _gpuActivityTimer = new UiPeriodicTimer(TimeSpan.FromMilliseconds(TelemetryCadence.GpuActivityPollMs),
            () => { _ = RefreshGpuActivityAsync(); });
        foreach (var slider in new[] { BlueLightSlider, BrightnessSlider, VolumeSlider })
        {
            slider.AddHandler(UIElement.PointerPressedEvent,
                new PointerEventHandler((s, _) => _activeSlider = s as Slider), handledEventsToo: true);
            slider.AddHandler(UIElement.PointerReleasedEvent,
                new PointerEventHandler((s, _) => { if (ReferenceEquals(_activeSlider, s)) _activeSlider = null; }), handledEventsToo: true);
            slider.AddHandler(UIElement.PointerCanceledEvent,
                new PointerEventHandler((s, _) => { if (ReferenceEquals(_activeSlider, s)) _activeSlider = null; }), handledEventsToo: true);
            slider.AddHandler(UIElement.PointerCaptureLostEvent,
                new PointerEventHandler((s, _) => { if (ReferenceEquals(_activeSlider, s)) _activeSlider = null; }), handledEventsToo: true);
        }
        Loaded += (_, _) =>
        {
            AppServices.Hardware.FullDutyStatusChanged -= OnFanStatusChanged;
            AppServices.Hardware.FullDutyStatusChanged += OnFanStatusChanged;
            if (AppServices.FanController is { } controller)
            {
                controller.ActiveChanged -= OnFanStatusChanged;
                controller.ActiveChanged += OnFanStatusChanged;
            }
            _window = WindowHelper.FindWindow(this);
            _windowActive = _window is not null && WindowHelper.IsShown(_window);
            if (_window is not null)
            {
                _window.VisibilityChanged -= OnWindowVisibilityChanged;
                _window.VisibilityChanged += OnWindowVisibilityChanged;
                _window.Activated -= OnWindowStateChanged;
                _window.Activated += OnWindowStateChanged;
            }
            try { SystemEventService.EnsureStarted(); } catch { }
            SystemEventService.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            SystemEventService.DisplaySettingsChanged += OnDisplaySettingsChanged;
            if (AppServices.Osd is { } osd)
            {
                osd.LockKeysChanged -= OnLockKeysChanged;
                osd.LockKeysChanged += OnLockKeysChanged;
            }
            ThemeService.ThemeApplied -= OnThemeApplied;
            ThemeService.ThemeApplied += OnThemeApplied;
            if (!_initialized) _initialized = true;
            ReloadAll();
            UpdateDashboardLayout(ActualWidth, force: true);
            UpdatePollingState();
            _ = RefreshGpuActivityAsync();
        };
        Unloaded += (_, _) =>
        {
            if (_window is not null)
            {
                _window.VisibilityChanged -= OnWindowVisibilityChanged;
                _window.Activated -= OnWindowStateChanged;
            }
            AppServices.Hardware.FullDutyStatusChanged -= OnFanStatusChanged;
            if (AppServices.FanController is { } controller) controller.ActiveChanged -= OnFanStatusChanged;
            _window = null;
            _windowActive = false;
            StopPollingTimers();
            SystemEventService.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            if (AppServices.Osd is { } osd) osd.LockKeysChanged -= OnLockKeysChanged;
            ThemeService.ThemeApplied -= OnThemeApplied;
        };
    }

    private void OnFanStatusChanged(object? sender, EventArgs e) => UiThread.Post(RefreshFanSelection);

    private void OnThemeApplied(object? sender, EventArgs e)
    {
        if (!IsLoaded) return;
        RefreshThemeBrushes();
    }

    private void RefreshThemeBrushes()
    {
        Brush primary = ThemeResources.PrimaryText(this);
        Brush secondary = ThemeResources.SecondaryText(this);
        foreach (var row in SystemTogglePanel.Children.OfType<Grid>())
        {
            foreach (var text in row.Children.OfType<TextBlock>())
                text.Foreground = Grid.GetColumn(text) == 0 ? primary : secondary;
        }
        foreach (var panel in LockKeyPanel.Children.OfType<StackPanel>())
        {
            int index = 0;
            foreach (var text in panel.Children.OfType<TextBlock>())
                text.Foreground = index++ == 0 ? primary : secondary;
        }
        UpdateLockIndicator(_capsIndicator, _lastCapsLockState == true);
        UpdateLockIndicator(_numIndicator, _lastNumLockState == true);
        UpdateLockIndicator(_scrollIndicator, _lastScrollLockState == true);
        GpuActivityDot.Background = ThemeResources.Brush(GpuActivityDot, _gpuActivityDotBrush,
            ActivityFallbackColor(_gpuActivityDotBrush, ThemeResources.IsDark(GpuActivityDot)));
    }

    public void RefreshFanSelection()
    {
        if (IsLoaded && !_loading && FanModeCombo.IsEnabled && !FanModeCombo.IsDropDownOpen &&
            AppServices.Hardware.Capabilities.HasFanControl) ReloadFanRuleOptions();
    }

    private void OnWindowStateChanged(object sender, WindowActivatedEventArgs e)
    {
        _windowActive = e.WindowActivationState != WindowActivationState.Deactivated;
        UpdatePollingState();
    }

    private void OnWindowVisibilityChanged(object sender, WindowVisibilityChangedEventArgs e) => UpdatePollingState();

    private void StopPollingTimers()
    {
        _lockTimer.Stop();
        _statePollTimer.Stop();
        _gpuActivityTimer.Stop();
    }

    /// <summary>
    /// Periodic dashboard polling only runs while the page is attached, visible and the window
    /// is foreground. The tray/minimized state therefore costs no polling CPU.
    /// </summary>
    private void UpdatePollingState()
    {
        var window = _window;
        bool active = IsPageVisible && window is not null && WindowHelper.IsShown(window) && _windowActive &&
                      !WindowHelper.IsMinimized(window);
        if (!active)
        {
            StopPollingTimers();
            return;
        }
        if (!_lockTimer.IsRunning) _lockTimer.Start();
        if (!_statePollTimer.IsRunning) _statePollTimer.Start();
        if (!_gpuActivityTimer.IsRunning) _gpuActivityTimer.Start();
        RefreshLockKeys();
        _ = RefreshGpuActivityAsync();
    }

    public void OnNavigatedTo()
    {
        if (!_initialized)
        {
            _initialized = true;
            PrepareInitialLayout();
        }
        if (IsLoaded) ReloadAll();
        if (AppServices.Telemetry is not null) UpdateTelemetry(AppServices.Telemetry.Current);
        UpdatePollingState();
    }

    /// <summary>
    /// Builds the capability-gated card skeleton synchronously before the first window
    /// measurement. The async hardware read then fills values without changing card
    /// visibility, so the initial window height is fitted to the real dashboard layout
    /// instead of falling back to the oversized default height.
    /// </summary>
    private void PrepareInitialLayout()
    {
        var cap = AppServices.Hardware.Capabilities;
        _loading = true;
        try
        {
            UpdatePowerRowLayout(cap);
            UpdateGpuSelector();
            bool hasGpuActivity = cap.HasIntegratedGpu || cap.HasDiscreteGpu;
            GpuSwitchCard.Visibility = cap.HasGpuSwitch || hasGpuActivity ? Visibility.Visible : Visibility.Collapsed;
            GpuModeRow.Visibility = cap.HasGpuSwitch ? Visibility.Visible : Visibility.Collapsed;
            GpuSwitchTitle.Text = AppServices.Loc[cap.HasGpuSwitch ? "Controls.GpuSwitch" : "Gpu.Manage.Title"];
            if (cap.HasGpuSwitch)
            {
                var loc = AppServices.Loc;
                GpuStatusGrid.Visibility = hasGpuActivity ? Visibility.Visible : Visibility.Collapsed;
                GpuCurrentModeLabel.Text = loc["Controls.Gpu.CurrentMode"];
                GpuIntegratedLabel.Text = loc["Controls.Gpu.IntegratedGpu"];
                GpuDiscreteLabel.Text = loc["Controls.Gpu.DiscreteGpu"];
                GpuCurrentModeValue.Text = loc["Common.Dash"];
                GpuIntegratedValue.Text = string.IsNullOrWhiteSpace(cap.IntegratedGpuName)
                    ? loc["Controls.Gpu.StatusAbsent"] : cap.IntegratedGpuName;
                GpuDiscreteValue.Text = string.IsNullOrWhiteSpace(cap.DiscreteGpuName)
                    ? loc["Controls.Gpu.StatusAbsent"] : cap.DiscreteGpuName;
            }
            BlueLightPanel.Visibility = cap.HasBlueLightFilter ? Visibility.Visible : Visibility.Collapsed;
            BrightnessPanel.Visibility = cap.HasBrightness ? Visibility.Visible : Visibility.Collapsed;
            VolumePanel.Visibility = cap.HasVolume ? Visibility.Visible : Visibility.Collapsed;
            ApplySystemToggles(cap, null, null, null, (false, false, false));
            RefreshLockKeys(force: true);
            UpdateDisplayCardLayout();
            var loc2 = AppServices.Loc;
            var missing = ComponentHealth.GetMissing(cap, AppServices.Settings.Current);
            ComponentsBar.Title = loc2["Components.MissingTitle"];
            ComponentsBar.Message = string.Format(loc2["Components.MissingMessage"], ComponentHealth.FormatMissing(missing, loc2));
            ComponentsBar.IsOpen = !AppEnvironment.IsSafeMode && missing.Count > 0;
        }
        finally
        {
            _loading = false;
        }
        UpdateDashboardLayout(ActualWidth, force: true);
    }

    private void DashboardPage_SizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateDashboardLayout(e.NewSize.Width);

    private void DashboardRow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.01 && sender is AdaptiveCardPanel row) BalanceCardRow(row);
    }

    // Avoid 3+1 telemetry rows; with three cards in two columns, let the last fill its row.
    private void BalanceCardRow(AdaptiveCardPanel row, double? availableWidth = null)
    {
        double width = availableWidth is > 1 ? availableWidth.Value : row.ActualWidth;
        int fit = AdaptiveCardPanel.ComputeColumnCount(width, row.Spacing, row.MinColumnWidth, 4);
        int visible = row.Children.Cast<UIElement>().Count(child => child.Visibility == Visibility.Visible);
        if (row == TelemetryPanel) row.MaxColumns = visible == 4 && fit == 3 ? 2 : 4;
        AdaptiveCardPanel.SetSpan(row == TelemetryPanel ? StorageCard : WinPowerCard, visible == 3 && fit == 2 ? 2 : 1);
    }

    /// <summary>
    /// Stack the controls on narrow screens; on wide/maximized windows the GPU switch
    /// joins the power-mode row and the display, internal display, system switches and lock
    /// keys cards flow below.
    /// </summary>
    private void UpdateDashboardLayout(double pageWidth, bool force = false)
    {
        if (PowerRow is null || ControlRow is null || WideControlPanel is null) return;
        var content = PageScroll.Content as FrameworkElement;
        double contentWidth = Math.Max(0, pageWidth - PageScroll.Padding.Left - PageScroll.Padding.Right -
            (content is not null ? content.Margin.Left + content.Margin.Right : 0));
        BalanceCardRow(TelemetryPanel, contentWidth);
        int columns = contentWidth >= 1180 ? 3 : contentWidth >= 780 ? 2 : 1;
        if (!force && _dashboardColumns == columns) return;
        _dashboardColumns = columns;
        bool wide = columns == 3;
        bool hasPowerCards = PowerModeCard.Visibility == Visibility.Visible || FanRuleCard.Visibility == Visibility.Visible ||
                             WinPowerCard.Visibility == Visibility.Visible || (wide && GpuSwitchCard.Visibility == Visibility.Visible);
        PowerRow.Visibility = hasPowerCards ? Visibility.Visible : Visibility.Collapsed;
        if (wide)
        {
            PowerRow.MaxColumns = 4;
            MoveToPanel(PowerRow, GpuSwitchCard);
            BalanceCardRow(PowerRow, contentWidth);
            GpuSwitchCard.Margin = new Thickness(0);
            MoveToPanel(WideControlPanel, DisplayCard);
            MoveToPanel(WideControlPanel, DisplayModeCard);
            MoveToPanel(WideControlPanel, SystemCard);
            MoveToPanel(WideControlPanel, LockKeysCard);
            DisplayCard.Margin = new Thickness(0);
            DisplayModeCard.Margin = new Thickness(0);
            SystemCard.Margin = new Thickness(0);
            LockKeysCard.Margin = new Thickness(0);
            WideControlPanel.Visibility = Visibility.Visible;
            ControlRow.Visibility = Visibility.Collapsed;
            return;
        }

        PowerRow.MaxColumns = 3;
        MoveToPanel(LeftControlColumn, GpuSwitchCard, 0);
        MoveToPanel(LeftControlColumn, DisplayCard, 1);
        MoveToPanel(RightControlColumn, DisplayModeCard, 0);
        MoveToPanel(RightControlColumn, SystemCard, 1);
        MoveToPanel(RightControlColumn, LockKeysCard, 2);
        BalanceCardRow(PowerRow, contentWidth);
        bool hasDisplay = DisplayCard.Visibility == Visibility.Visible;
        GpuSwitchCard.Margin = hasDisplay ? new Thickness(0, 0, 0, UiLayout.CardGap) : default;
        DisplayCard.Margin = new Thickness(0);
        DisplayModeCard.Margin = new Thickness(0, 0, 0, UiLayout.CardGap);
        SystemCard.Margin = new Thickness(0, 0, 0, UiLayout.CardGap);
        LockKeysCard.Margin = new Thickness(0);
        WideControlPanel.Visibility = Visibility.Collapsed;
        ControlRow.Visibility = Visibility.Visible;

        bool leftVisible = GpuSwitchCard.Visibility == Visibility.Visible || hasDisplay;
        bool stacked = columns == 1 && leftVisible;
        LeftControlColumn.Visibility = leftVisible ? Visibility.Visible : Visibility.Collapsed;
        LeftControlColumn.Margin = stacked ? new Thickness(0, 0, 0, UiLayout.CardGap) : default;
        Grid.SetColumnSpan(LeftControlColumn, stacked ? 3 : 1);
        Grid.SetRow(RightControlColumn, stacked ? 1 : 0);
        Grid.SetColumn(RightControlColumn, leftVisible && !stacked ? 2 : 0);
        Grid.SetColumnSpan(RightControlColumn, leftVisible && !stacked ? 1 : 3);
    }

    private void MoveToPanel(Panel target, FrameworkElement child, int index = -1)
    {
        Panel? current = VisualTreeHelper.GetParent(child) as Panel ?? child.Parent as Panel;
        if (current is null)
        {
            foreach (var candidate in new Panel[] { PowerRow, LeftControlColumn, RightControlColumn, WideControlPanel })
            {
                if (candidate.Children.Contains(child))
                {
                    current = candidate;
                    break;
                }
            }
        }
        if (current is not null)
        {
            if (ReferenceEquals(current, target))
            {
                int existing = target.Children.IndexOf(child);
                if (index >= 0 && existing >= 0 && existing != index && index < target.Children.Count)
                    target.Children.RemoveAt(existing);
                else
                    return;
            }
            else
            {
                current.Children.Remove(child);
            }
        }
        if (index < 0 || index >= target.Children.Count) target.Children.Add(child);
        else target.Children.Insert(index, child);
    }

    /// <summary>Measures the unconstrained content height for a given page width (window auto-fit).</summary>
    public double MeasureNaturalHeight(double pageWidth)
    {
        if (PageScroll?.Content is not FrameworkElement content) return double.NaN;
        // The page may not have been laid out yet when the window computes its initial
        // height, so ActualWidth is still zero. Apply the responsive layout for the target
        // width first; otherwise the measurement uses the single-column layout and the
        // window opens far taller than the multi-column content it actually shows.
        UpdateDashboardLayout(pageWidth, force: true);
        // Measure subtracts content.Margin itself, so only remove the ScrollViewer padding here.
        double available = Math.Max(200, pageWidth - PageScroll.Padding.Left - PageScroll.Padding.Right);
        content.InvalidateMeasure();
        content.Measure(new Size(available, double.PositiveInfinity));
        double height = content.DesiredSize.Height + PageScroll.Padding.Top + PageScroll.Padding.Bottom;
        content.InvalidateMeasure();
        return height;
    }

    // -----------------------------------------------------------------
    // Load / reload
    // -----------------------------------------------------------------
    private sealed record DashboardRead(
        PowerMode? Power,
        IReadOnlyList<PowerMode> AvailableModes,
        bool WinPowerSupported,
        WindowsPowerMode WinAc,
        WindowsPowerMode WinDc,
        DisplayModeSnapshot Display,
        bool FanKnown,
        FanMode? Fan,
        bool FanSavedOnly,
        bool FanHandedBack,
        bool? TurboFan,
        bool? Noiseless,
        GpuSwitchInfo? GpuSwitch,
        bool? Touchpad,
        bool? Camera,
        bool? Airplane,
        (bool WinKeyLock, bool SwapWinFn, bool FnKeyLock) Keyboard,
        double? BlueLight,
        int? Brightness,
        int? Volume,
        bool? Muted);

    private int _reloadVersion;

    /// <summary>
    /// Collects every slow hardware reading (DCHU, WMI, display modes) off the UI thread so
    /// switching to the dashboard never blocks the frame while the device services respond.
    /// </summary>
    private static DashboardRead ReadDashboard()
    {
        var hardware = AppServices.Hardware;
        var cap = hardware.Capabilities;
        PowerMode? power = hardware.TryGetPowerMode(out var mode) ? mode : null;
        var available = cap.CanSwitchPowerMode ? hardware.GetAvailablePowerModes() : Array.Empty<PowerMode>();
        bool winPower = WindowsPowerModeService.IsSupported;
        var display = DisplayModeService.GetSnapshot();
        FanMode fan = default;
        bool fanSavedOnly = false, fanHandedBack = false;
        bool fanKnown = cap.HasFanControl && hardware.TryGetFanMode(out fan, out fanSavedOnly, out fanHandedBack);
        bool? turbo = cap.HasTurboFanSwitch && hardware.TryReadTurboFan(out var t) ? t : null;
        bool? noiseless = cap.HasNoiselessMode && hardware.TryReadNoiselessMode(out var n) ? n : null;
        GpuSwitchInfo? gpuSwitch = cap.HasGpuSwitch ? hardware.GetGpuSwitchInfo() : null;
        bool? touchpad = cap.HasTouchpadControl ? hardware.ReadTouchpad() : null;
        bool? camera = cap.HasCameraControl ? hardware.ReadCamera() : null;
        bool? airplane = cap.HasAirplaneControl ? hardware.ReadAirplaneMode() : null;
        var keyboard = cap.HasKeyboardSettings ? hardware.ReadKeyboardSettings() : (false, false, false);
        double? blue = cap.HasBlueLightFilter && hardware.Os.TryGetBlueLightPercent(out var b) ? b : null;
        int? brightness = cap.HasBrightness && hardware.Os.TryGetBrightness(out var br) ? br : null;
        int? volume = null;
        bool? muted = null;
        if (cap.HasVolume && hardware.Os.TryGetVolume(out var v, out var m))
        {
            volume = v;
            muted = m;
        }
        return new DashboardRead(power, available, winPower,
            winPower ? WindowsPowerModeService.ReadAc() : default,
            winPower ? WindowsPowerModeService.ReadDc() : default,
            display, fanKnown, fanKnown ? fan : null, fanSavedOnly, fanHandedBack, turbo, noiseless,
            gpuSwitch, touchpad, camera, airplane, keyboard, blue, brightness, volume, muted);
    }

    private void ApplyDashboard(DashboardRead read, HardwareCapabilities cap)
    {
        UpdatePowerRowLayout(cap);
        _powerMode = read.Power;
        ApplyPowerModeOptions(_powerMode, read.AvailableModes);
        if (read.WinPowerSupported) ApplyWindowsPowerModes(read.WinAc, read.WinDc);
        ShowDisplayModes(read.Display);
        if (cap.HasFanControl)
            ApplyFanRuleOptions(read.FanKnown, read.Fan, read.FanSavedOnly, read.FanHandedBack, read.TurboFan, read.Noiseless);
        ApplyGpuSwitch(read.GpuSwitch);
        ApplySystemToggles(cap, read.Touchpad, read.Camera, read.Airplane, read.Keyboard);

        _suppressSliderWrites = true;
        try
        {
            if (cap.HasBlueLightFilter && read.BlueLight is double blue)
            {
                BlueLightSlider.Value = SettingRanges.BlueLight.Clamp(blue);
                BlueLightValue.Text = $"{BlueLightSlider.Value:0}%";
                BlueLightPanel.Visibility = Visibility.Visible;
            }
            else BlueLightPanel.Visibility = Visibility.Collapsed;

            if (cap.HasBrightness && read.Brightness is int bright)
            {
                BrightnessSlider.Value = SettingRanges.Brightness.Clamp(bright);
                BrightnessValue.Text = $"{BrightnessSlider.Value:0}%";
                BrightnessPanel.Visibility = Visibility.Visible;
            }
            else BrightnessPanel.Visibility = Visibility.Collapsed;

            if (cap.HasVolume && read.Volume is int vol && read.Muted is bool muted)
            {
                VolumeSlider.Value = SettingRanges.Volume.Clamp(vol);
                SetMuteToggle(muted);
                UpdateVolumeLabel(VolumeSlider.Value);
                VolumePanel.Visibility = Visibility.Visible;
            }
            else VolumePanel.Visibility = Visibility.Collapsed;
            UpdateDisplayCardLayout();
        }
        finally { _suppressSliderWrites = false; }
    }

    private async void ReloadAll()
    {
        if (!IsLoaded) return;
        int version = ++_reloadVersion;
        var cap = AppServices.Hardware.Capabilities;
        _loading = true;
        try
        {
            UpdatePowerRowLayout(cap);
            var read = await Task.Run(ReadDashboard);
            if (version != _reloadVersion || !IsLoaded) return;
            ApplyDashboard(read, cap);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Dashboard refresh failed", ex);
        }
        finally
        {
            if (version == _reloadVersion)
            {
                _loading = false;
                _suppressSliderWrites = false;
            }
        }
        if (version != _reloadVersion || !IsLoaded) return;
        RefreshLockKeys();
        if (AppServices.Telemetry is not null) UpdateTelemetry(AppServices.Telemetry.Current);
        var loc = AppServices.Loc;
        var missing = ComponentHealth.GetMissing(cap, AppServices.Settings.Current);
        ComponentsBar.Title = loc["Components.MissingTitle"];
        ComponentsBar.Message = string.Format(loc["Components.MissingMessage"], ComponentHealth.FormatMissing(missing, loc));
        ComponentsBar.IsOpen = !AppEnvironment.IsSafeMode && missing.Count > 0;
    }

    private void ReloadWindowsPowerModes()
    {
        if (!WindowsPowerModeService.IsSupported) return;
        ApplyWindowsPowerModes(WindowsPowerModeService.ReadAc(), WindowsPowerModeService.ReadDc());
    }

    private void ApplyWindowsPowerModes(WindowsPowerMode ac, WindowsPowerMode dc)
    {
        bool previous = _loading;
        _loading = true;
        try
        {
            WinPowerAcCombo.ItemsSource = _winPowerOptions;
            WinPowerDcCombo.ItemsSource = _winPowerOptions;
            WinPowerAcCombo.SelectedItem = _winPowerOptions.FirstOrDefault(o => o.Mode == ac) ?? _winPowerOptions[1];
            WinPowerDcCombo.SelectedItem = _winPowerOptions.FirstOrDefault(o => o.Mode == dc) ?? _winPowerOptions[1];
        }
        finally { _loading = previous; }
    }

    private void WinPowerCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (WinPowerAcCombo.SelectedItem is not WindowsPowerModeOption ac ||
            WinPowerDcCombo.SelectedItem is not WindowsPowerModeOption dc) return;
        WinPowerAcCombo.IsEnabled = false;
        WinPowerDcCombo.IsEnabled = false;
        bool ok;
        try
        {
            ok = WindowsPowerModeService.Set(ac.Mode, AppServices.Hardware.Capabilities.HasBattery ? dc.Mode : null);
        }
        finally
        {
            WinPowerAcCombo.IsEnabled = true;
            WinPowerDcCombo.IsEnabled = true;
        }
        if (!ok)
        {
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
            ReloadWindowsPowerModes();
        }
    }

    // -----------------------------------------------------------------
    // Internal display resolution / refresh rate
    // -----------------------------------------------------------------
    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (!UiThread.HasAccess)
        {
            UiThread.Post(() =>
            {
                if (IsPageVisible) ReloadDisplayModes();
            });
            return;
        }
        if (IsPageVisible) ReloadDisplayModes();
    }

    private void ReloadDisplayModes() => ShowDisplayModes(DisplayModeService.GetSnapshot());

    internal void ShowDisplayModes(DisplayModeSnapshot snapshot)
    {
        bool previous = _displayModeLoading;
        _displayModeLoading = true;
        try
        {
            bool canApply = snapshot.CanApply;
            _displaySnapshot = snapshot;
            bool hasCurrent = snapshot.HasResolution || snapshot.HasRefreshRate;
            var preferred = !canApply && !hasCurrent ? snapshot.PreferredMode : null;
            bool hasPreferred = preferred is { Width: > 0, Height: > 0 } or { RefreshRate: > 1 and <= 1000 };
            DisplayModeDesc.Text = AppServices.Loc[canApply ? "Controls.DisplayMode.Desc" :
                hasCurrent ? "Controls.DisplayMode.ReadOnly" : hasPreferred ? "Controls.DisplayMode.Preferred" :
                "Controls.DisplayMode.Unavailable"];
            _displayModeCanApply = canApply;
            DisplayResolutionCombo.IsEnabled = canApply;
            DisplayRefreshCombo.IsEnabled = canApply;
            string displayName = snapshot.DisplayName.Trim();
            DisplayModelText.Text = displayName;
            string displayTip = AppServices.Loc["DisplayInfo.Tooltip"];
            ToolTipService.SetToolTip(DisplayModelPill,
                displayName.Length > 0 ? $"{displayTip} · {displayName}" : displayTip);
            AutomationProperties.SetName(DisplayModelPill,
                displayName.Length > 0 ? $"{displayTip}: {displayName}" : displayTip);
            DisplayModelPill.Visibility = displayName.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            DisplayModeApplyButton.IsEnabled = false;
            if (!canApply)
            {
                DisplayResolutionCombo.IsDropDownOpen = DisplayRefreshCombo.IsDropDownOpen = false;
                // The disabled fields show one verified reading each, never a draft,
                // a list of possible modes, or a mixture of current and preferred values.
                int width = preferred?.Width ?? snapshot.Width;
                int height = preferred?.Height ?? snapshot.Height;
                int rate = preferred?.RefreshRate ?? snapshot.RefreshRate;
                var size = width > 0 && height > 0 ? new DisplayResolutionOption { Width = width, Height = height } : null;
                var refresh = rate is > 1 and <= 1000 ? new DisplayRefreshOption { RefreshRate = rate } : null;
                DisplayResolutionCombo.ItemsSource = size is null ? null : new[] { size };
                DisplayResolutionCombo.SelectedItem = size;
                DisplayRefreshCombo.ItemsSource = refresh is null ? null : new[] { refresh };
                DisplayRefreshCombo.SelectedItem = refresh;
                return;
            }
            var resolutions = snapshot.Modes
                .GroupBy(m => (m.Width, m.Height))
                .Select(g => new DisplayResolutionOption { Width = g.Key.Width, Height = g.Key.Height })
                .OrderByDescending(r => (long)r.Width * r.Height)
                .ThenByDescending(r => r.Width)
                .ToList();
            DisplayResolutionCombo.ItemsSource = resolutions;
            var selected = resolutions.Single(r => r.Width == snapshot.Width && r.Height == snapshot.Height);
            DisplayResolutionCombo.SelectedItem = selected;
            PopulateRefreshOptions(selected, snapshot.RefreshRate);
            UpdateDisplayModeApplyState();
        }
        finally
        {
            _displayModeLoading = previous;
        }
    }

    private async void DisplayModelPill_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_displayInfoWindow is { IsClosed: false } existing)
            {
                try { if (WindowHelper.IsShown(existing)) existing.Activate(); } catch { }
                return;
            }
            var info = await Task.Run(DisplayInfoService.GetDisplayInfo);
            var loc = AppServices.Loc;
            var entries = new List<(string Label, string Value)>();
            void Add(string key, string? value)
            {
                if (!string.IsNullOrWhiteSpace(value)) entries.Add((loc[key], value!.Trim()));
            }
            Add("DisplayInfo.Name", info.DisplayName);
            Add("DisplayInfo.Id", info.DisplayId);
            Add("DisplayInfo.Model", info.Model);
            Add("DisplayInfo.Type", DisplayTypeText(info));
            Add("DisplayInfo.Manufacture", info is { ManufactureWeek: int week, ManufactureYear: int year }
                ? string.Format(loc["DisplayInfo.ManufactureFormat"], week, year) : null);
            Add("DisplayInfo.Serial", string.IsNullOrWhiteSpace(info.Serial) ? loc["DisplayInfo.None"] : info.Serial);
            Add("DisplayInfo.Size", DisplaySizeText(info));
            Add("DisplayInfo.Aspect", info.AspectRatio);
            Add("DisplayInfo.Resolution", info.PreferredWidth > 0 && info.PreferredHeight > 0
                ? $"{info.PreferredWidth} × {info.PreferredHeight}" : null);
            Add("DisplayInfo.PixelDensity", info.PixelDensity is double ppi
                ? $"{ppi.ToString("0", CultureInfo.InvariantCulture)} ppi" : null);
            Add("DisplayInfo.Gamma", info.Gamma is double gamma
                ? gamma.ToString("0.00", CultureInfo.InvariantCulture) : null);
            Add("DisplayInfo.Dpms", DisplayDpmsText(info, loc));
            Add("DisplayInfo.Input", DisplayInputText(info, loc));
            Add("DisplayInfo.Edid", info.EdidVersion);
            if (entries.Count == 0) return;
            var dialog = new SystemInfoWindow();
            _displayInfoWindow = dialog;
            dialog.Closed += (_, _) => { if (ReferenceEquals(_displayInfoWindow, dialog)) _displayInfoWindow = null; };
            dialog.LoadDetails(loc["DisplayInfo.Title"], entries);
            await dialog.ShowForOwnerAsync(WindowHelper.FindWindow(this));
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Display info window failed", ex);
        }
    }

    private static string? DisplayTypeText(DisplayDetailInfo info)
    {
        if (!info.HasData) return null;
        if (info.DiagonalInch is double diagonal && diagonal > 0)
            return $"{diagonal.ToString("0.0", CultureInfo.InvariantCulture)}\" LCD";
        return "LCD";
    }

    private static string? DisplaySizeText(DisplayDetailInfo info)
    {
        if (info.WidthMm <= 0 || info.HeightMm <= 0) return null;
        string size = $"{info.WidthMm} mm × {info.HeightMm} mm";
        if (info.DiagonalInch is double diagonal && diagonal > 0)
            size += $" ({diagonal.ToString("0.0", CultureInfo.InvariantCulture)}\")";
        return size;
    }

    private static string? DisplayDpmsText(DisplayDetailInfo info, LocalizationService loc)
    {
        if (!info.HasData) return null;
        var modes = new List<string>();
        if (info.DpmsStandby) modes.Add(loc["DisplayInfo.Dpms.Standby"]);
        if (info.DpmsSuspend) modes.Add(loc["DisplayInfo.Dpms.Suspend"]);
        if (info.DpmsOff) modes.Add(loc["DisplayInfo.Dpms.Off"]);
        return modes.Count == 0 ? loc["DisplayInfo.None"] : string.Join(" · ", modes);
    }

    private static string? DisplayInputText(DisplayDetailInfo info, LocalizationService loc)
    {
        if (info.DigitalInput is not bool digital) return null;
        var parts = new List<string> { loc[digital ? "DisplayInfo.Digital" : "DisplayInfo.Analog"] };
        if (info.InputInterface.Length > 0) parts.Add(info.InputInterface);
        if (info.BitsPerChannel is int bits) parts.Add($"{bits} bpc");
        return string.Join(" · ", parts);
    }

    private void PopulateRefreshOptions(DisplayResolutionOption resolution, int preferredRate)
    {
        var rates = (_displaySnapshot?.Modes ?? [])
            .Where(m => m.Width == resolution.Width && m.Height == resolution.Height)
            .Select(m => m.RefreshRate)
            .Distinct()
            .OrderByDescending(r => r)
            .Select(r => new DisplayRefreshOption { RefreshRate = r })
            .ToList();
        bool previous = _displayModeLoading;
        _displayModeLoading = true;
        try
        {
            DisplayRefreshCombo.ItemsSource = rates;
            // Only a user-selected new resolution may default to a supported draft
            // rate. The initial selection must always be the verified current rate.
            var selected = rates.FirstOrDefault(r => r.RefreshRate == preferredRate);
            if (_displaySnapshot is { CanApply: true } snapshot &&
                (resolution.Width != snapshot.Width || resolution.Height != snapshot.Height))
                selected ??= rates.FirstOrDefault();
            DisplayRefreshCombo.SelectedItem = selected;
        }
        finally { _displayModeLoading = previous; }
    }

    private void DisplayResolutionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_displayModeLoading || _displaySnapshot is not { CanApply: true } snapshot) return;
        if (DisplayResolutionCombo.SelectedItem is DisplayResolutionOption resolution)
            PopulateRefreshOptions(resolution, snapshot.RefreshRate);
        UpdateDisplayModeApplyState();
    }

    private void DisplayRefreshCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_displayModeLoading) return;
        UpdateDisplayModeApplyState();
    }

    private DisplayModeOption? PendingDisplayMode()
    {
        if (_displaySnapshot is not { CanApply: true } snapshot || !_displayModeCanApply ||
            DisplayResolutionCombo.SelectedItem is not DisplayResolutionOption resolution ||
            DisplayRefreshCombo.SelectedItem is not DisplayRefreshOption refresh) return null;
        var pending = new DisplayModeOption(resolution.Width, resolution.Height, refresh.RefreshRate);
        return (pending.Width != snapshot.Width || pending.Height != snapshot.Height || pending.RefreshRate != snapshot.RefreshRate) &&
            snapshot.Modes.Contains(pending) ? pending : null;
    }

    private void UpdateDisplayModeApplyState()
    {
        if (DisplayModeApplyButton is not null) DisplayModeApplyButton.IsEnabled = PendingDisplayMode() is not null;
    }

    private void DisplayModeApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (PendingDisplayMode() is not { } mode) return;
        DisplayModeApplyButton.IsEnabled = false;
        bool ok = DisplayModeService.TryApply(mode.Width, mode.Height, mode.RefreshRate, out var error);
        if (!ok)
        {
            if (!string.IsNullOrWhiteSpace(error))
                AppEnvironment.Log("Internal display mode apply failed: " + error);
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
        }
        ReloadDisplayModes();
    }

    // -----------------------------------------------------------------
    // Power mode + default fan rule
    // -----------------------------------------------------------------
    private void UpdatePowerRowLayout(HardwareCapabilities cap)
    {
        PowerModeCard.Visibility = cap.CanSwitchPowerMode ? Visibility.Visible : Visibility.Collapsed;
        FanRuleCard.Visibility = cap.HasFanControl ? Visibility.Visible : Visibility.Collapsed;
        WinPowerCard.Visibility = WindowsPowerModeService.IsSupported ? Visibility.Visible : Visibility.Collapsed;
        WinPowerDcLabel.Visibility = WinPowerDcCombo.Visibility = cap.HasBattery ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumnSpan(WinPowerAcLabel, cap.HasBattery ? 1 : 3);
        Grid.SetColumnSpan(WinPowerAcCombo, cap.HasBattery ? 1 : 3);
    }

    private void ReloadPowerModeOptions()
    {
        var hardware = AppServices.Hardware;
        ApplyPowerModeOptions(_powerMode, hardware.Capabilities.CanSwitchPowerMode
            ? hardware.GetAvailablePowerModes() : Array.Empty<PowerMode>());
    }

    private void ApplyPowerModeOptions(PowerMode? selectedMode, IReadOnlyList<PowerMode> available)
    {
        var loc = AppServices.Loc;
        foreach (var option in _powerModeOptions)
            option.Display = loc[$"Mode.{option.Mode}"];
        // Only offer the power modes the firmware declares (same list as F3 and the tray menu).
        var visible = available
            .Select(mode => _powerModeOptions.FirstOrDefault(o => o.Mode == mode))
            .Where(o => o is not null)
            .Select(o => o!)
            .ToList();
        bool previous = _loading;
        _loading = true;
        try
        {
            PowerModeCombo.ItemsSource = null;
            PowerModeCombo.ItemsSource = visible;
            PowerModeCombo.SelectedItem = visible.FirstOrDefault(o => o.Mode == selectedMode);
        }
        finally { _loading = previous; }
    }

    private async void PowerModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || PowerModeCombo.SelectedItem is not PowerModeOption option) return;
        PowerModeCombo.IsEnabled = FanModeCombo.IsEnabled = false;
        var mode = option.Mode;
        bool ok = false;
        try
        {
            ok = await Task.Run(() => AppServices.Hardware.Capabilities.CanSwitchPowerMode &&
                AppServices.Hardware.GetAvailablePowerModes().Contains(mode) &&
                AppServices.FanController?.TryDeactivate() != false &&
                AppServices.Hardware.SetPowerModeWithLinkedFan(mode, out var linkedFan) &&
                AppServices.TrySyncFanController(linkedFan));
            if (!IsLoaded) return;
            if (ok)
            {
                if (!AppServices.Settings.Update(s => s.LastPowerMode = mode))
                    FluentDialog.Warn(AppServices.Loc["Common.PreferenceNotSaved"]);
                AppServices.Trends.RecordEvent(TrendEventKinds.Mode, mode.ToString());
                AppServices.Osd.Show(AppServices.Loc["Controls.PowerMode"], AppServices.Loc[$"Mode.{mode}"], OsdGlyphs.PowerMode);
            }
        }
        catch (Exception ex) { AppEnvironment.Log("Dashboard power mode change failed", ex); }
        finally { PowerModeCombo.IsEnabled = FanModeCombo.IsEnabled = true; }
        if (!ok) WarnFanChange();
        if (AppServices.Hardware.TryGetPowerMode(out var actual)) RefreshPowerModeFromHardware(actual);
        else
        {
            _powerMode = null;
            ReloadPowerModeOptions();
            if (AppServices.Hardware.Capabilities.HasFanControl) ReloadFanRuleOptions();
        }
    }

    private static void WarnFanChange() => FluentDialog.Warn(AppServices.Loc[
        AppServices.Hardware.FanAutoRestorePending ? "Fan.RestoreFailed" : "Common.Failed"]);

    public void RefreshPowerModeFromHardware(PowerMode mode)
    {
        _powerMode = mode;
        ReloadPowerModeOptions();
        if (AppServices.Hardware.Capabilities.HasFanControl) ReloadFanRuleOptions();
        else AppServices.FanController?.Deactivate();
    }

    private void ReloadFanRuleOptions()
    {
        var hardware = AppServices.Hardware;
        var cap = hardware.Capabilities;
        bool known = hardware.TryGetFanMode(out var current, out bool savedOnly, out bool handedBack);
        bool? turbo = cap.HasTurboFanSwitch && hardware.TryReadTurboFan(out var t) ? t : null;
        bool? noiseless = cap.HasNoiselessMode && hardware.TryReadNoiselessMode(out var n) ? n : null;
        ApplyFanRuleOptions(known, known ? current : null, savedOnly, handedBack, turbo, noiseless);
    }

    private void ApplyFanRuleOptions(bool known, FanMode? current, bool savedOnly, bool handedBack, bool? turbo, bool? noiseless)
    {
        var loc = AppServices.Loc;
        var options = _powerMode is PowerMode power
            ? FanOptionBuilder.Build(power, loc, AppServices.Hardware.Capabilities) : [];
        if (_powerMode is not { } profile || !AppServices.CanUseFanProfile(profile))
            options.RemoveAll(o => o.Mode == FanMode.Custom);
        _displayedFan = known ? current : null;
        bool hasOverlay = turbo == true || noiseless == true;
        bool previous = _loading;
        _loading = true;
        try
        {
            FanModeCombo.ItemsSource = options;
            FanOptionBuilder.Select(FanModeCombo, FanModePlaceholder, _displayedFan,
                AppServices.FanSelectionPending(_powerMode, _displayedFan, savedOnly, handedBack));
            FanModeCombo.IsEnabled = known && _powerMode.HasValue;
            FanRuleDesc.Text = loc[handedBack ? "Fan.Mode.HandedBack" :
                AppServices.Hardware.UsingSoftwareCurve && AppServices.FanController?.IsActive == true
                    ? "Fan.Mode.SoftwareRunning"
                    : AppServices.Hardware.Capabilities.HasLegacyClevoEc
                        ? "Fan.Mode.DescLegacy" : "Controls.FanRule.Desc"];
            FanRuleNotice.Text = AppServices.FanSelectionNotice(_powerMode, _displayedFan, savedOnly, hasOverlay, handedBack) ?? string.Empty;
            FanRuleNotice.Visibility = FanRuleNotice.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _loading = previous; }
    }

    private async void FanModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || FanModeCombo.SelectedItem is not FanOption option) return;
        FanModePlaceholder.Visibility = Visibility.Collapsed;
        await SelectFanModeAsync(option.Mode);
    }

    private async Task SelectFanModeAsync(FanMode requested)
    {
        if (_powerMode is not { } power || _displayedFan is not { } previous || !FanModeCombo.IsEnabled) return;
        PowerModeCombo.IsEnabled = FanModeCombo.IsEnabled = false;
        var result = FanModeResult.Rejected;
        try { result = await Task.Run(() => AppServices.ChangeFanMode(power, requested, previous)); }
        catch (Exception ex) { AppEnvironment.Log("Dashboard fan mode change failed", ex); }
        finally { PowerModeCombo.IsEnabled = FanModeCombo.IsEnabled = true; }
        if (!IsLoaded) return;
        if (result is FanModeResult.Applied or FanModeResult.HandedBack or FanModeResult.SoftwareControl)
            AppServices.Osd.Show(AppServices.Loc["Controls.FanMode"], AppServices.Loc[$"FanMode.{requested}"], OsdGlyphs.FanMode);
        else if (result != FanModeResult.Unconfirmed) FluentDialog.Warn(AppServices.FanChangeMessage(result));
        _powerMode = AppServices.Hardware.TryGetPowerMode(out var actual) ? actual : null;
        ReloadPowerModeOptions();
        ReloadFanRuleOptions();
    }

    // -----------------------------------------------------------------
    // GPU telemetry selector (integrated / one or more discrete adapters)
    // -----------------------------------------------------------------
    private IReadOnlyList<GpuDeviceInfo> DisplayGpus()
    {
        var caps = AppServices.Hardware.Capabilities;
        if (caps.Gpus.Count > 0) return caps.Gpus;
        var result = new List<GpuDeviceInfo>();
        if (caps.HasDiscreteGpu && !string.IsNullOrWhiteSpace(caps.DiscreteGpuName))
            result.Add(new GpuDeviceInfo
            {
                Id = "discrete:" + caps.DiscreteGpuName, Name = caps.DiscreteGpuName, IsDiscrete = true,
            });
        if (caps.HasIntegratedGpu && !string.IsNullOrWhiteSpace(caps.IntegratedGpuName))
            result.Add(new GpuDeviceInfo
            {
                Id = "integrated:" + caps.IntegratedGpuName, Name = caps.IntegratedGpuName, IsDiscrete = false,
            });
        return result;
    }

    private string GpuRoleLabel(GpuDeviceInfo gpu)
    {
        var loc = AppServices.Loc;
        if (!gpu.IsDiscrete) return loc["Controls.Gpu.IntegratedGpu"];
        var discrete = DisplayGpus().Where(g => g.IsDiscrete).ToList();
        if (discrete.Count <= 1) return loc["Controls.Gpu.DiscreteGpu"];
        int index = discrete.FindIndex(g => string.Equals(g.Id, gpu.Id, StringComparison.OrdinalIgnoreCase)) + 1;
        return $"{loc["Controls.Gpu.DiscreteGpu"]} {Math.Max(1, index)}";
    }

    private void UpdateGpuSelector()
    {
        if (GpuSelectButton is null || GpuSelectText is null) return;
        var caps = AppServices.Hardware.Capabilities;
        var gpus = DisplayGpus();
        if (gpus.Count == 0)
        {
            GpuSelectButton.Visibility = Visibility.Collapsed;
            return;
        }
        if (_selectedGpuId is null || !gpus.Any(g => string.Equals(g.Id, _selectedGpuId, StringComparison.OrdinalIgnoreCase)))
        {
            var primary = gpus.FirstOrDefault(g =>
                              !string.IsNullOrWhiteSpace(caps.GpuName) &&
                              OsHardwareProvider.GpuNamesMatch(g.Name, caps.GpuName))
                          ?? gpus.FirstOrDefault(g => g.IsDiscrete) ?? gpus[0];
            _selectedGpuId = primary.Id;
        }
        var selected = gpus.FirstOrDefault(g => string.Equals(g.Id, _selectedGpuId, StringComparison.OrdinalIgnoreCase))
                       ?? gpus[0];
        bool multiple = gpus.Count > 1;
        GpuSelectButton.Visibility = multiple ? Visibility.Visible : Visibility.Collapsed;
        GpuSelectText.Text = GpuRoleLabel(selected) + "  \u25BE";
        string label = multiple ? AppServices.Loc["Overview.GpuSelect"] : GpuRoleLabel(selected);
        ToolTipService.SetToolTip(GpuSelectButton, multiple ? label : null);
        AutomationProperties.SetName(GpuSelectButton, label);
    }

    private void GpuSelectButton_Click(object sender, RoutedEventArgs e)
    {
        var gpus = DisplayGpus();
        if (gpus.Count <= 1) return;
        var flyout = new MenuFlyout
        {
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft,
            AreOpenCloseAnimationsEnabled = false,
        };
        foreach (var gpu in gpus)
        {
            string role = GpuRoleLabel(gpu);
            string id = gpu.Id;
            var item = new ToggleMenuFlyoutItem
            {
                Text = $"{role} · {gpu.Name}",
                IsChecked = string.Equals(gpu.Id, _selectedGpuId, StringComparison.OrdinalIgnoreCase),
            };
            item.Click += (_, _) =>
            {
                if (string.Equals(_selectedGpuId, id, StringComparison.OrdinalIgnoreCase)) return;
                _selectedGpuId = id;
                UpdateGpuSelector();
                UpdateTelemetry(_snapshot);
                _ = AppServices.Telemetry?.PollOnceAsync();
            };
            flyout.Items.Add(item);
        }
        flyout.ShowAt(GpuSelectButton);
    }

    // -----------------------------------------------------------------
    // GPU switch (upstream-style drop-down)
    // -----------------------------------------------------------------
    private void ReloadGpuSwitch()
    {
        var cap = AppServices.Hardware.Capabilities;
        ApplyGpuSwitch(cap.HasGpuSwitch ? AppServices.Hardware.GetGpuSwitchInfo() : null);
    }

    private static bool SupportsGpuSwitch(GpuSwitchInfo? info) =>
        info is not null && (info.SupportsIntegrated || info.SupportsHybrid || info.SupportsDynamic || info.SupportsDiscrete);

    private void ApplyGpuSwitch(GpuSwitchInfo? info)
    {
        _gpuInfo = info;
        bool hasSwitch = SupportsGpuSwitch(_gpuInfo);
        var cap = AppServices.Hardware.Capabilities;
        bool hasActivity = cap.HasIntegratedGpu || cap.HasDiscreteGpu || AppServices.Hardware.DiscreteGpu.HasGpuActivity;
        bool show = hasSwitch || hasActivity;
        GpuSwitchCard.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        GpuModeRow.Visibility = hasSwitch ? Visibility.Visible : Visibility.Collapsed;
        GpuSwitchTitle.Text = AppServices.Loc[hasSwitch ? "Controls.GpuSwitch" : "Gpu.Manage.Title"];
        if (!show) GpuActivityPanel.Visibility = Visibility.Collapsed;
        UpdateGpuActivityChrome();
        UpdateDashboardLayout(ActualWidth, force: true);
        if (hasSwitch) BuildGpuOptions();
        else GpuModeCombo.ItemsSource = null;
        RefreshGpuStatus();
        _ = RefreshGpuActivityAsync();
    }

    private async Task RefreshGpuActivityAsync()
    {
        if (_gpuActivityRefreshing != 0) return;
        _gpuActivityRefreshing = 1;
        try
        {
            if (!IsPageVisible || (_window is not null && (!WindowHelper.IsShown(_window) || !_windowActive)))
            {
                return;
            }
            var service = AppServices.Hardware.DiscreteGpu;
            bool eligible = GpuSwitchCard.Visibility == Visibility.Visible && service.HasGpuActivity;
            if (!eligible)
            {
                GpuActivityPanel.Visibility = Visibility.Collapsed;
                UpdateGpuActivityChrome();
                return;
            }
            var activity = await service.GetPrimaryActivityAsync();
            if (GpuActivityPanel is null) return;
            UpdateGpuActivityUi(activity);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("GPU activity refresh failed", ex);
        }
        finally
        {
            _gpuActivityRefreshing = 0;
        }
    }

    private void UpdateGpuActivityUi(GpuAdapterActivity activity)
    {
        var loc = AppServices.Loc;
        string appsText = string.Format(loc["Gpu.Activity.Apps"], activity.AppCount);
        string status;
        string dotBrush;
        if (activity.PowerState == GpuPowerState.Active)
        {
            if (activity.DisplayConnected)
            {
                status = activity.Processes.Count > 0
                    ? $"{loc["Gpu.Activity.DisplayAttached"]} · {appsText}"
                    : loc["Gpu.Activity.DisplayAttached"];
                dotBrush = "SystemFillColorCautionBrush";
            }
            else if (activity.Processes.Count > 0)
            {
                status = $"{loc["Gpu.Activity.Active"]} · {appsText}";
                dotBrush = "SystemFillColorCautionBrush";
            }
            else
            {
                status = loc["Gpu.Activity.Idle"];
                dotBrush = "AccentFillColorDefaultBrush";
            }
        }
        else
        {
            status = activity.PowerState switch
            {
                GpuPowerState.D3Sleep => loc["Gpu.Activity.PoweredOff"],
                GpuPowerState.Disabled => loc["Gpu.Activity.Disabled"],
                _ => loc["Gpu.Activity.Unknown"],
            };
            dotBrush = activity.PowerState is GpuPowerState.D3Sleep or GpuPowerState.Disabled
                ? "SystemFillColorSuccessBrush"
                : "TextFillColorTertiaryBrush";
        }
        // App management covers every adapter; the status line still says which GPU the
        // dashboard summary is currently describing (discrete in Hybrid/Dynamic, integrated in iGPU mode).
        string adapterLabel = string.IsNullOrWhiteSpace(activity.Name)
            ? string.Empty
            : loc[activity.IsDiscrete ? "Gpu.Activity.Title" : "Gpu.Activity.TitleIntegrated"];
        GpuActivityTitle.Text = loc["Gpu.Activity.ManageTitle"];
        GpuActivityManageButton.Content = loc["Gpu.Activity.Manage"];
        GpuActivityStatus.Text = string.IsNullOrEmpty(adapterLabel) ? status : $"{adapterLabel} · {status}";
        _gpuActivityDotBrush = dotBrush;
        GpuActivityDot.Background = ThemeResources.Brush(GpuActivityDot, dotBrush,
            ActivityFallbackColor(dotBrush, ThemeResources.IsDark(GpuActivityDot)));
        GpuActivityPanel.Visibility = Visibility.Visible;
        UpdateGpuActivityChrome();
    }

    private static Color ActivityFallbackColor(string key, bool dark) => key switch
    {
        "SystemFillColorCautionBrush" => Color.FromArgb(255, 0xCA, 0x50, 0x10),
        "SystemFillColorSuccessBrush" => Color.FromArgb(255, 0x0F, 0x7B, 0x0F),
        "AccentFillColorDefaultBrush" => dark ? Color.FromArgb(255, 0x60, 0xCD, 0xFF) : Color.FromArgb(255, 0x00, 0x78, 0xD4),
        _ => dark ? Color.FromArgb(255, 0x9A, 0x9A, 0x9A) : Color.FromArgb(255, 0x8A, 0x8A, 0x8A),
    };

    private void UpdateGpuActivityChrome()
    {
        if (GpuActivityDivider is null || GpuActivityPanel is null || GpuStatusGrid is null) return;
        bool statusVisible = GpuStatusGrid.Visibility == Visibility.Visible;
        bool activityVisible = GpuActivityPanel.Visibility == Visibility.Visible;
        GpuActivityDivider.Visibility = statusVisible && activityVisible ? Visibility.Visible : Visibility.Collapsed;
        bool modeVisible = GpuModeRow.Visibility == Visibility.Visible;
        GpuActivityPanel.Margin = statusVisible ? new Thickness(0)
            : new Thickness(0, modeVisible ? 8 : 0, 0, 0);
    }

    private async void GpuActivityManageButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new DiscreteGpuWindow();
            await dialog.ShowDialogForOwner(WindowHelper.FindWindow(this));
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Discrete GPU window failed", ex);
        }
        _ = RefreshGpuActivityAsync();
    }

    private static string GpuModeName(GpuMode mode, LocalizationService loc) => mode switch
    {
        GpuMode.Integrated => loc["Controls.Gpu.Integrated"],
        GpuMode.Discrete => loc["Controls.Gpu.Discrete"],
        GpuMode.Dynamic => loc["Controls.Gpu.Dynamic"],
        _ => loc["Controls.Gpu.Hybrid"],
    };

    /// <summary>Shows the active graphics mode plus integrated/discrete adapter state.</summary>
    private void RefreshGpuStatus()
    {
        if (GpuStatusGrid is null) return;
        if (_gpuInfo is null || GpuSwitchCard.Visibility != Visibility.Visible || GpuModeRow.Visibility != Visibility.Visible)
        {
            GpuStatusGrid.Visibility = Visibility.Collapsed;
            UpdateGpuActivityChrome();
            return;
        }
        var cap = AppServices.Hardware.Capabilities;
        var loc = AppServices.Loc;
        GpuStatusGrid.Visibility = Visibility.Visible;
        GpuCurrentModeLabel.Text = loc["Controls.Gpu.CurrentMode"];
        GpuCurrentModeValue.Text = GpuModeName(_gpuInfo.CurrentMode, loc);

        bool hasIntegrated = cap.HasIntegratedGpu && !string.IsNullOrWhiteSpace(cap.IntegratedGpuName);
        GpuIntegratedLabel.Text = loc["Controls.Gpu.IntegratedGpu"];
        GpuIntegratedValue.Text = hasIntegrated ? cap.IntegratedGpuName : loc["Controls.Gpu.StatusAbsent"];
        SetRowVisible(GpuIntegratedLabel, hasIntegrated);

        bool hasDiscrete = cap.HasDiscreteGpu && !string.IsNullOrWhiteSpace(cap.DiscreteGpuName);
        GpuDiscreteLabel.Text = loc["Controls.Gpu.DiscreteGpu"];
        string discreteState = _gpuInfo.CurrentMode == GpuMode.Integrated
            ? loc["Controls.Gpu.StatusDisabled"]
            : _gpuInfo.CurrentMode == GpuMode.Discrete
                ? loc["Controls.Gpu.StatusActive"]
                : loc["Controls.Gpu.StatusAvailable"];
        GpuDiscreteValue.Text = hasDiscrete ? $"{cap.DiscreteGpuName} · {discreteState}" : loc["Controls.Gpu.StatusAbsent"];
        SetRowVisible(GpuDiscreteLabel, hasDiscrete);

        // Keep the status block from leaving an empty row box when adapters are absent.
        if (!hasIntegrated && !hasDiscrete)
            GpuStatusGrid.Visibility = Visibility.Collapsed;
        UpdateGpuApplyState();
        UpdateGpuActivityChrome();
    }

    private void BuildGpuOptions()
    {
        bool previous = _loading;
        _loading = true;
        try
        {
            if (_gpuInfo is null)
            {
                GpuModeCombo.ItemsSource = null;
                return;
            }
            var loc = AppServices.Loc;
            var options = new List<GpuModeOption>();
            if (_gpuInfo.SupportsIntegrated) options.Add(new GpuModeOption { Mode = GpuMode.Integrated, Display = loc["Controls.Gpu.Integrated"] });
            if (_gpuInfo.SupportsHybrid) options.Add(new GpuModeOption { Mode = GpuMode.Hybrid, Display = loc["Controls.Gpu.Hybrid"] });
            if (_gpuInfo.SupportsDynamic) options.Add(new GpuModeOption { Mode = GpuMode.Dynamic, Display = loc["Controls.Gpu.Dynamic"] });
            if (_gpuInfo.SupportsDiscrete) options.Add(new GpuModeOption { Mode = GpuMode.Discrete, Display = loc["Controls.Gpu.Discrete"] });
            GpuModeCombo.ItemsSource = options;
            GpuModeCombo.SelectedItem = options.FirstOrDefault(o => o.Mode == _gpuInfo.CurrentMode) ?? options.FirstOrDefault();
        }
        finally { _loading = previous; }
        UpdateGpuApplyState();
    }

    private void GpuModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        UpdateGpuApplyState();
    }

    /// <summary>Applying is only possible when the selected mode differs from the active one.</summary>
    private void UpdateGpuApplyState()
    {
        if (GpuApplyButton is null) return;
        bool canApply = _gpuInfo is not null &&
                        GpuModeCombo.SelectedItem is GpuModeOption option &&
                        option.Mode != _gpuInfo.CurrentMode;
        GpuApplyButton.IsEnabled = canApply;
        ToolTipService.SetToolTip(GpuApplyButton, canApply ? null : AppServices.Loc["Controls.Gpu.SameModeTip"]);
    }

    private async void GpuApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_gpuInfo is null || GpuModeCombo.SelectedItem is not GpuModeOption option) return;
        if (option.Mode == _gpuInfo.CurrentMode) return;
        GpuApplyButton.IsEnabled = false;
        GpuModeCombo.IsEnabled = false;
        bool ok;
        try
        {
            ok = AppServices.Hardware.SetGpuMode(option.Mode);
        }
        finally
        {
            GpuModeCombo.IsEnabled = true;
            UpdateGpuApplyState();
        }
        if (!ok)
        {
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
            ReloadGpuSwitch();
            RefreshGpuStatus();
            return;
        }
        _gpuInfo.CurrentMode = option.Mode;
        RefreshGpuStatus();
        UpdateGpuApplyState();
        _ = RefreshGpuActivityAsync();
        var loc = AppServices.Loc;
        if (await FluentDialog.ConfirmAsync(loc["Controls.Gpu.RestartTitle"], loc["Controls.Gpu.RestartText"], loc["Settings.RestartAction"], loc["Common.Cancel"]))
        {
            AppEnvironment.RestartSystem();
        }
        else FluentDialog.Info(loc["Controls.Gpu.Saved"]);
    }

    // -----------------------------------------------------------------
    // System toggles + lock keys (all clickable switches)
    // -----------------------------------------------------------------
    private void BuildSystemToggles()
    {
        var hardware = AppServices.Hardware;
        var cap = hardware.Capabilities;
        bool? touchpad = cap.HasTouchpadControl ? hardware.ReadTouchpad() : null;
        bool? camera = cap.HasCameraControl ? hardware.ReadCamera() : null;
        bool? airplane = cap.HasAirplaneControl ? hardware.ReadAirplaneMode() : null;
        var keyboard = cap.HasKeyboardSettings ? hardware.ReadKeyboardSettings() : (false, false, false);
        ApplySystemToggles(cap, touchpad, camera, airplane, keyboard);
    }

    private void ApplySystemToggles(HardwareCapabilities cap, bool? touchpad, bool? camera, bool? airplane,
        (bool WinKeyLock, bool SwapWinFn, bool FnKeyLock) keyboard)
    {
        SystemTogglePanel.Children.Clear();
        SystemTogglePanel.RowDefinitions.Clear();
        LockKeyPanel.Children.Clear();
        _toggleStatus.Clear();
        var loc = AppServices.Loc;
        if (cap.HasTouchpadControl)
            AddToggleRow(SystemTogglePanel, loc["Controls.Touchpad"], touchpad ?? false,
                v => AppServices.Hardware.SetTouchpad(v),
                v => AppServices.Osd.Show(loc["Osd.Touchpad"], loc[v ? "Osd.TouchpadOn" : "Osd.TouchpadOff"], OsdGlyphs.Touchpad, !v));
        if (cap.HasCameraControl)
            AddToggleRow(SystemTogglePanel, loc["Controls.Camera"], camera ?? false,
                v => AppServices.Hardware.SetCamera(v),
                v => AppServices.Osd.Show(loc["Osd.Camera"], loc[v ? "Osd.CameraOn" : "Osd.CameraOff"], OsdGlyphs.Camera, !v));
        if (cap.ShowAirplaneControl)
            // Airplane mode feedback is provided by the Windows system OSD, matching the F11 hotkey.
            AddToggleRow(SystemTogglePanel, loc["Controls.Airplane"], airplane ?? false,
                v => AppServices.Features.AirplaneMode.SetState(v).Success,
                enabled: cap.HasWirelessAdapter, disabledText: loc["Controls.Airplane.NoWireless"]);
        if (cap.HasKeyboardSettings)
        {
            var (winLock, swap, fnLock) = keyboard;
            AddToggleRow(SystemTogglePanel, loc["Controls.WinKeyLock"], winLock, v =>
            {
                var (w, s, f) = AppServices.Hardware.ReadKeyboardSettings();
                return AppServices.Hardware.WriteKeyboardSettings(v, s, f);
            }, v => AppServices.Osd.Show(loc["Osd.WinLock"], loc[v ? "Osd.Locked" : "Osd.Unlocked"],
                OsdGlyphs.Lock, disabled: !v));
            AddToggleRow(SystemTogglePanel, loc["Controls.FnKeyLock"], fnLock, v =>
            {
                var (w, s, f) = AppServices.Hardware.ReadKeyboardSettings();
                return AppServices.Hardware.WriteKeyboardSettings(w, s, v);
            }, v => AppServices.Osd.Show(loc["Osd.FnLock"], loc[v ? "Osd.Locked" : "Osd.Unlocked"],
                OsdGlyphs.Lock, disabled: !v));
            AddToggleRow(SystemTogglePanel, loc["Controls.FnWinSwap"], swap, v =>
            {
                var (w, s, f) = AppServices.Hardware.ReadKeyboardSettings();
                return AppServices.Hardware.WriteKeyboardSettings(w, v, f);
            }, v => AppServices.Osd.Show(loc["Controls.FnWinSwap"], loc[v ? "Osd.On" : "Osd.Off"], OsdGlyphs.Info, disabled: !v));
        }

        SystemCard.Visibility = SystemTogglePanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (SystemTogglePanel.Children.Count == 1) Grid.SetColumnSpan((FrameworkElement)SystemTogglePanel.Children[0], 3);

        // Caps/Num/Scroll Lock are status-only indicators on their own full-width row.
        var (caps, num, scroll) = ReadLockKeyStates();
        _capsIndicator = AddLockKeyIndicator(LockKeyPanel, loc["Controls.CapsLock"], caps);
        _numIndicator = AddLockKeyIndicator(LockKeyPanel, loc["Controls.NumLock"], num);
        _scrollIndicator = AddLockKeyIndicator(LockKeyPanel, loc["Controls.ScrollLock"], scroll);
    }

    private (Ellipse Dot, TextBlock Label, TextBlock State) AddLockKeyIndicator(Panel host, string label, bool initial)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 4),
        };
        var dot = new Ellipse { Width = 10, Height = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 8, 0) };
        var text = new TextBlock { Text = label, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        text.Foreground = ThemeResources.PrimaryText(this);
        var state = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        state.Foreground = ThemeResources.SecondaryText(this);
        panel.Children.Add(dot);
        panel.Children.Add(text);
        panel.Children.Add(state);
        host.Children.Add(panel);
        var result = (dot, text, state);
        UpdateLockIndicator(result, initial);
        return result;
    }

    private void UpdateLockIndicator((Ellipse Dot, TextBlock Label, TextBlock State)? indicator, bool value)
    {
        if (indicator is not var (dot, label, state)) return;
        label.Foreground = ThemeResources.PrimaryText(this);
        state.Foreground = ThemeResources.SecondaryText(this);
        state.Text = value ? AppServices.Loc["Controls.StateOn"] : AppServices.Loc["Controls.StateOff"];
        AutomationProperties.SetLabeledBy(state, label);
        AutomationProperties.SetName(state, $"{label.Text}: {state.Text}");
        dot.Fill = ThemeResources.Brush(dot,
            value ? "SystemFillColorSuccessBrush" : "TextFillColorTertiaryBrush",
            value ? Color.FromArgb(255, 0x0F, 0x7B, 0x0F)
                : ThemeResources.IsDark(dot) ? Color.FromArgb(255, 0x9A, 0x9A, 0x9A) : Color.FromArgb(255, 0x8A, 0x8A, 0x8A));
    }

    private ToggleSwitch AddToggleRow(Panel host, string label, bool initial, Func<bool, bool> setter,
        Action<bool>? feedback = null, bool enabled = true, string? disabledText = null)
    {
        int index = host.Children.Count;
        var row = new Grid
        {
            Margin = new Thickness(0, 3, 0, 3),
            MinHeight = 32,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        if (host is Grid grid)
        {
            // Two equally wide columns separated by the 16 px spacer column in XAML.
            int gridRow = index / 2;
            int gridColumn = index % 2 == 0 ? 0 : 2;
            while (grid.RowDefinitions.Count <= gridRow)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(row, gridRow);
            Grid.SetColumn(row, gridColumn);
        }
        else if (host is UniformGrid uniform)
        {
            int columns = Math.Max(1, uniform.Columns);
            row.Margin = new Thickness(0, 3, index % columns == columns - 1 ? 0 : 14, 3);
        }
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13,
            Margin = new Thickness(0, 0, 8, 0),
            TextWrapping = TextWrapping.Wrap,
        };
        text.Foreground = ThemeResources.PrimaryText(this);
        var status = new TextBlock
        {
            Text = !enabled
                ? disabledText ?? AppServices.Loc["Common.NotAvailable"]
                : initial ? AppServices.Loc["Controls.StateOn"] : AppServices.Loc["Controls.StateOff"],
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12,
            Margin = new Thickness(0, 0, 8, 0),
        };
        status.Foreground = ThemeResources.SecondaryText(this);
        var toggle = new ToggleSwitch
        {
            IsOn = initial,
            IsEnabled = enabled,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 0,
            OnContent = string.Empty,
            OffContent = string.Empty,
        };
        AutomationProperties.SetLabeledBy(toggle, text);
        AutomationProperties.SetName(toggle, label);
        if (!enabled) AutomationProperties.SetHelpText(toggle, status.Text);
        toggle.Toggled += (_, _) =>
        {
            if (_suppressToggleEvents) return;
            bool value = toggle.IsOn;
            bool ok = setter(value);
            if (!ok)
            {
                SetToggle(toggle, !value);
                value = !value;
                FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
            }
            UpdateToggleStatus(toggle, value);
            if (ok) feedback?.Invoke(value);
        };
        Grid.SetColumn(status, 1);
        Grid.SetColumn(toggle, 2);
        row.Children.Add(text);
        row.Children.Add(status);
        row.Children.Add(toggle);
        host.Children.Add(row);
        _toggleStatus[toggle] = status;
        return toggle;
    }

    private void UpdateToggleStatus(ToggleSwitch toggle, bool value)
    {
        if (_toggleStatus.TryGetValue(toggle, out var status))
            status.Text = value ? AppServices.Loc["Controls.StateOn"] : AppServices.Loc["Controls.StateOff"];
    }

    private void OnLockKeysChanged(object? sender, LockKeyStates state)
    {
        if (!UiThread.HasAccess) { UiThread.Post(() => ApplyLockKeyStates(state)); return; }
        ApplyLockKeyStates(state);
    }

    private static LockKeyStates ReadLockKeyStates() =>
        AppServices.Osd is { } osd && osd.TryGetLockKeys(out var tracked)
            ? tracked
            : HardwareService.GetLockKeyStates();

    private void RefreshLockKeys(bool force = false) => ApplyLockKeyStates(ReadLockKeyStates(), force);

    private void ApplyLockKeyStates(LockKeyStates state, bool force = false)
    {
        if (force || _lastCapsLockState != state.Caps)
        {
            _lastCapsLockState = state.Caps;
            UpdateLockIndicator(_capsIndicator, state.Caps);
        }
        if (force || _lastNumLockState != state.Num)
        {
            _lastNumLockState = state.Num;
            UpdateLockIndicator(_numIndicator, state.Num);
        }
        if (force || _lastScrollLockState != state.Scroll)
        {
            _lastScrollLockState = state.Scroll;
            UpdateLockIndicator(_scrollIndicator, state.Scroll);
        }
    }

    // -----------------------------------------------------------------
    // Display & audio
    // -----------------------------------------------------------------
    private void UpdateDisplayCardLayout()
    {
        bool hasVolume = VolumePanel.Visibility == Visibility.Visible;
        bool hasBrightness = BrightnessPanel.Visibility == Visibility.Visible;
        bool hasBlue = BlueLightPanel.Visibility == Visibility.Visible;
        DisplayCard.Visibility = hasBrightness || hasVolume || hasBlue
            ? Visibility.Visible : Visibility.Collapsed;
        UpdateDashboardLayout(ActualWidth, force: true);
    }

    private void BlueLightSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (BlueLightValue is null) return;
        BlueLightValue.Text = $"{e.NewValue:0}%";
        if (_suppressSliderWrites || _loading) return;
        _blueTimer.Trigger();
    }

    private void BrightnessSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (BrightnessValue is null) return;
        BrightnessValue.Text = $"{e.NewValue:0}%";
        if (_suppressSliderWrites || _loading) return;
        Interlocked.Increment(ref _systemStateGeneration);
        _brightnessTimer.Trigger();
    }

    private void VolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (VolumeValue is null || MuteToggle is null) return;
        if (_suppressSliderWrites || _loading)
        {
            UpdateVolumeLabel(e.NewValue);
            return;
        }
        // Match Windows: moving the volume slider while muted unmutes the endpoint.
        if (e.NewValue > 0 && MuteToggle.IsOn)
            SetToggle(MuteToggle, false);
        UpdateVolumeLabel(e.NewValue);
        Interlocked.Increment(ref _systemStateGeneration);
        _volumeTimer.Trigger();
    }

    private void SetToggle(ToggleSwitch toggle, bool value)
    {
        if (toggle.IsOn == value) return;
        bool previous = _suppressToggleEvents;
        _suppressToggleEvents = true;
        try { toggle.IsOn = value; }
        finally { _suppressToggleEvents = previous; }
    }

    private void SetMuteToggle(bool muted) => SetToggle(MuteToggle, muted);

    private void UpdateVolumeLabel(double value)
    {
        if (VolumeValue is null || MuteToggle is null) return;
        bool muted = MuteToggle.IsOn;
        VolumeValue.Text = muted ? AppServices.Loc["Osd.Muted"] : $"{value:0}%";
        VolumeValue.FontWeight = muted ? Microsoft.UI.Text.FontWeights.Normal : Microsoft.UI.Text.FontWeights.Medium;
    }

    private bool IsSliderDragging(Slider slider) =>
        ReferenceEquals(_activeSlider, slider) || slider.PointerCaptures is { Count: > 0 };

    private bool ApplySystemSetting(Func<bool> apply, Action<AppSettings> save)
    {
        Interlocked.Increment(ref _systemStateGeneration);
        if (!AppEnvironment.IsSafeMode && !apply())
        {
            RefreshSystemState();
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
            return false;
        }
        if (!AppServices.Settings.Update(save))
            FluentDialog.Warn(AppServices.Loc["Common.PreferenceNotSaved"]);
        return true;
    }

    private void ApplyBlueLight()
    {
        double percent = Math.Round(BlueLightSlider.Value);
        if (ApplySystemSetting(() => AppServices.Hardware.Os.TrySetBlueLightPercent(percent),
            s => s.BlueLightLevel = percent)) return;
        _suppressSliderWrites = true;
        try { BlueLightSlider.Value = AppServices.Settings.Current.BlueLightLevel; }
        finally { _suppressSliderWrites = false; }
    }

    private void ApplyBrightness()
    {
        int value = (int)Math.Round(BrightnessSlider.Value);
        if (ApplySystemSetting(() => AppServices.Hardware.Os.TrySetBrightness(value), s => s.Brightness = value))
            AppServices.Osd.Show(AppServices.Loc["Controls.Brightness"], $"{value}%", OsdGlyphs.Brightness);
    }

    private void ApplyVolume()
    {
        int value = (int)Math.Round(VolumeSlider.Value);
        bool muted = MuteToggle.IsOn;
        // Windows provides the volume OSD, including mute changes.
        if (ApplySystemSetting(() => AppServices.Hardware.Os.TrySetVolume(value, muted),
            s => { s.Volume = value; s.Muted = muted; }))
            UpdateVolumeLabel(VolumeSlider.Value);
    }

    private void MuteToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressToggleEvents || _suppressSliderWrites || _loading) return;
        _volumeTimer.Cancel();
        ApplyVolume();
    }

    // -----------------------------------------------------------------
    // System state sync (Fn brightness/volume keys, tray, other apps)
    // -----------------------------------------------------------------
    public void RefreshSystemState()
    {
        if (!UiThread.HasAccess) { UiThread.Post(RefreshSystemState); return; }
        if (!_initialized) return;
        Interlocked.Increment(ref _systemStateGeneration);
        var cap = AppServices.Hardware.Capabilities;
        if (cap.HasBrightness && AppServices.Hardware.Os.TryGetBrightness(out var bright))
            ApplySystemBrightness(bright);
        if (cap.HasVolume && AppServices.Hardware.Os.TryGetVolume(out var vol, out var muted))
            ApplySystemVolume(vol, muted);
        if (_toggleStatus.Count > 0) BuildSystemToggles();
    }

    private async Task PollSystemStateAsync()
    {
        if (Interlocked.Exchange(ref _statePolling, 1) == 1) return;
        int generation = Volatile.Read(ref _systemStateGeneration);
        try
        {
            if (!_initialized || !IsPageVisible) return;
            var window = _window;
            if (window is null || !WindowHelper.IsShown(window) || !_windowActive || WindowHelper.IsMinimized(window)) return;
            var cap = AppServices.Hardware.Capabilities;
            bool needBrightness = cap.HasBrightness;
            bool needVolume = cap.HasVolume;
            if (!needBrightness && !needVolume) return;
            var result = await Task.Run(() =>
            {
                int b = 0, v = 0;
                bool mm = false;
                bool bo = needBrightness && AppServices.Hardware.Os.TryGetBrightness(out b);
                bool vo = needVolume && AppServices.Hardware.Os.TryGetVolume(out v, out mm);
                return (bo, b, vo, v, mm);
            });
            if (!IsPageVisible || generation != Volatile.Read(ref _systemStateGeneration)) return;
            if (result.bo) ApplySystemBrightness(result.b);
            if (result.vo) ApplySystemVolume(result.v, result.mm);
        }
        catch { }
        finally { Interlocked.Exchange(ref _statePolling, 0); }
    }

    private void ApplySystemBrightness(int brightness)
    {
        if (_brightnessTimer.IsPending || IsSliderDragging(BrightnessSlider)) return;
        double value = SettingRanges.Brightness.Clamp(brightness);
        if (Math.Abs(BrightnessSlider.Value - value) > 0.4)
        {
            _suppressSliderWrites = true;
            try { BrightnessSlider.Value = value; }
            finally { _suppressSliderWrites = false; }
        }
        BrightnessValue.Text = $"{value:0}%";
        if (BrightnessPanel.Visibility == Visibility.Collapsed)
        {
            BrightnessPanel.Visibility = Visibility.Visible;
            UpdateDisplayCardLayout();
        }
    }

    private void ApplySystemVolume(int volume, bool muted)
    {
        if (_volumeTimer.IsPending || IsSliderDragging(VolumeSlider)) return;
        double value = SettingRanges.Volume.Clamp(volume);
        if (Math.Abs(VolumeSlider.Value - value) > 0.4)
        {
            _suppressSliderWrites = true;
            try { VolumeSlider.Value = value; }
            finally { _suppressSliderWrites = false; }
        }
        SetMuteToggle(muted);
        UpdateVolumeLabel(value);
        if (VolumePanel.Visibility == Visibility.Collapsed)
        {
            VolumePanel.Visibility = Visibility.Visible;
            UpdateDisplayCardLayout();
        }
    }

    // -----------------------------------------------------------------
    // Telemetry
    // -----------------------------------------------------------------
    public void UpdateTelemetry(TelemetrySnapshot s)
    {
        if (!UiThread.HasAccess) { UiThread.Post(() => UpdateTelemetry(s)); return; }
        _snapshot = s;
        var loc = AppServices.Loc;
        var caps = AppServices.Hardware.Capabilities;

        CpuNameText.Text = string.IsNullOrWhiteSpace(s.CpuName) ? caps.CpuName : s.CpuName;
        UpdateGpuSelector();
        var gpuReadings = s.GpuReadings;
        GpuTelemetryReading? gpuReading = null;
        if (gpuReadings.Count > 0)
        {
            if (!string.IsNullOrWhiteSpace(_selectedGpuId))
                gpuReading = gpuReadings.FirstOrDefault(r =>
                    string.Equals(r.Id, _selectedGpuId, StringComparison.OrdinalIgnoreCase));
            if (gpuReading is null)
            {
                gpuReading = gpuReadings.FirstOrDefault(r =>
                                !string.IsNullOrWhiteSpace(caps.GpuName) &&
                                OsHardwareProvider.GpuNamesMatch(r.Name, caps.GpuName))
                            ?? gpuReadings.FirstOrDefault(r => r.IsDiscrete) ?? gpuReadings[0];
                _selectedGpuId = gpuReading.Id;
            }
        }
        bool gpuPrimary = gpuReading is null ||
                          (string.IsNullOrWhiteSpace(s.GpuName) || OsHardwareProvider.GpuNamesMatch(gpuReading.Name, s.GpuName));
        string gpuName = (gpuReading?.Name ??
                          (string.IsNullOrWhiteSpace(s.GpuName) ? caps.GpuName : s.GpuName))
                         .ReplaceLineEndings(" ").Trim();
        var gpuPowerState = gpuReading?.PowerState ?? s.GpuPowerState;
        var gpuVisibility = caps.HasDiscreteGpu || caps.HasIntegratedGpu || gpuReadings.Count > 0 ||
                            s.GpuTemperatureC.HasValue || s.GpuFanRpm.HasValue
            ? Visibility.Visible : Visibility.Collapsed;
        if (gpuPowerState == GpuPowerState.D3Sleep || gpuPowerState == GpuPowerState.Disabled)
        {
            string stateKey = gpuPowerState == GpuPowerState.D3Sleep ? "Gpu.State.D3" : "Gpu.State.Disabled";
            GpuNameText.Text = $"{gpuName} · {loc[stateKey]}";
            ToolTipService.SetToolTip(GpuNameText, gpuPowerState == GpuPowerState.D3Sleep ? loc["Gpu.State.PollingPausedTip"] : null);
        }
        else
        {
            GpuNameText.Text = gpuName;
            ToolTipService.SetToolTip(GpuNameText, gpuName);
        }
        FanChannelTelemetry? FanBySlot(int slot) => s.FanChannels.FirstOrDefault(c => c.Slot == slot);
        static string FanRpmText(FanChannelTelemetry? channel, LocalizationService loc) =>
            channel?.Rpm is int rpm ? $"{rpm} RPM" : loc["Common.Dash"];
        var cpuFan = FanBySlot(0);
        var gpuFan = FanBySlot(1);
        var gpuFan2 = FanBySlot(2);
        var systemFan = FanBySlot(3);
        CpuUsageValue.Text = Percent(s.CpuUsagePercent);
        CpuFreqValue.Text = s.CpuFrequencyMhz.HasValue ? $"{s.CpuFrequencyMhz.Value:0} MHz" : loc["Common.Dash"];
        CpuVoltageValue.Text = s.CpuVoltageV.HasValue ? $"{s.CpuVoltageV.Value:0.000} V" : loc["Common.Dash"];
        CpuFanValue.Text = FanRpmText(cpuFan, loc);
        CpuTempValue.Text = Temp(s.CpuTemperatureC);
        CpuPowerValue.Text = Watt(s.CpuPowerW);

        double? gpuUsage = gpuReading is not null ? gpuReading.UsagePercent : s.GpuUsagePercent;
        double? gpuClock = gpuReading is not null ? gpuReading.ClockMhz : s.GpuClockMhz;
        double? gpuTemp = gpuReading is not null
            ? gpuReading.TemperatureC ?? (gpuPrimary ? s.GpuTemperatureC : null)
            : s.GpuTemperatureC;
        double? gpuPower = gpuReading is not null ? gpuReading.PowerW : s.GpuPowerW;
        double? gpuMemClock = gpuReading is not null ? gpuReading.MemoryClockMhz : s.GpuMemoryClockMhz;
        double? gpuMemEffective = gpuReading is not null ? gpuReading.MemoryClockEffectiveMhz : s.GpuMemoryClockEffectiveMhz;
        double? gpuVramUsed = gpuReading is not null ? gpuReading.MemoryUsedMb : s.GpuMemoryUsedMb;
        double? gpuVramTotal = gpuReading is not null ? gpuReading.MemoryTotalMb : s.GpuMemoryTotalMb;
        GpuUsageValue.Text = Percent(gpuUsage);
        bool showEffectiveClock = AppServices.Settings.Current.VramClockDisplay == VramClockDisplayMode.Effective;
        bool usingEffective = showEffectiveClock && gpuMemEffective.HasValue;
        double? vramClock = usingEffective ? gpuMemEffective : gpuMemClock;
        GpuClockValue.Text = (gpuClock, vramClock) switch
        {
            (double c, double m) => $"{c:0} / {m:0} MHz",
            (double c, null) => $"{c:0} MHz",
            (null, double m) => $"{m:0} MHz",
            _ => loc["Common.Dash"],
        };
        string? clockTip = null;
        if (gpuClock.HasValue && vramClock.HasValue)
        {
            string vramDetail = gpuMemClock.HasValue && gpuMemEffective.HasValue
                ? string.Format(loc["Overview.VramClockTooltip"], gpuMemClock.Value, gpuMemEffective.Value)
                : $"{vramClock.Value:0} MHz";
            clockTip = $"{loc["Overview.ShortClock"]}: {gpuClock.Value:0} MHz\n{loc["Overview.ShortMemoryClock"]}: {vramDetail}";
        }
        else if (gpuMemClock.HasValue && gpuMemEffective.HasValue)
        {
            clockTip = string.Format(loc["Overview.VramClockTooltip"], gpuMemClock.Value, gpuMemEffective.Value);
        }
        SetStableToolTip(GpuClockValue, clockTip);
        // Physical GPU fan rows use the same canonical channel list as the Cooling page.
        GpuFanLabel.Text = loc["Overview.ShortFan2"];
        GpuFan2Label.Text = loc["Overview.ShortFan3"];
        GpuFanValue.Text = FanRpmText(gpuFan, loc);
        GpuFan2Value.Text = FanRpmText(gpuFan2, loc);
        GpuTempValue.Text = Temp(gpuTemp);
        GpuPowerValue.Text = Watt(gpuPower);
        GpuVramValue.Text = gpuVramUsed.HasValue
            ? FormatVram(gpuVramUsed.Value, gpuVramTotal)
            : gpuVramTotal.HasValue
                ? (gpuVramTotal.Value >= 1024 ? $"{gpuVramTotal.Value / 1024.0:0} GB" : $"{gpuVramTotal.Value:0} MB")
                : loc["Common.Dash"];
        SetStableToolTip(GpuVramValue, GpuVramValue.Text);

        // Only show rows backed by telemetry: an integrated GPU exposes no dedicated VRAM or
        // power when its driver does not provide them, and absent adapters hide their rows.
        SetRowVisible(GpuUsageLabel, gpuUsage.HasValue);
        SetRowVisible(GpuClockLabel, gpuClock.HasValue || vramClock.HasValue);
        SetRowVisible(GpuFanLabel, gpuFan?.Rpm.HasValue == true);
        SetRowVisible(GpuFan2Label, gpuFan2?.Rpm.HasValue == true);
        SetRowVisible(GpuTempLabel, gpuTemp.HasValue);
        SetRowVisible(GpuPowerLabel, gpuPower.HasValue);
        SetRowVisible(GpuVramLabel, gpuVramUsed.HasValue || gpuVramTotal.HasValue);

        // Mainboard / battery
        PchTempValue.Text = Temp(s.PchTemperatureC);
        ToolTipService.SetToolTip(PchTempValue, string.IsNullOrWhiteSpace(s.PchTemperatureSource) ? null : s.PchTemperatureSource);
        SetRowVisible(PchTempLabel, s.PchTemperatureC.HasValue);
        BoardFanValue.Text = FanRpmText(systemFan, loc);
        SetRowVisible(BoardFanLabel, systemFan?.Rpm.HasValue == true);
        NpuUsageValue.Text = s.NpuUsagePercent.HasValue ? $"{s.NpuUsagePercent.Value:0.#}%" : loc["Common.Dash"];
        ToolTipService.SetToolTip(NpuUsageValue, string.IsNullOrWhiteSpace(s.NpuName) ? null : s.NpuName);
        SetRowVisible(NpuUsageLabel, caps.HasNpuUsage);
        BatteryStatusValue.Text = LocalizedBatteryStatus(s.BatteryStatus);
        BatteryLevelValue.Text = s.BatteryPercent.HasValue ? $"{s.BatteryPercent.Value:0}%" : loc["Common.Dash"];
        SetRowVisible(BatteryStatusLabel, caps.HasBattery);
        SetRowVisible(BatteryLevelLabel, caps.HasBattery);
        bool hasBoard = s.PchTemperatureC.HasValue || systemFan?.Rpm.HasValue == true || caps.HasNpuUsage;
        var boardVisibility = hasBoard || caps.HasBattery ? Visibility.Visible : Visibility.Collapsed;
        if (MainboardCard.Visibility != boardVisibility || GpuCard.Visibility != gpuVisibility)
        {
            MainboardCard.Visibility = boardVisibility;
            GpuCard.Visibility = gpuVisibility;
            BalanceCardRow(TelemetryPanel);
        }
        BoardSectionIcon.Kind = hasBoard ? VectorIconKind.Board : VectorIconKind.Battery;
        BoardSectionTitle.Text = loc[hasBoard ? "Overview.Board" : "Overview.Battery"];
        BatterySectionHeader.Visibility = BatteryDivider.Visibility = hasBoard && caps.HasBattery
            ? Visibility.Visible : Visibility.Collapsed;

        // Memory / disk
        MemoryUsageValue.Text = Percent(s.MemoryUsagePercent);
        MemoryCapacityValue.Text = FormatCapacity(s.MemoryUsedGb, s.MemoryTotalGb, loc);
        ToolTipService.SetToolTip(MemoryCapacityValue, MemoryCapacityValue.Text);
        SetRowVisible(MemoryCapacityLabel, s.MemoryUsedGb.HasValue && s.MemoryTotalGb.HasValue);
        int memoryModules = s.MemoryModuleCount ?? 0;
        bool hasMemSpec = memoryModules > 0;
        if (hasMemSpec)
        {
            string modules = s.MemorySlotCount is > 0
                ? $"{memoryModules}/{s.MemorySlotCount}"
                : memoryModules.ToString();
            string type = string.IsNullOrWhiteSpace(s.MemoryType) ? "RAM" : s.MemoryType;
            MemorySpecValue.Text = s.MemorySpeedMts.HasValue
                ? string.Format(loc["Overview.MemorySpecValue"], modules, type, $" {s.MemorySpeedMts.Value}")
                : $"{modules} · {type}";
        }
        else
        {
            MemorySpecValue.Text = loc["Common.Dash"];
        }
        ToolTipService.SetToolTip(MemorySpecValue, null);
        SetRowVisible(MemorySpecLabel, hasMemSpec);

        DiskUsageValue.Text = Percent(s.DiskUsagePercent);
        DiskCapacityValue.Text = FormatCapacity(s.DiskUsedGb, s.DiskTotalGb, loc);
        ToolTipService.SetToolTip(DiskCapacityValue, DiskCapacityValue.Text);
        SetRowVisible(DiskCapacityLabel, s.DiskUsedGb.HasValue && s.DiskTotalGb.HasValue);

        SetRowVisible(CpuVoltageLabel, s.CpuVoltageV.HasValue);
        SetRowVisible(CpuFanLabel, cpuFan?.Rpm.HasValue == true);
        SetRowVisible(CpuTempLabel, s.CpuTemperatureC.HasValue);
        SetRowVisible(CpuPowerLabel, s.CpuPowerW.HasValue);
    }

    private string LocalizedBatteryStatus(string status)
    {
        var loc = AppServices.Loc;
        return status switch
        {
            "Charging" => loc["Battery.Charging"],
            "Discharging" => loc["Battery.Discharging"],
            "FullyCharged" => loc["Battery.Full"],
            "OnAc" => loc["Battery.OnAc"],
            _ => loc["Battery.Unknown"],
        };
    }

    private static string FormatCapacity(double? usedGb, double? totalGb, LocalizationService loc)
    {
        if (!usedGb.HasValue || !totalGb.HasValue) return loc["Common.Dash"];
        static string Format(double value) => value >= 100 || Math.Abs(value - Math.Round(value)) < 0.05
            ? $"{value:0}"
            : $"{value:0.0}";
        return $"{Format(usedGb.Value)} / {Format(totalGb.Value)} GB";
    }

    private static string FormatVram(double usedMb, double? totalMb)
    {
        if (totalMb.HasValue && totalMb.Value >= 1024)
            return $"{usedMb / 1024.0:0.0} / {totalMb.Value / 1024.0:0} GB";
        return totalMb.HasValue ? $"{usedMb:0} / {totalMb.Value:0} MB" : $"{usedMb:0} MB";
    }

    private static string Percent(double? v) => v.HasValue ? $"{v.Value:0.#}%" : "—";
    private static string Temp(double? v) => v.HasValue ? $"{v.Value:0.#} °C" : "—";
    private static string Watt(double? v) => v.HasValue ? $"{v.Value:0.#} W" : "—";

    private static void SetRowVisible(FrameworkElement element, bool visible)
    {
        Grid? grid = element.Parent as Grid ?? VisualTreeHelper.GetParent(element) as Grid;
        if (grid is null) return;
        int row = Grid.GetRow(element);
        if (row >= 0 && row < grid.RowDefinitions.Count)
        {
            var definition = grid.RowDefinitions[row];
            definition.MinHeight = visible ? 22 : 0;
            definition.Height = GridLength.Auto;
        }
        foreach (var child in grid.Children.OfType<FrameworkElement>())
        {
            if (Grid.GetRow(child) == row)
                child.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // -----------------------------------------------------------------
    // Control Center warning (LLT-style services-running notice)
    // -----------------------------------------------------------------
    private bool _ccRunning;
    private string[] _ccProcesses = Array.Empty<string>();
    private bool _ccShieldEnabled = true;

    /// <summary>Called by the main window when the set of running Control Center processes changes.</summary>
    private string? _ccScanError;

    public void SetCcWarning(bool running, string[] processes, bool shieldEnabled, string? scanError = null)
    {
        _ccScanError = scanError;
        _ccRunning = running;
        _ccProcesses = processes;
        _ccShieldEnabled = shieldEnabled;
        UpdateCcWarningBar();
    }

    private void UpdateCcWarningBar()
    {
        if (CcWarningBar is null) return;
        var loc = AppServices.Loc;
        CcWarningBar.Title = loc["CcWarning.Title"];
        CcWarningBar.Message = string.Format(loc[_ccShieldEnabled ? "CcWarning.RunningShield" : "CcWarning.Running"],
            string.Join(loc["Common.ListSeparator"], _ccProcesses));
        if (_ccScanError is not null)
        {
            if (!_ccRunning) CcWarningBar.Title = loc["Settings.CcSection"];
            CcWarningBar.Message = (_ccRunning ? CcWarningBar.Message + " " : string.Empty) + loc["CcWarning.ScanFailed"];
        }
        ToolTipService.SetToolTip(CcWarningBar, _ccScanError);
        CcWarningBar.IsOpen = (_ccRunning || _ccScanError is not null) && !AppEnvironment.IsSafeMode;
    }

    // -----------------------------------------------------------------
    // Localization
    // -----------------------------------------------------------------
    public void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        SafeModeBar.Title = loc["Common.SafeMode"];
        SafeModeBar.Message = loc["Overview.SafeMode"];
        SafeModeBar.IsOpen = AppEnvironment.IsSafeMode;
        UpdateCcWarningBar();
        var missing = ComponentHealth.GetMissing(AppServices.Hardware.Capabilities, AppServices.Settings.Current);
        ComponentsBar.Title = loc["Components.MissingTitle"];
        ComponentsBar.Message = string.Format(loc["Components.MissingMessage"], ComponentHealth.FormatMissing(missing, loc));
        ComponentsBar.IsOpen = !AppEnvironment.IsSafeMode && missing.Count > 0;

        PowerModeTitle.Text = loc["Controls.PowerMode"];
        PowerModeDesc.Text = loc["Controls.PowerMode.Desc"];
        FanRuleTitle.Text = loc["Controls.FanRule"];
        FanRuleDesc.Text = loc[AppServices.Hardware.Capabilities.HasLegacyClevoEc
            ? "Fan.Mode.DescLegacy" : "Controls.FanRule.Desc"];
        ReloadPowerModeOptions();

        WinPowerTitle.Text = loc["PowerModeWindows.Title"];
        WinPowerAcLabel.Text = loc["PowerModeWindows.Ac"];
        WinPowerDcLabel.Text = loc["PowerModeWindows.Dc"];
        DisplayModeTitle.Text = loc["Controls.DisplayMode"];
        DisplayResolutionLabel.Text = loc["Controls.DisplayMode.Resolution"];
        DisplayRefreshLabel.Text = loc["Controls.DisplayMode.RefreshRate"];
        DisplayModeApplyButton.Content = loc["Common.Apply"];
        if (_initialized) ReloadDisplayModes();
        else ShowDisplayModes(_displaySnapshot ?? new());
        _winPowerOptions[0].Display = loc["PowerModeWindows.Efficiency"];
        _winPowerOptions[1].Display = loc["PowerModeWindows.Balanced"];
        _winPowerOptions[2].Display = loc["PowerModeWindows.Performance"];
        bool wasLoading = _loading;
        _loading = true;
        try
        {
            var acIndex = WinPowerAcCombo.SelectedIndex;
            var dcIndex = WinPowerDcCombo.SelectedIndex;
            WinPowerAcCombo.ItemsSource = null; WinPowerAcCombo.ItemsSource = _winPowerOptions; WinPowerAcCombo.SelectedIndex = acIndex;
            WinPowerDcCombo.ItemsSource = null; WinPowerDcCombo.ItemsSource = _winPowerOptions; WinPowerDcCombo.SelectedIndex = dcIndex;
        }
        finally { _loading = wasLoading; }

        CpuTitle.Text = loc["Overview.CPU"];
        GpuTitle.Text = loc["Overview.GPU"];
        BatterySectionTitle.Text = loc["Overview.Battery"];
        MemorySectionTitle.Text = loc["Overview.Memory"];
        DiskSectionTitle.Text = loc["Overview.Disk"];
        CpuUsageLabel.Text = loc["Overview.ShortUsage"];
        CpuFreqLabel.Text = loc["Overview.ShortFreq"];
        CpuVoltageLabel.Text = loc["Overview.ShortVoltage"];
        CpuFanLabel.Text = loc["Overview.ShortFan"];
        CpuTempLabel.Text = loc["Overview.ShortTemp"];
        CpuPowerLabel.Text = loc["Overview.ShortPower"];
        GpuUsageLabel.Text = loc["Overview.ShortUsage"];
        GpuClockLabel.Text = loc["Overview.ShortFreq"];
        GpuFanLabel.Text = loc["Overview.ShortFan2"];
        GpuFan2Label.Text = loc["Overview.ShortFan3"];
        GpuTempLabel.Text = loc["Overview.ShortTemp"];
        GpuPowerLabel.Text = loc["Overview.ShortPower"];
        GpuVramLabel.Text = loc["Overview.ShortVram"];
        PchTempLabel.Text = loc["Overview.PchTemp"];
        BoardFanLabel.Text = loc["Overview.ShortFan4"];
        NpuUsageLabel.Text = loc["Overview.NpuUsage"];
        BatteryStatusLabel.Text = loc["Overview.BatteryStatus"];
        BatteryLevelLabel.Text = loc["Overview.BatteryLevel"];
        MemoryUsageLabel.Text = loc["Overview.ShortUsage"];
        MemoryCapacityLabel.Text = loc["Overview.ShortCapacity"];
        MemorySpecLabel.Text = loc["Overview.ShortMemorySpec"];
        DiskUsageLabel.Text = loc["Overview.ShortUsage"];
        DiskCapacityLabel.Text = loc["Overview.ShortCapacity"];

        UpdateGpuSelector();
        bool hasSwitch = _gpuInfo is null ? AppServices.Hardware.Capabilities.HasGpuSwitch : SupportsGpuSwitch(_gpuInfo);
        GpuSwitchTitle.Text = loc[hasSwitch ? "Controls.GpuSwitch" : "Gpu.Manage.Title"];
        GpuApplyButton.Content = loc["Controls.Gpu.Apply"];
        GpuActivityTitle.Text = loc["Gpu.Activity.ManageTitle"];
        GpuActivityManageButton.Content = loc["Gpu.Activity.Manage"];
        BuildGpuOptions();
        RefreshGpuStatus();
        if (_initialized) _ = RefreshGpuActivityAsync();
        SystemTitle.Text = loc["Controls.SystemToggles"];
        LockKeysTitle.Text = loc["Controls.LockKeys"];

        DisplayTitle.Text = loc["Controls.DisplayAudio"];
        BlueLightLabel.Text = loc["Controls.BlueLight"];
        BrightnessLabel.Text = loc["Controls.Brightness"];
        VolumeLabel.Text = loc["Controls.Volume"];
        RefreshLockKeys(force: true);
        if (AppServices.Hardware.Capabilities.HasFanControl && _initialized)
            ReloadFanRuleOptions();
        if (LockKeyPanel.Children.Count > 0) BuildSystemToggles();
        if (MuteToggle.IsOn) UpdateVolumeLabel(VolumeSlider.Value);
        UpdateTelemetry(_snapshot);
    }

    private static void SetStableToolTip(FrameworkElement target, string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            if (ToolTipService.GetToolTip(target) is not null)
                ToolTipService.SetToolTip(target, null);
            return;
        }
        if (ToolTipService.GetToolTip(target) is ToolTip existing)
        {
            if (!Equals(existing.Content, text)) existing.Content = text;
        }
        else
        {
            ToolTipService.SetToolTip(target, new ToolTip { Content = text });
        }
    }
}
