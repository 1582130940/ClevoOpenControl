// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Segmented light-bar illustration modeled after the Control Center light-bar artwork.
/// Animates the selected effect, color, brightness and speed without touching hardware.
/// </summary>
public sealed class LightBarPreview : FrameworkElement
{
    private const int SegmentCount = 14;
    private readonly DispatcherTimer _timer;
    private double _phase;

    public LightBarEffect PreviewEffect { get; set; } = LightBarEffect.Static;
    public int ColorRgb { get; set; } = 0x0000FF;
    public int Brightness { get; set; } = 4;
    public int Speed { get; set; } = 1;

    public LightBarPreview()
    {
        SnapsToDevicePixels = true;
        ClipToBounds = true;
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(40) };
        _timer.Tick += (_, _) =>
        {
            _phase += 0.04;
            InvalidateVisual();
        };
        Loaded += (_, _) => { if (!_timer.IsEnabled) _timer.Start(); };
        Unloaded += (_, _) => _timer.Stop();
        Height = 54;
    }

    public void UpdatePreview(LightBarEffect effect, int colorRgb, int brightness, int speed)
    {
        PreviewEffect = effect;
        ColorRgb = colorRgb;
        Brightness = Math.Clamp(brightness, 0, 4);
        Speed = Math.Clamp(speed, 1, 3);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 30 || h < 20) return;

        // Metal housing with rounded ends.
        double barW = w - 8;
        double barH = Math.Min(24, h - 14);
        double barX = 4;
        double barY = (h - barH) / 2 + 2;
        var housing = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops =
            {
                new GradientStop(Color.FromRgb(0x5C, 0x62, 0x6D), 0),
                new GradientStop(Color.FromRgb(0x2C, 0x30, 0x38), 0.55),
                new GradientStop(Color.FromRgb(0x1B, 0x1E, 0x24), 1),
            },
        };
        dc.DrawRoundedRectangle(housing, new Pen(new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), 1),
            new Rect(barX, barY, barW, barH), barH / 2, barH / 2);

        // Dark recess where the LEDs sit.
        var recess = new Rect(barX + 5, barY + 4, barW - 10, barH - 8);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x07, 0x08, 0x0B)), null, recess, (barH - 8) / 2, (barH - 8) / 2);

        double gap = 3.0;
        double segW = (recess.Width - gap * (SegmentCount - 1) - 2) / SegmentCount;
        double segH = recess.Height - 2;
        if (segW <= 1) return;
        double time = _phase * (0.65 + 0.35 * Speed);
        double bright = Brightness <= 0 ? 0 : 0.30 + 0.70 * (Brightness / 4.0);
        Color baseColor = ColorFromRgb(ColorRgb);

        for (int i = 0; i < SegmentCount; i++)
        {
            double xNorm = i / (double)(SegmentCount - 1);
            Color color = Evaluate(i, xNorm, time, baseColor, out double intensity);
            intensity = Math.Clamp(intensity, 0, 1) * bright;
            var rect = new Rect(recess.X + 1 + i * (segW + gap), recess.Y + 1, segW, segH);
            if (intensity > 0.04)
            {
                var glowRect = new Rect(rect.X - 2, rect.Y - 2, rect.Width + 4, rect.Height + 4);
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb((byte)(64 * intensity), color.R, color.G, color.B)),
                    null, glowRect, segH / 2 + 2, segH / 2 + 2);
            }
            Color lit = Blend(Color.FromRgb(0x1A, 0x1D, 0x23), color, 0.25 + 0.75 * intensity);
            dc.DrawRoundedRectangle(new SolidColorBrush(lit), null, rect, segH / 2, segH / 2);
            if (intensity > 0.15)
            {
                var highlight = new Rect(rect.X + 1, rect.Y + 1, rect.Width - 2, Math.Max(1, rect.Height * 0.28));
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb((byte)(55 * intensity), 0xFF, 0xFF, 0xFF)),
                    null, highlight, highlight.Height / 2, highlight.Height / 2);
            }
        }
    }

    private Color Evaluate(int index, double xNorm, double time, Color baseColor, out double intensity)
    {
        switch (PreviewEffect)
        {
            case LightBarEffect.Breathe:
                intensity = 0.35 + 0.65 * (0.5 + 0.5 * Math.Sin(time * 2.4));
                return baseColor;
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
        Color.FromRgb((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));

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
        return Color.FromRgb((byte)Math.Clamp((r + m) * 255, 0, 255),
            (byte)Math.Clamp((g + m) * 255, 0, 255), (byte)Math.Clamp((b + m) * 255, 0, 255));
    }

    private static Color Blend(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    }
}
