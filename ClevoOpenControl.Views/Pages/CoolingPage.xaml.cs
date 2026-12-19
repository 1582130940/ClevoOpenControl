// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Views;

public partial class CoolingPage : UserControl
{
    private bool _loading = true;
    private bool _initialized;
    private PowerMode _powerMode = PowerMode.Entertainment;
    private PowerMode? _curvesMode;
    private readonly Dictionary<int, FanCurve> _fanCurves = new();
    private int _selectedFanIndex;
    private readonly ObservableCollection<FanPointRow> _fanRows = new();
    private bool _drawingPreview;
    private bool _fanOffsetUpdating;
    private bool _curveSmoothed;
    private bool _curveDirty;
    private bool _smoothHintShown;
    private bool _applyingCurveChange;
    private int _appliedFanOffset;
    private const string FanCurveFileSchema = "coc.fan-curves.v1";
    private static readonly JsonSerializerOptions CurveJsonOptions = new() { WriteIndented = true };
    private static bool IsLegacyFan => AppServices.Hardware.Capabilities.HasLegacyFanTable;
    private static int CurvePointCount => IsLegacyFan ? FanCurve.LegacyPointCount : FanCurve.PointCount;
    private static int CurveChannelCount
    {
        get
        {
            var cap = AppServices.Hardware.Capabilities;
            return IsLegacyFan
                ? Math.Clamp(cap.FanCurveChannelCount, 1, 3)
                : Math.Max(1, cap.FanCount);
        }
    }

    public CoolingPage()
    {
        InitializeComponent();
        FanPointsItems.ItemsSource = _fanRows;
        Loaded += (_, _) =>
        {
            ThemeService.ThemeApplied -= OnThemeApplied;
            ThemeService.ThemeApplied += OnThemeApplied;
            if (!_initialized) { _initialized = true; ReloadAll(); }
        };
        Unloaded += (_, _) => ThemeService.ThemeApplied -= OnThemeApplied;
    }

    private void OnThemeApplied(object? sender, EventArgs e) => UpdateFanCurvePreview();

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
            CoolingPanel.Visibility = hasCooling ? Visibility.Visible : Visibility.Collapsed;
            UnsupportedCard.Visibility = hasCooling ? Visibility.Collapsed : Visibility.Visible;

            if (cap.HasFanControl)
            {
                _powerMode = AppServices.Hardware.GetPowerMode();
                ReloadFanOptions();
                ReloadFanExtras();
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
            }
        }
        finally { _loading = false; }
        UpdateFanControlInterlocks(current);

        if (_fanCurves.Count == 0 || (!IsLegacyFan && _curvesMode != _powerMode))
        {
            LoadCurvesForPowerMode();
        }
        else if (IsLegacyFan)
        {
            _curvesMode = _powerMode;
            UpdateFanCurveNote();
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
        if (FanApplyButton is not null) FanApplyButton.IsEnabled = editable && _curveDirty;
        if (FanResetButton is not null) FanResetButton.IsEnabled = editable;
        if (FanSmoothButton is not null)
        {
            FanSmoothButton.Visibility = IsLegacyFan ? Visibility.Collapsed : Visibility.Visible;
            FanSmoothButton.IsEnabled = editable && !_curveSmoothed && !IsLegacyFan;
        }
        if (FanCurveHint is not null) FanCurveHint.Visibility = editable ? Visibility.Collapsed : Visibility.Visible;
        if (FanCurveSmoothHint is not null)
        {
            bool showSmoothHint = editable && _curveSmoothed && _smoothHintShown && !IsLegacyFan;
            FanCurveSmoothHint.Visibility = showSmoothHint ? Visibility.Visible : Visibility.Collapsed;
        }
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
                _appliedFanOffset = offset;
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
        RefreshFanOffsetPreview();
        UpdateFanControlInterlocks(AppServices.Hardware.GetFanMode());
    }

    private void UpdateFanOffsetEditorState(bool enabled)
    {
        if (FanOffsetEditor is null) return;
        FanOffsetEditor.IsEnabled = enabled;
        UpdateFanOffsetApplyState();
    }

    private void UpdateFanOffsetApplyState()
    {
        if (FanOffsetApplyButton is null || FanOffsetSlider is null) return;
        bool active = FanOffsetToggle?.IsChecked == true && FanOffsetEditor?.IsEnabled == true;
        int selected = (int)Math.Round(FanOffsetSlider.Value);
        if (FanOffsetBox is not null)
        {
            if (!int.TryParse(FanOffsetBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out selected))
            {
                FanOffsetApplyButton.IsEnabled = false;
                return;
            }
            selected = Math.Clamp(selected, 0, 100);
        }
        FanOffsetApplyButton.IsEnabled = active && selected != _appliedFanOffset;
    }

    private void FanOffsetBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || _fanOffsetUpdating) return;
        UpdateFanOffsetApplyState();
    }

    private int CurrentFanOffsetPreview =>
        FanOffsetToggle?.IsChecked == true ? (int)Math.Round(FanOffsetSlider?.Value ?? 0) : 0;

    private void RefreshFanOffsetPreview()
    {
        if (_fanRows is null) return;
        int offset = CurrentFanOffsetPreview;
        bool active = offset > 0;
        foreach (var row in _fanRows) row.OffsetPercent = offset;
        if (FanOffsetLegendText is not null)
            FanOffsetLegendText.Text = string.Format(AppServices.Loc["Controls.Fan.OffsetCurve"], offset);
        if (FanOffsetLegendLine is not null)
        {
            FanOffsetLegendLine.SetResourceReference(Shape.StrokeProperty,
                active ? "SystemFillColorCautionBrush" : "TextFillColorSecondaryBrush");
            FanOffsetLegendLine.Opacity = active ? 1 : 0.5;
        }
        if (FanOffsetLegendText is not null)
            FanOffsetLegendText.Opacity = active ? 1 : 0.55;
        UpdateFanCurvePreview();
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
                    _appliedFanOffset = 0;
                    FanOffsetSlider.Value = 0;
                    FanOffsetBox.Text = "0";
                    AppServices.Settings.Current.FanOffsetEnabled = false;
                    AppServices.Settings.Current.FanOffsetPercent = 0;
                    AppServices.Settings.Save();
                    UpdateFanOffsetEditorState(false);
                    AppServices.Osd.Show(AppServices.Loc["Fan.Offset"], AppServices.Loc["Osd.Off"], "\uE9E9", disabled: true);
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
        RefreshFanOffsetPreview();
        UpdateFanOffsetApplyState();
    }

    private void FanOffsetSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (FanOffsetBox is null) return;
        FanOffsetBox.Text = $"{Math.Round(e.NewValue):0}";
        if (!_loading)
        {
            RefreshFanOffsetPreview();
            UpdateFanOffsetApplyState();
        }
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
        UpdateFanOffsetApplyState();
    }

    private void FanOffsetApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || FanOffsetToggle?.IsChecked != true) return;
        CommitFanOffsetBox();
        int percent = (int)Math.Round(FanOffsetSlider.Value);
        FanOffsetApplyButton.IsEnabled = false;
        bool ok;
        try { ok = AppServices.Hardware.SetFanOffset(percent); }
        catch (Exception ex)
        {
            AppEnvironment.Log("Fan offset apply failed", ex);
            ok = false;
        }
        if (ok)
        {
            _appliedFanOffset = percent;
            AppServices.Settings.Current.FanOffsetEnabled = true;
            AppServices.Settings.Current.FanOffsetPercent = percent;
            AppServices.Settings.Save();
            AppServices.Osd.Show(AppServices.Loc["Fan.Offset"], $"{percent}%", "\uE9E9");
            UpdateFanOffsetApplyState();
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
        var hw = AppServices.Hardware;
        bool enabled = TurboFanToggle.IsChecked == true;
        TurboFanToggle.IsEnabled = false;
        bool ok = true;
        try
        {
            if (enabled)
            {
                if (hw.TryReadNoiselessMode(out var noiselessOn) && noiselessOn)
                {
                    ok = hw.SetNoiselessMode(false);
                    if (hw.TryReadNoiselessMode(out var noiselessAfter)) NoiselessToggle.IsChecked = noiselessAfter;
                }
                if (ok && !EnsureAutomaticFanMode()) ok = false;
            }
            if (ok) ok = hw.SetTurboFan(enabled);
        }
        finally { TurboFanToggle.IsEnabled = true; }
        if (ok)
        {
            AppServices.Osd.Show(AppServices.Loc["Fan.TurboFan"], enabled ? AppServices.Loc["Osd.On"] : AppServices.Loc["Osd.Off"], OsdGlyphs.FanMode, disabled: !enabled);
        }
        else
        {
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
            if (hw.TryReadTurboFan(out var actual)) TurboFanToggle.IsChecked = actual;
            if (hw.TryReadNoiselessMode(out var noiselessActual)) NoiselessToggle.IsChecked = noiselessActual;
        }
        ReloadFanOptions();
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

    /// <summary>
    /// Loads saved curves for the active power mode (same layout as CC profile_Fan.xml).
    /// Compatibility fallback: the classic 4-point table stores one global curve set.
    /// </summary>
    private void LoadCurvesForPowerMode()
    {
        int count = CurveChannelCount;
        _fanCurves.Clear();
        if (IsLegacyFan)
        {
            var legacy = AppServices.Settings.Current.GetLegacyFanCurves();
            for (int i = 0; i < count; i++)
            {
                var curve = legacy.TryGetValue(i, out var saved) && saved is not null
                    ? saved
                    : new FanCurve { Points = FanCurve.CreateLegacyDefaultPoints() };
                _fanCurves[i] = curve.Clone();
            }
        }
        else
        {
            for (int i = 0; i < count; i++)
                _fanCurves[i] = AppServices.Settings.Current.GetFanCurve(_powerMode, i).Clone();
        }
        _curvesMode = _powerMode;
        InitializeFanSelector(count);
        UpdateFanCurveNote();
    }

    private void UpdateFanCurveNote()
    {
        if (FanCurveNote is null) return;
        var loc = AppServices.Loc;
        FanCurveNote.Text = loc[IsLegacyFan ? "Fan.Curve.LegacyNote" : "Fan.Curve.CCNote"];
        if (FanResetButton is not null)
            FanResetButton.ToolTip = loc[IsLegacyFan ? "Fan.Curve.LegacyResetTip" : "Controls.Fan.ResetTip"];
    }

    private void ShowFanCurve(int index)
    {
        _selectedFanIndex = Math.Max(0, index);
        var defaultCurve = IsLegacyFan
            ? new FanCurve { Points = FanCurve.CreateLegacyDefaultPoints() }
            : new FanCurve();
        var curve = _fanCurves.TryGetValue(_selectedFanIndex, out var c) && c is not null ? c : defaultCurve;
        _fanRows.Clear();
        // The built-in template is already smooth; the Smooth button stays disabled until an edit.
        _curveSmoothed = !IsLegacyFan && curve.IsBuiltInTemplate();
        _curveDirty = false;
        _smoothHintShown = false;
        int pointCount = CurvePointCount;
        for (int i = 0; i < pointCount; i++)
        {
            var p = curve.Points.ElementAtOrDefault(i) ?? new FanCurvePoint();
            // Compatibility fallback: command 14 never carries T1/T4, so keep them read-only.
            bool readOnly = IsLegacyFan && (i == 0 || i == pointCount - 1);
            var row = new FanPointRow
            {
                Index = i + 1,
                Temperature = p.Temperature,
                Duty = p.Duty,
                OffsetPercent = CurrentFanOffsetPreview,
                IsReadOnly = readOnly,
            };
            row.Changed += (_, _) =>
            {
                if (!_applyingCurveChange)
                {
                    _curveSmoothed = false;
                    _curveDirty = true;
                    _smoothHintShown = false;
                    UpdateFanCurveEditingState(AppServices.Hardware.GetFanMode());
                }
                UpdateFanCurvePreview();
            };
            _fanRows.Add(row);
        }
        FanCurveSmoothHint.Visibility = Visibility.Collapsed;
        UpdateFanCurveEditingState(AppServices.Hardware.GetFanMode());
        RefreshFanOffsetPreview();
    }

    private FanCurve BuildCurveFromRows()
    {
        int pointCount = CurvePointCount;
        var curve = new FanCurve { Points = new List<FanCurvePoint>(pointCount) };
        for (int i = 0; i < pointCount; i++)
        {
            var row = i < _fanRows.Count ? _fanRows[i] : null;
            int temperature = row is null ? 50 : row.Temperature;
            int duty = row is null ? 50 : row.Duty;
            if (IsLegacyFan)
            {
                temperature = Math.Clamp(temperature, 0, FanCurve.MaxTemperatureC);
                duty = Math.Clamp(duty, 0, 100);
            }
            curve.Points.Add(new FanCurvePoint { Temperature = temperature, Duty = duty });
        }
        return IsLegacyFan ? curve : curve.Normalized();
    }

    private FanCurve? BuildCurveForApply()
    {
        var curve = BuildCurveFromRows();
        return IsLegacyFan ? curve.NormalizeLegacy() : curve.Normalized();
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
            bool legacy = IsLegacyFan;
            var points = (legacy ? curve.Points : curve.Normalized().Points)
                .Where(p => p is not null)
                .OrderBy(p => p.Temperature)
                .ToList();
            if (points.Count == 0) return;
            double EvaluateAt(double temperature) => legacy
                ? curve.EvaluateLegacyLinear(temperature)
                : curve.Evaluate(temperature);
            double minTemp = Math.Min(30, points.Min(p => p.Temperature));
            double maxTemp = Math.Max(100, points.Max(p => p.Temperature));
            if (maxTemp - minTemp < 10) maxTemp = minTemp + 10;

            const double left = 54, top = 18, right = 24, bottom = 34;
            double plotW = width - left - right;
            double plotH = height - top - bottom;
            if (plotW <= 10 || plotH <= 10) return;

            var accentBrush = TryFindResource("AccentFillColorDefaultBrush") as SolidColorBrush ?? new SolidColorBrush(Color.FromRgb(0, 120, 212));
            var accent = accentBrush.Color;
            var labelBrush = TryFindResource("TextFillColorSecondaryBrush") as Brush ?? Brushes.Gray;
            var surfaceBrush = TryFindResource("CardBackgroundFillColorDefaultBrush") as Brush ?? Brushes.White;
            var gridBrush = new SolidColorBrush(accent) { Opacity = 0.28 };
            var verticalGridBrush = new SolidColorBrush(accent) { Opacity = 0.12 };
            var axisBrush = new SolidColorBrush(accent) { Opacity = 0.45 };
            var accentLine = new SolidColorBrush(accent);
            var fillBrush = new LinearGradientBrush(
                Color.FromArgb(86, accent.R, accent.G, accent.B),
                Color.FromArgb(8, accent.R, accent.G, accent.B), 90);

            double X(double t) => left + (t - minTemp) / (maxTemp - minTemp) * plotW;
            double Y(double d) => top + (1.0 - Math.Clamp(d, 0, 100) / 100.0) * plotH;

            foreach (int pct in new[] { 0, 25, 50, 75, 100 })
            {
                double y = Y(pct);
                FanCurveCanvas.Children.Add(new Line
                {
                    X1 = left,
                    Y1 = y,
                    X2 = left + plotW,
                    Y2 = y,
                    Stroke = gridBrush,
                    StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 3, 4 },
                    SnapsToDevicePixels = true,
                });
                AddCanvasText($"{pct}%", 6, y - 8, labelBrush, 11.5);
            }
            FanCurveCanvas.Children.Add(new Line
            {
                X1 = left,
                Y1 = top + plotH,
                X2 = left + plotW,
                Y2 = top + plotH,
                Stroke = axisBrush,
                StrokeThickness = 1,
                SnapsToDevicePixels = true,
            });

            // X axis: show every curve temperature with a tick, keeping labels readable.
            double lastLabelX = double.NegativeInfinity;
            foreach (var p in points)
            {
                double x = X(p.Temperature);
                FanCurveCanvas.Children.Add(new Line
                {
                    X1 = x,
                    Y1 = top,
                    X2 = x,
                    Y2 = top + plotH,
                    Stroke = verticalGridBrush,
                    StrokeThickness = 1,
                    SnapsToDevicePixels = true,
                });
                FanCurveCanvas.Children.Add(new Line
                {
                    X1 = x,
                    Y1 = top + plotH,
                    X2 = x,
                    Y2 = top + plotH + 4,
                    Stroke = axisBrush,
                    StrokeThickness = 1,
                    SnapsToDevicePixels = true,
                });
                if (x - lastLabelX >= 28 && x >= left + 8 && x <= left + plotW - 8)
                {
                    AddCanvasText($"{p.Temperature}°C", x, top + plotH + 9, labelBrush, 11,
                        HorizontalAlignment.Center);
                    lastLabelX = x;
                }
            }
            if (points.Count > 0 && X(points[0].Temperature) - left < 28)
                AddCanvasText($"{minTemp:0}°C", left, top + plotH + 9, labelBrush, 11, HorizontalAlignment.Left);
            if (points.Count > 0 && left + plotW - X(points[^1].Temperature) < 28)
                AddCanvasText($"{maxTemp:0}°C", left + plotW, top + plotH + 9, labelBrush, 11, HorizontalAlignment.Right);

            const int samples = 180;
            var area = new StreamGeometry();
            using (var ctx = area.Open())
            {
                ctx.BeginFigure(new Point(X(minTemp), Y(EvaluateAt(minTemp))), isClosed: true, isFilled: true);
                for (int i = 1; i <= samples; i++)
                {
                    double t = minTemp + (maxTemp - minTemp) * i / samples;
                    ctx.LineTo(new Point(X(t), Y(EvaluateAt(t))), true, false);
                }
                ctx.LineTo(new Point(X(maxTemp), top + plotH), true, false);
                ctx.LineTo(new Point(X(minTemp), top + plotH), true, false);
            }
            area.Freeze();
            FanCurveCanvas.Children.Add(new Path { Data = area, Fill = fillBrush });

            var line = new StreamGeometry();
            using (var ctx = line.Open())
            {
                ctx.BeginFigure(new Point(X(minTemp), Y(EvaluateAt(minTemp))), isClosed: false, isFilled: false);
                for (int i = 1; i <= samples; i++)
                {
                    double t = minTemp + (maxTemp - minTemp) * i / samples;
                    ctx.LineTo(new Point(X(t), Y(EvaluateAt(t))), true, true);
                }
            }
            line.Freeze();
            FanCurveCanvas.Children.Add(new Path
            {
                Data = line,
                Stroke = accentLine,
                StrokeThickness = 3,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
            });

            int offset = CurrentFanOffsetPreview;
            bool offsetActive = offset > 0;
            var offsetBrush = offsetActive
                ? TryFindResource("SystemFillColorCautionBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(245, 158, 11))
                : TryFindResource("TextFillColorSecondaryBrush") as Brush ?? Brushes.Gray;
            var offsetLine = new StreamGeometry();
            using (var ctx = offsetLine.Open())
            {
                ctx.BeginFigure(new Point(X(minTemp), Y(Math.Min(100, EvaluateAt(minTemp) + offset))), isClosed: false, isFilled: false);
                for (int i = 1; i <= samples; i++)
                {
                    double t = minTemp + (maxTemp - minTemp) * i / samples;
                    ctx.LineTo(new Point(X(t), Y(Math.Min(100, EvaluateAt(t) + offset))), true, true);
                }
            }
            offsetLine.Freeze();
            FanCurveCanvas.Children.Add(new Path
            {
                Data = offsetLine,
                Stroke = offsetBrush,
                StrokeThickness = 2.5,
                Opacity = offsetActive ? 1 : 0.55,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
            });

            foreach (var p in points)
            {
                string tip = offset > 0
                    ? $"{p.Temperature}°C · {p.Duty}% → {Math.Min(100, p.Duty + offset)}%"
                    : $"{p.Temperature}°C · {p.Duty}%";
                var dot = new Ellipse
                {
                    Width = 10,
                    Height = 10,
                    Fill = accentLine,
                    Stroke = surfaceBrush,
                    StrokeThickness = 2,
                    ToolTip = tip,
                };
                Canvas.SetLeft(dot, X(p.Temperature) - 5);
                Canvas.SetTop(dot, Y(p.Duty) - 5);
                FanCurveCanvas.Children.Add(dot);
            }
        }
        finally { _drawingPreview = false; }
    }

    private void AddCanvasText(string text, double x, double y, Brush brush, double fontSize,
        HorizontalAlignment alignment = HorizontalAlignment.Left)
    {
        var block = new TextBlock { Text = text, Foreground = brush, FontSize = fontSize };
        if (alignment != HorizontalAlignment.Left)
        {
            block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double width = block.DesiredSize.Width;
            x -= alignment == HorizontalAlignment.Right ? width : width / 2;
        }
        Canvas.SetLeft(block, x);
        Canvas.SetTop(block, y);
        FanCurveCanvas.Children.Add(block);
    }

    private void FanModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || FanModeCombo.SelectedItem is not FanOption option) return;
        var hw = AppServices.Hardware;
        FanModeCombo.IsEnabled = false;
        bool ok;
        try
        {
            bool cleared = hw.ClearFanEnhancements();
            if (hw.TryReadNoiselessMode(out var noiselessNow)) NoiselessToggle.IsChecked = noiselessNow;
            if (hw.TryReadTurboFan(out var turboNow)) TurboFanToggle.IsChecked = turboNow;
            if (!cleared)
            {
                ok = false;
            }
            else
            {
                if (option.Mode != FanMode.Custom) AppServices.FanController?.Deactivate();
                ok = hw.SetFanModeForPowerMode(_powerMode, option.Mode);
                if (ok) AppServices.Settings.Save();
                if (ok && option.Mode == FanMode.Custom)
                {
                    LoadCurvesForPowerMode();
                    // Apply this power mode's saved curve so the firmware table matches the editor
                    // (Control Center does the same when switching into the Custom mode).
                    AppServices.ApplyCustomFanCurvesForMode(_powerMode);
                    AppServices.SyncFanController(FanMode.Custom);
                }
                else
                {
                    AppServices.FanController?.Deactivate();
                }
            }
        }
        finally
        {
            FanModeCombo.IsEnabled = true;
        }
        if (ok)
        {
            AppServices.Osd.Show(AppServices.Loc["Controls.FanMode"], AppServices.Loc[$"FanMode.{option.Mode}"], OsdGlyphs.FanMode);
            UpdateFanControlInterlocks(option.Mode);
            UpdateFanCurveEditingState(option.Mode);
        }
        else
        {
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
            ReloadFanOptions();
        }
    }

    private void UpdateNoiselessEnabled(FanMode mode) => UpdateFanControlInterlocks(mode);

    /// <summary>
    /// Keeps the reason hints visible without blocking the controls. Enabling Noiseless or
    /// Turbo fan or changing the fan mode automatically turns off conflicting overlays first.
    /// </summary>
    private void UpdateFanControlInterlocks(FanMode mode)
    {
        if (NoiselessToggle is null || TurboFanToggle is null || NoiselessWarning is null || TurboFanWarning is null) return;
        var loc = AppServices.Loc;
        bool auto = mode == FanMode.Auto;
        bool noiselessOn = NoiselessToggle.IsChecked == true;
        bool turboOn = TurboFanToggle.IsChecked == true;

        string? noiselessTip = turboOn ? loc["Fan.Noiseless.TurboOn"]
            : !auto ? loc["Fan.Mode.EnablingSwitchesAuto"]
            : null;
        NoiselessToggle.IsEnabled = true;
        NoiselessToggle.ToolTip = noiselessTip;
        NoiselessWarning.Visibility = noiselessTip is null ? Visibility.Collapsed : Visibility.Visible;
        NoiselessWarning.ToolTip = noiselessTip;
        NoiselessHeader.Notice = noiselessTip;

        string? turboTip = noiselessOn ? loc["Fan.TurboFan.NoiselessOn"]
            : !auto ? loc["Fan.Mode.EnablingSwitchesAuto"]
            : null;
        TurboFanToggle.IsEnabled = true;
        TurboFanToggle.ToolTip = turboTip;
        TurboFanWarning.Visibility = turboTip is null ? Visibility.Collapsed : Visibility.Visible;
        TurboFanWarning.ToolTip = turboTip;
        TurboFanHeader.Notice = turboTip;

        FanModeHeader.Notice = turboOn || noiselessOn ? loc["Fan.Mode.AutoClearsExtras"] : null;
    }

    private void SelectFanModeOption(FanMode mode)
    {
        bool previous = _loading;
        _loading = true;
        try
        {
            FanModeCombo.SelectedItem = (FanModeCombo.ItemsSource as IEnumerable<FanOption>)
                ?.FirstOrDefault(o => o.Mode == mode) ?? FanModeCombo.SelectedItem;
        }
        finally { _loading = previous; }
        UpdateFanCurveEditingState(mode);
    }

    private bool EnsureAutomaticFanMode()
    {
        if (AppServices.Hardware.GetFanMode() == FanMode.Auto) return true;
        AppServices.FanController?.Deactivate();
        if (!AppServices.Hardware.SetFanModeForPowerMode(_powerMode, FanMode.Auto)) return false;
        AppServices.Settings.Save();
        SelectFanModeOption(FanMode.Auto);
        UpdateFanControlInterlocks(FanMode.Auto);
        return true;
    }

    private void NoiselessToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var hw = AppServices.Hardware;
        bool enabled = NoiselessToggle.IsChecked == true;
        NoiselessToggle.IsEnabled = false;
        bool ok = true;
        try
        {
            if (enabled)
            {
                if (hw.TryReadTurboFan(out var turboOn) && turboOn)
                {
                    ok = hw.SetTurboFan(false);
                    if (hw.TryReadTurboFan(out var turboAfter)) TurboFanToggle.IsChecked = turboAfter;
                }
                if (ok && !EnsureAutomaticFanMode()) ok = false;
            }
            if (ok) ok = hw.SetNoiselessMode(enabled);
        }
        finally
        {
            NoiselessToggle.IsEnabled = true;
        }
        if (ok)
        {
            AppServices.Osd.Show(AppServices.Loc["Fan.Noiseless"], enabled ? AppServices.Loc["Osd.On"] : AppServices.Loc["Osd.Off"], OsdGlyphs.FanMode, disabled: !enabled);
        }
        else
        {
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
            NoiselessToggle.IsChecked = hw.TryReadNoiselessMode(out var actual) && actual;
            if (hw.TryReadTurboFan(out var turboActual)) TurboFanToggle.IsChecked = turboActual;
        }
        UpdateFanControlInterlocks(hw.GetFanMode());
    }

    private void FanSelectorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        ShowFanCurve(FanSelectorCombo.SelectedIndex);
    }

    private void FanApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (AppServices.Hardware.GetFanMode() != FanMode.Custom) return;
        var curve = BuildCurveForApply();
        if (curve is null)
        {
            FluentDialog.Warn(AppServices.Loc["Fan.Curve.LegacyInvalid"]);
            return;
        }
        var previous = _fanCurves.TryGetValue(_selectedFanIndex, out var old) ? old : null;
        _fanCurves[_selectedFanIndex] = curve;
        bool ok = AppServices.Hardware.WriteFanCurves(_fanCurves);
        if (!ok)
        {
            // Keep the cached curve aligned with the firmware when the write is rejected.
            if (previous is not null) _fanCurves[_selectedFanIndex] = previous;
            else _fanCurves.Remove(_selectedFanIndex);
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
            return;
        }
        SaveCurvesToSettings();
        ShowFanCurve(_selectedFanIndex);
        AppServices.SyncFanController(FanMode.Custom);
    }

    private void SaveCurvesToSettings()
    {
        if (IsLegacyFan)
            AppServices.Settings.Update(s => s.SetLegacyFanCurves(_fanCurves));
        else
            AppServices.Settings.Update(s => s.SetFanCurves(_powerMode, _fanCurves));
    }

    /// <summary>Loads the built-in template into the editor (10-point or legacy 4-point).</summary>
    private void FanResetButton_Click(object sender, RoutedEventArgs e)
    {
        if (AppServices.Hardware.GetFanMode() != FanMode.Custom) return;
        var defaults = IsLegacyFan
            ? new FanCurve { Points = FanCurve.CreateLegacyDefaultPoints() }
            : new FanCurve();
        _applyingCurveChange = true;
        try
        {
            for (int i = 0; i < _fanRows.Count && i < defaults.Points.Count; i++)
            {
                _fanRows[i].Temperature = defaults.Points[i].Temperature;
                _fanRows[i].Duty = defaults.Points[i].Duty;
            }
        }
        finally { _applyingCurveChange = false; }
        // The built-in template is the final smooth curve; smoothing it again would flatten it.
        _curveSmoothed = !IsLegacyFan;
        _curveDirty = true;
        _smoothHintShown = false;
        UpdateFanCurveEditingState(FanMode.Custom);
        UpdateFanCurvePreview();
    }

    private void FanSmoothButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsLegacyFan || AppServices.Hardware.GetFanMode() != FanMode.Custom || _curveSmoothed) return;
        var curve = BuildCurveFromRows();
        curve.SmoothDuties();
        _applyingCurveChange = true;
        try
        {
            for (int i = 0; i < _fanRows.Count && i < curve.Points.Count; i++)
                _fanRows[i].Duty = curve.Points[i].Duty;
        }
        finally { _applyingCurveChange = false; }
        _curveSmoothed = true;
        _curveDirty = true;
        _smoothHintShown = true;
        UpdateFanCurveEditingState(FanMode.Custom);
        UpdateFanCurvePreview();
    }

    private void FanExportButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = AppServices.Loc["Fan.Curve.ExportTitle"],
                Filter = "JSON (*.json)|*.json",
                FileName = IsLegacyFan ? "coc-fan-curves-legacy.json" : $"coc-fan-curves-{_powerMode}.json",
                DefaultExt = ".json",
                AddExtension = true,
                OverwritePrompt = true,
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            int fanCount = CurveChannelCount;
            var fans = new Dictionary<string, object?>();
            for (int i = 0; i < fanCount; i++)
            {
                FanCurve curve;
                if (IsLegacyFan)
                {
                    curve = _fanCurves.TryGetValue(i, out var existing) && existing is not null
                        ? existing.NormalizeLegacy() ?? new FanCurve { Points = FanCurve.CreateLegacyDefaultPoints() }
                        : new FanCurve { Points = FanCurve.CreateLegacyDefaultPoints() };
                }
                else
                {
                    curve = _fanCurves.TryGetValue(i, out var existing) && existing is not null
                        ? existing.Normalized()
                        : new FanCurve().Normalized();
                }
                fans[i.ToString(CultureInfo.InvariantCulture)] = curve.Points
                    .Select(p => new { temperature = p.Temperature, duty = p.Duty })
                    .ToList();
            }
            var payload = new
            {
                schema = FanCurveFileSchema,
                powerMode = IsLegacyFan ? "Global" : _powerMode.ToString(),
                pointCount = CurvePointCount,
                fans,
            };
            string json = JsonSerializer.Serialize(payload, CurveJsonOptions);
            System.IO.File.WriteAllText(dialog.FileName, json, new UTF8Encoding(false));
            FluentDialog.Info(AppServices.Loc["Fan.Curve.Exported"]);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Fan curve export failed", ex);
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
        }
    }

    private void FanImportButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = AppServices.Loc["Fan.Curve.ImportTitle"],
                Filter = "JSON (*.json)|*.json",
                CheckFileExists = true,
                Multiselect = false,
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            var importInfo = new System.IO.FileInfo(dialog.FileName);
            if (!importInfo.Exists || importInfo.Length > 1024 * 1024)
            {
                AppEnvironment.Log("Fan curve import rejected: file missing or larger than 1 MB");
                FluentDialog.Warn(AppServices.Loc["Fan.Curve.ImportInvalid"]);
                return;
            }
            if (!TryParseFanCurvesFile(System.IO.File.ReadAllText(dialog.FileName), CurvePointCount, IsLegacyFan,
                    out var imported, out var error))
            {
                AppEnvironment.Log("Fan curve import rejected: " + error);
                FluentDialog.Warn(AppServices.Loc["Fan.Curve.ImportInvalid"]);
                return;
            }
            int fanCount = CurveChannelCount;
            for (int i = 0; i < fanCount; i++)
            {
                if (imported.TryGetValue(i, out var curve))
                {
                    var normalized = IsLegacyFan ? curve.NormalizeLegacy() : curve.Normalized();
                    if (normalized is null)
                    {
                        AppEnvironment.Log("Fan curve import rejected: legacy curve validation failed");
                        FluentDialog.Warn(AppServices.Loc["Fan.Curve.ImportInvalid"]);
                        return;
                    }
                    _fanCurves[i] = normalized;
                }
                else if (!_fanCurves.ContainsKey(i))
                {
                    _fanCurves[i] = IsLegacyFan
                        ? new FanCurve { Points = FanCurve.CreateLegacyDefaultPoints() }
                        : new FanCurve();
                }
            }
            SaveCurvesToSettings();
            ShowFanCurve(Math.Clamp(_selectedFanIndex, 0, fanCount - 1));
            bool ok = true;
            if (AppServices.Hardware.GetFanMode() == FanMode.Custom)
            {
                ok = AppServices.Hardware.WriteFanCurves(_fanCurves);
                if (ok) AppServices.SyncFanController(FanMode.Custom);
            }
            if (ok) FluentDialog.Info(AppServices.Loc["Fan.Curve.Imported"]);
            else FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Fan curve import failed", ex);
            FluentDialog.Warn(AppServices.Loc["Common.Failed"]);
        }
    }

    private static bool TryParseFanCurvesFile(string json, int expectedPointCount, bool legacy,
        out Dictionary<int, FanCurve> curves, out string error)
    {
        curves = new Dictionary<int, FanCurve>();
        error = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { error = "root is not an object"; return false; }
            if (root.TryGetProperty("schema", out var schema) &&
                (schema.ValueKind != JsonValueKind.String || !string.Equals(schema.GetString(), FanCurveFileSchema, StringComparison.Ordinal)))
            {
                error = "unknown schema";
                return false;
            }
            if (!root.TryGetProperty("fans", out var fans) || fans.ValueKind != JsonValueKind.Object)
            {
                error = "missing fans object";
                return false;
            }
            int maxFanIndex = legacy ? 2 : 3;
            int minDuty = legacy ? 0 : FanCurve.MinDutyPercent;
            foreach (var fan in fans.EnumerateObject())
            {
                if (!int.TryParse(fan.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) ||
                    index < 0 || index > maxFanIndex)
                {
                    error = "invalid fan index " + fan.Name;
                    return false;
                }
                if (fan.Value.ValueKind != JsonValueKind.Array) { error = "fan curve is not an array"; return false; }
                var points = new List<FanCurvePoint>();
                foreach (var item in fan.Value.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object ||
                        !TryGetJsonInt(item, "temperature", out int temperature) ||
                        !TryGetJsonInt(item, "duty", out int duty))
                    {
                        error = "invalid point";
                        return false;
                    }
                    if (temperature is < 0 or > FanCurve.MaxTemperatureC ||
                        duty < minDuty || duty > 100)
                    {
                        error = "point out of range";
                        return false;
                    }
                    points.Add(new FanCurvePoint { Temperature = temperature, Duty = duty });
                }
                if (points.Count != expectedPointCount)
                {
                    error = $"curve must contain {expectedPointCount} points";
                    return false;
                }
                if (legacy)
                {
                    // Compatibility fallback: endpoints may be zero on partially populated channels.
                    if (points[1].Temperature <= 0 ||
                        points[2].Temperature <= points[1].Temperature ||
                        (points[0].Temperature > 0 && points[1].Temperature <= points[0].Temperature) ||
                        (points[3].Temperature > 0 && points[2].Temperature >= points[3].Temperature))
                    {
                        error = "legacy temperatures must rise across the middle points";
                        return false;
                    }
                    if (points[2].Duty < points[1].Duty)
                    {
                        error = "duty values must be non-decreasing";
                        return false;
                    }
                }
                else
                {
                    for (int i = 1; i < points.Count; i++)
                        if (points[i].Temperature <= points[i - 1].Temperature)
                        {
                            error = "temperatures must be strictly increasing";
                            return false;
                        }
                    for (int i = 1; i < points.Count; i++)
                        if (points[i].Duty < points[i - 1].Duty)
                        {
                            error = "duty values must be non-decreasing";
                            return false;
                        }
                }
                curves[index] = new FanCurve { Points = points };
            }
            if (curves.Count == 0) { error = "no fan curves found"; return false; }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool TryGetJsonInt(JsonElement obj, string name, out int value)
    {
        value = 0;
        foreach (var property in obj.EnumerateObject())
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out value);
        return false;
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

    /// <summary>Refreshes the page when the power mode changed from F3, tray or the dashboard.</summary>
    public void OnPowerModeChangedExternally()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(OnPowerModeChangedExternally); return; }
        if (!_initialized || _loading) return;
        var mode = AppServices.Hardware.GetPowerMode();
        if (mode == _powerMode && _curvesMode == mode) return;
        ReloadAll();
    }

    public void ApplyLanguage()
    {
        var loc = AppServices.Loc;
        SafeModeBar.Title = loc["Common.SafeMode"];
        SafeModeBar.Message = loc["Overview.SafeMode"];
        SafeModeBar.IsOpen = AppEnvironment.IsSafeMode;
        UnsupportedText.Text = loc["Fan.CoolingUnsupported"];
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
        UpdateFanCurveNote();
        FanCurveHint.Text = loc["Fan.Curve.CustomOnly"];
        FanCurveSmoothHint.Text = loc["Fan.Curve.Smoothed"];
        FanSelectLabel.Text = loc["Controls.Fan.Fan"];
        FanTempHeader.Text = loc["Controls.Fan.Temp"];
        FanDutyHeader.Text = loc["Controls.Fan.Duty"];
        FanActualHeader.Text = loc["Controls.Fan.Actual"];
        FanBaseLegendText.Text = loc["Controls.Fan.BaseCurve"];
        FanOffsetLegendText.Text = string.Format(loc["Controls.Fan.OffsetCurve"], Math.Max(0, CurrentFanOffsetPreview));
        FanApplyButton.Content = loc["Controls.Fan.Apply"];
        FanResetButton.Content = loc["Controls.Fan.Reset"];
        UpdateFanCurveNote();
        FanSmoothButton.Content = loc["Controls.Fan.Smooth"];
        FanImportButton.Content = loc["Fan.Curve.Import"];
        FanImportButton.ToolTip = loc["Fan.Curve.ImportTip"];
        FanExportButton.Content = loc["Fan.Curve.Export"];
        FanExportButton.ToolTip = loc["Fan.Curve.ExportTip"];

        if (!_initialized) return;
        ReloadAll();
    }
}
