// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using ClevoOpenControl.Services;
using Windows.Foundation;
using Windows.UI;

namespace ClevoOpenControl.Controls;

/// <summary>Large horizontal battery gauge with fill level and optional charging bolt.</summary>
public sealed class BatteryGauge : Grid
{
    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(
        nameof(Level), typeof(double), typeof(BatteryGauge),
        new PropertyMetadata(0.0, OnVisualPropertyChanged));

    public static readonly DependencyProperty ChargingProperty = DependencyProperty.Register(
        nameof(Charging), typeof(bool), typeof(BatteryGauge),
        new PropertyMetadata(false, OnVisualPropertyChanged));

    private readonly Canvas _canvas = new() { IsHitTestVisible = false };
    private readonly Rectangle _cap = new();
    private readonly Rectangle _body = new();
    private readonly Rectangle _fill = new();
    private readonly Polygon _bolt = new() { Stretch = Stretch.None };
    private readonly SolidColorBrush _whiteBrush = new(Color.FromArgb(255, 255, 255, 255));

    public double Level
    {
        get => (double)GetValue(LevelProperty);
        set => SetValue(LevelProperty, Math.Clamp(value, 0, 100));
    }

    public bool Charging
    {
        get => (bool)GetValue(ChargingProperty);
        set => SetValue(ChargingProperty, value);
    }

    public BatteryGauge()
    {
        Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        _canvas.HorizontalAlignment = HorizontalAlignment.Stretch;
        _canvas.VerticalAlignment = VerticalAlignment.Stretch;
        Children.Add(_canvas);
        _canvas.Children.Add(_cap);
        _canvas.Children.Add(_body);
        _canvas.Children.Add(_fill);
        _canvas.Children.Add(_bolt);

        SizeChanged += (_, _) => Refresh();
        ActualThemeChanged += (_, _) => Refresh();
        Loaded += (_, _) =>
        {
            ThemeService.ThemeApplied -= OnThemeApplied;
            ThemeService.ThemeApplied += OnThemeApplied;
            Refresh();
        };
        Unloaded += (_, _) => ThemeService.ThemeApplied -= OnThemeApplied;
    }

    private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((BatteryGauge)d).Refresh();

    private void OnThemeApplied(object? sender, EventArgs e) => UiThread.Post(Refresh);

    private void Refresh()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 20)
        {
            _canvas.Visibility = Visibility.Collapsed;
            return;
        }
        _canvas.Visibility = Visibility.Visible;

        Brush outline = ThemeResources.Brush(this, "TextFillColorSecondaryBrush",
            Color.FromArgb(255, 0x6B, 0x72, 0x80));
        // Semantic battery fill: green while charging, red when low, neutral otherwise.
        Brush fill;
        if (Charging)
            fill = ThemeResources.Brush(this, "SystemFillColorSuccessBrush",
                Color.FromArgb(255, 0x0F, 0x7B, 0x0F));
        else if (Level <= 15)
            fill = ThemeResources.Brush(this, "SystemFillColorCriticalBrush",
                Color.FromArgb(255, 0xC4, 0x2B, 0x1C));
        else
            fill = ThemeResources.PrimaryText(this);

        double capW = Math.Max(5, w * 0.055);
        double capH = h * 0.38;
        double gap = 2;
        double bodyX = 1, bodyY = 1;
        double bodyW = w - capW - gap - 2;
        double bodyH = h - 2;
        double bodyRight = bodyX + bodyW;
        double radius = Math.Min(10, bodyH * 0.22);

        Place(_cap, bodyRight - 1, (h - capH) / 2, capW, capH);
        _cap.Fill = outline;
        _cap.RadiusX = _cap.RadiusY = 2;

        Place(_body, bodyX, bodyY, bodyW, bodyH);
        _body.Fill = ThemeResources.Brush(this, "ControlFillColorSecondaryBrush",
            Color.FromArgb(24, 128, 128, 128));
        _body.Stroke = outline;
        _body.StrokeThickness = 2.2;
        _body.RadiusX = _body.RadiusY = radius;

        double inset = 5;
        double innerX = bodyX + inset, innerY = bodyY + inset;
        double innerW = Math.Max(0, bodyW - inset * 2);
        double innerH = Math.Max(0, bodyH - inset * 2);
        if (innerW > 2 && innerH > 2)
        {
            double fillW = innerW * Math.Clamp(Level / 100.0, 0, 1);
            double innerRadius = Math.Max(2, radius - inset / 2);
            Place(_fill, innerX, innerY, fillW, innerH);
            _fill.Fill = fill;
            _fill.RadiusX = _fill.RadiusY = innerRadius;
            _fill.Visibility = fillW > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        else _fill.Visibility = Visibility.Collapsed;

        if (Charging)
        {
            double cx = bodyX + bodyW * 0.54;
            double cy = bodyY + bodyH * 0.5;
            double s = innerH * 0.34;
            (double X, double Y)[] points =
            [
                (cx + 0.25 * s, cy - 1.0 * s),
                (cx - 0.70 * s, cy + 0.12 * s),
                (cx - 0.08 * s, cy + 0.12 * s),
                (cx - 0.32 * s, cy + 1.0 * s),
                (cx + 0.72 * s, cy - 0.08 * s),
                (cx + 0.10 * s, cy - 0.08 * s),
            ];
            double minX = points.Min(p => p.X);
            double minY = points.Min(p => p.Y);
            double maxX = points.Max(p => p.X);
            double maxY = points.Max(p => p.Y);
            var polygon = new PointCollection();
            var list = (IList<Point>)polygon;
            foreach (var p in points) list.Add(new Point(p.X - minX, p.Y - minY));
            _bolt.Points = polygon;
            Place(_bolt, minX, minY, Math.Max(0.1, maxX - minX), Math.Max(0.1, maxY - minY));
            double fillFraction = (Level / 100.0) * innerW;
            bool overFill = fillFraction >= bodyW * 0.54;
            _bolt.Fill = overFill ? _whiteBrush : fill;
            _bolt.Visibility = Visibility.Visible;
        }
        else _bolt.Visibility = Visibility.Collapsed;
    }

    private static void Place(FrameworkElement element, double x, double y, double width, double height)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        element.Width = Math.Max(0, width);
        element.Height = Math.Max(0, height);
    }
}
