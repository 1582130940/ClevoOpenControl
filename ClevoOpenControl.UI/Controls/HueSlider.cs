// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ClevoOpenControl.Controls;

/// <summary>Horizontal rainbow hue strip (0–360°) drawn with WPF primitives.</summary>
public sealed class HueSlider : FrameworkElement
{
    private double _value;
    private bool _dragging;

    public event EventHandler? ValueChanged;

    public double Value
    {
        get => _value;
        set
        {
            double clamped = Math.Clamp(value, 0, 359.999);
            if (Math.Abs(clamped - _value) < 0.001) return;
            _value = clamped;
            InvalidateVisual();
        }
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

    private void UpdateFromPoint(Point p)
    {
        if (ActualWidth <= 0) return;
        _value = Math.Clamp(p.X / ActualWidth, 0, 1) * 359.999;
        InvalidateVisual();
        ValueChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 20 || h < 10) return;
        double pad = 8;
        double barW = Math.Max(1, w - pad * 2);
        double barH = 10;
        double barY = (h - barH) / 2;
        var barRect = new Rect(pad, barY, barW, barH);
        var rainbow = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
            GradientStops =
            {
                new GradientStop(Color.FromRgb(255, 0, 0), 0.0),
                new GradientStop(Color.FromRgb(255, 255, 0), 1.0 / 6),
                new GradientStop(Color.FromRgb(0, 255, 0), 2.0 / 6),
                new GradientStop(Color.FromRgb(0, 255, 255), 3.0 / 6),
                new GradientStop(Color.FromRgb(0, 0, 255), 4.0 / 6),
                new GradientStop(Color.FromRgb(255, 0, 255), 5.0 / 6),
                new GradientStop(Color.FromRgb(255, 0, 0), 1.0),
            },
        };
        dc.DrawRoundedRectangle(rainbow, null, barRect, barH / 2, barH / 2);

        int rgb = ColorUtils.HsvToRgb(_value, 1, 1);
        var thumbFill = new SolidColorBrush(Color.FromRgb(ColorUtils.R(rgb), ColorUtils.G(rgb), ColorUtils.B(rgb)));
        double x = pad + (_value / 359.999) * barW;
        var center = new Point(x, h / 2);
        dc.DrawEllipse(Brushes.White, new Pen(new SolidColorBrush(Color.FromArgb(60, 0, 0, 0)), 1), center, 8, 8);
        dc.DrawEllipse(thumbFill, new Pen(Brushes.White, 2), center, 8, 8);
    }
}
