// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Windows;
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
}

/// <summary>
/// Lightweight multi-series line chart for recent telemetry trends. Draws with WPF primitives,
/// supports an optional right-side axis (for example °C on the left and RPM on the right)
/// and repaints when the application theme changes.
/// </summary>
public sealed class TrendChart : FrameworkElement
{
    private IReadOnlyList<TrendPoint> _points = Array.Empty<TrendPoint>();
    private IReadOnlyList<TrendSeries> _series = Array.Empty<TrendSeries>();
    private int _rangeMinutes = 60;

    public string LeftUnit { get; set; } = string.Empty;
    public string RightUnit { get; set; } = string.Empty;
    public bool LeftZeroBased { get; set; } = true;
    public bool RightZeroBased { get; set; } = true;
    public double? LeftFixedMin { get; set; }
    public double? LeftFixedMax { get; set; }
    public double? RightFixedMin { get; set; }
    public double? RightFixedMax { get; set; }
    public string EmptyText { get; set; } = string.Empty;

    public TrendChart()
    {
        Loaded += (_, _) => ThemeService.ThemeApplied += OnThemeApplied;
        Unloaded += (_, _) => ThemeService.ThemeApplied -= OnThemeApplied;
    }

    private void OnThemeApplied(object? sender, EventArgs e) => InvalidateVisual();

    public void SetData(IReadOnlyList<TrendPoint> points, IReadOnlyList<TrendSeries> series, int rangeMinutes)
    {
        _points = points;
        _series = series;
        _rangeMinutes = Math.Clamp(rangeMinutes, 1, 180);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 120 || h < 70) return;

        var secondary = TryFindResource("TextFillColorSecondaryBrush") as Brush
                        ?? new SolidColorBrush(Color.FromArgb(200, 128, 128, 128));
        var gridBrush = TryFindResource("TextFillColorTertiaryBrush") as Brush
                        ?? new SolidColorBrush(Color.FromArgb(60, 128, 128, 128));
        var fontFamily = TryFindResource("AppFontFamily") as FontFamily ?? new FontFamily("Segoe UI");
        var typeface = new Typeface(fontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        bool hasRight = _series.Any(s => s.RightAxis);
        double left = 44, right = hasRight ? 46 : 10, top = 8, bottom = 24;
        var plot = new Rect(left, top, Math.Max(1, w - left - right), Math.Max(1, h - top - bottom));
        if (plot.Width < 30 || plot.Height < 30) return;

        DateTime windowEnd = DateTime.Now;
        if (_points.Count > 0 && _points[^1].Timestamp > windowEnd) windowEnd = _points[^1].Timestamp;
        DateTime windowStart = windowEnd.AddMinutes(-_rangeMinutes);
        double totalSeconds = Math.Max(1, (windowEnd - windowStart).TotalSeconds);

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
                double x = (point.Timestamp - windowStart).TotalSeconds / totalSeconds;
                list.Add((x, value.Value));
                (series.RightAxis ? rightValues : leftValues).Add(value.Value);
            }
            seriesValues[series] = list;
        }

        var (leftMin, leftMax) = ComputeBounds(leftValues, LeftZeroBased, LeftFixedMin, LeftFixedMax);
        var (rightMin, rightMax) = ComputeBounds(rightValues, RightZeroBased, RightFixedMin, RightFixedMax);

        // Horizontal grid and axis labels.
        var gridPen = new Pen(gridBrush, 1) { DashStyle = new DashStyle([3, 4], 0) };
        const int divisions = 4;
        for (int i = 0; i <= divisions; i++)
        {
            double fraction = i / (double)divisions;
            double y = plot.Top + plot.Height * fraction;
            dc.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));

            double leftValue = leftMax - (leftMax - leftMin) * fraction;
            DrawLabel(dc, FormatAxis(leftValue) + LeftUnit, plot.Left - 6, y - 7, secondary, typeface, 10.5, dpi, TextAlignment.Right, plot.Left - 6);
            if (hasRight)
            {
                double rightValue = rightMax - (rightMax - rightMin) * fraction;
                DrawLabel(dc, FormatAxis(rightValue) + RightUnit, plot.Right + 6, y - 7, secondary, typeface, 10.5, dpi, TextAlignment.Left, plot.Right + 6);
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
            DateTime labelTime = windowStart.AddSeconds(totalSeconds * fraction);
            string label = labelTime.ToString("HH:mm", CultureInfo.InvariantCulture);
            DrawLabel(dc, label, x, plot.Bottom + 5, secondary, typeface, 10.5, dpi, TextAlignment.Center, x);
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
                    double timeSeconds = xv * totalSeconds;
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
        dc.Pop();

        if (visible.Count == 0 && !string.IsNullOrWhiteSpace(EmptyText))
        {
            DrawLabel(dc, EmptyText, plot.Left + plot.Width / 2, plot.Top + plot.Height / 2 - 7,
                secondary, typeface, 12, dpi, TextAlignment.Center, plot.Left + plot.Width / 2);
        }
    }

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
