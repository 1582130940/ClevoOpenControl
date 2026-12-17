// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Media;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Controls;

/// <summary>Large horizontal battery gauge with fill level and optional charging bolt.</summary>
public sealed class BatteryGauge : FrameworkElement
{
    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(
        nameof(Level), typeof(double), typeof(BatteryGauge),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ChargingProperty = DependencyProperty.Register(
        nameof(Charging), typeof(bool), typeof(BatteryGauge),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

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
        SnapsToDevicePixels = true;
        Loaded += (_, _) => ThemeService.ThemeApplied += OnThemeApplied;
        Unloaded += (_, _) => ThemeService.ThemeApplied -= OnThemeApplied;
    }

    private void OnThemeApplied(object? sender, EventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 20) return;

        Brush outline = TryFindResource("TextFillColorSecondaryBrush") as Brush
            ?? new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));
        // Semantic battery fill: green while charging, red when low, neutral otherwise.
        Brush fill;
        if (Charging)
            fill = TryFindResource("SystemFillColorSuccessBrush") as Brush
                ?? new SolidColorBrush(Color.FromRgb(0x0F, 0x7B, 0x0F));
        else if (Level <= 15)
            fill = TryFindResource("SystemFillColorCriticalBrush") as Brush
                ?? new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C));
        else
            fill = TryFindResource("TextFillColorPrimaryBrush") as Brush
                ?? new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A));

        double capW = Math.Max(5, w * 0.055);
        double capH = h * 0.38;
        double gap = 2;
        var body = new Rect(1, 1, w - capW - gap - 2, h - 2);
        double radius = Math.Min(10, body.Height * 0.22);

        dc.DrawRoundedRectangle(outline, null, new Rect(body.Right - 1, (h - capH) / 2, capW, capH), 2, 2);

        var fillBase = TryFindResource("ControlFillColorSecondaryBrush") as Brush
            ?? new SolidColorBrush(Color.FromArgb(24, 128, 128, 128));
        dc.DrawRoundedRectangle(fillBase, new Pen(outline, 2.2), body, radius, radius);

        double inset = 5;
        var inner = new Rect(body.X + inset, body.Y + inset, Math.Max(0, body.Width - inset * 2), Math.Max(0, body.Height - inset * 2));
        if (inner.Width > 2 && inner.Height > 2)
        {
            dc.PushClip(new RectangleGeometry(inner, Math.Max(2, radius - inset / 2), Math.Max(2, radius - inset / 2)));
            double fillW = inner.Width * Math.Clamp(Level / 100.0, 0, 1);
            if (fillW > 0)
                dc.DrawRectangle(fill, null, new Rect(inner.X, inner.Y, fillW, inner.Height));
            dc.Pop();
        }

        if (Charging)
        {
            double cx = body.X + body.Width * 0.54;
            double cy = body.Y + body.Height * 0.5;
            double s = inner.Height * 0.34;
            var bolt = new StreamGeometry();
            using (var g = bolt.Open())
            {
                g.BeginFigure(new Point(cx + 0.25 * s, cy - 1.0 * s), true, true);
                g.LineTo(new Point(cx - 0.70 * s, cy + 0.12 * s), true, false);
                g.LineTo(new Point(cx - 0.08 * s, cy + 0.12 * s), true, false);
                g.LineTo(new Point(cx - 0.32 * s, cy + 1.0 * s), true, false);
                g.LineTo(new Point(cx + 0.72 * s, cy - 0.08 * s), true, false);
                g.LineTo(new Point(cx + 0.10 * s, cy - 0.08 * s), true, false);
            }
            bolt.Freeze();
            bool overFill = (Level / 100.0) * inner.Width >= body.Width * 0.54;
            Brush boltBrush = overFill ? Brushes.White : fill;
            dc.DrawGeometry(boltBrush, null, bolt);
        }
    }
}
