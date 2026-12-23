// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using ClevoOpenControl.Services;
using Windows.Foundation;
using Windows.UI;

namespace ClevoOpenControl.Controls;

/// <summary>HSV saturation/value color field rendered with WinUI shapes.</summary>
public sealed class ColorSpectrum : Grid
{
    private const double MarkerInset = 8;

    private readonly Canvas _canvas = new() { IsHitTestVisible = false };
    private readonly Rectangle _baseRect = new();
    private readonly Rectangle _whiteRect = new();
    private readonly Rectangle _blackRect = new();
    private readonly Rectangle _borderRect = new();
    private readonly Ellipse _markerOuter = new();
    private readonly Ellipse _markerInner = new();
    private readonly SolidColorBrush _baseBrush = new(Color.FromArgb(255, 255, 0, 0));
    private readonly SolidColorBrush _whiteBrush = new(Color.FromArgb(255, 255, 255, 255));
    private readonly SolidColorBrush _blackBrush = new(Color.FromArgb(255, 0, 0, 0));

    private double _hue;
    private double _saturation = 1;
    private double _value = 1;
    private bool _dragging;
    private Pointer? _capturedPointer;

    public event EventHandler? ColorChanged;

    public ColorSpectrum()
    {
        Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));

        _baseRect.Fill = _baseBrush;
        _whiteRect.Fill = CreateWhiteGradient();
        _blackRect.Fill = CreateBlackGradient();
        _borderRect.Fill = null;
        _borderRect.StrokeThickness = 1;
        _markerOuter.Fill = null;
        _markerOuter.Stroke = _blackBrush;
        _markerOuter.StrokeThickness = 3;
        _markerInner.Fill = null;
        _markerInner.Stroke = _whiteBrush;
        _markerInner.StrokeThickness = 2;

        _canvas.HorizontalAlignment = HorizontalAlignment.Stretch;
        _canvas.VerticalAlignment = VerticalAlignment.Stretch;
        Children.Add(_canvas);
        _canvas.Children.Add(_baseRect);
        _canvas.Children.Add(_whiteRect);
        _canvas.Children.Add(_blackRect);
        _canvas.Children.Add(_borderRect);
        _canvas.Children.Add(_markerOuter);
        _canvas.Children.Add(_markerInner);

        SizeChanged += (_, _) => Refresh();
        ActualThemeChanged += (_, _) => Refresh();
        Loaded += (_, _) =>
        {
            ThemeService.ThemeApplied -= OnThemeApplied;
            ThemeService.ThemeApplied += OnThemeApplied;
            Refresh();
        };
        Unloaded += (_, _) => ThemeService.ThemeApplied -= OnThemeApplied;

        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCanceled += OnPointerCaptureLost;
        PointerCaptureLost += OnPointerCaptureLost;
    }

    public double Hue
    {
        get => _hue;
        set
        {
            _hue = ((value % 360) + 360) % 360;
            Refresh();
        }
    }

    public double Saturation
    {
        get => _saturation;
        set
        {
            _saturation = Math.Clamp(value, 0, 1);
            Refresh();
        }
    }

    public double Value
    {
        get => _value;
        set
        {
            _value = Math.Clamp(value, 0, 1);
            Refresh();
        }
    }

    public int CurrentRgb => ColorUtils.HsvToRgb(_hue, _saturation, _value);

    private static LinearGradientBrush CreateWhiteGradient()
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
        };
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 255, 255, 255), Offset = 0 });
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0, 255, 255, 255), Offset = 1 });
        return brush;
    }

    private static LinearGradientBrush CreateBlackGradient()
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0),
            EndPoint = new Point(0.5, 1),
        };
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0, 0, 0, 0), Offset = 0 });
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0, 0, 0), Offset = 1 });
        return brush;
    }

    private void OnThemeApplied(object? sender, EventArgs e) => UiThread.Post(Refresh);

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
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        double spanW = Math.Max(1, w - MarkerInset * 2);
        double spanH = Math.Max(1, h - MarkerInset * 2);
        _saturation = Math.Clamp((p.X - MarkerInset) / spanW, 0, 1);
        _value = Math.Clamp(1 - (p.Y - MarkerInset) / spanH, 0, 1);
        Refresh();
        ColorChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Refresh()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 8 || h < 8)
        {
            _canvas.Visibility = Visibility.Collapsed;
            return;
        }
        _canvas.Visibility = Visibility.Visible;

        double radius = 4;
        if (ThemeResources.TryResource("ControlCornerRadius", out CornerRadius corner))
            radius = Math.Min(corner.TopLeft, 8);

        Place(_baseRect, 0, 0, w, h, radius);
        Place(_whiteRect, 0, 0, w, h, radius);
        Place(_blackRect, 0, 0, w, h, radius);
        int rgb = ColorUtils.HsvToRgb(_hue, 1, 1);
        _baseBrush.Color = Color.FromArgb(255, ColorUtils.R(rgb), ColorUtils.G(rgb), ColorUtils.B(rgb));

        Place(_borderRect, 0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1), radius);
        _borderRect.Stroke = ThemeResources.Brush(this, "ControlStrokeColorDefaultBrush",
            Color.FromArgb(40, 0, 0, 0));

        double cx = MarkerInset + _saturation * Math.Max(1, w - MarkerInset * 2);
        double cy = MarkerInset + (1 - _value) * Math.Max(1, h - MarkerInset * 2);
        Place(_markerOuter, cx - 7, cy - 7, 14, 14);
        Place(_markerInner, cx - 7, cy - 7, 14, 14);
    }

    private static void Place(Rectangle element, double x, double y, double width, double height, double radius)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        element.Width = Math.Max(0, width);
        element.Height = Math.Max(0, height);
        element.RadiusX = radius;
        element.RadiusY = radius;
    }

    private static void Place(Ellipse element, double x, double y, double width, double height)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        element.Width = Math.Max(0, width);
        element.Height = Math.Max(0, height);
    }
}
