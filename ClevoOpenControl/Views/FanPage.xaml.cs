// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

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

    public FanPage()
    {
        InitializeComponent();
        FanPointsItems.ItemsSource = _fanRows;
        Loaded += (_, _) =>
        {
            if (!_initialized) { _initialized = true; ReloadAll(); }
        };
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
            bool hasFan = cap.HasFanControl;
            bool hasPl = cap.HasPl1Pl2;
            FanModeCard.Visibility = hasFan ? Visibility.Visible : Visibility.Collapsed;
            NoiselessCard.Visibility = hasFan && cap.HasNoiselessMode ? Visibility.Visible : Visibility.Collapsed;
            ActiveFanCard.Visibility = hasFan ? Visibility.Visible : Visibility.Collapsed;
            FanCard.Visibility = hasFan ? Visibility.Visible : Visibility.Collapsed;
            PlCard.Visibility = hasPl ? Visibility.Visible : Visibility.Collapsed;
            UnsupportedCard.Visibility = (!hasFan && !hasPl) ? Visibility.Visible : Visibility.Collapsed;

            _powerMode = AppServices.Hardware.GetPowerMode();
            if (hasFan) ReloadFanOptions();
            if (hasPl)
            {
                if (!AppServices.Hardware.TryReadPl1Pl2(out var pl1, out var pl2))
                {
                    var s = AppServices.Settings.Current;
                    pl1 = s.Pl1Watts > 0 ? s.Pl1Watts : 45;
                    pl2 = s.Pl2Watts > 0 ? s.Pl2Watts : 80;
                }
                Pl1Box.Text = pl1.ToString();
                Pl2Box.Text = pl2.ToString();
            }
        }
        finally { _loading = false; }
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
        AppServices.FanController?.SetCurves(_fanCurves);
        if (current == FanMode.Custom) AppServices.SyncFanController(FanMode.Custom);
        else AppServices.FanController?.Deactivate();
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
            AppServices.Osd.Show(AppServices.Loc["Fan.Noiseless"], enabled ? AppServices.Loc["Common.On"] : AppServices.Loc["Common.Off"]);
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
            AppServices.SyncFanController(FanMode.Custom);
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
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
            return;
        }
        bool ok = AppServices.Hardware.SetPl1Pl2(pl1, pl2);
        if (ok)
        {
            AppServices.Settings.Current.Pl1Watts = pl1;
            AppServices.Settings.Current.Pl2Watts = pl2;
            AppServices.Settings.Save();
            AppServices.Osd.Show(AppServices.Loc["Fan.PowerLimits"], $"PL1 {pl1} W · PL2 {pl2} W", "\uE9D9");
        }
        else FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
    }

    public void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        SafeModeBar.Title = loc["Common.SafeMode"];
        SafeModeBar.Message = loc["Overview.SafeMode"];
        SafeModeBar.IsOpen = AppEnvironment.IsSafeMode;
        UnsupportedText.Text = loc["Fan.Unsupported"];
        FanModeHeader.Title = loc["Controls.FanMode"];
        FanModeHeader.Subtitle = loc["Fan.Mode.Desc"];
        NoiselessHeader.Title = loc["Fan.Noiseless"];
        NoiselessHeader.Subtitle = loc["Fan.Noiseless.Hint"];
        ActiveFanHeader.Title = loc["Controls.Fan.Active"];
        ActiveFanHeader.Subtitle = loc["Controls.Fan.ActiveNote"];
        FanCurveTitle.Text = loc["Controls.Fan.Curve"];
        FanSelectLabel.Text = loc["Controls.Fan.Fan"];
        FanTempHeader.Text = loc["Controls.Fan.Temp"];
        FanDutyHeader.Text = loc["Controls.Fan.Duty"];

        FanApplyButton.Content = loc["Controls.Fan.Apply"];
        FanResetButton.Content = loc["Controls.Fan.Reset"];
        FanResetButton.ToolTip = loc["Controls.Fan.ResetTip"];
        FanSmoothButton.Content = loc["Controls.Fan.Smooth"];
        PlTitle.Text = loc["Fan.PowerLimits"];
        Pl1Label.Text = loc["Controls.Pl1"];
        Pl2Label.Text = loc["Controls.Pl2"];
        PlApplyButton.Content = loc["Controls.Pl.Apply"];

        if (!_initialized) return;
        bool previous = _loading;
        _loading = true;
        try
        {
            if (AppServices.Hardware.Capabilities.HasFanControl) ReloadFanOptions();
            if (AppServices.Hardware.Capabilities.HasPl1Pl2)
            {
                if (!AppServices.Hardware.TryReadPl1Pl2(out var pl1, out var pl2))
                {
                    var s = AppServices.Settings.Current;
                    pl1 = s.Pl1Watts > 0 ? s.Pl1Watts : 45;
                    pl2 = s.Pl2Watts > 0 ? s.Pl2Watts : 80;
                }
                Pl1Box.Text = pl1.ToString();
                Pl2Box.Text = pl2.ToString();
            }
        }
        finally { _loading = previous; }
    }
}
