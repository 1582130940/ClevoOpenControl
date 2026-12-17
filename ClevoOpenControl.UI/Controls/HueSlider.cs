// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ClevoOpenControl.Controls;

/// <summary>Horizontal rainbow hue strip (0–360°) drawn with WPF primitives.</summary>
public sealed class HueSlider : FrameworkElement
{
    private double _value;
    private bool _dragging;

    public event EventHandler? ValueChanged;

    public Orientation Orientation { get; set; } = Orientation.Horizontal;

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
        if (Orientation == Orientation.Vertical)
        {
            double pad = 8;
            double span = Math.Max(1, ActualHeight - pad * 2);
            _value = Math.Clamp((p.Y - pad) / span, 0, 1) * 359.999;
        }
        else
        {
            if (ActualWidth <= 0) return;
            _value = Math.Clamp(p.X / ActualWidth, 0, 1) * 359.999;
        }
        InvalidateVisual();
        ValueChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        bool vertical = Orientation == Orientation.Vertical;
        if (w < 10 || h < 10) return;
        double pad = 8;
        Rect barRect;
        if (vertical)
        {
            double barW = 10;
            double barH = Math.Max(1, h - pad * 2);
            barRect = new Rect((w - barW) / 2, pad, barW, barH);
        }
        else
        {
            if (w < 20) return;
            double barW = Math.Max(1, w - pad * 2);
            double barH = 10;
            barRect = new Rect(pad, (h - barH) / 2, barW, barH);
        }
        var rainbow = new LinearGradientBrush
        {
            StartPoint = vertical ? new Point(0.5, 0) : new Point(0, 0.5),
            EndPoint = vertical ? new Point(0.5, 1) : new Point(1, 0.5),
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
        double radius = Math.Min(barRect.Width, barRect.Height) / 2;
        dc.DrawRoundedRectangle(rainbow, null, barRect, radius, radius);

        int rgb = ColorUtils.HsvToRgb(_value, 1, 1);
        var thumbFill = new SolidColorBrush(Color.FromRgb(ColorUtils.R(rgb), ColorUtils.G(rgb), ColorUtils.B(rgb)));
        Point center = vertical
            ? new Point(w / 2, barRect.Top + (_value / 359.999) * barRect.Height)
            : new Point(barRect.Left + (_value / 359.999) * barRect.Width, h / 2);
        dc.DrawEllipse(Brushes.White, new Pen(new SolidColorBrush(Color.FromArgb(60, 0, 0, 0)), 1), center, 8, 8);
        dc.DrawEllipse(thumbFill, new Pen(Brushes.White, 2), center, 8, 8);
    }
}
