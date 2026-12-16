// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Views;

public sealed class FanPointRow : ObservableObject
{
    private int _temperature;
    private int _duty;
    public int Index { get; init; }
    public int Temperature { get => _temperature; set => SetProperty(ref _temperature, Math.Clamp(value, 0, 120)); }
    public int Duty { get => _duty; set => SetProperty(ref _duty, Math.Clamp(value, 0, 100)); }
}

public sealed class FanOption
{
    public FanMode Mode { get; init; }
    public string Label { get; init; } = string.Empty;
    public override string ToString() => Label;
}

public partial class ControlsPage : UserControl
{
    private bool _loading = true;
    private bool _initialized;
    private PowerMode _powerMode = PowerMode.Entertainment;
    private readonly Dictionary<int, FanCurve> _fanCurves = new();
    private int _selectedFanIndex;
    private GpuSwitchInfo? _gpuInfo;
    private readonly ObservableCollection<FanPointRow> _fanRows = new();
    private readonly DispatcherTimer _lockTimer;
    private readonly DispatcherTimer _blueTimer;
    private readonly DispatcherTimer _brightnessTimer;
    private readonly DispatcherTimer _volumeTimer;
    private bool _suppressSliderWrites = true;

    public ControlsPage()
    {
        InitializeComponent();
        FanPointsItems.ItemsSource = _fanRows;
        _lockTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _lockTimer.Tick += (_, _) => RefreshLockKeys();
        _blueTimer = Debounce(() => ApplyBlueLight());
        _brightnessTimer = Debounce(() => ApplyBrightness());
        _volumeTimer = Debounce(() => ApplyVolume());
        Loaded += (_, _) =>
        {
            _lockTimer.Start();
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
    }

    private void ReloadAll()
    {
        var cap = AppServices.Hardware.Capabilities;
        _loading = true;
        try
        {
            FanCard.Visibility = cap.HasFanControl ? Visibility.Visible : Visibility.Collapsed;
            PlPanel.Visibility = cap.HasPl1Pl2 ? Visibility.Visible : Visibility.Collapsed;
            SystemCard.Visibility = (cap.HasTouchpadControl || cap.HasCameraControl || cap.HasAirplaneControl || cap.HasKeyboardSettings) ? Visibility.Visible : Visibility.Collapsed;
            DisplayCard.Visibility = (cap.HasBrightness || cap.HasBlueLightFilter || cap.HasVolume) ? Visibility.Visible : Visibility.Collapsed;

            _powerMode = AppServices.Hardware.GetPowerMode();
            RbQuiet.IsChecked = _powerMode == PowerMode.Quiet;
            RbEntertainment.IsChecked = _powerMode == PowerMode.Entertainment;
            RbPerformance.IsChecked = _powerMode == PowerMode.Performance;
            UpdatePowerModeHint();

            if (cap.HasFanControl) ReloadFanOptions();
            if (cap.HasPl1Pl2 && AppServices.Hardware.TryReadPl1Pl2(out var pl1, out var pl2))
            {
                Pl1Box.Text = pl1.ToString();
                Pl2Box.Text = pl2.ToString();
            }
            ReloadGpuSwitch();
            BuildSystemToggles();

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
            _suppressSliderWrites = false;
        }
        finally { _loading = false; }
        RefreshLockKeys();
        _suppressSliderWrites = false;
    }

    private void ReloadFanOptions()
    {
        var loc = AppServices.Loc;
        var options = new List<FanOption> { new() { Mode = FanMode.Auto, Label = loc["FanMode.Auto"] } };
        switch (_powerMode)
        {
            case PowerMode.Performance:
                options.Add(new FanOption { Mode = FanMode.Max, Label = loc["FanMode.Max"] });
                options.Add(new FanOption { Mode = FanMode.Custom, Label = loc["FanMode.Custom"] });
                if (AppServices.Hardware.Capabilities.HasFanTurbo)
                    options.Add(new FanOption { Mode = FanMode.MaxQ, Label = loc["FanMode.Turbo"] });
                break;
            case PowerMode.Entertainment:
                options.Add(new FanOption { Mode = FanMode.Silent, Label = loc["FanMode.Silent"] });
                options.Add(new FanOption { Mode = FanMode.Max, Label = loc["FanMode.Max"] });
                options.Add(new FanOption { Mode = FanMode.Custom, Label = loc["FanMode.Custom"] });
                break;
            default:
                options.Add(new FanOption { Mode = FanMode.Max, Label = loc["FanMode.Max"] });
                options.Add(new FanOption { Mode = FanMode.Custom, Label = loc["FanMode.Custom"] });
                break;
        }
        var current = AppServices.Hardware.GetFanMode();
        if (options.All(o => o.Mode != current))
        {
            // Keep the actual mode visible even if the current power-mode list does not offer it.
            options.Add(new FanOption { Mode = current, Label = loc[$"FanMode.{current}"] });
        }
        FanModeCombo.ItemsSource = options;
        FanModeCombo.SelectedItem = options.FirstOrDefault(o => o.Mode == current) ?? options[0];
        UpdateFanCurveVisibility(current);
        if (current == FanMode.Custom)
        {
            // Show saved curves without reading the EC until the user explicitly selects Custom.
            _fanCurves.Clear();
            int count = Math.Max(1, AppServices.Hardware.Capabilities.FanCount);
            for (int i = 0; i < count; i++) _fanCurves[i] = AppServices.Settings.Current.GetFanCurve(i).Clone();
            InitializeFanSelector(count);
        }
    }

    private void InitializeFanSelector(int count)
    {
        var loc = AppServices.Loc;
        var items = new List<string>();
        for (int i = 0; i < count; i++) items.Add(i switch
        {
            0 => loc["Controls.Fan.Fan1"],
            1 => loc["Controls.Fan.Fan2"],
            2 => loc["Controls.Fan.Fan3"],
            _ => loc["Controls.Fan.Fan4"],
        });
        FanSelectorCombo.ItemsSource = items;
        FanSelectorCombo.SelectedIndex = Math.Clamp(_selectedFanIndex, 0, items.Count - 1);
        ShowFanCurve(FanSelectorCombo.SelectedIndex);
    }

    private void UpdateFanCurveVisibility(FanMode mode)
    {
        FanCurvePanel.Visibility = mode == FanMode.Custom ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LoadFanCurvesFromHardware()
    {
        if (_fanCurves.Count > 0 && _loading) return;
        var curves = AppServices.Hardware.ReadFanCurves();
        _fanCurves.Clear();
        int count = Math.Max(1, AppServices.Hardware.Capabilities.FanCount);
        if (curves is not null)
        {
            foreach (var (index, curve) in curves) _fanCurves[index] = curve;
        }
        if (_fanCurves.Count == 0)
        {
            for (int i = 0; i < count; i++) _fanCurves[i] = AppServices.Settings.Current.GetFanCurve(i).Clone();
        }
        InitializeFanSelector(count);
    }

    private void ShowFanCurve(int index)
    {
        _selectedFanIndex = Math.Max(0, index);
        var curve = _fanCurves.TryGetValue(_selectedFanIndex, out var c) ? c : new FanCurve();
        _fanRows.Clear();
        for (int i = 0; i < FanCurve.PointCount; i++)
        {
            var p = curve.Points.ElementAtOrDefault(i) ?? new FanCurvePoint();
            _fanRows.Add(new FanPointRow { Index = i + 1, Temperature = p.Temperature, Duty = p.Duty });
        }
    }

    private void PowerMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var mode = ReferenceEquals(sender, RbPerformance) ? PowerMode.Performance
            : ReferenceEquals(sender, RbQuiet) ? PowerMode.Quiet
            : PowerMode.Entertainment;
        _powerMode = mode;
        bool ok = AppServices.Hardware.SetPowerMode(mode);
        AppServices.Settings.Current.LastPowerMode = mode;
        AppServices.Settings.Save();
        UpdatePowerModeHint();
        AppServices.Osd.Show(AppServices.Loc[$"Mode.{mode}"], AppServices.Loc["Controls.PowerMode"]);
        if (!ok) MessageBox.Show(AppServices.Loc["Common.Failed"], AppEnvironment.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
        if (AppServices.Hardware.Capabilities.HasFanControl) ReloadFanOptions();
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
        if (AppServices.Hardware.Capabilities.HasFanControl) ReloadFanOptions();
    }

    private void FanModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || FanModeCombo.SelectedItem is not FanOption option) return;
        bool ok = AppServices.Hardware.SetFanMode(option.Mode);
        AppServices.Settings.Current.FanModeByPowerMode.Set(_powerMode, option.Mode);
        AppServices.Settings.Save();
        UpdateFanCurveVisibility(option.Mode);
        if (option.Mode == FanMode.Custom) LoadFanCurvesFromHardware();
        if (!ok) MessageBox.Show(AppServices.Loc["Common.Failed"], AppEnvironment.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void FanSelectorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        ShowFanCurve(FanSelectorCombo.SelectedIndex);
    }

    private void FanApplyButton_Click(object sender, RoutedEventArgs e)
    {
        var curve = _fanCurves.TryGetValue(_selectedFanIndex, out var existing) ? existing : new FanCurve();
        curve.Points = _fanRows.Select(r => new FanCurvePoint { Temperature = r.Temperature, Duty = r.Duty }).ToList();
        _fanCurves[_selectedFanIndex] = curve;
        bool ok = AppServices.Hardware.WriteFanCurves(_fanCurves);
        if (ok)
        {
            foreach (var (idx, c) in _fanCurves) AppServices.Settings.Current.CustomFanCurves[idx] = c.Clone();
            AppServices.Settings.Save();
        }
        else MessageBox.Show(AppServices.Loc["Common.Failed"], AppEnvironment.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void FanResetButton_Click(object sender, RoutedEventArgs e)
    {
        var defaults = FanCurve.CreateDefaultPoints();
        for (int i = 0; i < _fanRows.Count && i < defaults.Count; i++)
        {
            _fanRows[i].Temperature = defaults[i].Temperature;
            _fanRows[i].Duty = defaults[i].Duty;
        }
    }

    private void PlApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(Pl1Box.Text, out var pl1) || !int.TryParse(Pl2Box.Text, out var pl2))
        {
            MessageBox.Show(AppServices.Loc["Common.Failed"], AppEnvironment.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        bool ok = AppServices.Hardware.SetPl1Pl2(pl1, pl2);
        if (ok)
        {
            AppServices.Settings.Current.Pl1Watts = pl1;
            AppServices.Settings.Current.Pl2Watts = pl2;
            AppServices.Settings.Save();
        }
        else MessageBox.Show(AppServices.Loc["Common.Failed"], AppEnvironment.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void ReloadGpuSwitch()
    {
        var cap = AppServices.Hardware.Capabilities;
        _gpuInfo = cap.HasGpuSwitch ? AppServices.Hardware.GetGpuSwitchInfo() : null;
        if (_gpuInfo is null)
        {
            GpuCard.Visibility = Visibility.Collapsed;
            return;
        }
        GpuCard.Visibility = Visibility.Visible;
        RbGpuIntegrated.Visibility = _gpuInfo.SupportsIntegrated ? Visibility.Visible : Visibility.Collapsed;
        RbGpuHybrid.Visibility = _gpuInfo.SupportsHybrid ? Visibility.Visible : Visibility.Collapsed;
        RbGpuDiscrete.Visibility = _gpuInfo.SupportsDiscrete ? Visibility.Visible : Visibility.Collapsed;
        RbGpuIntegrated.IsChecked = _gpuInfo.CurrentMode == GpuMode.Integrated;
        RbGpuHybrid.IsChecked = _gpuInfo.CurrentMode is GpuMode.Hybrid or GpuMode.Dynamic;
        RbGpuDiscrete.IsChecked = _gpuInfo.CurrentMode == GpuMode.Discrete;
    }

    private void GpuApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_gpuInfo is null) return;
        GpuMode mode = RbGpuIntegrated.IsChecked == true ? GpuMode.Integrated
            : RbGpuDiscrete.IsChecked == true ? GpuMode.Discrete
            : GpuMode.Hybrid;
        bool ok = AppServices.Hardware.SetGpuMode(mode, _gpuInfo.SupportsDynamic);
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

    private void BuildSystemToggles()
    {
        SystemTogglePanel.Children.Clear();
        var cap = AppServices.Hardware.Capabilities;
        var loc = AppServices.Loc;
        if (cap.HasTouchpadControl) AddToggle(loc["Controls.Touchpad"], AppServices.Hardware.ReadTouchpad(), v => AppServices.Hardware.SetTouchpad(v));
        if (cap.HasCameraControl) AddToggle(loc["Controls.Camera"], AppServices.Hardware.ReadCamera(), v => AppServices.Hardware.SetCamera(v));
        if (cap.HasAirplaneControl) AddToggle(loc["Controls.Airplane"], AppServices.Hardware.ReadAirplaneMode(), v => AppServices.Hardware.SetAirplaneMode(v));
        if (cap.HasKeyboardSettings)
        {
            var (winLock, _, fnLock) = AppServices.Hardware.ReadKeyboardSettings();
            AddToggle(loc["Controls.WinKeyLock"], winLock, v =>
            {
                var (w, s, f) = AppServices.Hardware.ReadKeyboardSettings();
                return AppServices.Hardware.WriteKeyboardSettings(v, s, f);
            });
            AddToggle(loc["Controls.FnKeyLock"], fnLock, v =>
            {
                var (w, s, f) = AppServices.Hardware.ReadKeyboardSettings();
                return AppServices.Hardware.WriteKeyboardSettings(w, s, v);
            });
        }
    }

    private void AddToggle(string label, bool initial, Func<bool, bool> setter)
    {
        var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 14, Foreground = (Brush)FindResource("TextFillColorPrimaryBrush") };
        var toggle = new Wpf.Ui.Controls.ToggleSwitch { IsChecked = initial, VerticalAlignment = VerticalAlignment.Center };
        toggle.Click += (_, _) =>
        {
            bool value = toggle.IsChecked == true;
            bool ok = setter(value);
            if (!ok) MessageBox.Show(AppServices.Loc["Common.Failed"], AppEnvironment.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
        };
        Grid.SetColumn(toggle, 1);
        row.Children.Add(text);
        row.Children.Add(toggle);
        SystemTogglePanel.Children.Add(row);
    }

    private void RefreshLockKeys()
    {
        var (caps, num, scroll) = HardwareService.GetLockKeyStates();
        var loc = AppServices.Loc;
        CapsLabel.Text = loc["Controls.CapsLock"];
        NumLabel.Text = loc["Controls.NumLock"];
        ScrollLabel.Text = loc["Controls.ScrollLock"];
        CapsState.Text = caps ? loc["Controls.On"] : loc["Controls.Off"];
        NumState.Text = num ? loc["Controls.On"] : loc["Controls.Off"];
        ScrollState.Text = scroll ? loc["Controls.On"] : loc["Controls.Off"];
        var onBrush = TryFindResource("AccentFillColorDefaultBrush") as Brush ?? Brushes.DodgerBlue;
        var offBrush = TryFindResource("ControlStrongFillColorDefaultBrush") as Brush ?? Brushes.Gray;
        CapsDot.Fill = caps ? onBrush : offBrush;
        NumDot.Fill = num ? onBrush : offBrush;
        ScrollDot.Fill = scroll ? onBrush : offBrush;
    }

    public void UpdateLiveState(TelemetrySnapshot snapshot)
    {
        if (IsVisible) RefreshLockKeys();
    }

    // -----------------------------------------------------------------
    // Display & audio sliders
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
        AppServices.Osd.Show(AppServices.Loc["Controls.Brightness"], $"{value}%");
    }

    private void ApplyVolume()
    {
        int value = (int)Math.Round(VolumeSlider.Value);
        bool muted = MuteToggle.IsChecked == true;
        AppServices.Hardware.Os.TrySetVolume(value, muted);
        AppServices.Settings.Current.Volume = value;
        AppServices.Settings.Save();
        AppServices.Osd.Show(AppServices.Loc["Controls.Volume"], $"{value}%");
    }

    private void MuteToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressSliderWrites || _loading) return;
        bool muted = MuteToggle.IsChecked == true;
        int value = (int)Math.Round(VolumeSlider.Value);
        AppServices.Hardware.Os.TrySetVolume(value, muted);
        AppServices.Settings.Current.Muted = muted;
        AppServices.Settings.Save();
        AppServices.Osd.Show(AppServices.Loc["Controls.Mute"], muted ? AppServices.Loc["Controls.On"] : AppServices.Loc["Controls.Off"]);
    }

    public void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        TitleText.Text = loc["Controls.Title"];
        SubtitleText.Text = loc["Controls.Subtitle"];
        SafeModeBar.Title = loc["Common.SafeMode"];
        SafeModeBar.Message = loc["Overview.SafeMode"];
        SafeModeBar.IsOpen = AppEnvironment.IsSafeMode;
        PowerModeTitle.Text = loc["Controls.PowerMode"];
        PowerModeDesc.Text = loc["Controls.PowerMode.Desc"];
        RbQuiet.Content = loc["Mode.Quiet"];
        RbEntertainment.Content = loc["Mode.Entertainment"];
        RbPerformance.Content = loc["Mode.Performance"];
        UpdatePowerModeHint();
        FanTitle.Text = loc["Controls.Fan"];
        FanDesc.Text = loc["Controls.Fan.Desc"];
        FanModeLabel.Text = loc["Controls.FanMode"];
        FanCurveTitle.Text = loc["Controls.Fan.Curve"];
        FanSelectLabel.Text = loc["Controls.Fan.Fan"];
        FanTempHeader.Text = loc["Controls.Fan.Temp"];
        FanDutyHeader.Text = loc["Controls.Fan.Duty"];
        FanApplyButton.Content = loc["Controls.Fan.Apply"];
        FanResetButton.Content = loc["Controls.Fan.Reset"];
        FanNoteText.Text = loc["Controls.Fan.Note"];
        Pl1Label.Text = loc["Controls.Pl1"];
        Pl2Label.Text = loc["Controls.Pl2"];
        PlApplyButton.Content = loc["Controls.Pl.Apply"];
        PlNoteText.Text = loc["Controls.Pl.Note"];
        GpuTitle.Text = loc["Controls.GpuSwitch"];
        GpuDesc.Text = loc["Controls.GpuSwitch.Desc"];
        RbGpuIntegrated.Content = loc["Controls.Gpu.Integrated"];
        RbGpuHybrid.Content = loc["Controls.Gpu.Hybrid"];
        RbGpuDiscrete.Content = loc["Controls.Gpu.Discrete"];
        GpuApplyButton.Content = loc["Controls.Gpu.Apply"];
        SystemTitle.Text = loc["Controls.SystemToggles"];
        LockKeysTitle.Text = loc["Controls.LockKeys"];
        DisplayTitle.Text = loc["Controls.DisplayAudio"];
        BlueLightLabel.Text = loc["Controls.BlueLight"];
        BrightnessLabel.Text = loc["Controls.Brightness"];
        VolumeLabel.Text = loc["Controls.Volume"];
        MuteToggle.OnContent = loc["Controls.Mute"];
        MuteToggle.OffContent = loc["Controls.Mute"];
        RefreshLockKeys();
        if (FanModeCombo.ItemsSource is not null && AppServices.Hardware.Capabilities.HasFanControl) ReloadFanOptions();
        if (SystemTogglePanel.Children.Count > 0) BuildSystemToggles();
    }
}
