// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Controls;

/// <summary>A single plotted metric mapped from a <see cref="TrendPoint"/>.</summary>
public sealed class TrendSeries
{
    public string Name { get; init; } = string.Empty;
    public Color Color { get; init; } = Colors.DodgerBlue;
    public bool RightAxis { get; init; }
    public Func<TrendPoint, double?> Value { get; init; } = _ => null;
    /// <summary>Formats a value for the hover readout (may include its unit).</summary>
    public Func<double, string>? FormatValue { get; init; }
}

/// <summary>
/// Lightweight multi-series line chart for recent telemetry trends. Draws with WPF primitives,
/// supports an optional right-side axis (for example °C on the left and RPM on the right),
/// a hover readout with an opaque card (no blur or transparency), drag-to-zoom time selection
/// and a double-click reset. Repaints when the application theme changes.
/// </summary>
public sealed class TrendChart : FrameworkElement
{
    private IReadOnlyList<TrendPoint> _points = Array.Empty<TrendPoint>();
    private IReadOnlyList<TrendSeries> _series = Array.Empty<TrendSeries>();
    private int _rangeMinutes = 60;

    private DateTime? _zoomStart;
    private DateTime? _zoomEnd;
    private DateTime? _hoverTime;
    private Point _hoverMouse;
    private bool _dragging;
    private DateTime _dragStart;
    private DateTime _dragEnd;

    private bool _hasPlot;
    private Rect _plot;
    private DateTime _windowStart;
    private DateTime _windowEnd;
    private double _totalSeconds = 1;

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
        ClipToBounds = true;
        Focusable = false;
        Cursor = Cursors.Arrow;
        Loaded += (_, _) => ThemeService.ThemeApplied += OnThemeApplied;
        Unloaded += (_, _) => ThemeService.ThemeApplied -= OnThemeApplied;
    }

    private void OnThemeApplied(object? sender, EventArgs e) => InvalidateVisual();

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
        InvalidateVisual();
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
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (wasZoomed) ZoomChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        _hasPlot = false;
        if (w < 120 || h < 70) return;

        var secondary = TryFindResource("TextFillColorSecondaryBrush") as Brush
                        ?? new SolidColorBrush(Color.FromArgb(200, 128, 128, 128));
        var gridBrush = TryFindResource("TextFillColorTertiaryBrush") as Brush
                        ?? new SolidColorBrush(Color.FromArgb(60, 128, 128, 128));
        var fontFamily = TryFindResource("AppFontFamily") as FontFamily ?? new FontFamily("Segoe UI");
        var typeface = new Typeface(fontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var boldTypeface = new Typeface(fontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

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
        const double axisFontSize = 10.5;
        double leftLabelWidth = 0, rightLabelWidth = 0;
        for (int i = 0; i <= divisions; i++)
        {
            double fraction = i / (double)divisions;
            double leftValue = leftMax - (leftMax - leftMin) * fraction;
            leftLabelWidth = Math.Max(leftLabelWidth, MeasureLabelWidth(FormatAxis(leftValue) + LeftUnit, typeface, axisFontSize, dpi));
            if (hasRight)
            {
                double rightValue = rightMax - (rightMax - rightMin) * fraction;
                rightLabelWidth = Math.Max(rightLabelWidth, MeasureLabelWidth(FormatAxis(rightValue) + RightUnit, typeface, axisFontSize, dpi));
            }
        }
        double timeLabelWidth = MeasureLabelWidth("00:00", typeface, axisFontSize, dpi);
        double axisLabelHeight = MeasureLabelHeight("0", typeface, axisFontSize, dpi);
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
        _hasPlot = true;

        // Horizontal grid and axis labels.
        var gridPen = new Pen(gridBrush, 1) { DashStyle = new DashStyle([3, 4], 0) };
        for (int i = 0; i <= divisions; i++)
        {
            double fraction = i / (double)divisions;
            double y = plot.Top + plot.Height * fraction;
            dc.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));

            double leftValue = leftMax - (leftMax - leftMin) * fraction;
            DrawLabel(dc, FormatAxis(leftValue) + LeftUnit, plot.Left - axisGap, y - axisLabelHeight / 2, secondary, typeface, axisFontSize, dpi, TextAlignment.Right, plot.Left - axisGap);
            if (hasRight)
            {
                double rightValue = rightMax - (rightMax - rightMin) * fraction;
                DrawLabel(dc, FormatAxis(rightValue) + RightUnit, plot.Right + axisGap, y - axisLabelHeight / 2, secondary, typeface, axisFontSize, dpi, TextAlignment.Left, plot.Right + axisGap);
            }
        }

        // Vertical grid and time labels.
        const int timeDivisions = 4;
        for (int i = 0; i <= timeDivisions; i++)
        {
            double fraction = i / (double)timeDivisions;
            double x = plot.Left + plot.Width * fraction;
            if (i > 0 && i < timeDivisions)
                dc.DrawLine(gridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            DateTime labelTime = windowStart.AddSeconds(_totalSeconds * fraction);
            string label = labelTime.ToString("HH:mm", CultureInfo.InvariantCulture);
            DrawLabel(dc, label, x, plot.Bottom + 5, secondary, typeface, axisFontSize, dpi, TextAlignment.Center, x);
        }

        // Series lines clipped to the plot rectangle.
        dc.PushClip(new RectangleGeometry(plot));
        foreach (var series in _series)
        {
            var values = seriesValues[series];
            if (values.Count == 0) continue;
            var color = series.Color;
            var brush = new SolidColorBrush(color);
            bool rightAxis = series.RightAxis;
            double min = rightAxis ? rightMin : leftMin;
            double max = rightAxis ? rightMax : leftMax;
            double span = Math.Max(1e-9, max - min);
            if (values.Count == 1)
            {
                double px = plot.Left + values[0].X * plot.Width;
                double py = plot.Bottom - (values[0].V - min) / span * plot.Height;
                dc.DrawEllipse(brush, null, new Point(px, py), 2.5, 2.5);
                continue;
            }

            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                bool open = false;
                double previousTime = 0;
                foreach (var (xv, v) in values)
                {
                    // Recover the timestamp spacing from the normalized x coordinate.
                    double timeSeconds = xv * _totalSeconds;
                    bool gap = open && timeSeconds - previousTime > 35;
                    double px = plot.Left + xv * plot.Width;
                    double py = plot.Bottom - (v - min) / span * plot.Height;
                    if (!open || gap)
                    {
                        ctx.BeginFigure(new Point(px, py), isFilled: false, isClosed: false);
                        open = true;
                    }
                    else
                    {
                        ctx.LineTo(new Point(px, py), isStroked: true, isSmoothJoin: true);
                    }
                    previousTime = timeSeconds;
                }
            }
            geometry.Freeze();
            var pen = new Pen(brush, 1.7) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawGeometry(null, pen, geometry);
        }

        if (visible.Count == 0 && !string.IsNullOrWhiteSpace(EmptyText))
        {
            DrawLabel(dc, EmptyText, plot.Left + plot.Width / 2, plot.Top + plot.Height / 2 - 7,
                secondary, typeface, 12, dpi, TextAlignment.Center, plot.Left + plot.Width / 2);
        }

        if (_dragging)
        {
            DateTime from = _dragStart <= _dragEnd ? _dragStart : _dragEnd;
            DateTime to = _dragStart <= _dragEnd ? _dragEnd : _dragStart;
            double x1 = plot.Left + Math.Clamp((from - windowStart).TotalSeconds / _totalSeconds, 0, 1) * plot.Width;
            double x2 = plot.Left + Math.Clamp((to - windowStart).TotalSeconds / _totalSeconds, 0, 1) * plot.Width;
            double rx = Math.Min(x1, x2);
            double rw = Math.Abs(x2 - x1);
            var accent = TryFindResource("AccentFillColorDefaultBrush") as SolidColorBrush;
            Color ac = accent?.Color ?? Color.FromRgb(0x00, 0x78, 0xD4);
            var fill = new SolidColorBrush(Color.FromArgb(36, ac.R, ac.G, ac.B));
            var edge = new SolidColorBrush(Color.FromArgb(180, ac.R, ac.G, ac.B));
            if (rw >= 1)
                dc.DrawRectangle(fill, new Pen(edge, 1), new Rect(rx, plot.Top, rw, plot.Height));
        }
        dc.Pop();

        if (!_dragging && _hoverTime.HasValue && _hasPlot)
            DrawHover(dc, plot, typeface, boldTypeface, secondary, dpi, leftMin, leftMax, rightMin, rightMax);
    }

    private void DrawHover(DrawingContext dc, Rect plot, Typeface typeface, Typeface boldTypeface, Brush secondary,
        double dpi, double leftMin, double leftMax, double rightMin, double rightMax)
    {
        TrendPoint? hp = null;
        if (_hoverTime.HasValue)
        {
            foreach (var point in _points)
            {
                if (point.Timestamp == _hoverTime.Value) { hp = point; break; }
            }
        }
        if (hp is null || hp.Timestamp < _windowStart || hp.Timestamp > _windowEnd) return;

        double fraction = (hp.Timestamp - _windowStart).TotalSeconds / _totalSeconds;
        double px = plot.Left + Math.Clamp(fraction, 0, 1) * plot.Width;
        var primary = TryFindResource("TextFillColorPrimaryBrush") as Brush
                      ?? new SolidColorBrush(Color.FromArgb(255, 230, 230, 230));
        // SolidBackgroundFillColor*Brush is an opaque theme colour; avoid translucent cards and blur.
        var hoverBg = TryFindResource("SolidBackgroundFillColorTertiaryBrush") as Brush
                      ?? new SolidColorBrush(Color.FromRgb(0x28, 0x28, 0x28));
        var borderBrush = TryFindResource("ControlStrokeColorSecondaryBrush") as Brush
                          ?? new SolidColorBrush(Color.FromArgb(180, 128, 128, 128));

        var rows = new List<(TrendSeries Series, double Value, FormattedText Formatted)>();
        double maxRowWidth = 0;
        foreach (var series in _series)
        {
            double? raw = series.Value(hp);
            if (!raw.HasValue || !double.IsFinite(raw.Value)) continue;
            string text = series.FormatValue is { } formatter
                ? formatter(raw.Value)
                : raw.Value.ToString("0.##", CultureInfo.CurrentCulture);
            var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 11.5, primary, dpi);
            rows.Add((series, raw.Value, formatted));
            double nameWidth = new FormattedText(series.Name, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 11.5, secondary, dpi).Width;
            maxRowWidth = Math.Max(maxRowWidth, 14 + nameWidth + 18 + formatted.Width);
        }
        if (rows.Count == 0) return;

        // Crosshair and point markers.
        var lineBrush = new SolidColorBrush((secondary as SolidColorBrush)?.Color ?? Colors.Gray) { Opacity = 0.55 };
        var crossPen = new Pen(lineBrush, 1) { DashStyle = new DashStyle([2, 3], 0) };
        dc.DrawLine(crossPen, new Point(px, plot.Top), new Point(px, plot.Bottom));
        foreach (var (series, value, _) in rows)
        {
            bool rightAxis = series.RightAxis;
            double min = rightAxis ? rightMin : leftMin;
            double max = rightAxis ? rightMax : leftMax;
            double span = Math.Max(1e-9, max - min);
            double py = plot.Bottom - (value - min) / span * plot.Height;
            var markerPen = new Pen(hoverBg, 1.5);
            dc.DrawEllipse(new SolidColorBrush(series.Color), markerPen, new Point(px, Math.Clamp(py, plot.Top, plot.Bottom)), 3.5, 3.5);
        }

        // Opaque tooltip card (no blur/transparency so it stays readable and cheap to draw).
        var timeText = new FormattedText(hp.Timestamp.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            CultureInfo.CurrentCulture, FlowDirection.LeftToRight, boldTypeface, 11.5, primary, dpi);
        const double padX = 10, padY = 8, rowHeight = 18;
        double boxW = Math.Max(timeText.Width, maxRowWidth) + padX * 2;
        double boxH = padY * 2 + timeText.Height + 4 + rows.Count * rowHeight;
        double bx = px + 12;
        if (bx + boxW > plot.Right - 2) bx = px - 12 - boxW;
        if (bx < plot.Left + 2) bx = plot.Left + 2;
        double maxY = Math.Max(plot.Top + 2, plot.Bottom - boxH - 2);
        double by = Math.Clamp(_hoverMouse.Y - boxH / 2, plot.Top + 2, maxY);
        var box = new Rect(bx, by, boxW, boxH);
        dc.DrawRoundedRectangle(hoverBg, new Pen(borderBrush, 1), box, 6, 6);
        dc.DrawText(timeText, new Point(bx + padX, by + padY));

        double rowY = by + padY + timeText.Height + 4;
        foreach (var (series, _, formatted) in rows)
        {
            dc.DrawEllipse(new SolidColorBrush(series.Color), null, new Point(bx + padX + 4, rowY + rowHeight / 2), 3.5, 3.5);
            var nameText = new FormattedText(series.Name, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 11.5, secondary, dpi);
            dc.DrawText(nameText, new Point(bx + padX + 14, rowY + 1));
            dc.DrawText(formatted, new Point(bx + boxW - padX - formatted.Width, rowY + 1));
            rowY += rowHeight;
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!_hasPlot) return;
        if (e.ClickCount == 2)
        {
            ResetZoom();
            e.Handled = true;
            return;
        }
        var p = e.GetPosition(this);
        if (!_plot.Contains(p)) return;
        _dragging = true;
        _dragStart = _dragEnd = TimeAtX(p.X);
        _hoverTime = null;
        CaptureMouse();
        Cursor = Cursors.Cross;
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_hasPlot) return;
        var p = e.GetPosition(this);
        if (_dragging)
        {
            _dragEnd = TimeAtX(Math.Clamp(p.X, _plot.Left, _plot.Right));
            InvalidateVisual();
            return;
        }
        if (!_plot.Contains(p))
        {
            Cursor = Cursors.Arrow;
            ClearHover();
            return;
        }
        Cursor = Cursors.Cross;
        DateTime? nearest = FindNearestPointTime(TimeAtX(p.X));
        if (nearest != _hoverTime || Math.Abs(p.Y - _hoverMouse.Y) >= 3)
        {
            _hoverTime = nearest;
            _hoverMouse = p;
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_dragging) return;
        _dragging = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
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
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_dragging) return;
        Cursor = Cursors.Arrow;
        ClearHover();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_dragging)
        {
            _dragging = false;
            InvalidateVisual();
        }
    }

    private void ClearHover()
    {
        if (!_hoverTime.HasValue) return;
        _hoverTime = null;
        InvalidateVisual();
    }

    private DateTime TimeAtX(double x)
    {
        double fraction = Math.Clamp((x - _plot.Left) / Math.Max(1, _plot.Width), 0, 1);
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

    private static double MeasureLabelWidth(string text, Typeface typeface, double fontSize, double dpi) =>
        new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, fontSize, Brushes.Black, dpi).Width;

    private static double MeasureLabelHeight(string text, Typeface typeface, double fontSize, double dpi) =>
        new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, fontSize, Brushes.Black, dpi).Height;

    private static void DrawLabel(DrawingContext dc, string text, double x, double y, Brush brush, Typeface typeface,
        double fontSize, double dpi, TextAlignment alignment, double anchorX)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, fontSize, brush, dpi);
        double drawX = alignment switch
        {
            TextAlignment.Right => anchorX - formatted.Width,
            TextAlignment.Center => anchorX - formatted.Width / 2,
            _ => anchorX,
        };
        dc.DrawText(formatted, new Point(drawX, y));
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
