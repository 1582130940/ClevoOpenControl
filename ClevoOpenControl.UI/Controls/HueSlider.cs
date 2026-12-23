// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace ClevoOpenControl.Controls;

/// <summary>Horizontal or vertical rainbow hue strip (0–360°) rendered with WinUI shapes.</summary>
public sealed class HueSlider : Grid
{
    public static readonly DependencyProperty OrientationProperty = DependencyProperty.Register(
        nameof(Orientation), typeof(Orientation), typeof(HueSlider),
        new PropertyMetadata(Orientation.Horizontal, OnOrientationChanged));

    private readonly Canvas _canvas = new() { IsHitTestVisible = false };
    private readonly Rectangle _rainbow = new();
    private readonly Ellipse _thumbBack = new();
    private readonly Ellipse _thumbFill = new();
    private readonly LinearGradientBrush _rainbowBrush = new();
    private readonly SolidColorBrush _thumbBrush = new(Color.FromArgb(255, 255, 0, 0));
    private readonly SolidColorBrush _whiteBrush = new(Color.FromArgb(255, 255, 255, 255));
    private readonly SolidColorBrush _thumbStroke = new(Color.FromArgb(60, 0, 0, 0));

    private double _value;
    private bool _dragging;
    private Pointer? _capturedPointer;

    public event EventHandler? ValueChanged;

    public Orientation Orientation
    {
        get => (Orientation)GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    private static void OnOrientationChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((HueSlider)d).Refresh();

    public double Value
    {
        get => _value;
        set
        {
            double clamped = Math.Clamp(value, 0, 359.999);
            if (Math.Abs(clamped - _value) < 0.001) return;
            _value = clamped;
            Refresh();
        }
    }

    public HueSlider()
    {
        Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));

        AddStop(0.0, 255, 0, 0);
        AddStop(1.0 / 6, 255, 255, 0);
        AddStop(2.0 / 6, 0, 255, 0);
        AddStop(3.0 / 6, 0, 255, 255);
        AddStop(4.0 / 6, 0, 0, 255);
        AddStop(5.0 / 6, 255, 0, 255);
        AddStop(1.0, 255, 0, 0);

        _rainbow.Fill = _rainbowBrush;
        _thumbBack.Fill = _whiteBrush;
        _thumbBack.Stroke = _thumbStroke;
        _thumbBack.StrokeThickness = 1;
        _thumbFill.Fill = _thumbBrush;
        _thumbFill.Stroke = _whiteBrush;
        _thumbFill.StrokeThickness = 2;

        _canvas.HorizontalAlignment = HorizontalAlignment.Stretch;
        _canvas.VerticalAlignment = VerticalAlignment.Stretch;
        Children.Add(_canvas);
        _canvas.Children.Add(_rainbow);
        _canvas.Children.Add(_thumbBack);
        _canvas.Children.Add(_thumbFill);

        SizeChanged += (_, _) => Refresh();

        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCanceled += OnPointerCaptureLost;
        PointerCaptureLost += OnPointerCaptureLost;
    }

    private void AddStop(double offset, byte r, byte g, byte b) =>
        _rainbowBrush.GradientStops.Add(new GradientStop
        {
            Color = Color.FromArgb(255, r, g, b),
            Offset = offset,
        });

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed) return;
        CapturePointer(e.Pointer);
        _capturedPointer = e.Pointer;
        _dragging = true;
        UpdateFromPoint(point.Position);
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed) { EndDrag(); return; }
        UpdateFromPoint(point.Position);
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        EndDrag();
        e.Handled = true;
    }

    private void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _dragging = false;
        _capturedPointer = null;
    }

    private void EndDrag()
    {
        _dragging = false;
        var pointer = _capturedPointer;
        _capturedPointer = null;
        if (pointer is not null) ReleasePointerCapture(pointer);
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
            double pad = 8;
            double span = Math.Max(1, ActualWidth - pad * 2);
            _value = Math.Clamp((p.X - pad) / span, 0, 1) * 359.999;
        }
        Refresh();
        ValueChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Refresh()
    {
        double w = ActualWidth, h = ActualHeight;
        bool vertical = Orientation == Orientation.Vertical;
        if (w < 10 || h < 10 || (!vertical && w < 20))
        {
            _canvas.Visibility = Visibility.Collapsed;
            return;
        }
        _canvas.Visibility = Visibility.Visible;

        double pad = 8;
        double barX, barY, barW, barH;
        if (vertical)
        {
            barW = 10;
            barH = Math.Max(1, h - pad * 2);
            barX = (w - barW) / 2;
            barY = pad;
        }
        else
        {
            barW = Math.Max(1, w - pad * 2);
            barH = 10;
            barX = pad;
            barY = (h - barH) / 2;
        }

        _rainbowBrush.StartPoint = vertical ? new Point(0.5, 0) : new Point(0, 0.5);
        _rainbowBrush.EndPoint = vertical ? new Point(0.5, 1) : new Point(1, 0.5);
        double radius = Math.Min(barW, barH) / 2;
        Place(_rainbow, barX, barY, barW, barH);
        _rainbow.RadiusX = _rainbow.RadiusY = radius;

        int rgb = ColorUtils.HsvToRgb(_value, 1, 1);
        _thumbBrush.Color = Color.FromArgb(255, ColorUtils.R(rgb), ColorUtils.G(rgb), ColorUtils.B(rgb));
        Point center = vertical
            ? new Point(w / 2, barY + (_value / 359.999) * barH)
            : new Point(barX + (_value / 359.999) * barW, h / 2);
        Place(_thumbBack, center.X - 8, center.Y - 8, 16, 16);
        Place(_thumbFill, center.X - 8, center.Y - 8, 16, 16);
    }

    private static void Place(FrameworkElement element, double x, double y, double width, double height)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        element.Width = Math.Max(0, width);
        element.Height = Math.Max(0, height);
    }
}
