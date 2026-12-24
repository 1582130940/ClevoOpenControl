// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using Windows.Foundation;
using Windows.UI;

namespace ClevoOpenControl.Controls;

/// <summary>The seven swatches in light-bar palette ID order, shared by the picker and preview.</summary>
public static class LightBarPalette
{
    public static ReadOnlySpan<int> Colors => [0xFF0000, 0xFFFF00, 0x80FF00, 0x00FF00, 0x00FFFF, 0x0000FF, 0x8000FF];

    // Preview timing only. Breathe has no HID color parameter. Start at a visible peak and
    // change the whole strip to the next swatch at the dark point between pulses.
    internal const double BreathPeriod = 2 * Math.PI / 2.4;
    internal static (int Rgb, double Intensity) Breathe(double time)
    {
        double cycle = time / BreathPeriod + 0.5;
        double step = Math.Floor(cycle);
        return (Colors[(int)(step % Colors.Length)], 0.5 - 0.5 * Math.Cos((cycle - step) * 2 * Math.PI));
    }
}

/// <summary>
/// Segmented light-bar illustration modeled after the Control Center LightStripArtwork:
/// 12 rounded LED segments inside a dark recess and a machined metal housing (400x28 viewBox).
/// Shows a static snapshot of the selected effect, color, brightness and speed without touching
/// hardware or running a UI-thread animation timer.
/// </summary>
public sealed class LightBarPreview : Grid
{
    private const int SegmentCount = 12;

    private sealed class SegmentVisual
    {
        public Rectangle Glow { get; init; } = null!;
        public Rectangle Fill { get; init; } = null!;
        public Rectangle Highlight { get; init; } = null!;
        public Color LastFill { get; set; } = Color.FromArgb(0, 0, 0, 0);
        public Color LastGlow { get; set; } = Color.FromArgb(0, 0, 0, 0);
        public Color LastHighlight { get; set; } = Color.FromArgb(0, 0, 0, 0);
        public bool GlowVisible { get; set; }
        public bool HighlightVisible { get; set; }
    }

    private readonly LinearGradientBrush _darkHousing = CreateHousing(true);
    private readonly LinearGradientBrush _lightHousing = CreateHousing(false);
    private readonly Canvas _canvas = new() { IsHitTestVisible = false };
    private readonly Rectangle _shadow = new();
    private readonly Rectangle _housing = new();
    private readonly Rectangle _recess = new();
    private readonly SegmentVisual[] _segments = new SegmentVisual[SegmentCount];
    private double _layoutWidth = -1, _layoutHeight = -1;

    private LightBarEffect _previewEffect = LightBarEffect.Static;
    private int _colorRgb = 0x0000FF;
    private int _brightness = 2;
    private int _speed = 2;

    public LightBarEffect PreviewEffect
    {
        get => _previewEffect;
        set
        {
            if (_previewEffect == value) return;
            _previewEffect = value;
            OnVisualStateChanged();
        }
    }

    public int ColorRgb
    {
        get => _colorRgb;
        set
        {
            if (_colorRgb == value) return;
            _colorRgb = value;
            OnVisualStateChanged();
        }
    }

    public int Brightness
    {
        get => _brightness;
        set
        {
            if (_brightness == value) return;
            _brightness = value;
            OnVisualStateChanged();
        }
    }

    public int Speed
    {
        get => _speed;
        set
        {
            if (_speed == value) return;
            _speed = value;
            OnVisualStateChanged();
        }
    }

    public LightBarPreview()
    {
        Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        Height = 58;
        _canvas.HorizontalAlignment = HorizontalAlignment.Stretch;
        _canvas.VerticalAlignment = VerticalAlignment.Stretch;
        Children.Add(_canvas);
        _canvas.Children.Add(_shadow);
        _canvas.Children.Add(_housing);
        _canvas.Children.Add(_recess);
        for (int i = 0; i < SegmentCount; i++)
        {
            var glow = new Rectangle { IsHitTestVisible = false };
            var fill = new Rectangle { IsHitTestVisible = false };
            var highlight = new Rectangle { IsHitTestVisible = false };
            _segments[i] = new SegmentVisual { Glow = glow, Fill = fill, Highlight = highlight };
            _canvas.Children.Add(glow);
            _canvas.Children.Add(fill);
            _canvas.Children.Add(highlight);
        }

        SizeChanged += (_, _) =>
        {
            UpdateClip();
            UpdateVisuals();
        };
        ActualThemeChanged += (_, _) => UpdateVisuals();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private static LinearGradientBrush CreateHousing(bool dark)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.35, 0),
            EndPoint = new Point(0.55, 1),
        };
        if (dark)
        {
            brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0x8A, 0x90, 0x9B), Offset = 0 });
            brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0x4A, 0x50, 0x5A), Offset = 0.55 });
            brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0x2A, 0x2E, 0x36), Offset = 1 });
        }
        else
        {
            brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0xFB, 0xFC, 0xFD), Offset = 0 });
            brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0xDC, 0xE1, 0xE8), Offset = 0.55 });
            brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0xB9, 0xC1, 0xCD), Offset = 1 });
        }
        return brush;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ThemeService.ThemeApplied -= OnThemeApplied;
        ThemeService.ThemeApplied += OnThemeApplied;
        UpdateVisuals();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => ThemeService.ThemeApplied -= OnThemeApplied;

    private void OnThemeApplied(object? sender, EventArgs e) => UiThread.Post(() =>
    {
        _layoutWidth = -1;
        UpdateVisuals();
    });

    private void UpdateClip()
    {
        double w = ActualWidth, h = ActualHeight;
        Clip = w > 0 && h > 0 ? new RectangleGeometry { Rect = new Rect(0, 0, w, h) } : null;
    }

    private void OnVisualStateChanged() => UpdateVisuals();

    public void UpdatePreview(LightBarEffect effect, int colorRgb, int brightness, int speed)
    {
        _previewEffect = effect;
        _colorRgb = colorRgb;
        _brightness = Math.Clamp(brightness, 0, 4);
        _speed = Math.Clamp(speed, 1, 3);
        UpdateVisuals();
    }

    private void UpdateVisuals()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 30 || h < 16)
        {
            _canvas.Visibility = Visibility.Collapsed;
            return;
        }
        _canvas.Visibility = Visibility.Visible;

        // Fit the 400x28 artwork to the available area, preserving its aspect ratio.
        double scale = Math.Min(w / 404.0, h / 34.0);
        double artW = 400 * scale, artH = 28 * scale;
        double ox = (w - artW) / 2, oy = (h - artH) / 2;
        Rect R(double x, double y, double rw, double rh) => new(ox + x * scale, oy + y * scale, rw * scale, rh * scale);

        bool dark = IsDarkTheme();
        Color shadowColor = dark ? Color.FromArgb(255, 0x0B, 0x0C, 0x0F) : Color.FromArgb(40, 0, 0, 0);
        Color recessColor = dark ? Color.FromArgb(255, 0x08, 0x09, 0x0C) : Color.FromArgb(255, 0x3B, 0x43, 0x50);
        Color emptySegment = dark ? Color.FromArgb(255, 0x1B, 0x1E, 0x24) : Color.FromArgb(255, 0x59, 0x62, 0x70);
        Color segmentBase = dark ? Color.FromArgb(255, 0x15, 0x18, 0x1E) : Color.FromArgb(255, 0x2B, 0x31, 0x3C);
        const double segmentWidth = 386.0 / SegmentCount;
        bool layoutChanged = Math.Abs(w - _layoutWidth) > 0.01 || Math.Abs(h - _layoutHeight) > 0.01;
        if (layoutChanged)
        {
            _layoutWidth = w;
            _layoutHeight = h;
            // Shadow edge under the housing.
            Place(_shadow, R(1, 5, 398, 21), 8 * scale, 8 * scale);
            // Metal housing (gradients are created once, not every frame).
            Place(_housing, R(1, 2, 398, 21), 8 * scale, 8 * scale);
            // LED recess.
            Place(_recess, R(5, 6, 390, 12), 5 * scale, 5 * scale);
            for (int i = 0; i < SegmentCount; i++)
            {
                Place(_segments[i].Glow, R(5.5 + i * segmentWidth, 5.5, segmentWidth, 13), 6 * scale, 6 * scale);
                Place(_segments[i].Fill, R(7 + i * segmentWidth, 7, segmentWidth - 3, 10), 4 * scale, 4 * scale);
                Place(_segments[i].Highlight, R(8 + i * segmentWidth, 8, segmentWidth - 5, 2.6), 1.3 * scale, 1.3 * scale);
            }
        }
        _shadow.Fill = UiRenderCache.Brush(shadowColor);
        _housing.Fill = dark ? _darkHousing : _lightHousing;
        Color housingBorder = dark ? Color.FromArgb(0x3A, 255, 255, 255) : Color.FromArgb(0x90, 255, 255, 255);
        _housing.Stroke = UiRenderCache.Brush(housingBorder);
        _housing.StrokeThickness = 1;
        _recess.Fill = UiRenderCache.Brush(recessColor);

        // Deterministic snapshot phase: the speed slider still changes the visible pattern
        // without running a continuous UI-thread frame timer.
        double time = (_speed - 1) * 0.35;
        double brightness = _brightness <= 0 ? 0 : 0.25 + 0.75 * (_brightness / 4.0);
        bool breathing = _previewEffect == LightBarEffect.Breathe;
        var (rgb, pulse) = breathing
            ? LightBarPalette.Breathe(time)
            : (_colorRgb, 1.0);
        Color baseColor = ColorFromRgb(rgb);
        for (int i = 0; i < SegmentCount; i++)
        {
            double xNorm = i / (double)(SegmentCount - 1);
            double intensity = pulse;
            Color color = breathing ? baseColor : Evaluate(i, xNorm, time, baseColor, out intensity);
            intensity = Math.Clamp(intensity, 0, 1) * brightness;
            var segment = _segments[i];
            if (intensity > 0.04)
            {
                var glow = UiRenderCache.Quantize(Color.FromArgb(
                    (byte)Math.Clamp(64 * intensity, 0, 255), color.R, color.G, color.B));
                if (!segment.GlowVisible)
                {
                    segment.Glow.Visibility = Visibility.Visible;
                    segment.GlowVisible = true;
                }
                if (glow != segment.LastGlow)
                {
                    segment.Glow.Fill = UiRenderCache.Brush(glow);
                    segment.LastGlow = glow;
                }
            }
            else if (segment.GlowVisible)
            {
                segment.Glow.Visibility = Visibility.Collapsed;
                segment.GlowVisible = false;
            }
            Color fill = UiRenderCache.Quantize(_brightness <= 0
                ? emptySegment
                : Blend(segmentBase, color, breathing ? intensity : 0.20 + 0.80 * intensity));
            if (fill != segment.LastFill)
            {
                segment.Fill.Fill = UiRenderCache.Brush(fill);
                segment.LastFill = fill;
            }
            if (intensity > 0.12)
            {
                var highlight = UiRenderCache.Quantize(Color.FromArgb(
                    (byte)Math.Clamp(70 * intensity, 0, 255), 255, 255, 255));
                if (!segment.HighlightVisible)
                {
                    segment.Highlight.Visibility = Visibility.Visible;
                    segment.HighlightVisible = true;
                }
                if (highlight != segment.LastHighlight)
                {
                    segment.Highlight.Fill = UiRenderCache.Brush(highlight);
                    segment.LastHighlight = highlight;
                }
            }
            else if (segment.HighlightVisible)
            {
                segment.Highlight.Visibility = Visibility.Collapsed;
                segment.HighlightVisible = false;
            }
        }
    }

    private Color Evaluate(int index, double xNorm, double time, Color baseColor, out double intensity)
    {
        switch (_previewEffect)
        {
            case LightBarEffect.Wave:
                {
                    double wave = 0.5 + 0.5 * Math.Sin(xNorm * 9 - time * 3.2);
                    intensity = 0.22 + 0.78 * wave;
                    return ShiftHue(baseColor, xNorm * 70 + time * 35);
                }
            case LightBarEffect.Random:
                {
                    int tick = (int)(time * 1.4);
                    intensity = 0.85;
                    return Hsv(Hash(index, tick) * 360, 0.86, 1.0);
                }
            case LightBarEffect.Scan:
                {
                    double band = (time * 0.5) % 1.3 - 0.15;
                    double d = Math.Abs(xNorm - band);
                    intensity = 0.12 + 0.88 * Math.Exp(-(d * d) / 0.012);
                    return baseColor;
                }
            case LightBarEffect.Color:
                intensity = 0.9;
                return Hsv((xNorm * 300 + time * 80) % 360, 0.86, 1.0);
            default:
                intensity = 0.95;
                return baseColor;
        }
    }

    private static Color ColorFromRgb(int rgb) =>
        Color.FromArgb(255, (byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));

    private static Color ShiftHue(Color color, double degrees)
    {
        double max = Math.Max(color.R, Math.Max(color.G, color.B)) / 255.0;
        double min = Math.Min(color.R, Math.Min(color.G, color.B)) / 255.0;
        double delta = max - min;
        if (delta < 0.001) return color;
        double hue;
        if (max == color.R / 255.0) hue = 60 * (((color.G - color.B) / 255.0 / delta) % 6);
        else if (max == color.G / 255.0) hue = 60 * (((color.B - color.R) / 255.0 / delta) + 2);
        else hue = 60 * (((color.R - color.G) / 255.0 / delta) + 4);
        double sat = max <= 0 ? 0 : delta / max;
        return Hsv(hue + degrees, sat, max);
    }

    private static double Hash(int a, int b)
    {
        uint h = (uint)(a * 374761393 + b * 668265263);
        h = (h ^ (h >> 13)) * 1274126177u;
        return ((h ^ (h >> 16)) & 0xFFFF) / 65535.0;
    }

    private static Color Hsv(double hue, double saturation, double value)
    {
        hue = ((hue % 360) + 360) % 360;
        double c = value * saturation;
        double x = c * (1 - Math.Abs((hue / 60.0) % 2 - 1));
        double m = value - c;
        double r, g, b;
        if (hue < 60) { r = c; g = x; b = 0; }
        else if (hue < 120) { r = x; g = c; b = 0; }
        else if (hue < 180) { r = 0; g = c; b = x; }
        else if (hue < 240) { r = 0; g = x; b = c; }
        else if (hue < 300) { r = x; g = 0; b = c; }
        else { r = c; g = 0; b = x; }
        return Color.FromArgb(255,
            (byte)Math.Clamp((r + m) * 255, 0, 255),
            (byte)Math.Clamp((g + m) * 255, 0, 255),
            (byte)Math.Clamp((b + m) * 255, 0, 255));
    }

    private static Color Blend(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromArgb(255,
            (byte)(a.R + (b.R - a.R) * t),
            (byte)(a.G + (b.G - a.G) * t),
            (byte)(a.B + (b.B - a.B) * t));
    }

    private static void Place(Rectangle rectangle, Rect rect, double radiusX, double radiusY)
    {
        Canvas.SetLeft(rectangle, rect.X);
        Canvas.SetTop(rectangle, rect.Y);
        rectangle.Width = Math.Max(0, rect.Width);
        rectangle.Height = Math.Max(0, rect.Height);
        rectangle.RadiusX = Math.Max(0, radiusX);
        rectangle.RadiusY = Math.Max(0, radiusY);
    }

    private bool IsDarkTheme()
    {
        try
        {
            if (Application.Current is not null) return ThemeResources.IsDark(this);
        }
        catch { }
        try
        {
            if (ActualTheme != ElementTheme.Default) return ActualTheme == ElementTheme.Dark;
            if (ThemeResources.TryResource("ApplicationBackgroundBrush", out Brush background) &&
                background is SolidColorBrush brush)
            {
                Color c = brush.Color;
                return (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) < 128;
            }
        }
        catch { }
        return false;
    }
}
