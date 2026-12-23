// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using Windows.Foundation;
using Windows.UI;

namespace ClevoOpenControl.Controls;

/// <summary>A single plotted metric mapped from a <see cref="TrendPoint"/>.</summary>
public sealed class TrendSeries
{
    public string Name { get; init; } = string.Empty;
    public Color Color { get; init; } = Color.FromArgb(255, 0x1E, 0x90, 0xFF);
    public bool RightAxis { get; init; }
    public Func<TrendPoint, double?> Value { get; init; } = _ => null;
    /// <summary>Formats a value for the hover readout (may include its unit).</summary>
    public Func<double, string>? FormatValue { get; init; }
}

/// <summary>
/// Lightweight multi-series line chart for recent telemetry trends. Renders with WinUI shapes,
/// supports an optional right-side axis (for example °C on the left and RPM on the right),
/// a hover readout with an opaque card (no blur or transparency), drag-to-zoom time selection
/// and a double-click reset. Repaints when the application theme changes.
/// </summary>
public sealed class TrendChart : Grid
{
    private static readonly InputSystemCursor? ArrowCursor = CreateCursor(InputSystemCursorShape.Arrow);
    private static readonly InputSystemCursor? CrossCursor = CreateCursor(InputSystemCursorShape.Cross);

    private static InputSystemCursor? CreateCursor(InputSystemCursorShape shape)
    {
        try { return InputSystemCursor.Create(shape); }
        catch { return null; }
    }

    private readonly Canvas _axisCanvas = new() { IsHitTestVisible = false };
    private readonly Canvas _plotCanvas = new() { IsHitTestVisible = false };
    private readonly Canvas _selectionCanvas = new() { IsHitTestVisible = false };
    private readonly Canvas _hoverCanvas = new() { IsHitTestVisible = false };

    private IReadOnlyList<TrendPoint> _points = Array.Empty<TrendPoint>();
    private IReadOnlyList<TrendSeries> _series = Array.Empty<TrendSeries>();
    private int _rangeMinutes = 60;

    private DateTime? _zoomStart;
    private DateTime? _zoomEnd;
    private DateTime? _hoverTime;
    private Point _hoverMouse;
    private bool _dragging;
    private bool _dragMoved;
    private DateTime _dragStart;
    private DateTime _dragEnd;
    private long _lastPressTick;
    private Pointer? _capturedPointer;
    private Point _lastPressPoint;

    private bool _hasPlot;
    private Rect _plot;
    private DateTime _windowStart;
    private DateTime _windowEnd;
    private double _totalSeconds = 1;
    private double _leftMin, _leftMax, _rightMin, _rightMax;

    public string LeftUnit { get; set; } = string.Empty;
    public string RightUnit { get; set; } = string.Empty;
    public bool LeftZeroBased { get; set; } = true;
    public bool RightZeroBased { get; set; } = true;
    public double? LeftFixedMin { get; set; }
    public double? LeftFixedMax { get; set; }
    public double? RightFixedMin { get; set; }
    public double? RightFixedMax { get; set; }
    public string EmptyText { get; set; } = string.Empty;
    public event EventHandler? ZoomChanged;

    public bool IsZoomed => _zoomStart.HasValue && _zoomEnd.HasValue && _zoomEnd.Value > _zoomStart.Value;

    public TrendChart()
    {
        Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));

        _axisCanvas.HorizontalAlignment = HorizontalAlignment.Stretch;
        _axisCanvas.VerticalAlignment = VerticalAlignment.Stretch;
        _plotCanvas.HorizontalAlignment = HorizontalAlignment.Stretch;
        _plotCanvas.VerticalAlignment = VerticalAlignment.Stretch;
        _selectionCanvas.HorizontalAlignment = HorizontalAlignment.Stretch;
        _selectionCanvas.VerticalAlignment = VerticalAlignment.Stretch;
        _hoverCanvas.HorizontalAlignment = HorizontalAlignment.Stretch;
        _hoverCanvas.VerticalAlignment = VerticalAlignment.Stretch;
        Children.Add(_axisCanvas);
        Children.Add(_plotCanvas);
        Children.Add(_selectionCanvas);
        Children.Add(_hoverCanvas);

        SizeChanged += (_, _) =>
        {
            UpdateClip();
            Refresh();
        };
        ActualThemeChanged += (_, _) => Refresh();
        Loaded += (_, _) =>
        {
            ThemeService.ThemeApplied -= OnThemeApplied;
            ThemeService.ThemeApplied += OnThemeApplied;
            UpdateClip();
            Refresh();
        };
        Unloaded += (_, _) => ThemeService.ThemeApplied -= OnThemeApplied;

        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCanceled += OnPointerCaptureLost;
        PointerCaptureLost += OnPointerCaptureLost;
        PointerExited += OnPointerExited;
        DoubleTapped += OnDoubleTapped;
    }

    private void OnThemeApplied(object? sender, EventArgs e) => UiThread.Post(Refresh);

    private void UpdateClip()
    {
        double w = ActualWidth, h = ActualHeight;
        Clip = w > 0 && h > 0
            ? new RectangleGeometry { Rect = new Rect(0, 0, w, h) }
            : null;
    }

    public void SetData(IReadOnlyList<TrendPoint> points, IReadOnlyList<TrendSeries> series, int rangeMinutes)
    {
        int clamped = Math.Clamp(rangeMinutes, 1, 180);
        bool wasZoomed = IsZoomed;
        if (clamped != _rangeMinutes)
        {
            _zoomStart = null;
            _zoomEnd = null;
            _hoverTime = null;
            _dragging = false;
        }
        _points = points;
        _series = series;
        _rangeMinutes = clamped;
        if (wasZoomed != IsZoomed) ZoomChanged?.Invoke(this, EventArgs.Empty);
        Refresh();
    }

    /// <summary>Returns to the full selected retention range after a drag zoom.</summary>
    public void ResetZoom()
    {
        if (!_zoomStart.HasValue && !_zoomEnd.HasValue && !_dragging) return;
        bool wasZoomed = IsZoomed;
        _zoomStart = null;
        _zoomEnd = null;
        _hoverTime = null;
        _dragging = false;
        ReleaseCapture();
        if (wasZoomed) ZoomChanged?.Invoke(this, EventArgs.Empty);
        Refresh();
    }

    private void Refresh()
    {
        _axisCanvas.Children.Clear();
        _plotCanvas.Children.Clear();
        _plotCanvas.Clip = null;
        _selectionCanvas.Children.Clear();
        _hoverCanvas.Children.Clear();
        _hasPlot = false;
        BuildPlot();
        UpdateSelection();
        UpdateHover();
    }

    private void BuildPlot()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 120 || h < 70) return;

        Brush secondary = ThemeResources.Brush(this, "TextFillColorSecondaryBrush",
            Color.FromArgb(200, 128, 128, 128));
        Brush gridBrush = ThemeResources.Brush(this, "TextFillColorTertiaryBrush",
            Color.FromArgb(60, 128, 128, 128));
        FontFamily fontFamily = ResolveFontFamily();

        bool hasRight = _series.Any(s => s.RightAxis);

        DateTime baseEnd = DateTime.Now;
        if (_points.Count > 0 && _points[^1].Timestamp > baseEnd) baseEnd = _points[^1].Timestamp;
        DateTime baseStart = baseEnd.AddMinutes(-_rangeMinutes);
        DateTime windowStart = IsZoomed ? _zoomStart!.Value : baseStart;
        DateTime windowEnd = IsZoomed ? _zoomEnd!.Value : baseEnd;
        if (windowEnd <= windowStart) windowEnd = windowStart.AddSeconds(1);
        _totalSeconds = Math.Max(1, (windowEnd - windowStart).TotalSeconds);

        var visible = new List<TrendPoint>();
        foreach (var point in _points)
            if (point.Timestamp >= windowStart && point.Timestamp <= windowEnd) visible.Add(point);

        var leftValues = new List<double>();
        var rightValues = new List<double>();
        var seriesValues = new Dictionary<TrendSeries, List<(double X, double V)>>();
        foreach (var series in _series)
        {
            var list = new List<(double, double)>();
            foreach (var point in visible)
            {
                double? value = series.Value(point);
                if (!value.HasValue || !double.IsFinite(value.Value)) continue;
                double x = (point.Timestamp - windowStart).TotalSeconds / _totalSeconds;
                list.Add((x, value.Value));
                (series.RightAxis ? rightValues : leftValues).Add(value.Value);
            }
            seriesValues[series] = list;
        }

        var (leftMin, leftMax) = ComputeBounds(leftValues, LeftZeroBased, LeftFixedMin, LeftFixedMax);
        var (rightMin, rightMax) = ComputeBounds(rightValues, RightZeroBased, RightFixedMin, RightFixedMax);

        // Measure axis labels first so long values such as "4000 RPM" are never clipped.
        const int divisions = 4;
        const double axisFontSize = 11;
        double leftLabelWidth = 0, rightLabelWidth = 0;
        for (int i = 0; i <= divisions; i++)
        {
            double fraction = i / (double)divisions;
            double leftValue = leftMax - (leftMax - leftMin) * fraction;
            leftLabelWidth = Math.Max(leftLabelWidth, MeasureLabelWidth(FormatAxis(leftValue) + LeftUnit, fontFamily, axisFontSize));
            if (hasRight)
            {
                double rightValue = rightMax - (rightMax - rightMin) * fraction;
                rightLabelWidth = Math.Max(rightLabelWidth, MeasureLabelWidth(FormatAxis(rightValue) + RightUnit, fontFamily, axisFontSize));
            }
        }
        double timeLabelWidth = MeasureLabelWidth("00:00", fontFamily, axisFontSize);
        double axisLabelHeight = MeasureLabelHeight("0", fontFamily, axisFontSize);
        const double axisGap = 6;
        double left = Math.Ceiling(Math.Max(leftLabelWidth + axisGap + 2, timeLabelWidth / 2 + 2));
        double right = Math.Ceiling(Math.Max(hasRight ? rightLabelWidth + axisGap + 2 : 0, timeLabelWidth / 2 + 2));
        double top = 8;
        double bottom = Math.Ceiling(axisLabelHeight + 10);
        var plot = new Rect(left, top, Math.Max(1, w - left - right), Math.Max(1, h - top - bottom));
        if (plot.Width < 30 || plot.Height < 30) return;

        _plot = plot;
        _windowStart = windowStart;
        _windowEnd = windowEnd;
        _leftMin = leftMin;
        _leftMax = leftMax;
        _rightMin = rightMin;
        _rightMax = rightMax;
        _hasPlot = true;
        _plotCanvas.Clip = new RectangleGeometry { Rect = plot };

        // Horizontal grid and axis labels.
        for (int i = 0; i <= divisions; i++)
        {
            double fraction = i / (double)divisions;
            double y = plot.Y + plot.Height * fraction;
            AddLine(_axisCanvas, plot.X, y, plot.X + plot.Width, y, gridBrush, 1, Dashes(3, 4));

            double leftValue = leftMax - (leftMax - leftMin) * fraction;
            AddLabel(_axisCanvas, FormatAxis(leftValue) + LeftUnit, plot.X - axisGap, y - axisLabelHeight / 2,
                secondary, fontFamily, axisFontSize, TextAlignment.Right);
            if (hasRight)
            {
                double rightValue = rightMax - (rightMax - rightMin) * fraction;
                AddLabel(_axisCanvas, FormatAxis(rightValue) + RightUnit, plot.X + plot.Width + axisGap,
                    y - axisLabelHeight / 2, secondary, fontFamily, axisFontSize, TextAlignment.Left);
            }
        }

        // Vertical grid and time labels.
        const int timeDivisions = 4;
        for (int i = 0; i <= timeDivisions; i++)
        {
            double fraction = i / (double)timeDivisions;
            double x = plot.X + plot.Width * fraction;
            if (i > 0 && i < timeDivisions)
                AddLine(_axisCanvas, x, plot.Y, x, plot.Y + plot.Height, gridBrush, 1, Dashes(3, 4));
            DateTime labelTime = windowStart.AddSeconds(_totalSeconds * fraction);
            string label = labelTime.ToString("HH:mm", CultureInfo.InvariantCulture);
            AddLabel(_axisCanvas, label, x, plot.Y + plot.Height + 5, secondary, fontFamily, axisFontSize, TextAlignment.Center);
        }

        // Series lines clipped to the plot rectangle. Long ranges can hold thousands of
        // samples; keep each pixel bucket's minimum and maximum so spikes survive while
        // avoiding tens of thousands of polyline points on every telemetry update.
        int sampleLimit = Math.Max(200, (int)(plot.Width * 2));
        foreach (var series in _series)
        {
            var values = Decimate(seriesValues[series], sampleLimit);
            if (values.Count == 0) continue;
            var brush = new SolidColorBrush(series.Color);
            bool rightAxis = series.RightAxis;
            double min = rightAxis ? rightMin : leftMin;
            double max = rightAxis ? rightMax : leftMax;
            double span = Math.Max(1e-9, max - min);
            if (values.Count == 1)
            {
                double px = plot.X + values[0].X * plot.Width;
                double py = plot.Y + plot.Height - (values[0].V - min) / span * plot.Height;
                AddSeriesDot(_plotCanvas, new Point(px, py), brush);
                continue;
            }

            var run = new List<Point>();
            bool open = false;
            double previousTime = 0;
            foreach (var (xv, v) in values)
            {
                // Recover the timestamp spacing from the normalized x coordinate.
                double timeSeconds = xv * _totalSeconds;
                bool gap = open && timeSeconds - previousTime > 35;
                double px = plot.X + xv * plot.Width;
                double py = plot.Y + plot.Height - (v - min) / span * plot.Height;
                if (!open || gap)
                {
                    AddSeriesRunOrDot(_plotCanvas, run, brush);
                    run.Clear();
                    open = true;
                }
                run.Add(new Point(px, py));
                previousTime = timeSeconds;
            }
            AddSeriesRunOrDot(_plotCanvas, run, brush);
        }

        if (visible.Count == 0 && !string.IsNullOrWhiteSpace(EmptyText))
        {
            AddLabel(_plotCanvas, EmptyText, plot.X + plot.Width / 2, plot.Y + plot.Height / 2 - 7,
                secondary, fontFamily, 12, TextAlignment.Center);
        }
    }

    private static List<(double X, double V)> Decimate(List<(double X, double V)> values, int limit)
    {
        if (values.Count <= limit) return values;
        int buckets = Math.Max(1, limit / 2);
        var result = new List<(double X, double V)>(limit + 2);
        double first = values[0].X, last = values[^1].X;
        double span = Math.Max(1e-9, last - first);
        int index = 0;
        for (int bucket = 0; bucket < buckets && index < values.Count; bucket++)
        {
            double edge = bucket == buckets - 1 ? double.PositiveInfinity : first + span * (bucket + 1) / buckets;
            int minIndex = index, maxIndex = index;
            while (index < values.Count && values[index].X <= edge)
            {
                if (values[index].V < values[minIndex].V) minIndex = index;
                if (values[index].V > values[maxIndex].V) maxIndex = index;
                index++;
            }
            if (minIndex < maxIndex)
            {
                result.Add(values[minIndex]);
                result.Add(values[maxIndex]);
            }
            else
            {
                result.Add(values[maxIndex]);
                if (minIndex != maxIndex) result.Add(values[minIndex]);
            }
        }
        if (result.Count == 0 || !result[^1].Equals(values[^1])) result.Add(values[^1]);
        return result;
    }

    private void UpdateSelection()
    {
        _selectionCanvas.Children.Clear();
        if (!_hasPlot || !_dragging) return;
        DateTime from = _dragStart <= _dragEnd ? _dragStart : _dragEnd;
        DateTime to = _dragStart <= _dragEnd ? _dragEnd : _dragStart;
        double x1 = _plot.X + Math.Clamp((from - _windowStart).TotalSeconds / _totalSeconds, 0, 1) * _plot.Width;
        double x2 = _plot.X + Math.Clamp((to - _windowStart).TotalSeconds / _totalSeconds, 0, 1) * _plot.Width;
        double rx = Math.Min(x1, x2);
        double rw = Math.Abs(x2 - x1);
        Color ac = Color.FromArgb(255, 0x00, 0x78, 0xD4);
        if (ThemeResources.TryResource("AccentFillColorDefaultBrush", out Brush accentBrush) &&
            accentBrush is SolidColorBrush accentScb)
            ac = accentScb.Color;
        if (rw >= 1)
        {
            var rect = new Rectangle
            {
                Fill = new SolidColorBrush(Color.FromArgb(36, ac.R, ac.G, ac.B)),
                Stroke = new SolidColorBrush(Color.FromArgb(180, ac.R, ac.G, ac.B)),
                StrokeThickness = 1,
            };
            Place(rect, rx, _plot.Y, rw, _plot.Height);
            _selectionCanvas.Children.Add(rect);
        }
    }

    private void UpdateHover()
    {
        _hoverCanvas.Children.Clear();
        if (_dragging || !_hoverTime.HasValue || !_hasPlot) return;

        TrendPoint? hp = null;
        foreach (var point in _points)
        {
            if (point.Timestamp == _hoverTime.Value) { hp = point; break; }
        }
        if (hp is null || hp.Timestamp < _windowStart || hp.Timestamp > _windowEnd) return;

        var plot = _plot;
        double fraction = (hp.Timestamp - _windowStart).TotalSeconds / _totalSeconds;
        double px = plot.X + Math.Clamp(fraction, 0, 1) * plot.Width;
        Brush primary = ThemeResources.PrimaryText(this);
        Brush secondary = ThemeResources.Brush(this, "TextFillColorSecondaryBrush",
            Color.FromArgb(200, 128, 128, 128));
        Brush hoverBg = ThemeResources.Brush(this, "SolidBackgroundFillColorTertiaryBrush",
            Color.FromArgb(255, 0x28, 0x28, 0x28));
        Brush borderBrush = ThemeResources.Brush(this, "ControlStrokeColorSecondaryBrush",
            Color.FromArgb(180, 128, 128, 128));
        FontFamily fontFamily = ResolveFontFamily();
        const double fontSize = 11.5;

        var rows = new List<(TrendSeries Series, double Value, string Text, double TextWidth)>();
        double maxRowWidth = 0;
        foreach (var series in _series)
        {
            double? raw = series.Value(hp);
            if (!raw.HasValue || !double.IsFinite(raw.Value)) continue;
            string text = series.FormatValue is { } formatter
                ? formatter(raw.Value)
                : raw.Value.ToString("0.##", CultureInfo.CurrentCulture);
            double textWidth = MeasureLabelWidth(text, fontFamily, fontSize);
            rows.Add((series, raw.Value, text, textWidth));
            double nameWidth = MeasureLabelWidth(series.Name, fontFamily, fontSize);
            maxRowWidth = Math.Max(maxRowWidth, 14 + nameWidth + 18 + textWidth);
        }
        if (rows.Count == 0) return;

        // Crosshair and point markers.
        Color secondaryColor = secondary is SolidColorBrush secondaryBrush
            ? secondaryBrush.Color
            : Color.FromArgb(255, 128, 128, 128);
        var lineBrush = new SolidColorBrush(secondaryColor) { Opacity = 0.55 };
        var crosshair = new Line
        {
            X1 = px,
            Y1 = plot.Y,
            X2 = px,
            Y2 = plot.Y + plot.Height,
            Stroke = lineBrush,
            StrokeThickness = 1,
            StrokeDashArray = Dashes(2, 3),
        };
        _hoverCanvas.Children.Add(crosshair);

        foreach (var (series, value, _, _) in rows)
        {
            bool rightAxis = series.RightAxis;
            double min = rightAxis ? _rightMin : _leftMin;
            double max = rightAxis ? _rightMax : _leftMax;
            double span = Math.Max(1e-9, max - min);
            double py = plot.Y + plot.Height - (value - min) / span * plot.Height;
            var marker = new Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = new SolidColorBrush(series.Color),
                Stroke = hoverBg,
                StrokeThickness = 1.5,
            };
            Canvas.SetLeft(marker, px - 3.5);
            Canvas.SetTop(marker, Math.Clamp(py, plot.Y, plot.Y + plot.Height) - 3.5);
            _hoverCanvas.Children.Add(marker);
        }

        // Opaque tooltip card (no blur/transparency so it stays readable and cheap to draw).
        string timeText = hp.Timestamp.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        double timeWidth = MeasureLabelWidth(timeText, fontFamily, fontSize);
        double timeHeight = MeasureLabelHeight(timeText, fontFamily, fontSize);
        const double padX = 10, padY = 8, rowHeight = 18;
        double boxW = Math.Max(timeWidth, maxRowWidth) + padX * 2;
        double boxH = padY * 2 + timeHeight + 4 + rows.Count * rowHeight;
        double bx = px + 12;
        if (bx + boxW > plot.X + plot.Width - 2) bx = px - 12 - boxW;
        if (bx < plot.X + 2) bx = plot.X + 2;
        double maxY = Math.Max(plot.Y + 2, plot.Y + plot.Height - boxH - 2);
        double by = Math.Clamp(_hoverMouse.Y - boxH / 2, plot.Y + 2, maxY);

        var card = new Border
        {
            Background = hoverBg,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
        };
        Place(card, bx, by, boxW, boxH);
        _hoverCanvas.Children.Add(card);

        AddText(_hoverCanvas, timeText, bx + padX, by + padY, primary, fontFamily, fontSize);

        double rowY = by + padY + timeHeight + 4;
        foreach (var (series, _, text, textWidth) in rows)
        {
            var dot = new Ellipse { Width = 7, Height = 7, Fill = new SolidColorBrush(series.Color) };
            Canvas.SetLeft(dot, bx + padX + 4 - 3.5);
            Canvas.SetTop(dot, rowY + rowHeight / 2 - 3.5);
            _hoverCanvas.Children.Add(dot);
            AddText(_hoverCanvas, series.Name, bx + padX + 14, rowY + 1, secondary, fontFamily, fontSize);
            AddText(_hoverCanvas, text, bx + boxW - padX - textWidth, rowY + 1, primary, fontFamily, fontSize);
            rowY += rowHeight;
        }
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_hasPlot) return;
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed) return;
        var p = point.Position;

        long now = Environment.TickCount64;
        bool doubleClick = now - _lastPressTick <= 400 &&
                           Math.Abs(p.X - _lastPressPoint.X) <= 4 &&
                           Math.Abs(p.Y - _lastPressPoint.Y) <= 4;
        _lastPressTick = now;
        _lastPressPoint = p;
        if (doubleClick)
        {
            _lastPressTick = 0;
            ResetZoom();
            e.Handled = true;
            return;
        }

        if (!ContainsPoint(_plot, p)) return;
        _dragging = true;
        _dragMoved = false;
        _dragStart = _dragEnd = TimeAtX(p.X);
        _hoverTime = null;
        CapturePointer(e.Pointer);
        _capturedPointer = e.Pointer;
        ProtectedCursor = CrossCursor;
        e.Handled = true;
        UpdateSelection();
        UpdateHover();
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_hasPlot) return;
        var p = e.GetCurrentPoint(this).Position;
        if (_dragging)
        {
            if (Math.Abs(p.X - _lastPressPoint.X) > 4 || Math.Abs(p.Y - _lastPressPoint.Y) > 4)
                _dragMoved = true;
            _dragEnd = TimeAtX(Math.Clamp(p.X, _plot.X, _plot.X + _plot.Width));
            UpdateSelection();
            return;
        }
        if (!ContainsPoint(_plot, p))
        {
            ProtectedCursor = ArrowCursor;
            ClearHover();
            return;
        }
        ProtectedCursor = CrossCursor;
        DateTime? nearest = FindNearestPointTime(TimeAtX(p.X));
        if (nearest != _hoverTime || Math.Abs(p.Y - _hoverMouse.Y) >= 3)
        {
            _hoverTime = nearest;
            _hoverMouse = p;
            UpdateHover();
        }
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        if (_dragMoved) _lastPressTick = 0;
        ReleaseCapture();
        bool wasZoomed = IsZoomed;
        DateTime from = _dragStart <= _dragEnd ? _dragStart : _dragEnd;
        DateTime to = _dragStart <= _dragEnd ? _dragEnd : _dragStart;
        if ((to - from).TotalSeconds >= 1)
        {
            int inside = 0;
            foreach (var point in _points)
                if (point.Timestamp >= from && point.Timestamp <= to) inside++;
            if (inside >= 2)
            {
                _zoomStart = from < _windowStart ? _windowStart : from;
                _zoomEnd = to > _windowEnd ? _windowEnd : to;
                if (_zoomEnd <= _zoomStart) { _zoomStart = null; _zoomEnd = null; }
            }
        }
        _hoverTime = null;
        if (wasZoomed != IsZoomed) ZoomChanged?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
        Refresh();
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_dragging) return;
        ProtectedCursor = ArrowCursor;
        ClearHover();
    }

    private void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _capturedPointer = null;
        if (!_dragging) return;
        _dragging = false;
        _lastPressTick = 0;
        UpdateSelection();
    }

    private void ReleaseCapture()
    {
        var pointer = _capturedPointer;
        _capturedPointer = null;
        if (pointer is not null) ReleasePointerCapture(pointer);
    }

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (!_hasPlot) return;
        ResetZoom();
        e.Handled = true;
    }

    private void ClearHover()
    {
        if (!_hoverTime.HasValue) return;
        _hoverTime = null;
        UpdateHover();
    }

    private DateTime TimeAtX(double x)
    {
        double fraction = Math.Clamp((x - _plot.X) / Math.Max(1, _plot.Width), 0, 1);
        return _windowStart.AddSeconds(_totalSeconds * fraction);
    }

    private DateTime? FindNearestPointTime(DateTime t)
    {
        if (_points.Count == 0) return null;
        int lo = 0, hi = _points.Count - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (_points[mid].Timestamp < t) lo = mid + 1;
            else hi = mid - 1;
        }
        TrendPoint? best = null;
        double bestDelta = double.MaxValue;
        for (int i = Math.Max(0, lo - 1); i <= Math.Min(_points.Count - 1, lo); i++)
        {
            var p = _points[i];
            if (p.Timestamp < _windowStart || p.Timestamp > _windowEnd) continue;
            double delta = Math.Abs((p.Timestamp - t).TotalSeconds);
            if (delta < bestDelta) { bestDelta = delta; best = p; }
        }
        return best?.Timestamp;
    }

    private FontFamily ResolveFontFamily() =>
        ThemeResources.TryResource("AppFontFamily", out FontFamily family) ? family : new FontFamily("Segoe UI");

    private static bool ContainsPoint(Rect rect, Point point) =>
        point.X >= rect.X && point.X <= rect.X + rect.Width &&
        point.Y >= rect.Y && point.Y <= rect.Y + rect.Height;

    private static double MeasureLabelWidth(string text, FontFamily fontFamily, double fontSize)
    {
        var label = new TextBlock { Text = text, FontFamily = fontFamily, FontSize = fontSize };
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return label.DesiredSize.Width;
    }

    private static double MeasureLabelHeight(string text, FontFamily fontFamily, double fontSize)
    {
        var label = new TextBlock { Text = text, FontFamily = fontFamily, FontSize = fontSize };
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return label.DesiredSize.Height;
    }

    private static void AddLabel(Canvas canvas, string text, double anchorX, double y, Brush brush,
        FontFamily fontFamily, double fontSize, TextAlignment alignment)
    {
        var label = new TextBlock
        {
            Text = text,
            Foreground = brush,
            FontFamily = fontFamily,
            FontSize = fontSize,
            IsHitTestVisible = false,
        };
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double drawX = alignment switch
        {
            TextAlignment.Right => anchorX - label.DesiredSize.Width,
            TextAlignment.Center => anchorX - label.DesiredSize.Width / 2,
            _ => anchorX,
        };
        Canvas.SetLeft(label, drawX);
        Canvas.SetTop(label, y);
        canvas.Children.Add(label);
    }

    private static void AddText(Canvas canvas, string text, double x, double y, Brush brush,
        FontFamily fontFamily, double fontSize)
    {
        var label = new TextBlock
        {
            Text = text,
            Foreground = brush,
            FontFamily = fontFamily,
            FontSize = fontSize,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(label, x);
        Canvas.SetTop(label, y);
        canvas.Children.Add(label);
    }

    private static void AddLine(Canvas canvas, double x1, double y1, double x2, double y2,
        Brush stroke, double thickness, DoubleCollection? dash)
    {
        var line = new Line
        {
            X1 = x1,
            Y1 = y1,
            X2 = x2,
            Y2 = y2,
            Stroke = stroke,
            StrokeThickness = thickness,
            IsHitTestVisible = false,
        };
        if (dash is not null) line.StrokeDashArray = dash;
        canvas.Children.Add(line);
    }

    private static void AddSeriesRunOrDot(Canvas canvas, List<Point> points, Brush stroke)
    {
        if (points.Count == 1) AddSeriesDot(canvas, points[0], stroke);
        else AddSeriesRun(canvas, points, stroke);
    }

    private static void AddSeriesDot(Canvas canvas, Point point, Brush stroke)
    {
        var dot = new Ellipse { Width = 5, Height = 5, Fill = stroke, IsHitTestVisible = false };
        Canvas.SetLeft(dot, point.X - 2.5);
        Canvas.SetTop(dot, point.Y - 2.5);
        canvas.Children.Add(dot);
    }

    private static void AddSeriesRun(Canvas canvas, List<Point> points, Brush stroke)
    {
        if (points.Count == 0) return;
        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        foreach (var point in points)
        {
            minX = Math.Min(minX, point.X);
            minY = Math.Min(minY, point.Y);
            maxX = Math.Max(maxX, point.X);
            maxY = Math.Max(maxY, point.Y);
        }
        var localPoints = new PointCollection();
        var list = (IList<Point>)localPoints;
        foreach (var point in points)
            list.Add(new Point(point.X - minX, point.Y - minY));
        var polyline = new Polyline
        {
            Stroke = stroke,
            StrokeThickness = 1.7,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Stretch = Stretch.None,
            Points = localPoints,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(polyline, minX);
        Canvas.SetTop(polyline, minY);
        polyline.Width = Math.Max(1, maxX - minX);
        polyline.Height = Math.Max(1, maxY - minY);
        canvas.Children.Add(polyline);
    }

    private static DoubleCollection Dashes(params double[] values)
    {
        var collection = new DoubleCollection();
        var list = (IList<double>)collection;
        foreach (double value in values) list.Add(value);
        return collection;
    }

    private static void Place(FrameworkElement element, double x, double y, double width, double height)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        element.Width = Math.Max(0, width);
        element.Height = Math.Max(0, height);
    }

    private static string FormatAxis(double value)
    {
        double abs = Math.Abs(value);
        if (abs >= 100) return value.ToString("0", CultureInfo.InvariantCulture);
        if (abs >= 10) return value.ToString("0.#", CultureInfo.InvariantCulture);
        return value.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private static (double Min, double Max) ComputeBounds(List<double> values, bool zeroBased, double? fixedMin, double? fixedMax)
    {
        if (fixedMin.HasValue && fixedMax.HasValue && fixedMax.Value > fixedMin.Value)
            return (fixedMin.Value, fixedMax.Value);
        if (values.Count == 0) return (0, 100);
        double min = values.Min();
        double max = values.Max();
        if (fixedMin.HasValue) min = fixedMin.Value;
        else if (zeroBased) min = 0;
        if (fixedMax.HasValue) max = fixedMax.Value;

        if (max - min < 1e-6) max = min + Math.Max(1, Math.Abs(min) * 0.05);
        if (!zeroBased && !fixedMin.HasValue)
        {
            double pad = Math.Max(1, (max - min) * 0.12);
            min -= pad;
            if (values.Min() >= 0 && min < 0) min = 0;
        }
        if (!fixedMax.HasValue)
        {
            double pad = zeroBased ? (max - min) * 0.05 : 0;
            max += pad;
        }
        double step = NiceStep(Math.Max(1e-6, (max - min) / 4.0));
        if (!fixedMin.HasValue) min = Math.Floor(min / step) * step;
        if (!fixedMax.HasValue) max = Math.Ceiling(max / step) * step;
        if (max <= min) max = min + step;
        return (min, max);
    }

    private static double NiceStep(double raw)
    {
        double exp = Math.Floor(Math.Log10(raw));
        double magnitude = Math.Pow(10, exp);
        double norm = raw / magnitude;
        double nice = norm <= 1 ? 1 : norm <= 2 ? 2 : norm <= 5 ? 5 : 10;
        return nice * magnitude;
    }
}
