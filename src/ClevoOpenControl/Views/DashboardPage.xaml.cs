// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Views;

public sealed class FanPointRow : ObservableObject
{
    private int _temperature;
    private int _duty;
    public event EventHandler? Changed;
    public int Index { get; init; }
    public int Temperature
    {
        get => _temperature;
        set { if (SetProperty(ref _temperature, Math.Clamp(value, 0, 120))) Changed?.Invoke(this, EventArgs.Empty); }
    }
    public int Duty
    {
        get => _duty;
        set { if (SetProperty(ref _duty, Math.Clamp(value, 0, 100))) Changed?.Invoke(this, EventArgs.Empty); }
    }
}

public sealed class FanOption
{
    public FanMode Mode { get; init; }
    public string Label { get; init; } = string.Empty;
    public override string ToString() => Label;
}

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
    private readonly Dictionary<int, FanCurve> _fanCurves = new();
    private int _selectedFanIndex;
    private GpuSwitchInfo? _gpuInfo;
    private readonly ObservableCollection<FanPointRow> _fanRows = new();
    private readonly DispatcherTimer _lockTimer;
    private readonly DispatcherTimer _blueTimer;
    private readonly DispatcherTimer _brightnessTimer;
    private readonly DispatcherTimer _volumeTimer;
    private bool _suppressSliderWrites = true;
    private bool _drawingPreview;
    private TelemetrySnapshot _snapshot = new();

    private readonly List<WindowsPowerModeOption> _winPowerOptions =
    [
        new() { Mode = WindowsPowerMode.BestPowerEfficiency },
        new() { Mode = WindowsPowerMode.Balanced },
        new() { Mode = WindowsPowerMode.BestPerformance },
    ];

    public DashboardPage()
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
        if (AppServices.Telemetry is not null) UpdateTelemetry(AppServices.Telemetry.Current);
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
            FanCard.Visibility = cap.HasFanControl ? Visibility.Visible : Visibility.Collapsed;
            PlPanel.Visibility = cap.HasPl1Pl2 ? Visibility.Visible : Visibility.Collapsed;
            SystemCard.Visibility = (cap.HasTouchpadControl || cap.HasCameraControl || cap.HasAirplaneControl || cap.HasKeyboardSettings)
                ? Visibility.Visible : Visibility.Collapsed;
            DisplayCard.Visibility = (cap.HasBrightness || cap.HasBlueLightFilter || cap.HasVolume) ? Visibility.Visible : Visibility.Collapsed;

            _powerMode = AppServices.Hardware.GetPowerMode();
            RbQuiet.IsChecked = _powerMode == PowerMode.Quiet;
            RbEntertainment.IsChecked = _powerMode == PowerMode.Entertainment;
            RbPerformance.IsChecked = _powerMode == PowerMode.Performance;
            UpdatePowerModeHint();

            ReloadWindowsPowerModes();
            if (cap.HasFanControl) ReloadFanOptions();
            if (cap.HasPl1Pl2 && AppServices.Hardware.TryReadPl1Pl2(out var pl1, out var pl2))
            {
                Pl1Box.Text = pl1.ToString();
                Pl2Box.Text = pl2.ToString();
            }
            ReloadGpuSwitch();
            BuildSystemToggles();
            ControlRow.Visibility = (GpuCard.Visibility == Visibility.Visible || SystemCard.Visibility == Visibility.Visible)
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
    // Power mode (linked with fan mode)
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
        UpdatePowerModeHint();
        AppServices.Osd.Show(AppServices.Loc[$"Mode.{mode}"], AppServices.Loc["Controls.PowerMode"]);
        if (!ok) MessageBox.Show(AppServices.Loc["Common.Failed"], AppEnvironment.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
        if (AppServices.Hardware.Capabilities.HasFanControl) ReloadFanOptions();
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
        if (AppServices.Hardware.Capabilities.HasFanControl) ReloadFanOptions();
    }

    // -----------------------------------------------------------------
    // Fan control + smooth curve editor
    // -----------------------------------------------------------------
    private void ReloadFanOptions()
    {
        var loc = AppServices.Loc;
        var options = BuildFanOptionsForMode(_powerMode, loc);
        var current = AppServices.Hardware.GetFanMode();
        if (options.All(o => o.Mode != current))
            options.Add(new FanOption { Mode = current, Label = loc[$"FanMode.{current}"] });
        _loading = true;
        try
        {
            FanModeCombo.ItemsSource = options;
            FanModeCombo.SelectedItem = options.FirstOrDefault(o => o.Mode == current) ?? options[0];
            UpdateFanCurveVisibility(current);
            ActiveFanToggle.IsChecked = AppServices.Settings.Current.ActiveFanControl;
        }
        finally { _loading = false; }
        if (current == FanMode.Custom)
        {
            if (_fanCurves.Count == 0)
            {
                int count = Math.Max(1, AppServices.Hardware.Capabilities.FanCount);
                for (int i = 0; i < count; i++) _fanCurves[i] = AppServices.Settings.Current.GetFanCurve(i).Clone();
                InitializeFanSelector(count);
            }
            AppServices.FanController?.SetCurves(_fanCurves);
            if (AppServices.Settings.Current.ActiveFanControl) SyncFanController(true);
            else AppServices.FanController?.Deactivate();
        }
        else
        {
            AppServices.FanController?.Deactivate();
        }
    }

    private List<FanOption> BuildFanOptionsForMode(PowerMode powerMode, LocalizationService loc)
    {
        var options = new List<FanOption> { new() { Mode = FanMode.Auto, Label = loc["FanMode.Auto"] } };
        switch (powerMode)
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
        return options;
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
            var row = new FanPointRow { Index = i + 1, Temperature = p.Temperature, Duty = p.Duty };
            row.Changed += (_, _) => UpdateFanCurvePreview();
            _fanRows.Add(row);
        }
        UpdateFanCurvePreview();
    }

    private FanCurve BuildCurveFromRows()
    {
        var curve = new FanCurve();
        for (int i = 0; i < curve.Points.Count; i++)
        {
            var row = i < _fanRows.Count ? _fanRows[i] : null;
            curve.Points[i] = row is null
                ? new FanCurvePoint { Temperature = 50, Duty = 50 }
                : new FanCurvePoint { Temperature = row.Temperature, Duty = row.Duty };
        }
        return curve.Normalized();
    }

    private void FanCurveCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateFanCurvePreview();

    private void UpdateFanCurvePreview()
    {
        if (_drawingPreview || FanCurveCanvas is null) return;
        double width = FanCurveCanvas.ActualWidth;
        double height = FanCurveCanvas.ActualHeight;
        if (width < 80 || height < 80) return;
        _drawingPreview = true;
        try
        {
            FanCurveCanvas.Children.Clear();
            var curve = BuildCurveFromRows();
            var points = curve.Normalized().Points;
            double minTemp = Math.Min(30, points.Min(p => p.Temperature));
            double maxTemp = Math.Max(100, points.Max(p => p.Temperature));
            if (maxTemp - minTemp < 10) maxTemp = minTemp + 10;

            const double left = 42, top = 14, right = 12, bottom = 26;
            double plotW = width - left - right;
            double plotH = height - top - bottom;
            if (plotW <= 10 || plotH <= 10) return;

            var accentBrush = TryFindResource("AccentFillColorDefaultBrush") as SolidColorBrush ?? new SolidColorBrush(Color.FromRgb(0, 120, 212));
            var accent = accentBrush.Color;
            var labelBrush = TryFindResource("TextFillColorSecondaryBrush") as Brush ?? Brushes.Gray;
            var gridBrush = new SolidColorBrush(accent) { Opacity = 0.22 };
            var accentLine = new SolidColorBrush(accent);
            var fillBrush = new LinearGradientBrush(
                Color.FromArgb(70, accent.R, accent.G, accent.B),
                Color.FromArgb(4, accent.R, accent.G, accent.B), 90);

            double X(double t) => left + (t - minTemp) / (maxTemp - minTemp) * plotW;
            double Y(double d) => top + (1.0 - Math.Clamp(d, 0, 100) / 100.0) * plotH;

            foreach (int pct in new[] { 0, 25, 50, 75, 100 })
            {
                double y = Y(pct);
                FanCurveCanvas.Children.Add(new Line
                {
                    X1 = left, Y1 = y, X2 = left + plotW, Y2 = y,
                    Stroke = gridBrush, StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 3, 4 },
                });
                AddCanvasText($"{pct}%", 4, y - 7, labelBrush, 10);
            }
            AddCanvasText($"{minTemp:0}°C", left, top + plotH + 4, labelBrush, 10);
            double midTemp = (minTemp + maxTemp) / 2.0;
            AddCanvasText($"{midTemp:0}°C", X(midTemp) - 14, top + plotH + 4, labelBrush, 10);
            AddCanvasText($"{maxTemp:0}°C", left + plotW - 34, top + plotH + 4, labelBrush, 10);

            const int samples = 140;
            var area = new StreamGeometry();
            using (var ctx = area.Open())
            {
                ctx.BeginFigure(new Point(X(minTemp), Y(curve.Evaluate(minTemp))), isClosed: true, isFilled: true);
                for (int i = 1; i <= samples; i++)
                {
                    double t = minTemp + (maxTemp - minTemp) * i / samples;
                    ctx.LineTo(new Point(X(t), Y(curve.Evaluate(t))), true, false);
                }
                ctx.LineTo(new Point(X(maxTemp), top + plotH), true, false);
                ctx.LineTo(new Point(X(minTemp), top + plotH), true, false);
            }
            area.Freeze();
            FanCurveCanvas.Children.Add(new Path { Data = area, Fill = fillBrush });

            var line = new StreamGeometry();
            using (var ctx = line.Open())
            {
                ctx.BeginFigure(new Point(X(minTemp), Y(curve.Evaluate(minTemp))), isClosed: false, isFilled: false);
                for (int i = 1; i <= samples; i++)
                {
                    double t = minTemp + (maxTemp - minTemp) * i / samples;
                    ctx.LineTo(new Point(X(t), Y(curve.Evaluate(t))), true, true);
                }
            }
            line.Freeze();
            FanCurveCanvas.Children.Add(new Path
            {
                Data = line, Stroke = accentLine, StrokeThickness = 2.5,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            });

            foreach (var p in points)
            {
                var dot = new Ellipse
                {
                    Width = 8, Height = 8, Fill = Brushes.White,
                    Stroke = accentLine, StrokeThickness = 2,
                    ToolTip = $"{p.Temperature}°C · {p.Duty}%",
                };
                Canvas.SetLeft(dot, X(p.Temperature) - 4);
                Canvas.SetTop(dot, Y(p.Duty) - 4);
                FanCurveCanvas.Children.Add(dot);
            }
        }
        finally { _drawingPreview = false; }
    }

    private void AddCanvasText(string text, double x, double y, Brush brush, double fontSize)
    {
        var block = new TextBlock { Text = text, Foreground = brush, FontSize = fontSize };
        Canvas.SetLeft(block, x);
        Canvas.SetTop(block, y);
        FanCurveCanvas.Children.Add(block);
    }

    private void SyncFanController(bool activate)
    {
        var controller = AppServices.FanController;
        if (controller is null) return;
        if (activate && AppServices.Settings.Current.ActiveFanControl && AppServices.Hardware.GetFanMode() == FanMode.Custom)
        {
            if (_fanCurves.Count == 0)
            {
                int count = Math.Max(1, AppServices.Hardware.Capabilities.FanCount);
                for (int i = 0; i < count; i++) _fanCurves[i] = AppServices.Settings.Current.GetFanCurve(i).Clone();
            }
            controller.Activate(_fanCurves);
        }
        else controller.Deactivate();
    }

    private void FanModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || FanModeCombo.SelectedItem is not FanOption option) return;
        bool ok = AppServices.Hardware.SetFanModeForPowerMode(_powerMode, option.Mode);
        AppServices.Settings.Save();
        UpdateFanCurveVisibility(option.Mode);
        if (option.Mode == FanMode.Custom)
        {
            LoadFanCurvesFromHardware();
            SyncFanController(true);
        }
        else
        {
            AppServices.FanController?.Deactivate();
        }
        if (!ok) MessageBox.Show(AppServices.Loc["Common.Failed"], AppEnvironment.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void FanSelectorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        ShowFanCurve(FanSelectorCombo.SelectedIndex);
    }

    private void FanApplyButton_Click(object sender, RoutedEventArgs e)
    {
        var curve = BuildCurveFromRows();
        _fanCurves[_selectedFanIndex] = curve;
        bool ok = AppServices.Hardware.WriteFanCurves(_fanCurves);
        if (ok)
        {
            foreach (var (idx, c) in _fanCurves) AppServices.Settings.Current.CustomFanCurves[idx] = c.Clone();
            AppServices.Settings.Save();
            ShowFanCurve(_selectedFanIndex);
            if (AppServices.Settings.Current.ActiveFanControl) SyncFanController(true);
            else AppServices.FanController?.Deactivate();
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
        UpdateFanCurvePreview();
    }

    private void FanSmoothButton_Click(object sender, RoutedEventArgs e)
    {
        var curve = BuildCurveFromRows();
        curve.SmoothDuties();
        for (int i = 0; i < _fanRows.Count && i < curve.Points.Count; i++)
            _fanRows[i].Duty = curve.Points[i].Duty;
        UpdateFanCurvePreview();
    }

    private void ActiveFanToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool enabled = ActiveFanToggle.IsChecked == true;
        AppServices.Settings.Current.ActiveFanControl = enabled;
        AppServices.Settings.Save();
        if (enabled && FanModeCombo.SelectedItem is FanOption { Mode: FanMode.Custom })
        {
            if (_fanCurves.Count > 0) AppServices.FanController?.SetCurves(_fanCurves);
            SyncFanController(true);
        }
        else
        {
            AppServices.FanController?.Deactivate();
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

    // -----------------------------------------------------------------
    // GPU switch
    // -----------------------------------------------------------------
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
    // System toggles + lock keys
    // -----------------------------------------------------------------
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
        var row = new Grid { Margin = new Thickness(0, 3, 26, 3) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 14,
            Foreground = (Brush)FindResource("TextFillColorPrimaryBrush"),
        };
        var toggle = new Wpf.Ui.Controls.ToggleSwitch
        {
            IsChecked = initial,
            VerticalAlignment = VerticalAlignment.Center,
            OnContent = AppServices.Loc["Controls.On"],
            OffContent = AppServices.Loc["Controls.Off"],
        };
        toggle.OnContent = string.Empty;
        toggle.OffContent = string.Empty;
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
        MemoryTempValue.Text = Temp(s.MemoryTemperatureC);
        SetRowVisible(MemoryTempLabel, s.MemoryTemperatureC.HasValue);

        DiskUsageValue.Text = Percent(s.DiskUsagePercent);
        DiskTempValue.Text = Temp(s.DiskTemperatureC);
        SetRowVisible(DiskTempLabel, s.DiskTemperatureC.HasValue);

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
            grid.RowDefinitions[row].Height = new GridLength(visible ? 20 : 0);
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
        MemoryTempLabel.Text = loc["Overview.ShortTemp"];
        DiskUsageLabel.Text = loc["Overview.ShortUsage"];
        DiskTempLabel.Text = loc["Overview.ShortTemp"];

        GpuSwitchTitle.Text = loc["Controls.GpuSwitch"];
        GpuDesc.Text = loc["Controls.GpuSwitch.Desc"];
        RbGpuIntegrated.Content = loc["Controls.Gpu.Integrated"];
        RbGpuHybrid.Content = loc["Controls.Gpu.Hybrid"];
        RbGpuDynamic.Content = loc["Controls.Gpu.Dynamic"];
        RbGpuDiscrete.Content = loc["Controls.Gpu.Discrete"];
        GpuApplyButton.Content = loc["Controls.Gpu.Apply"];
        SystemTitle.Text = loc["Controls.SystemToggles"];

        FanTitle.Text = loc["Controls.Fan"];
        FanDesc.Text = loc["Controls.Fan.Desc"];
        FanModeLabel.Text = loc["Controls.FanMode"];
        FanSelectLabel.Text = loc["Controls.Fan.Fan"];
        FanTempHeader.Text = loc["Controls.Fan.Temp"];
        FanDutyHeader.Text = loc["Controls.Fan.Duty"];
        ActiveFanLabel.Text = loc["Controls.Fan.Active"];
        ActiveFanNoteText.Text = loc["Controls.Fan.ActiveNote"];
        ActiveFanToggle.OnContent = loc["Controls.On"];
        ActiveFanToggle.OffContent = loc["Controls.Off"];
        FanApplyButton.Content = loc["Controls.Fan.Apply"];
        FanResetButton.Content = loc["Controls.Fan.Reset"];
        FanSmoothButton.Content = loc["Controls.Fan.Smooth"];
        FanNoteText.Text = loc["Controls.Fan.Note"];
        Pl1Label.Text = loc["Controls.Pl1"];
        Pl2Label.Text = loc["Controls.Pl2"];
        PlApplyButton.Content = loc["Controls.Pl.Apply"];
        PlNoteText.Text = loc["Controls.Pl.Note"];

        LockKeysTitle.Text = loc["Controls.LockKeys"];
        DisplayTitle.Text = loc["Controls.DisplayAudio"];
        BlueLightLabel.Text = loc["Controls.BlueLight"];
        BrightnessLabel.Text = loc["Controls.Brightness"];
        VolumeLabel.Text = loc["Controls.Volume"];
        MuteToggle.OnContent = loc["Controls.Unmute"];
        MuteToggle.OffContent = loc["Controls.Mute"];
        RefreshLockKeys();
        if (FanModeCombo.ItemsSource is not null && AppServices.Hardware.Capabilities.HasFanControl)
        {
            _loading = true;
            try { ReloadFanOptions(); }
            finally { _loading = wasLoading; }
        }
        if (SystemTogglePanel.Children.Count > 0) BuildSystemToggles();
        UpdateTelemetry(_snapshot);
    }
}
