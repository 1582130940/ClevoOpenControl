// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Views;

public sealed class WindowsPowerModeOption
{
    public WindowsPowerMode Mode { get; init; }
    public string Display { get; set; } = string.Empty;
    public override string ToString() => Display;
}

public partial class DashboardPage : UserControl
{
    private bool _loading = true;
    private bool _initialized;
    private PowerMode _powerMode = PowerMode.Entertainment;
    private GpuSwitchInfo? _gpuInfo;
    private readonly DispatcherTimer _lockTimer;
    private readonly DispatcherTimer _blueTimer;
    private readonly DispatcherTimer _brightnessTimer;
    private readonly DispatcherTimer _volumeTimer;
    private bool _suppressSliderWrites = true;
    private TelemetrySnapshot _snapshot = new();
    private Wpf.Ui.Controls.ToggleSwitch? _capsToggle;
    private Wpf.Ui.Controls.ToggleSwitch? _numToggle;
    private Wpf.Ui.Controls.ToggleSwitch? _scrollToggle;
    private int _telemetryColumns;

    private readonly List<WindowsPowerModeOption> _winPowerOptions =
    [
        new() { Mode = WindowsPowerMode.BestPowerEfficiency },
        new() { Mode = WindowsPowerMode.Balanced },
        new() { Mode = WindowsPowerMode.BestPerformance },
    ];

    public DashboardPage()
    {
        InitializeComponent();
        _lockTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _lockTimer.Tick += (_, _) => RefreshLockKeys();
        _blueTimer = Debounce(() => ApplyBlueLight());
        _brightnessTimer = Debounce(() => ApplyBrightness());
        _volumeTimer = Debounce(() => ApplyVolume());
        Loaded += (_, _) =>
        {
            _lockTimer.Start();
            UpdateTelemetryLayout(ActualWidth > 0 ? ActualWidth : 1040);
            if (!_initialized) { _initialized = true; ReloadAll(); }
        };
        Unloaded += (_, _) => _lockTimer.Stop();
    }

    private static DispatcherTimer Debounce(Action action)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        timer.Tick += (_, _) => { timer.Stop(); action(); };
        return timer;
    }

    public void OnNavigatedTo()
    {
        if (!_initialized) _initialized = true;
        ReloadAll();
        UpdateTelemetryLayout(ActualWidth);
        if (AppServices.Telemetry is not null) UpdateTelemetry(AppServices.Telemetry.Current);
    }

    private void DashboardPage_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateTelemetryLayout(e.NewSize.Width);

    /// <summary>Reflows the 5 telemetry cards into 5, 3, 2 or 1 columns based on available width.</summary>
    private void UpdateTelemetryLayout(double viewportWidth)
    {
        if (TelemetryGrid is null || viewportWidth <= 0) return;
        double contentWidth = Math.Max(0, viewportWidth - 40);
        int columns = contentWidth >= 1020 ? 5 : contentWidth >= 760 ? 3 : contentWidth >= 480 ? 2 : 1;
        if (columns == _telemetryColumns && TelemetryGrid.ColumnDefinitions.Count == columns) return;
        _telemetryColumns = columns;

        TelemetryGrid.ColumnDefinitions.Clear();
        TelemetryGrid.RowDefinitions.Clear();
        for (int c = 0; c < columns; c++)
            TelemetryGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Border[] cards = [CpuCard, GpuCard, MainboardCard, MemoryCard, DiskCard];
        int rows = (cards.Length + columns - 1) / columns;
        for (int r = 0; r < rows; r++)
            TelemetryGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i = 0; i < cards.Length; i++)
        {
            Grid.SetColumn(cards[i], i % columns);
            Grid.SetRow(cards[i], i / columns);
        }
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        try { await AppServices.Telemetry.PollOnceAsync(); }
        catch (Exception ex) { AppEnvironment.Log("Manual telemetry refresh failed", ex); }
    }

    // -----------------------------------------------------------------
    // Load / reload
    // -----------------------------------------------------------------
    private void ReloadAll()
    {
        var cap = AppServices.Hardware.Capabilities;
        _loading = true;
        try
        {
            FanRuleRow.Visibility = cap.HasFanControl ? Visibility.Visible : Visibility.Collapsed;
            FanRulePanel.Visibility = cap.HasFanControl ? Visibility.Visible : Visibility.Collapsed;
            SystemCard.Visibility = Visibility.Visible;
            DisplayCard.Visibility = (cap.HasBrightness || cap.HasBlueLightFilter || cap.HasVolume) ? Visibility.Visible : Visibility.Collapsed;

            _powerMode = AppServices.Hardware.GetPowerMode();
            RbQuiet.IsChecked = _powerMode == PowerMode.Quiet;
            RbEntertainment.IsChecked = _powerMode == PowerMode.Entertainment;
            RbPerformance.IsChecked = _powerMode == PowerMode.Performance;
            UpdatePowerModeHint();

            ReloadWindowsPowerModes();
            if (cap.HasFanControl) ReloadFanRuleOptions();
            ReloadGpuSwitch();
            BuildSystemToggles();
            ControlRow.Visibility = (GpuSwitchCard.Visibility == Visibility.Visible || SystemCard.Visibility == Visibility.Visible)
                ? Visibility.Visible : Visibility.Collapsed;

            _suppressSliderWrites = true;
            if (cap.HasBlueLightFilter && AppServices.Hardware.Os.TryGetBlueLightLevel(out var blue))
            {
                BlueLightSlider.Value = Math.Clamp(blue, 0, 10);
                BlueLightValue.Text = BlueLightSlider.Value.ToString("0");
                BlueLightPanel.Visibility = Visibility.Visible;
            }
            else BlueLightPanel.Visibility = Visibility.Collapsed;

            if (cap.HasBrightness && AppServices.Hardware.Os.TryGetBrightness(out var bright))
            {
                BrightnessSlider.Value = Math.Clamp(bright, 0, 100);
                BrightnessValue.Text = $"{BrightnessSlider.Value:0}%";
                BrightnessPanel.Visibility = Visibility.Visible;
            }
            else BrightnessPanel.Visibility = Visibility.Collapsed;

            if (cap.HasVolume && AppServices.Hardware.Os.TryGetVolume(out var vol, out var muted))
            {
                VolumeSlider.Value = Math.Clamp(vol, 0, 100);
                VolumeValue.Text = $"{VolumeSlider.Value:0}%";
                MuteToggle.IsChecked = muted;
                VolumePanel.Visibility = Visibility.Visible;
            }
            else VolumePanel.Visibility = Visibility.Collapsed;
        }
        finally
        {
            _loading = false;
            _suppressSliderWrites = false;
        }
        RefreshLockKeys();
        if (AppServices.Telemetry is not null) UpdateTelemetry(AppServices.Telemetry.Current);
    }

    private void ReloadWindowsPowerModes()
    {
        bool previous = _loading;
        _loading = true;
        try
        {
            var ac = WindowsPowerModeService.ReadAc();
            var dc = WindowsPowerModeService.ReadDc();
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
        bool ok = WindowsPowerModeService.Set(ac.Mode, dc.Mode);
        if (!ok)
            MessageBox.Show(AppServices.Loc["Common.Failed"], AppEnvironment.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    // -----------------------------------------------------------------
    // Power mode + default fan rule
    // -----------------------------------------------------------------
    private void PowerMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var mode = ReferenceEquals(sender, RbPerformance) ? PowerMode.Performance
            : ReferenceEquals(sender, RbQuiet) ? PowerMode.Quiet
            : PowerMode.Entertainment;
        _powerMode = mode;
        bool ok = AppServices.Hardware.SetPowerModeWithLinkedFan(mode, out var linkedFan);
        AppServices.Settings.Current.LastPowerMode = mode;
        AppServices.Settings.Save();
        AppServices.SyncFanController(linkedFan);
        UpdatePowerModeHint();
        AppServices.Osd.Show(AppServices.Loc[$"Mode.{mode}"], AppServices.Loc["Controls.PowerMode"]);
        if (!ok) MessageBox.Show(AppServices.Loc["Common.Failed"], AppEnvironment.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
        if (AppServices.Hardware.Capabilities.HasFanControl) ReloadFanRuleOptions();
        AppServices.Tray?.RefreshModeChecks();
    }

    private void UpdatePowerModeHint()
    {
        var loc = AppServices.Loc;
        PowerModeHint.Text = _powerMode switch
        {
            PowerMode.Performance => loc["Mode.Performance.Desc"],
            PowerMode.Quiet => loc["Mode.Quiet.Desc"],
            _ => loc["Mode.Entertainment.Desc"],
        };
    }

    public void RefreshPowerModeFromHardware(PowerMode mode)
    {
        _powerMode = mode;
        _loading = true;
        RbQuiet.IsChecked = mode == PowerMode.Quiet;
        RbEntertainment.IsChecked = mode == PowerMode.Entertainment;
        RbPerformance.IsChecked = mode == PowerMode.Performance;
        _loading = false;
        UpdatePowerModeHint();
        if (AppServices.Hardware.Capabilities.HasFanControl) ReloadFanRuleOptions();
        else AppServices.FanController?.Deactivate();
    }

    private void ReloadFanRuleOptions()
    {
        var loc = AppServices.Loc;
        var options = FanOptionBuilder.Build(_powerMode, loc, AppServices.Hardware.Capabilities.HasFanTurbo);
        var current = AppServices.Hardware.GetFanMode();
        if (options.All(o => o.Mode != current))
            options.Add(new FanOption { Mode = current, Label = loc[$"FanMode.{current}"] });
        bool previous = _loading;
        _loading = true;
        try
        {
            FanModeCombo.ItemsSource = options;
            FanModeCombo.SelectedItem = options.FirstOrDefault(o => o.Mode == current) ?? options[0];
        }
        finally { _loading = previous; }
    }

    private void FanModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || FanModeCombo.SelectedItem is not FanOption option) return;
        bool ok = AppServices.Hardware.SetFanModeForPowerMode(_powerMode, option.Mode);
        AppServices.Settings.Save();
        AppServices.SyncFanController(option.Mode);
        AppServices.Osd.Show(AppServices.Loc[$"FanMode.{option.Mode}"], AppServices.Loc["Controls.FanMode"]);
        if (!ok) MessageBox.Show(AppServices.Loc["Common.Failed"], AppEnvironment.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    // -----------------------------------------------------------------
    // GPU switch
    // -----------------------------------------------------------------
    private void ReloadGpuSwitch()
    {
        var cap = AppServices.Hardware.Capabilities;
        _gpuInfo = cap.HasGpuSwitch ? AppServices.Hardware.GetGpuSwitchInfo() : null;
        bool show = _gpuInfo is not null;
        if (!show)
        {
            GpuSwitchCard.Visibility = Visibility.Collapsed;
            Grid.SetColumn(SystemCard, 0);
            Grid.SetColumnSpan(SystemCard, 3);
            return;
        }
        GpuSwitchCard.Visibility = Visibility.Visible;
        Grid.SetColumn(SystemCard, 2);
        Grid.SetColumnSpan(SystemCard, 1);
        RbGpuIntegrated.Visibility = _gpuInfo!.SupportsIntegrated ? Visibility.Visible : Visibility.Collapsed;
        RbGpuHybrid.Visibility = _gpuInfo.SupportsHybrid ? Visibility.Visible : Visibility.Collapsed;
        RbGpuDynamic.Visibility = _gpuInfo.SupportsDynamic ? Visibility.Visible : Visibility.Collapsed;
        RbGpuDiscrete.Visibility = _gpuInfo.SupportsDiscrete ? Visibility.Visible : Visibility.Collapsed;
        RbGpuIntegrated.IsChecked = _gpuInfo.CurrentMode == GpuMode.Integrated;
        RbGpuHybrid.IsChecked = _gpuInfo.CurrentMode == GpuMode.Hybrid;
        RbGpuDynamic.IsChecked = _gpuInfo.CurrentMode == GpuMode.Dynamic;
        RbGpuDiscrete.IsChecked = _gpuInfo.CurrentMode == GpuMode.Discrete;
    }

    private void GpuApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_gpuInfo is null) return;
        GpuMode mode = RbGpuIntegrated.IsChecked == true ? GpuMode.Integrated
            : RbGpuDiscrete.IsChecked == true ? GpuMode.Discrete
            : RbGpuDynamic.IsChecked == true && _gpuInfo.SupportsDynamic ? GpuMode.Dynamic
            : GpuMode.Hybrid;
        bool ok = AppServices.Hardware.SetGpuMode(mode);
        if (!ok)
        {
            MessageBox.Show(AppServices.Loc["Common.Failed"], AppEnvironment.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var loc = AppServices.Loc;
        var answer = MessageBox.Show(loc["Controls.Gpu.RestartText"], loc["Controls.Gpu.RestartTitle"], MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes)
        {
            try { Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 0") { UseShellExecute = false, CreateNoWindow = true }); }
            catch (Exception ex) { AppEnvironment.Log("Reboot request failed", ex); }
        }
        else MessageBox.Show(loc["Controls.Gpu.Saved"], AppEnvironment.AppName, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // -----------------------------------------------------------------
    // System toggles + lock keys (all clickable switches)
    // -----------------------------------------------------------------
    private void BuildSystemToggles()
    {
        SystemTogglePanel.Children.Clear();
        LockTogglePanel.Children.Clear();
        var cap = AppServices.Hardware.Capabilities;
        var loc = AppServices.Loc;
        if (cap.HasTouchpadControl) AddToggleRow(SystemTogglePanel, loc["Controls.Touchpad"], AppServices.Hardware.ReadTouchpad(), v => AppServices.Hardware.SetTouchpad(v));
        if (cap.HasCameraControl) AddToggleRow(SystemTogglePanel, loc["Controls.Camera"], AppServices.Hardware.ReadCamera(), v => AppServices.Hardware.SetCamera(v));
        if (cap.HasAirplaneControl) AddToggleRow(SystemTogglePanel, loc["Controls.Airplane"], AppServices.Hardware.ReadAirplaneMode(), v => AppServices.Hardware.SetAirplaneMode(v));
        if (cap.HasKeyboardSettings)
        {
            var (winLock, _, fnLock) = AppServices.Hardware.ReadKeyboardSettings();
            AddToggleRow(SystemTogglePanel, loc["Controls.WinKeyLock"], winLock, v =>
            {
                var (w, s, f) = AppServices.Hardware.ReadKeyboardSettings();
                return AppServices.Hardware.WriteKeyboardSettings(v, s, f);
            });
            AddToggleRow(SystemTogglePanel, loc["Controls.FnKeyLock"], fnLock, v =>
            {
                var (w, s, f) = AppServices.Hardware.ReadKeyboardSettings();
                return AppServices.Hardware.WriteKeyboardSettings(w, s, v);
            });
        }

        var (caps, num, scroll) = HardwareService.GetLockKeyStates();
        _capsToggle = AddToggleRow(LockTogglePanel, loc["Controls.CapsLock"], caps, v =>
        {
            HardwareService.ToggleLockKey(0x14);
            return true;
        });
        _numToggle = AddToggleRow(LockTogglePanel, loc["Controls.NumLock"], num, v =>
        {
            HardwareService.ToggleLockKey(0x90);
            return true;
        });
        _scrollToggle = AddToggleRow(LockTogglePanel, loc["Controls.ScrollLock"], scroll, v =>
        {
            HardwareService.ToggleLockKey(0x91);
            return true;
        });
    }

    private Wpf.Ui.Controls.ToggleSwitch AddToggleRow(Panel host, string label, bool initial, Func<bool, bool> setter)
    {
        var row = new Grid { Margin = new Thickness(0, 4, 22, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13,
            Foreground = (Brush)FindResource("TextFillColorPrimaryBrush"),
        };
        var toggle = new Wpf.Ui.Controls.ToggleSwitch
        {
            IsChecked = initial,
            VerticalAlignment = VerticalAlignment.Center,
            OnContent = string.Empty,
            OffContent = string.Empty,
        };
        toggle.Click += (_, _) =>
        {
            bool value = toggle.IsChecked == true;
            bool ok = setter(value);
            if (!ok) MessageBox.Show(AppServices.Loc["Common.Failed"], AppEnvironment.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
        };
        Grid.SetColumn(toggle, 1);
        row.Children.Add(text);
        row.Children.Add(toggle);
        host.Children.Add(row);
        return toggle;
    }

    private void RefreshLockKeys()
    {
        var (caps, num, scroll) = HardwareService.GetLockKeyStates();
        if (_capsToggle is not null && _capsToggle.IsChecked != caps) _capsToggle.IsChecked = caps;
        if (_numToggle is not null && _numToggle.IsChecked != num) _numToggle.IsChecked = num;
        if (_scrollToggle is not null && _scrollToggle.IsChecked != scroll) _scrollToggle.IsChecked = scroll;
    }

    // -----------------------------------------------------------------
    // Display & audio
    // -----------------------------------------------------------------
    private void BlueLightSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BlueLightValue is null) return;
        BlueLightValue.Text = e.NewValue.ToString("0");
        if (_suppressSliderWrites || _loading) return;
        _blueTimer.Stop(); _blueTimer.Start();
    }

    private void BrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BrightnessValue is null) return;
        BrightnessValue.Text = $"{e.NewValue:0}%";
        if (_suppressSliderWrites || _loading) return;
        _brightnessTimer.Stop(); _brightnessTimer.Start();
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (VolumeValue is null) return;
        VolumeValue.Text = $"{e.NewValue:0}%";
        if (_suppressSliderWrites || _loading) return;
        _volumeTimer.Stop(); _volumeTimer.Start();
    }

    private void ApplyBlueLight()
    {
        int level = (int)Math.Round(BlueLightSlider.Value);
        AppServices.Hardware.Os.TrySetBlueLightLevel(level);
        AppServices.Settings.Current.BlueLightLevel = level;
        AppServices.Settings.Save();
    }

    private void ApplyBrightness()
    {
        int value = (int)Math.Round(BrightnessSlider.Value);
        AppServices.Hardware.Os.TrySetBrightness(value);
        AppServices.Settings.Current.Brightness = value;
        AppServices.Settings.Save();
        AppServices.Osd.Show(AppServices.Loc["Controls.Brightness"], $"{value}%", "\uE706");
    }

    private void ApplyVolume()
    {
        int value = (int)Math.Round(VolumeSlider.Value);
        bool muted = MuteToggle.IsChecked == true;
        AppServices.Hardware.Os.TrySetVolume(value, muted);
        AppServices.Settings.Current.Volume = value;
        AppServices.Settings.Save();
        AppServices.Osd.Show(AppServices.Loc["Controls.Volume"], $"{value}%", muted ? "\uE74F" : "\uE767");
    }

    private void MuteToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressSliderWrites || _loading) return;
        bool muted = MuteToggle.IsChecked == true;
        int value = (int)Math.Round(VolumeSlider.Value);
        AppServices.Hardware.Os.TrySetVolume(value, muted);
        AppServices.Settings.Current.Muted = muted;
        AppServices.Settings.Save();
        AppServices.Osd.Show(AppServices.Loc["Controls.Mute"], muted ? AppServices.Loc["Controls.On"] : AppServices.Loc["Controls.Off"], muted ? "\uE74F" : "\uE767");
    }

    // -----------------------------------------------------------------
    // Telemetry
    // -----------------------------------------------------------------
    public void UpdateTelemetry(TelemetrySnapshot s)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => UpdateTelemetry(s)); return; }
        _snapshot = s;
        var loc = AppServices.Loc;
        var caps = AppServices.Hardware.Capabilities;

        CpuNameText.Text = string.IsNullOrWhiteSpace(s.CpuName) ? caps.CpuName : s.CpuName;
        GpuNameText.Text = string.IsNullOrWhiteSpace(s.GpuName) ? caps.GpuName : s.GpuName;
        CpuUsageValue.Text = Percent(s.CpuUsagePercent);
        CpuFreqValue.Text = s.CpuFrequencyMhz.HasValue ? $"{s.CpuFrequencyMhz.Value:0} MHz" : loc["Common.Dash"];
        CpuFanValue.Text = s.CpuFanRpm.HasValue ? $"{s.CpuFanRpm.Value} RPM" : loc["Common.Dash"];
        CpuTempValue.Text = Temp(s.CpuTemperatureC);
        CpuPowerValue.Text = Watt(s.CpuPowerW);

        GpuUsageValue.Text = Percent(s.GpuUsagePercent);
        GpuClockValue.Text = s.GpuClockMhz.HasValue ? $"{s.GpuClockMhz.Value:0} MHz" : loc["Common.Dash"];
        GpuFanValue.Text = s.GpuFanRpm.HasValue ? $"{s.GpuFanRpm.Value} RPM" : loc["Common.Dash"];
        GpuTempValue.Text = Temp(s.GpuTemperatureC);
        GpuPowerValue.Text = Watt(s.GpuPowerW);
        GpuVramValue.Text = s.GpuMemoryUsedMb.HasValue
            ? FormatVram(s.GpuMemoryUsedMb.Value, s.GpuMemoryTotalMb)
            : loc["Common.Dash"];
        GpuVramValue.ToolTip = GpuVramValue.Text;

        PchTempValue.Text = Temp(s.PchTemperatureC);
        PchTempValue.ToolTip = string.IsNullOrWhiteSpace(s.PchTemperatureSource) ? null : s.PchTemperatureSource;
        SetRowVisible(PchTempLabel, s.PchTemperatureC.HasValue);
        BatteryStatusValue.Text = LocalizedBatteryStatus(s.BatteryStatus);
        BatteryLevelValue.Text = s.BatteryPercent.HasValue ? $"{s.BatteryPercent.Value:0}%" : loc["Common.Dash"];
        SetRowVisible(BatteryStatusLabel, caps.HasBattery);
        SetRowVisible(BatteryLevelLabel, caps.HasBattery);

        MemoryUsageValue.Text = Percent(s.MemoryUsagePercent);
        MemoryCapacityValue.Text = FormatCapacity(s.MemoryUsedGb, s.MemoryTotalGb, loc);
        MemoryCapacityValue.ToolTip = MemoryCapacityValue.Text;
        MemoryTempValue.Text = Temp(s.MemoryTemperatureC);
        SetRowVisible(MemoryTempLabel, s.MemoryTemperatureC.HasValue);
        SetRowVisible(MemoryCapacityLabel, s.MemoryUsedGb.HasValue && s.MemoryTotalGb.HasValue);

        DiskUsageValue.Text = Percent(s.DiskUsagePercent);
        DiskCapacityValue.Text = FormatCapacity(s.DiskUsedGb, s.DiskTotalGb, loc);
        DiskCapacityValue.ToolTip = DiskCapacityValue.Text;
        DiskTempValue.Text = Temp(s.DiskTemperatureC);
        SetRowVisible(DiskTempLabel, s.DiskTemperatureC.HasValue);
        SetRowVisible(DiskCapacityLabel, s.DiskUsedGb.HasValue && s.DiskTotalGb.HasValue);

        SetRowVisible(CpuTempLabel, s.CpuTemperatureC.HasValue);
        SetRowVisible(CpuPowerLabel, s.CpuPowerW.HasValue);
        SetRowVisible(GpuTempLabel, s.GpuTemperatureC.HasValue);
        SetRowVisible(GpuPowerLabel, s.GpuPowerW.HasValue);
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
        if (element.Parent is not Grid grid) return;
        int row = Grid.GetRow(element);
        if (row >= 0 && row < grid.RowDefinitions.Count)
            grid.RowDefinitions[row].Height = new GridLength(visible ? 22 : 0);
        foreach (var child in grid.Children.OfType<FrameworkElement>())
        {
            if (Grid.GetRow(child) == row)
                child.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // -----------------------------------------------------------------
    // Localization
    // -----------------------------------------------------------------
    public void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        TitleText.Text = loc["Nav.Dashboard"];
        SubtitleText.Text = loc["Dashboard.Subtitle"];
        RefreshButton.Content = loc["Overview.Refresh"];
        SafeModeBar.Title = loc["Common.SafeMode"];
        SafeModeBar.Message = loc["Overview.SafeMode"];
        SafeModeBar.IsOpen = AppEnvironment.IsSafeMode;

        PowerModeTitle.Text = loc["Controls.PowerMode"];
        PowerModeDesc.Text = loc["Controls.PowerMode.Desc"];
        RbQuietTitle.Text = loc["Mode.Quiet"];
        RbQuietDesc.Text = loc["Mode.Quiet.Desc"];
        RbEntertainmentTitle.Text = loc["Mode.Entertainment"];
        RbEntertainmentDesc.Text = loc["Mode.Entertainment.Desc"];
        RbPerformanceTitle.Text = loc["Mode.Performance"];
        RbPerformanceDesc.Text = loc["Mode.Performance.Desc"];
        UpdatePowerModeHint();
        FanRuleTitle.Text = loc["Controls.FanRule"];
        FanRuleDesc.Text = loc["Controls.FanRule.Desc"];

        WinPowerTitle.Text = loc["PowerModeWindows.Title"];
        WinPowerDesc.Text = loc["PowerModeWindows.Desc"];
        WinPowerAcLabel.Text = loc["PowerModeWindows.Ac"];
        WinPowerDcLabel.Text = loc["PowerModeWindows.Dc"];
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
        BoardBatteryTitle.Text = loc["Overview.BoardBattery"];
        MemoryTitle.Text = loc["Overview.Memory"];
        DiskTitle.Text = loc["Overview.Disk"];
        CpuUsageLabel.Text = loc["Overview.ShortUsage"];
        CpuFreqLabel.Text = loc["Overview.ShortFreq"];
        CpuFanLabel.Text = loc["Overview.ShortFan"];
        CpuTempLabel.Text = loc["Overview.ShortTemp"];
        CpuPowerLabel.Text = loc["Overview.ShortPower"];
        GpuUsageLabel.Text = loc["Overview.ShortUsage"];
        GpuClockLabel.Text = loc["Overview.ShortClock"];
        GpuFanLabel.Text = loc["Overview.ShortFan"];
        GpuTempLabel.Text = loc["Overview.ShortTemp"];
        GpuPowerLabel.Text = loc["Overview.ShortPower"];
        GpuVramLabel.Text = loc["Overview.ShortVram"];
        PchTempLabel.Text = loc["Overview.ShortPch"];
        BatteryStatusLabel.Text = loc["Overview.ShortBatteryStatus"];
        BatteryLevelLabel.Text = loc["Overview.ShortBatteryLevel"];
        MemoryUsageLabel.Text = loc["Overview.ShortUsage"];
        MemoryCapacityLabel.Text = loc["Overview.ShortCapacity"];
        MemoryTempLabel.Text = loc["Overview.ShortTemp"];
        DiskUsageLabel.Text = loc["Overview.ShortUsage"];
        DiskCapacityLabel.Text = loc["Overview.ShortCapacity"];
        DiskTempLabel.Text = loc["Overview.ShortTemp"];

        GpuSwitchTitle.Text = loc["Controls.GpuSwitch"];
        GpuDesc.Text = loc["Controls.GpuSwitch.Desc"];
        RbGpuIntegrated.Content = loc["Controls.Gpu.Integrated"];
        RbGpuHybrid.Content = loc["Controls.Gpu.Hybrid"];
        RbGpuDynamic.Content = loc["Controls.Gpu.Dynamic"];
        RbGpuDiscrete.Content = loc["Controls.Gpu.Discrete"];
        GpuApplyButton.Content = loc["Controls.Gpu.Apply"];
        SystemTitle.Text = loc["Controls.SystemToggles"];
        LockSectionTitle.Text = loc["Controls.LockKeys"];

        DisplayTitle.Text = loc["Controls.DisplayAudio"];
        BlueLightLabel.Text = loc["Controls.BlueLight"];
        BrightnessLabel.Text = loc["Controls.Brightness"];
        VolumeLabel.Text = loc["Controls.Volume"];
        MuteToggle.OnContent = loc["Controls.Unmute"];
        MuteToggle.OffContent = loc["Controls.Mute"];
        RefreshLockKeys();
        if (AppServices.Hardware.Capabilities.HasFanControl && _initialized)
            ReloadFanRuleOptions();
        if (SystemTogglePanel.Children.Count > 0 || LockTogglePanel.Children.Count > 0) BuildSystemToggles();
        UpdateTelemetry(_snapshot);
    }
}
