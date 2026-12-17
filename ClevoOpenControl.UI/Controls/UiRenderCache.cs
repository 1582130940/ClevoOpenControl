// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows.Media;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Small frozen brush/pen cache for per-frame custom rendering (keyboard/light bar previews).
/// Colors are quantized so animated hue shifts reuse a bounded set of frozen brushes instead
/// of allocating hundreds of new brushes/pens on every rendered frame.
/// </summary>
internal static class UiRenderCache
{
    private const int MaxEntries = 4096;
    private static readonly Dictionary<uint, SolidColorBrush> Brushes = new();
    private static readonly Dictionary<ulong, Pen> Pens = new();

    public static SolidColorBrush Brush(Color c)
    {
        Color q = Quantize(c);
        uint key = ((uint)q.A << 24) | ((uint)q.R << 16) | ((uint)q.G << 8) | q.B;
        if (Brushes.TryGetValue(key, out var brush)) return brush;
        if (Brushes.Count >= MaxEntries) Brushes.Clear();
        brush = new SolidColorBrush(q);
        brush.Freeze();
        Brushes[key] = brush;
        return brush;
    }

    public static Pen Pen(Color c, double thickness = 1)
    {
        Color q = Quantize(c);
        int t = (int)Math.Round(Math.Clamp(thickness, 0.5, 8) * 10);
        ulong key = ((ulong)(((uint)q.A << 24) | ((uint)q.R << 16) | ((uint)q.G << 8) | q.B) << 8) | (uint)t;
        if (Pens.TryGetValue(key, out var pen)) return pen;
        if (Pens.Count >= MaxEntries) Pens.Clear();
        pen = new Pen(Brush(q), t / 10.0);
        pen.Freeze();
        Pens[key] = pen;
        return pen;
    }

    private static byte Q(byte v) => (byte)Math.Min(255, (v + 4) & ~7);

    public static Color Quantize(Color c) => Color.FromArgb(
        c.A >= 250 ? (byte)255 : Q(c.A),
        Q(c.R), Q(c.G), Q(c.B));
}
