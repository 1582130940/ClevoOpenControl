// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Controls;

/// <summary>HSV saturation/value color field drawn with WPF primitives.</summary>
public sealed class ColorSpectrum : FrameworkElement
{
    private double _hue;
    private double _saturation = 1;
    private double _value = 1;
    private bool _dragging;

    public event EventHandler? ColorChanged;

    public ColorSpectrum()
    {
        Loaded += (_, _) => ThemeService.ThemeApplied += OnThemeApplied;
        Unloaded += (_, _) => ThemeService.ThemeApplied -= OnThemeApplied;
    }

    private void OnThemeApplied(object? sender, EventArgs e) => InvalidateVisual();

    public double Hue
    {
        get => _hue;
        set { _hue = ((value % 360) + 360) % 360; InvalidateVisual(); }
    }

    public double Saturation
    {
        get => _saturation;
        set { _saturation = Math.Clamp(value, 0, 1); InvalidateVisual(); }
    }

    public double Value
    {
        get => _value;
        set { _value = Math.Clamp(value, 0, 1); InvalidateVisual(); }
    }

    public int CurrentRgb => ColorUtils.HsvToRgb(_hue, _saturation, _value);

    public void SetFromRgb(int rgb)
    {
        ColorUtils.RgbToHsv(rgb, out var h, out var s, out var v);
        _hue = h;
        _saturation = s;
        _value = v;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        CaptureMouse();
        _dragging = true;
        UpdateFromPoint(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!_dragging) return;
        if (e.LeftButton != MouseButtonState.Pressed) { EndDrag(); return; }
        UpdateFromPoint(e.GetPosition(this));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        EndDrag();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _dragging = false;
        base.OnLostMouseCapture(e);
    }

    private void EndDrag()
    {
        _dragging = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    private const double MarkerInset = 8;

    private void UpdateFromPoint(Point p)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        double spanW = Math.Max(1, w - MarkerInset * 2);
        double spanH = Math.Max(1, h - MarkerInset * 2);
        _saturation = Math.Clamp((p.X - MarkerInset) / spanW, 0, 1);
        _value = Math.Clamp(1 - (p.Y - MarkerInset) / spanH, 0, 1);
        InvalidateVisual();
        ColorChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 8 || h < 8) return;
        double radius = 4;
        if (TryFindResource("ControlCornerRadius") is CornerRadius cr) radius = Math.Min(cr.TopLeft, 8);
        var rect = new Rect(0, 0, w, h);
        var clip = new RectangleGeometry(rect, radius, radius);
        dc.PushClip(clip);
        dc.DrawRectangle(new SolidColorBrush(RgbColor(ColorUtils.HsvToRgb(_hue, 1, 1))), null, rect);
        var toWhite = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(255, 255, 255, 255), 0),
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 1),
            },
        };
        dc.DrawRectangle(toWhite, null, rect);
        var toBlack = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0),
            EndPoint = new Point(0.5, 1),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0, 0, 0, 0), 0),
                new GradientStop(Color.FromArgb(255, 0, 0, 0), 1),
            },
        };
        dc.DrawRectangle(toBlack, null, rect);
        dc.Pop();

        var borderBrush = TryFindResource("ControlStrokeColorDefaultBrush") as Brush
            ?? new SolidColorBrush(Color.FromArgb(40, 0, 0, 0));
        dc.DrawRoundedRectangle(null, new Pen(borderBrush, 1), new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)), radius, radius);

        double cx = MarkerInset + _saturation * Math.Max(1, w - MarkerInset * 2);
        double cy = MarkerInset + (1 - _value) * Math.Max(1, h - MarkerInset * 2);
        dc.DrawEllipse(null, new Pen(Brushes.Black, 3), new Point(cx, cy), 7, 7);
        dc.DrawEllipse(null, new Pen(Brushes.White, 2), new Point(cx, cy), 7, 7);
    }

    private static Color RgbColor(int rgb) =>
        Color.FromRgb(ColorUtils.R(rgb), ColorUtils.G(rgb), ColorUtils.B(rgb));
}
