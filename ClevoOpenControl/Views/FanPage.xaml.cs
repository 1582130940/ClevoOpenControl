// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Shapes;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Views;

public partial class FanPage : UserControl
{
    private bool _loading = true;
    private bool _initialized;
    private PowerMode _powerMode = PowerMode.Entertainment;
    private readonly Dictionary<int, FanCurve> _fanCurves = new();
    private int _selectedFanIndex;
    private readonly ObservableCollection<FanPointRow> _fanRows = new();
    private bool _drawingPreview;
    private GpuPowerLimitInfo? _gpuInfo;
    private bool _fanOffsetUpdating;
    private readonly DispatcherTimer _livePowerTimer;

    public FanPage()
    {
        InitializeComponent();
        FanPointsItems.ItemsSource = _fanRows;
        _livePowerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _livePowerTimer.Tick += (_, _) =>
        {
            if (IsVisible && Window.GetWindow(this) is { IsVisible: true, WindowState: not WindowState.Minimized })
                UpdateLivePowerReadout();
        };
        Loaded += (_, _) =>
        {
            if (!_initialized) { _initialized = true; ReloadAll(); }
            _livePowerTimer.Start();
        };
        Unloaded += (_, _) => _livePowerTimer.Stop();
    }

    public void OnNavigatedTo()
    {
        if (!_initialized) _initialized = true;
        ReloadAll();
        PageScroll.ScrollToTop();
    }

    private void ReloadAll()
    {
        var cap = AppServices.Hardware.Capabilities;
        _loading = true;
        try
        {
            bool hasCooling = cap.HasFanControl || cap.HasNoiselessMode;
            bool hasPower = cap.HasPl1Pl2 || cap.HasSpeedStepControl || cap.HasSpeedShiftControl || cap.HasGpuPowerLimit;
            CoolingColumn.Visibility = hasCooling ? Visibility.Visible : Visibility.Collapsed;
            PowerColumn.Visibility = hasPower ? Visibility.Visible : Visibility.Collapsed;
            UpdateColumnLayout(hasCooling, hasPower);
            UnsupportedCard.Visibility = (!hasCooling && !hasPower) ? Visibility.Visible : Visibility.Collapsed;
            PlCard.Visibility = cap.HasPl1Pl2 ? Visibility.Visible : Visibility.Collapsed;
            PowerUnsupportedCard.Visibility = hasPower ? Visibility.Collapsed : Visibility.Visible;
            CoolingUnsupportedCard.Visibility = hasCooling ? Visibility.Collapsed : Visibility.Visible;

            if (cap.HasFanControl)
            {
                _powerMode = AppServices.Hardware.GetPowerMode();
                ReloadFanOptions();
                ReloadFanExtras();
            }
            if (cap.HasPl1Pl2) ReloadPowerLimits();
            ReloadCpuFeatures();
            ReloadGpuLimit();
        }
        finally { _loading = false; }
    }

    private void UpdateColumnLayout(bool hasCooling, bool hasPower)
    {
        if (hasCooling && hasPower)
        {
            CoolingCol.Width = new GridLength(1.25, GridUnitType.Star);
            GapCol.Width = new GridLength(12);
            PowerCol.Width = new GridLength(1, GridUnitType.Star);
        }
        else if (hasCooling)
        {
            CoolingCol.Width = new GridLength(1, GridUnitType.Star);
            GapCol.Width = new GridLength(0);
            PowerCol.Width = new GridLength(0);
        }
        else
        {
            CoolingCol.Width = new GridLength(0);
            GapCol.Width = new GridLength(0);
            PowerCol.Width = new GridLength(1, GridUnitType.Star);
        }
    }

    private void ReloadFanOptions()
    {
        var loc = AppServices.Loc;
        var options = FanOptionBuilder.Build(_powerMode, loc, AppServices.Hardware.Capabilities.HasFanTurbo);
        var current = AppServices.Hardware.GetFanMode();
        if (options.All(o => o.Mode != current))
            options.Add(new FanOption { Mode = current, Label = loc[$"FanMode.{current}"] });
        _loading = true;
        try
        {
            FanModeCombo.ItemsSource = options;
            FanModeCombo.SelectedItem = options.FirstOrDefault(o => o.Mode == current) ?? options[0];
            ActiveFanToggle.IsChecked = AppServices.Settings.Current.ActiveFanControl;
            bool hasNoiseless = AppServices.Hardware.Capabilities.HasNoiselessMode;
            NoiselessCard.Visibility = hasNoiseless ? Visibility.Visible : Visibility.Collapsed;
            if (hasNoiseless)
            {
                NoiselessToggle.IsChecked = AppServices.Hardware.TryReadNoiselessMode(out var noiseless) && noiseless;
                UpdateNoiselessEnabled(current);
            }
        }
        finally { _loading = false; }

        if (_fanCurves.Count == 0)
        {
            int count = Math.Max(1, AppServices.Hardware.Capabilities.FanCount);
            for (int i = 0; i < count; i++) _fanCurves[i] = AppServices.Settings.Current.GetFanCurve(i).Clone();
            InitializeFanSelector(count);
        }
        UpdateFanCurveEditingState(current);
        AppServices.FanController?.SetCurves(_fanCurves);
        if (current == FanMode.Custom) AppServices.SyncFanController(FanMode.Custom);
        else AppServices.FanController?.Deactivate();
    }

    /// <summary>Fan table editing is only meaningful and allowed in Custom fan mode.</summary>
    private void UpdateFanCurveEditingState(FanMode mode)
    {
        bool editable = mode == FanMode.Custom;
        if (FanPointsItems is not null) FanPointsItems.IsEnabled = editable;
        if (FanApplyButton is not null) FanApplyButton.IsEnabled = editable;
        if (FanResetButton is not null) FanResetButton.IsEnabled = editable;
        if (FanSmoothButton is not null) FanSmoothButton.IsEnabled = editable;
        if (FanCurveHint is not null) FanCurveHint.Visibility = editable ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ReloadFanExtras()
    {
        var cap = AppServices.Hardware.Capabilities;
        bool previous = _loading;
        _loading = true;
        try
        {
            FanOffsetCard.Visibility = cap.HasFanOffsetControl ? Visibility.Visible : Visibility.Collapsed;
            if (cap.HasFanOffsetControl)
            {
                int offset = Math.Clamp(AppServices.Hardware.TryReadFanOffset(out var v) ? v : 0, 0, 100);
                // Hardware offset wins when non-zero (e.g. set by Control Center); otherwise the toggle is opt-in.
                bool enabled = offset > 0 || AppServices.Settings.Current.FanOffsetEnabled;
                FanOffsetToggle.IsChecked = enabled;
                FanOffsetSlider.Value = offset;
                FanOffsetBox.Text = offset.ToString(CultureInfo.InvariantCulture);
                UpdateFanOffsetEditorState(enabled);
            }
            TurboFanCard.Visibility = cap.HasTurboFanSwitch ? Visibility.Visible : Visibility.Collapsed;
            if (cap.HasTurboFanSwitch)
                TurboFanToggle.IsChecked = AppServices.Hardware.TryReadTurboFan(out var turbo) && turbo;
        }
        finally { _loading = previous; }
    }

    private void UpdateFanOffsetEditorState(bool enabled)
    {
        if (FanOffsetEditor is null) return;
        FanOffsetEditor.IsEnabled = enabled;
    }

    private void FanOffsetToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || _fanOffsetUpdating) return;
        bool enabling = FanOffsetToggle.IsChecked == true;
        _fanOffsetUpdating = true;
        FanOffsetToggle.IsEnabled = false;
        try
        {
            if (enabling)
            {
                AppServices.Settings.Current.FanOffsetEnabled = true;
                AppServices.Settings.Save();
                UpdateFanOffsetEditorState(true);
                AppServices.Osd.Show(AppServices.Loc["Fan.Offset"], AppServices.Loc["Osd.On"], "\uE9E9");
            }
            else
            {
                bool ok;
                try { ok = AppServices.Hardware.SetFanOffset(0); }
                catch (Exception ex) { AppEnvironment.Log("Disable fan offset failed", ex); ok = false; }
                if (ok)
                {
                    FanOffsetSlider.Value = 0;
                    FanOffsetBox.Text = "0";
                    AppServices.Settings.Current.FanOffsetEnabled = false;
                    AppServices.Settings.Current.FanOffsetPercent = 0;
                    AppServices.Settings.Save();
                    UpdateFanOffsetEditorState(false);
                    AppServices.Osd.Show(AppServices.Loc["Fan.Offset"], AppServices.Loc["Osd.Off"], "\uE9E9");
                }
                else
                {
                    FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
                    FanOffsetToggle.IsChecked = true;
                }
            }
        }
        finally
        {
            _fanOffsetUpdating = false;
            FanOffsetToggle.IsEnabled = true;
        }
    }

    private void FanOffsetSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (FanOffsetBox is null) return;
        FanOffsetBox.Text = $"{Math.Round(e.NewValue):0}";
    }

    private void FanOffsetBox_LostFocus(object sender, RoutedEventArgs e) => CommitFanOffsetBox();

    private void FanOffsetBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitFanOffsetBox();
        e.Handled = true;
    }

    private void CommitFanOffsetBox()
    {
        if (FanOffsetBox is null) return;
        if (FanOffsetToggle?.IsChecked != true)
        {
            FanOffsetBox.Text = $"{Math.Round(FanOffsetSlider.Value):0}";
            return;
        }
        if (int.TryParse(FanOffsetBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            value = Math.Clamp(value, 0, 100);
            FanOffsetSlider.Value = value;
            FanOffsetBox.Text = value.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            FanOffsetBox.Text = $"{Math.Round(FanOffsetSlider.Value):0}";
        }
    }

    private void FanOffsetApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || FanOffsetToggle?.IsChecked != true) return;
        CommitFanOffsetBox();
        int percent = (int)Math.Round(FanOffsetSlider.Value);
        FanOffsetApplyButton.IsEnabled = false;
        bool ok;
        try { ok = AppServices.Hardware.SetFanOffset(percent); }
        finally { FanOffsetApplyButton.IsEnabled = true; }
        if (ok)
        {
            AppServices.Settings.Current.FanOffsetEnabled = true;
            AppServices.Settings.Current.FanOffsetPercent = percent;
            AppServices.Settings.Save();
            AppServices.Osd.Show(AppServices.Loc["Fan.Offset"], $"{percent}%", "\uE9E9");
        }
        else
        {
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
            ReloadFanExtras();
        }
    }

    private void TurboFanToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool enabled = TurboFanToggle.IsChecked == true;
        TurboFanToggle.IsEnabled = false;
        bool ok;
        try { ok = AppServices.Hardware.SetTurboFan(enabled); }
        finally { TurboFanToggle.IsEnabled = true; }
        if (ok)
        {
            AppServices.Osd.Show(AppServices.Loc["Fan.TurboFan"], enabled ? AppServices.Loc["Osd.On"] : AppServices.Loc["Osd.Off"]);
        }
        else
        {
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
            if (AppServices.Hardware.TryReadTurboFan(out var actual)) TurboFanToggle.IsChecked = actual;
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

    private void LoadFanCurvesFromHardware()
    {
        var curves = AppServices.Hardware.ReadFanCurves();
        _fanCurves.Clear();
        int count = Math.Max(1, AppServices.Hardware.Capabilities.FanCount);
        if (curves is not null)
        {
            foreach (var (index, curve) in curves)
            {
                _fanCurves[index] = curve;
                AppServices.Settings.Current.CustomFanCurves[index] = curve.Clone();
            }
            if (curves.Count > 0) AppServices.Settings.Save();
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

            const double left = 44, top = 14, right = 12, bottom = 26;
            double plotW = width - left - right;
            double plotH = height - top - bottom;
            if (plotW <= 10 || plotH <= 10) return;

            var accentBrush = TryFindResource("AccentFillColorDefaultBrush") as SolidColorBrush ?? new SolidColorBrush(Color.FromRgb(0, 120, 212));
            var accent = accentBrush.Color;
            var labelBrush = TryFindResource("TextFillColorSecondaryBrush") as Brush ?? Brushes.Gray;
            var gridBrush = new SolidColorBrush(accent) { Opacity = 0.18 };
            var accentLine = new SolidColorBrush(accent);
            var fillBrush = new LinearGradientBrush(
                Color.FromArgb(60, accent.R, accent.G, accent.B),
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
                AddCanvasText($"{pct}%", 6, y - 7, labelBrush, 10);
            }
            AddCanvasText($"{minTemp:0}°C", left, top + plotH + 6, labelBrush, 10);
            double midTemp = (minTemp + maxTemp) / 2.0;
            AddCanvasText($"{midTemp:0}°C", X(midTemp) - 14, top + plotH + 6, labelBrush, 10);
            AddCanvasText($"{maxTemp:0}°C", left + plotW - 34, top + plotH + 6, labelBrush, 10);

            const int samples = 160;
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

    private void FanModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || FanModeCombo.SelectedItem is not FanOption option) return;
        UpdateNoiselessEnabled(option.Mode);
        FanModeCombo.IsEnabled = false;
        bool ok;
        try
        {
            ok = AppServices.Hardware.SetFanModeForPowerMode(_powerMode, option.Mode);
            AppServices.Settings.Save();
            if (option.Mode == FanMode.Custom)
            {
                LoadFanCurvesFromHardware();
                AppServices.SyncFanController(FanMode.Custom);
            }
            else
            {
                AppServices.FanController?.Deactivate();
            }
        }
        finally
        {
            FanModeCombo.IsEnabled = true;
        }
        if (ok)
        {
            AppServices.Osd.Show(AppServices.Loc[$"FanMode.{option.Mode}"], AppServices.Loc["Controls.FanMode"]);
            UpdateNoiselessEnabled(option.Mode);
            UpdateFanCurveEditingState(option.Mode);
        }
        else
        {
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
            ReloadFanOptions();
        }
    }

    private void UpdateNoiselessEnabled(FanMode mode)
    {
        if (NoiselessToggle is null) return;
        bool auto = mode == FanMode.Auto;
        NoiselessToggle.IsEnabled = auto;
        NoiselessToggle.ToolTip = auto ? null : AppServices.Loc["Fan.Noiseless.AutoOnly"];
    }

    private void NoiselessToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool enabled = NoiselessToggle.IsChecked == true;
        NoiselessToggle.IsEnabled = false;
        bool ok;
        try
        {
            ok = AppServices.Hardware.SetNoiselessMode(enabled);
        }
        finally
        {
            NoiselessToggle.IsEnabled = true;
        }
        if (ok)
        {
            AppServices.Osd.Show(AppServices.Loc["Fan.Noiseless"], enabled ? AppServices.Loc["Osd.On"] : AppServices.Loc["Osd.Off"]);
        }
        else
        {
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
            NoiselessToggle.IsChecked = AppServices.Hardware.TryReadNoiselessMode(out var actual) && actual;
        }
    }

    private void FanSelectorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        ShowFanCurve(FanSelectorCombo.SelectedIndex);
    }

    private void FanApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (AppServices.Hardware.GetFanMode() != FanMode.Custom) return;
        var curve = BuildCurveFromRows();
        _fanCurves[_selectedFanIndex] = curve;
        bool ok = AppServices.Hardware.WriteFanCurves(_fanCurves);
        if (!ok)
        {
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
            return;
        }
        foreach (var (idx, c) in _fanCurves) AppServices.Settings.Current.CustomFanCurves[idx] = c.Clone();
        // Applying a custom table implicitly selects Custom fan mode for the current power mode.
        if (AppServices.Hardware.GetFanMode() != FanMode.Custom)
        {
            AppServices.Hardware.SetFanModeForPowerMode(_powerMode, FanMode.Custom);
            ReloadFanOptions();
        }
        AppServices.Settings.Save();
        ShowFanCurve(_selectedFanIndex);
        AppServices.SyncFanController(FanMode.Custom);
    }

    /// <summary>Loads Control Center's built-in default 10-point fan curve into the editor.</summary>
    private void FanResetButton_Click(object sender, RoutedEventArgs e)
    {
        if (AppServices.Hardware.GetFanMode() != FanMode.Custom) return;
        var defaults = new FanCurve();
        for (int i = 0; i < _fanRows.Count && i < defaults.Points.Count; i++)
        {
            _fanRows[i].Temperature = defaults.Points[i].Temperature;
            _fanRows[i].Duty = defaults.Points[i].Duty;
        }
        UpdateFanCurvePreview();
    }

    private void FanSmoothButton_Click(object sender, RoutedEventArgs e)
    {
        if (AppServices.Hardware.GetFanMode() != FanMode.Custom) return;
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
            AppServices.SyncFanController(FanMode.Custom);
        }
        else
        {
            AppServices.FanController?.Deactivate();
        }
    }

    // -----------------------------------------------------------------
    // Power limits (PL1 / PL2 / PL time) + live MSR + PKG power
    // -----------------------------------------------------------------
    private void ReloadPowerLimits()
    {
        bool previous = _loading;
        _loading = true;
        try
        {
            var loc = AppServices.Loc;
            var s = AppServices.Settings.Current;
            AppServices.Hardware.TryReadDchuPowerState(out var savedPl1, out var savedPl2, out var savedTime,
                out var pl1Saved, out var pl2Saved, out var timeSaved);
            DchuPl1Value.Text = pl1Saved ? $"{savedPl1} W" : loc["Power.NotSet"];
            DchuPl2Value.Text = pl2Saved ? $"{savedPl2} W" : loc["Power.NotSet"];
            DchuPlTimeValue.Text = timeSaved ? $"{savedTime:0.#} s" : loc["Power.NotSet"];

            bool liveOk = AppServices.Hardware.TryReadLivePl1Pl2(out var live1, out var live2, out var liveT1, out var liveT2);
            ApplyLivePowerReadout(liveOk, live1, live2, liveT1, liveT2);
            AppServices.Hardware.TryReadDchuPowerDefaults(out var defPl1, out var defPl2, out var defTime);

            int shownPl1 = pl1Saved ? savedPl1
                : liveOk ? (int)Math.Round(live1)
                : defPl1 > 0 ? defPl1
                : Math.Max(0, s.Pl1Watts);
            int shownPl2 = pl2Saved ? savedPl2
                : liveOk ? (int)Math.Round(live2)
                : defPl2 > 0 ? defPl2
                : Math.Max(0, s.Pl2Watts);
            float shownTime = timeSaved ? savedTime
                : defTime > 0 ? defTime
                : 28f;

            Pl1Box.Text = shownPl1 > 0 ? shownPl1.ToString(CultureInfo.InvariantCulture) : string.Empty;
            Pl2Box.Text = shownPl2 > 0 ? shownPl2.ToString(CultureInfo.InvariantCulture) : string.Empty;
            PlTimeBox.Text = $"{shownTime:0.##}";
        }
        finally { _loading = previous; }
    }

    private void UpdateLivePowerReadout()
    {
        if (LivePl1Value is null) return;
        bool ok = AppServices.Hardware.TryReadLivePl1Pl2(out var live1, out var live2, out var liveT1, out var liveT2);
        ApplyLivePowerReadout(ok, live1, live2, liveT1, liveT2);
        double? pkg = AppServices.Telemetry?.Current?.CpuPowerW;
        if (!pkg.HasValue && AppServices.Hardware.TryReadCpuPower(out var p)) pkg = p;
        PkgPowerValue.Text = pkg.HasValue ? $"{pkg.Value:0.#} W" : AppServices.Loc["Common.Dash"];
    }

    private void ApplyLivePowerReadout(bool ok, double pl1, double pl2, double plTime1, double plTime2)
    {
        if (LivePl1Value is null) return;
        if (!ok)
        {
            LivePl1Value.Text = AppServices.Loc["Common.Dash"];
            LivePl2Value.Text = AppServices.Loc["Common.Dash"];
            LivePlTimeValue.Text = AppServices.Loc["Common.Dash"];
            LivePlTimeValue.ToolTip = null;
            return;
        }
        LivePl1Value.Text = $"{pl1:0.#} W";
        LivePl2Value.Text = $"{pl2:0.#} W";
        string t1 = FormatWindow(plTime1);
        string t2 = FormatWindow(plTime2);
        LivePlTimeValue.Text = t1 == AppServices.Loc["Common.Dash"] && t2 == AppServices.Loc["Common.Dash"]
            ? AppServices.Loc["Common.Dash"]
            : $"{t1} / {t2}";
        LivePlTimeValue.ToolTip = "PL1 / PL2";
    }

    /// <summary>Formats a RAPL time window; unknown or implausible values are shown as a dash.</summary>
    private string FormatWindow(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 1 || seconds > 128)
            return AppServices.Loc["Common.Dash"];
        return $"{seconds:0.#} s";
    }

    private void PlRefreshButton_Click(object sender, RoutedEventArgs e) => ReloadPowerLimits();

    private void PlApplyButton_Click(object sender, RoutedEventArgs e)
    {
        var loc = AppServices.Loc;
        if (!int.TryParse(Pl1Box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pl1) ||
            !int.TryParse(Pl2Box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pl2))
        {
            FluentDialog.Warn(string.Format(loc["Power.PlRange"], HardwareService.PowerLimitMinWatts, HardwareService.PowerLimitMaxWatts));
            return;
        }
        if (pl1 < HardwareService.PowerLimitMinWatts || pl1 > HardwareService.PowerLimitMaxWatts ||
            pl2 < HardwareService.PowerLimitMinWatts || pl2 > HardwareService.PowerLimitMaxWatts)
        {
            FluentDialog.Warn(string.Format(loc["Power.PlRange"], HardwareService.PowerLimitMinWatts, HardwareService.PowerLimitMaxWatts));
            return;
        }
        float? plTime = null;
        if (!TryParseNumber(PlTimeBox.Text, out var secs) || secs < 1 || secs > 128)
        {
            FluentDialog.Warn(loc["Power.PlTimeRange"]);
            return;
        }
        plTime = (float)Math.Round(secs, 2);
        PlApplyButton.IsEnabled = false;
        bool ok;
        try
        {
            ok = AppServices.Hardware.SetPl1Pl2(pl1, pl2, plTime);
        }
        finally { PlApplyButton.IsEnabled = true; }
        if (ok)
        {
            AppServices.Settings.Current.Pl1Watts = pl1;
            AppServices.Settings.Current.Pl2Watts = pl2;
            AppServices.Settings.Save();
            AppServices.Osd.Show(loc["Fan.PowerLimits"], $"PL1 {pl1} W · PL2 {pl2} W", "\uE9D9");
            ReloadPowerLimits();
        }
        else FluentDialog.Warn(loc["Common.Failed"]);
    }

    // -----------------------------------------------------------------
    // CPU power policy switches (SpeedStep / Speed Shift EPP)
    // -----------------------------------------------------------------
    private void ReloadCpuFeatures()
    {
        var cap = AppServices.Hardware.Capabilities;
        bool any = cap.HasSpeedStepControl || cap.HasSpeedShiftControl;
        CpuFeatureCard.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        if (!any) return;
        SpeedStepRow.Visibility = cap.HasSpeedStepControl ? Visibility.Visible : Visibility.Collapsed;
        SpeedShiftRow.Visibility = cap.HasSpeedShiftControl ? Visibility.Visible : Visibility.Collapsed;
        bool previous = _loading;
        _loading = true;
        try
        {
            if (cap.HasSpeedStepControl)
                SpeedStepToggle.IsChecked = AppServices.Hardware.TryReadSpeedStep(out var ss) && ss;
            if (cap.HasSpeedShiftControl)
            {
                int epp = Math.Clamp(AppServices.Hardware.TryReadSpeedShiftEpp(out var ac, out var dc) ? ac : 50, 0, 100);
                EppSlider.Value = epp;
                EppBox.Text = epp.ToString(CultureInfo.InvariantCulture);
            }
        }
        finally { _loading = previous; }
    }

    private void SpeedStepToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool enabled = SpeedStepToggle.IsChecked == true;
        SpeedStepToggle.IsEnabled = false;
        bool ok;
        try { ok = AppServices.Hardware.SetSpeedStep(enabled); }
        finally { SpeedStepToggle.IsEnabled = true; }
        if (ok)
        {
            AppServices.Osd.Show(AppServices.Loc["Power.SpeedStep"], enabled ? AppServices.Loc["Osd.On"] : AppServices.Loc["Osd.Off"]);
        }
        else
        {
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
            if (AppServices.Hardware.TryReadSpeedStep(out var actual)) SpeedStepToggle.IsChecked = actual;
        }
    }

    private void EppSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (EppBox is null) return;
        EppBox.Text = $"{Math.Round(e.NewValue):0}";
    }

    private void EppBox_LostFocus(object sender, RoutedEventArgs e) => CommitEppBox();

    private void EppBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitEppBox();
        e.Handled = true;
    }

    private void CommitEppBox()
    {
        if (EppBox is null) return;
        if (int.TryParse(EppBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            value = Math.Clamp(value, 0, 100);
            EppSlider.Value = value;
            EppBox.Text = value.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            EppBox.Text = $"{Math.Round(EppSlider.Value):0}";
        }
    }

    private void EppApplyButton_Click(object sender, RoutedEventArgs e)
    {
        CommitEppBox();
        int value = (int)Math.Round(EppSlider.Value);
        EppApplyButton.IsEnabled = false;
        bool ok;
        try { ok = AppServices.Hardware.SetSpeedShiftEpp(value); }
        finally { EppApplyButton.IsEnabled = true; }
        if (ok)
        {
            AppServices.Osd.Show(AppServices.Loc["Power.SpeedShift"], $"EPP {value}", "\uE9D9");
            ReloadCpuFeatures();
        }
        else
        {
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
            ReloadCpuFeatures();
        }
    }

    // -----------------------------------------------------------------
    // GPU board power limit
    // -----------------------------------------------------------------
    private void ReloadGpuLimit()
    {
        var cap = AppServices.Hardware.Capabilities;
        GpuPowerLimitInfo? info = null;
        bool show = cap.HasGpuPowerLimit && AppServices.Hardware.TryGetGpuPowerLimit(out info);
        if (show) _gpuInfo = info;
        GpuLimitCard.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show || _gpuInfo is null) return;
        bool previous = _loading;
        _loading = true;
        try
        {
            GpuLimitSlider.Minimum = _gpuInfo.MinW;
            GpuLimitSlider.Maximum = _gpuInfo.MaxW;
            double current = Math.Clamp(_gpuInfo.CurrentW, _gpuInfo.MinW, _gpuInfo.MaxW);
            GpuLimitSlider.Value = current;
            GpuLimitBox.Text = $"{current:0.#}";
            GpuRangeText.Text = string.Format(AppServices.Loc["Power.GpuRange"], _gpuInfo.MinW, _gpuInfo.MaxW, _gpuInfo.CurrentW, _gpuInfo.DefaultW);
        }
        finally { _loading = previous; }
    }

    private void GpuLimitSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (GpuLimitBox is null) return;
        GpuLimitBox.Text = $"{e.NewValue:0.#}";
    }

    private void GpuLimitBox_LostFocus(object sender, RoutedEventArgs e) => CommitGpuLimitBox();

    private void GpuLimitBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitGpuLimitBox();
        e.Handled = true;
    }

    private void CommitGpuLimitBox()
    {
        if (GpuLimitBox is null) return;
        if (TryParseNumber(GpuLimitBox.Text, out var watts))
        {
            watts = Math.Round(Math.Clamp(watts, GpuLimitSlider.Minimum, GpuLimitSlider.Maximum), 1);
            GpuLimitSlider.Value = watts;
            GpuLimitBox.Text = $"{watts:0.#}";
        }
        else
        {
            GpuLimitBox.Text = $"{GpuLimitSlider.Value:0.#}";
        }
    }

    private static bool TryParseNumber(string text, out double value)
    {
        text = text.Trim();
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
               double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
    }

    private void GpuApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_gpuInfo is null) return;
        CommitGpuLimitBox();
        double watts = Math.Round(GpuLimitSlider.Value, 1);
        GpuApplyButton.IsEnabled = false;
        bool ok;
        try { ok = AppServices.Hardware.SetGpuPowerLimit(watts); }
        finally { GpuApplyButton.IsEnabled = true; }
        if (ok)
        {
            AppServices.Osd.Show(AppServices.Loc["Power.GpuLimit"], $"{watts:0.#} W", "\uE9D9");
            ReloadGpuLimit();
        }
        else
        {
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
            ReloadGpuLimit();
        }
    }

    private void GpuDefaultButton_Click(object sender, RoutedEventArgs e)
    {
        if (_gpuInfo is null) return;
        GpuLimitSlider.Value = _gpuInfo.DefaultW;
    }

    public void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        SafeModeBar.Title = loc["Common.SafeMode"];
        SafeModeBar.Message = loc["Overview.SafeMode"];
        SafeModeBar.IsOpen = AppEnvironment.IsSafeMode;
        UnsupportedText.Text = loc["Fan.Unsupported"];
        CoolingUnsupportedText.Text = loc["Fan.CoolingUnsupported"];
        PowerUnsupportedText.Text = loc["Fan.PowerUnsupported"];
        CoolingTitle.Text = loc["Fan.CoolingSection"];
        PowerTitle.Text = loc["Fan.PowerSection"];
        FanOffsetHeader.Title = loc["Fan.Offset"];
        FanOffsetHeader.Subtitle = loc["Fan.Offset.Desc"];
        FanOffsetApplyButton.Content = loc["Common.Apply"];
        TurboFanHeader.Title = loc["Fan.TurboFan"];
        TurboFanHeader.Subtitle = loc["Fan.TurboFan.Desc"];
        FanModeHeader.Title = loc["Controls.FanMode"];
        FanModeHeader.Subtitle = loc["Fan.Mode.Desc"];
        NoiselessHeader.Title = loc["Fan.Noiseless"];
        NoiselessHeader.Subtitle = loc["Fan.Noiseless.Hint"];
        ActiveFanHeader.Title = loc["Controls.Fan.Active"];
        ActiveFanHeader.Subtitle = loc["Controls.Fan.ActiveNote"];
        FanCurveTitle.Text = loc["Controls.Fan.Curve"];
        FanCurveNote.Text = loc["Fan.Curve.CCNote"];
        FanCurveHint.Text = loc["Fan.Curve.CustomOnly"];
        FanSelectLabel.Text = loc["Controls.Fan.Fan"];
        FanTempHeader.Text = loc["Controls.Fan.Temp"];
        FanDutyHeader.Text = loc["Controls.Fan.Duty"];
        FanApplyButton.Content = loc["Controls.Fan.Apply"];
        FanResetButton.Content = loc["Controls.Fan.Reset"];
        FanResetButton.ToolTip = loc["Controls.Fan.ResetTip"];
        FanSmoothButton.Content = loc["Controls.Fan.Smooth"];

        PlTitle.Text = loc["Power.Title"];
        PlDesc.Text = loc["Power.PlDesc"];
        DchuCurrentTitle.Text = loc["Power.DchuCurrent"];
        DchuCurrentTitle.ToolTip = loc["Power.DchuCurrentTip"];
        DchuPl1Label.Text = loc["Power.DchuPl1"];
        DchuPl2Label.Text = loc["Power.DchuPl2"];
        DchuPlTimeLabel.Text = loc["Power.DchuPlTime"];
        LiveCurrentTitle.Text = loc["Power.LiveCurrent"];
        LivePl1Label.Text = loc["Power.LivePl1"];
        LivePl2Label.Text = loc["Power.LivePl2"];
        LivePlTimeLabel.Text = loc["Power.LivePlTime"];
        PkgPowerLabel.Text = loc["Power.PkgPower"];
        Pl1Label.Text = loc["Power.Pl1Input"];
        Pl2Label.Text = loc["Power.Pl2Input"];
        PlTimeLabel.Text = loc["Power.PlTime"];
        PlRangeHint.Text = string.Format(loc["Power.PlRange"], HardwareService.PowerLimitMinWatts, HardwareService.PowerLimitMaxWatts);
        PlApplyButton.Content = loc["Controls.Pl.Apply"];
        PlRefreshButton.Content = loc["Common.Refresh"];

        CpuFeatureTitle.Text = loc["Power.CpuFeatures"];
        SpeedStepTitle.Text = loc["Power.SpeedStep"];
        SpeedStepDesc.Text = loc["Power.SpeedStepDesc"];
        SpeedShiftTitle.Text = loc["Power.SpeedShift"];
        SpeedShiftDesc.Text = loc["Power.SpeedShiftDesc"];
        EppApplyButton.Content = loc["Common.Apply"];

        GpuLimitTitle.Text = loc["Power.GpuLimit"];
        GpuLimitDesc.Text = loc["Power.GpuLimitDesc"];
        GpuApplyButton.Content = loc["Common.Apply"];
        GpuDefaultButton.Content = loc["Power.GpuDefault"];

        if (!_initialized) return;
        ReloadAll();
    }
}
