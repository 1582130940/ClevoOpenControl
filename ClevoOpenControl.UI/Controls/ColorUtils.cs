// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Controls;

/// <summary>RGB/HSV helpers shared by the WinUI color picker controls.</summary>
public static class ColorUtils
{
    public static int HsvToRgb(double hue, double saturation, double value)
    {
        hue = ((hue % 360) + 360) % 360;
        saturation = Math.Clamp(saturation, 0, 1);
        value = Math.Clamp(value, 0, 1);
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
        int ri = (int)Math.Clamp(Math.Round((r + m) * 255), 0, 255);
        int gi = (int)Math.Clamp(Math.Round((g + m) * 255), 0, 255);
        int bi = (int)Math.Clamp(Math.Round((b + m) * 255), 0, 255);
        return (ri << 16) | (gi << 8) | bi;
    }

    public static void RgbToHsv(int rgb, out double hue, out double saturation, out double value)
    {
        double r = ((rgb >> 16) & 0xFF) / 255.0;
        double g = ((rgb >> 8) & 0xFF) / 255.0;
        double b = (rgb & 0xFF) / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;
        if (delta < 0.00001)
        {
            hue = 0;
            saturation = 0;
            value = max;
            return;
        }
        if (max == r) hue = 60 * (((g - b) / delta) % 6);
        else if (max == g) hue = 60 * ((b - r) / delta + 2);
        else hue = 60 * ((r - g) / delta + 4);
        if (hue < 0) hue += 360;
        saturation = max <= 0 ? 0 : delta / max;
        value = max;
    }

    public static byte R(int rgb) => (byte)((rgb >> 16) & 0xFF);
    public static byte G(int rgb) => (byte)((rgb >> 8) & 0xFF);
    public static byte B(int rgb) => (byte)(rgb & 0xFF);
}
