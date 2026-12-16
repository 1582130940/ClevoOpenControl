// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Illustrated keyboard deck that previews the selected lighting effect, color, brightness
/// and speed. Purely visual (no hardware access); keys are laid out to resemble a laptop deck.
/// </summary>
public sealed class KeyboardLightingPreview : FrameworkElement
{
    private sealed record KeyDef(double X, double Y, double W, double H, string Label, int Row);
    private sealed record RowDef(KeyDef[] Keys, double TotalUnits);

    private static readonly RowDef[] Rows = BuildRows();
    private static readonly int KeyCount = Rows.Sum(r => r.Keys.Length);
    private static readonly Typeface LabelTypeface = new(new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI"), FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);

    private readonly DispatcherTimer _timer;
    private readonly Dictionary<string, FormattedText> _labelCache = new();
    private double _phase;
    private int _frame;
    private double _labelPixelsPerDip = 1.0;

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
            _frame++;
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

    private static RowDef[] BuildRows()
    {
        var rows = new List<RowDef>();
        double[] row0 = [1.1, .. Enumerable.Repeat(0.92, 12), 1.15];
        string[] row0Labels = ["Esc", "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12", "Del"];
        rows.Add(BuildRow(row0, row0Labels, 0));

        double[] row1 = [1, .. Enumerable.Repeat(1.0, 10), 1, 1, 2.0];
        string[] row1Labels = ["`", "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "-", "=", "Bksp"];
        rows.Add(BuildRow(row1, row1Labels, 1));

        double[] row2 = [1.5, .. Enumerable.Repeat(1.0, 10), 1, 1, 1.45];
        string[] row2Labels = ["Tab", "Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P", "[", "]", "\\"];
        rows.Add(BuildRow(row2, row2Labels, 2));

        double[] row3 = [1.85, .. Enumerable.Repeat(1.0, 9), 1, 1, 2.15];
        string[] row3Labels = ["Caps", "A", "S", "D", "F", "G", "H", "J", "K", "L", ";", "'", "Enter"];
        rows.Add(BuildRow(row3, row3Labels, 3));

        double[] row4 = [2.3, .. Enumerable.Repeat(1.0, 7), 1, 1, 1, 2.65];
        string[] row4Labels = ["Shift", "Z", "X", "C", "V", "B", "N", "M", ",", ".", "/", "Shift"];
        rows.Add(BuildRow(row4, row4Labels, 4));

        double[] row5 = [1.3, 1.05, 1.15, 1.15, 6.2, 1.15, 1.3, 0.85, 0.85, 0.85];
        string[] row5Labels = ["Ctrl", "Fn", "Win", "Alt", "", "Alt", "Ctrl", "←", "↓", "→"];
        rows.Add(BuildRow(row5, row5Labels, 5));
        return rows.ToArray();
    }

    private static RowDef BuildRow(double[] widths, string[] labels, int row)
    {
        var keys = new KeyDef[widths.Length];
        double x = 0;
        for (int i = 0; i < widths.Length; i++)
        {
            keys[i] = new KeyDef(x, row, widths[i], 1.0, labels[i], row);
            x += widths[i];
        }
        return new RowDef(keys, x);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 20 || h < 20) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        _labelPixelsPerDip = dpi.PixelsPerDip > 0 ? dpi.PixelsPerDip : 1.0;

        // Deck background with a subtle vertical gradient.
        var deckRect = new Rect(0, 0, w, h);
        var deckBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0),
            EndPoint = new Point(0.5, 1),
            GradientStops =
            {
                new GradientStop(Color.FromRgb(0x1E, 0x21, 0x28), 0),
                new GradientStop(Color.FromRgb(0x14, 0x16, 0x1B), 1),
            },
        };
        dc.DrawRoundedRectangle(deckBrush, new Pen(new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)), 1), deckRect, 10, 10);

        double padX = Math.Max(10, w * 0.035);
        double padY = Math.Max(8, h * 0.10);
        double availW = w - padX * 2;
        double availH = h - padY * 2;
        double gapX = Math.Max(2.0, w * 0.006);
        double gapY = Math.Max(2.5, h * 0.024);
        double rowH = (availH - gapY * (Rows.Length - 1)) / Rows.Length;
        if (rowH <= 2) return;

        double time = _phase * (0.65 + 0.35 * Speed);
        double brightnessScale = Brightness <= 0 ? 0 : 0.28 + 0.72 * (Brightness / 4.0);
        Color baseColor = ColorFromRgb(ColorRgb);
        Color deckDim = Color.FromRgb(0x25, 0x29, 0x31);
        Color textBrushed = Color.FromRgb(0xE8, 0xEC, 0xF4);

        double top = padY;
        for (int r = 0; r < Rows.Length; r++)
        {
            var row = Rows[r];
            double units = row.TotalUnits;
            double unitW = (availW - gapX * (row.Keys.Length - 1)) / units;
            double x = padX;
            for (int i = 0; i < row.Keys.Length; i++)
            {
                var key = row.Keys[i];
                double kw = Math.Max(2, unitW * key.W);
                var rect = new Rect(x, top, kw, rowH);
                double xNorm = Math.Clamp((x + kw * 0.5 - padX) / Math.Max(1, availW), 0, 1);
                double yNorm = Rows.Length > 1 ? r / (double)(Rows.Length - 1) : 0;
                int keyIndex = r * 16 + i;
                int zone = Math.Min(3, (int)(xNorm * 4));
                Color litColor = EvaluateColor(keyIndex, zone, xNorm, yNorm, time, baseColor, out double intensity);
                intensity = Math.Clamp(intensity, 0, 1);
                if (brightnessScale <= 0) intensity = 0;

                // Soft under-key glow.
                if (intensity > 0.04)
                {
                    var glowRect = new Rect(rect.X - 2, rect.Y - 1, rect.Width + 4, rect.Height + 4);
                    var glow = Color.FromArgb((byte)(70 * intensity), litColor.R, litColor.G, litColor.B);
                    dc.DrawRoundedRectangle(new SolidColorBrush(glow), null, glowRect, 7, 7);
                }

                // Key body: dark cap tinted by the lighting color.
                Color capColor = intensity > 0.02
                    ? Blend(deckDim, litColor, 0.22 + 0.55 * intensity)
                    : deckDim;
                var faceRect = new Rect(rect.X, rect.Y, rect.Width, rect.Height - 2.0);
                var faceBrush = new LinearGradientBrush
                {
                    StartPoint = new Point(0.5, 0),
                    EndPoint = new Point(0.5, 1),
                    GradientStops =
                    {
                        new GradientStop(Lighten(capColor, 0.12), 0),
                        new GradientStop(capColor, 0.55),
                        new GradientStop(Darken(capColor, 0.22), 1),
                    },
                };
                Color borderColor = intensity > 0.02
                    ? Color.FromArgb((byte)(90 + 130 * intensity), litColor.R, litColor.G, litColor.B)
                    : Color.FromRgb(0x35, 0x3A, 0x44);
                double radius = Math.Min(6, rowH * 0.24);
                dc.DrawRoundedRectangle(faceBrush, new Pen(new SolidColorBrush(borderColor), 1), faceRect, radius, radius);

                // Top highlight line.
                if (faceRect.Height > 8)
                {
                    var hl = new Pen(new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)), 1);
                    dc.DrawLine(hl, new Point(faceRect.Left + radius, faceRect.Top + 1.5), new Point(faceRect.Right - radius, faceRect.Top + 1.5));
                }

                // Legend.
                if (!string.IsNullOrEmpty(key.Label) && faceRect.Width > 13 && faceRect.Height > 10)
                {
                    var text = GetLabel(key.Label, Math.Clamp(rowH * 0.34, 6.2, 10.5), textBrushed);
                    if (text.Width > faceRect.Width - 4 && key.Label.Length > 2)
                        text = GetLabel(key.Label[..1], Math.Clamp(rowH * 0.32, 6.0, 10.0), textBrushed);
                    if (text.Width <= faceRect.Width - 2)
                    {
                        dc.DrawText(text, new Point(faceRect.X + (faceRect.Width - text.Width) / 2,
                            faceRect.Y + (faceRect.Height - text.Height) / 2));
                    }
                }
                x += kw + gapX;
            }
            top += rowH + gapY;
        }
    }

    private Color EvaluateColor(int index, int zone, double xNorm, double yNorm, double time, Color baseColor, out double intensity)
    {
        double bright = Brightness <= 0 ? 0 : 0.30 + 0.70 * (Brightness / 4.0);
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
                double head = (time * 3.1) % Math.Max(1, IsPerKey ? 96 : 4) + 0.0;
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

    private FormattedText GetLabel(string text, double fontSize, Color color)
    {
        string key = $"{text}|{fontSize:0.0}|{_labelPixelsPerDip:0.00}|{color.R:X2}{color.G:X2}{color.B:X2}";
        if (_labelCache.TryGetValue(key, out var cached)) return cached;
        if (_labelCache.Count > 512) _labelCache.Clear();
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            LabelTypeface, fontSize, new SolidColorBrush(color), _labelPixelsPerDip);
        _labelCache[key] = formatted;
        return formatted;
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
}
