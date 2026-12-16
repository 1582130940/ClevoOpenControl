// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Illustrated keyboard deck that previews the selected lighting effect, color, brightness
/// and speed. Purely visual (no hardware access). Keycaps are blank blocks, inspired by the
/// Lenovo Legion Toolkit keyboard preview, with larger spacing and no printed legends.
/// </summary>
public sealed class KeyboardLightingPreview : FrameworkElement
{
    private sealed record KeyDef(double X, double Y, double W, double H, int Row);

    private static readonly KeyDef[][] Rows =
    [
        // Row 0: Esc + F1..F12 + Del (function row slightly narrower keys)
        BuildRow([1.0, .. Enumerable.Repeat(0.88, 12), 1.0], 0),
        BuildRow([1.0, .. Enumerable.Repeat(1.0, 10), 1.0, 1.0, 2.0], 1),
        BuildRow([1.5, .. Enumerable.Repeat(1.0, 10), 1.0, 1.0, 1.5], 2),
        BuildRow([1.85, .. Enumerable.Repeat(1.0, 9), 1.0, 1.0, 2.15], 3),
        BuildRow([2.3, .. Enumerable.Repeat(1.0, 7), 1.0, 1.0, 1.0, 2.3], 4),
        BuildRow([1.3, 1.05, 1.15, 1.15, 6.2, 1.15, 1.3, 0.9, 0.9, 0.9], 5),
    ];

    private static readonly double[] RowUnits = Rows.Select(r => r.Sum(k => k.W)).ToArray();

    private readonly DispatcherTimer _timer;
    private double _phase;

    public KeyboardEffect PreviewEffect { get; set; } = KeyboardEffect.Wave;
    public int ColorRgb { get; set; } = 0x0000FF;
    public int Brightness { get; set; } = 4;
    public int Speed { get; set; } = 1;
    public bool IsPerKey { get; set; } = true;
    public bool RandomVariant { get; set; }

    public KeyboardLightingPreview()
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
    }

    public void UpdatePreview(KeyboardEffect effect, int colorRgb, int brightness, int speed, bool perKey, bool randomVariant)
    {
        PreviewEffect = effect;
        ColorRgb = colorRgb;
        Brightness = Math.Clamp(brightness, 0, 4);
        Speed = Math.Clamp(speed, 1, 3);
        IsPerKey = perKey;
        RandomVariant = randomVariant;
        InvalidateVisual();
    }

    private static KeyDef[] BuildRow(double[] widths, int row)
    {
        var keys = new KeyDef[widths.Length];
        double x = 0;
        for (int i = 0; i < widths.Length; i++)
        {
            keys[i] = new KeyDef(x, row, widths[i], 1.0, row);
            x += widths[i];
        }
        return keys;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 20 || h < 20) return;

        var deckRect = new Rect(0, 0, w, h);
        var deckBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0),
            EndPoint = new Point(0.5, 1),
            GradientStops =
            {
                new GradientStop(Color.FromRgb(0x21, 0x24, 0x2B), 0),
                new GradientStop(Color.FromRgb(0x15, 0x17, 0x1C), 1),
            },
        };
        dc.DrawRoundedRectangle(deckBrush, new Pen(new SolidColorBrush(Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF)), 1), deckRect, 12, 12);

        double padX = Math.Max(12, w * 0.034);
        double padY = Math.Max(12, h * 0.075);
        double availW = w - padX * 2;
        double availH = h - padY * 2;
        double gapX = Math.Max(3.0, w * 0.0085);
        double gapY = Math.Max(5.0, h * 0.026);
        double rowH = (availH - gapY * (Rows.Length - 1)) / Rows.Length;
        if (rowH <= 4) return;

        double time = _phase * (0.65 + 0.35 * Speed);
        bool lit = Brightness > 0;
        double brightnessScale = Brightness / 4.0;
        Color baseColor = ColorFromRgb(ColorRgb);
        Color deckDim = Color.FromRgb(0x27, 0x2B, 0x33);

        double top = padY;
        for (int r = 0; r < Rows.Length; r++)
        {
            var row = Rows[r];
            double totalUnits = RowUnits[r];
            double unitW = (availW - gapX * (row.Length - 1)) / totalUnits;
            double x = padX;
            double rowHFactor = r == 0 ? 0.86 : 1.0;
            double kh = rowH * rowHFactor;
            double y = top + (rowH - kh) * 0.5;
            for (int i = 0; i < row.Length; i++)
            {
                var key = row[i];
                double kw = Math.Max(3, unitW * key.W);
                var rect = new Rect(x, y, kw, kh);
                double xNorm = Math.Clamp((x + kw * 0.5 - padX) / Math.Max(1, availW), 0, 1);
                double yNorm = Rows.Length > 1 ? r / (double)(Rows.Length - 1) : 0;
                int keyIndex = r * 16 + i;
                int zone = Math.Min(3, (int)(xNorm * 4));
                Color litColor = EvaluateColor(keyIndex, zone, xNorm, yNorm, time, baseColor, out double intensity);
                intensity = Math.Clamp(intensity, 0, 1);
                if (!lit) intensity = 0;

                double radius = Math.Min(7, kh * 0.22);
                // Glow rim under the keycap.
                if (intensity > 0.04)
                {
                    var glowRect = new Rect(rect.X - 2, rect.Y - 1.5, rect.Width + 4, rect.Height + 4);
                    var glow = Color.FromArgb((byte)(58 * intensity), litColor.R, litColor.G, litColor.B);
                    dc.DrawRoundedRectangle(new SolidColorBrush(glow), null, glowRect, radius + 2, radius + 2);
                }
                // Key bevel (lower shadow edge).
                var bevelRect = new Rect(rect.X + 0.5, rect.Y + 2.5, rect.Width - 1, rect.Height - 2);
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x0D, 0x0F, 0x13)), null, bevelRect, radius, radius);

                Color faceBase = intensity > 0.02 ? Blend(deckDim, litColor, 0.26 + 0.70 * intensity) : deckDim;
                if (lit) faceBase = ScaleValue(faceBase, 0.78 + 0.22 * brightnessScale);
                var faceRect = new Rect(rect.X + 0.5, rect.Y + 0.5, rect.Width - 1, rect.Height - 3.5);
                var faceBrush = new LinearGradientBrush
                {
                    StartPoint = new Point(0.5, 0),
                    EndPoint = new Point(0.5, 1),
                    GradientStops =
                    {
                        new GradientStop(Lighten(faceBase, 0.16), 0),
                        new GradientStop(faceBase, 0.52),
                        new GradientStop(Darken(faceBase, 0.18), 1),
                    },
                };
                Color border = intensity > 0.02
                    ? Color.FromArgb((byte)Math.Clamp(70 + 150 * intensity, 0, 255), litColor.R, litColor.G, litColor.B)
                    : Color.FromRgb(0x3A, 0x3F, 0x49);
                dc.DrawRoundedRectangle(faceBrush, new Pen(new SolidColorBrush(border), 1), faceRect, radius, radius);
                x += kw + gapX;
            }
            top += rowH + gapY;
        }
    }

    private Color EvaluateColor(int index, int zone, double xNorm, double yNorm, double time, Color baseColor, out double intensity)
    {
        double bright = Brightness <= 0 ? 0 : 0.35 + 0.65 * (Brightness / 4.0);
        int effIndex = IsPerKey ? index : 4096 + zone;
        double effX = IsPerKey ? xNorm : (zone + 0.5) / 4.0;

        switch (PreviewEffect)
        {
            case KeyboardEffect.Wave:
                intensity = bright;
                return Hsv((effX * 250 + time * 95) % 360, 0.82, 1.0);
            case KeyboardEffect.Breathe:
            {
                double pulse = 0.5 + 0.5 * Math.Sin(time * 2.4);
                intensity = bright * (0.30 + 0.70 * pulse);
                return RandomVariant ? Hsv((time * 45 + effX * 180) % 360, 0.82, 1.0) : baseColor;
            }
            case KeyboardEffect.Scan:
            {
                double band = (time * 0.42) % 1.25 - 0.12;
                double d = Math.Abs(effX - band);
                double bandIntensity = 0.16 + 0.84 * Math.Exp(-(d * d) / 0.012);
                intensity = bright * bandIntensity;
                return baseColor;
            }
            case KeyboardEffect.Blink:
            {
                double phase = (time * 1.55) % 1.0;
                bool on = phase < 0.52;
                intensity = on ? bright : 0.06;
                if (!on) return baseColor;
                return RandomVariant ? Hsv(Hash(effIndex, (int)(time * 1.25)) * 360, 0.84, 1.0) : baseColor;
            }
            case KeyboardEffect.Random:
            {
                int tick = (int)(time * 1.4);
                intensity = bright;
                return Hsv(Hash(effIndex, tick) * 360, 0.82, 1.0);
            }
            case KeyboardEffect.Ripple:
            {
                double dx = effX - 0.5;
                double dy = yNorm - 0.4;
                double dist = Math.Sqrt(dx * dx * 1.5 + dy * dy * 2.4);
                double wave = 0.5 + 0.5 * Math.Sin(dist * 18 - time * 4.4);
                intensity = bright * (0.20 + 0.80 * wave);
                return RandomVariant ? Hsv((dist * 260 + time * 55) % 360, 0.82, 1.0) : baseColor;
            }
            case KeyboardEffect.Snake:
            {
                double head = (time * 3.1) % Math.Max(1, IsPerKey ? 96 : 4);
                double delta = ((head - (IsPerKey ? index : zone)) % (IsPerKey ? 96 : 4) + (IsPerKey ? 96 : 4)) % (IsPerKey ? 96 : 4);
                double tail = Math.Max(0, 1.0 - delta / (IsPerKey ? 11.0 : 2.6));
                intensity = bright * (0.10 + 0.90 * tail * tail);
                return baseColor;
            }
            case KeyboardEffect.Fn:
            {
                bool isFn = index == 81; // row 5, key 1 = Fn
                intensity = isFn ? bright : bright * 0.12;
                return isFn ? baseColor : Color.FromRgb(0x55, 0x5B, 0x66);
            }
            case KeyboardEffect.FadeInOut:
            {
                double fade = 0.5 + 0.5 * Math.Sin(time * 2.0);
                intensity = bright * (0.20 + 0.80 * fade);
                return RandomVariant ? Hsv((time * 40 + effX * 90) % 360, 0.80, 1.0) : baseColor;
            }
            default:
                intensity = bright;
                return baseColor;
        }
    }

    private static Color ColorFromRgb(int rgb) =>
        Color.FromRgb((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));

    private static double Hash(int a, int b)
    {
        uint h = (uint)(a * 374761393 + b * 668265263);
        h = (h ^ (h >> 13)) * 1274126177u;
        uint mixed = h ^ (h >> 16);
        return (mixed & 0xFFFF) / 65535.0;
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

    private static Color Lighten(Color c, double amount) => Blend(c, Colors.White, amount);
    private static Color Darken(Color c, double amount) => Blend(c, Colors.Black, amount);
    private static Color ScaleValue(Color c, double factor) =>
        Color.FromRgb((byte)Math.Clamp(c.R * factor, 0, 255), (byte)Math.Clamp(c.G * factor, 0, 255), (byte)Math.Clamp(c.B * factor, 0, 255));
}
