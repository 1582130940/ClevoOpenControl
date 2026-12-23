// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Small brush cache for per-frame custom rendering (keyboard/light bar previews).
/// Colors are quantized so animated hue shifts reuse a bounded set of brushes instead
/// of allocating hundreds of new brushes on every rendered frame.
/// </summary>
internal static class UiRenderCache
{
    private const int MaxEntries = 4096;
    private static readonly Dictionary<uint, SolidColorBrush> Brushes = new();

    public static SolidColorBrush Brush(Color c)
    {
        Color q = Quantize(c);
        uint key = ((uint)q.A << 24) | ((uint)q.R << 16) | ((uint)q.G << 8) | q.B;
        if (Brushes.TryGetValue(key, out var brush)) return brush;
        if (Brushes.Count >= MaxEntries) Brushes.Clear();
        brush = new SolidColorBrush(q);
        Brushes[key] = brush;
        return brush;
    }

    private static byte Q(byte v) => (byte)Math.Min(255, (v + 4) & ~7);

    public static Color Quantize(Color c) => Color.FromArgb(
        c.A >= 250 ? (byte)255 : Q(c.A),
        Q(c.R), Q(c.G), Q(c.B));
}
