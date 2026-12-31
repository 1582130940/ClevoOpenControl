// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Rounded rectangle outline drawn as one filled and stroked vector path. WinUI draws a rounded
/// Border as two nested rounded fills (border fill plus an inset background fill); at fractional
/// DPI scaling the inset and the corner radius can be pixel-snapped differently, so the ring
/// gets uneven and visibly thicker at the corners. A single stroked path has a constant pen
/// width along straight edges and bends at every scale, and the fill and stroke are rendered by
/// the same visual so no seam or double-blended edge can appear between them.
/// </summary>
public sealed class OutlineBorder : ContentControl
{
    private const string OutlinePart = "Outline";

    private Path? _outline;

    public OutlineBorder()
    {
        IsTabStop = false;
        UseSystemFocusVisuals = false;
        SizeChanged += (_, _) => UpdateGeometry();
        Loaded += (_, _) => UpdateGeometry();
        RegisterPropertyChangedCallback(CornerRadiusProperty, (_, _) => UpdateGeometry());
        RegisterPropertyChangedCallback(BorderThicknessProperty, (_, _) => UpdateGeometry());
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _outline = GetTemplateChild(OutlinePart) as Path;
        if (_outline is not null) _outline.UseLayoutRounding = false;
        UpdateGeometry();
    }

    private void UpdateGeometry()
    {
        if (_outline is null) return;
        // Uniform stroke: all template call sites use the same thickness on every side.
        double t = Math.Max(0, Math.Max(BorderThickness.Left, BorderThickness.Top));
        _outline.StrokeThickness = t;
        double width = ActualWidth;
        double height = ActualHeight;
        if (double.IsNaN(width) || double.IsNaN(height) || width <= 0 || height <= 0)
        {
            _outline.Data = null;
            return;
        }

        // The path slot is the full control bounds; the stroke centreline is inset by half
        // the thickness so the whole pen stays inside the slot (WinUI clips Shape strokes at
        // the layout slot edge) and reaches the control bounds exactly.
        double inset = t / 2;
        double bodyWidth = width - t;
        double bodyHeight = height - t;
        if (bodyWidth <= 0 || bodyHeight <= 0)
        {
            _outline.Data = null;
            return;
        }
        _outline.Width = width;
        _outline.Height = height;
        _outline.Data = BuildRoundedGeometry(inset, inset, bodyWidth, bodyHeight,
            Math.Max(0, CornerRadius.TopLeft - inset),
            Math.Max(0, CornerRadius.TopRight - inset),
            Math.Max(0, CornerRadius.BottomRight - inset),
            Math.Max(0, CornerRadius.BottomLeft - inset));
    }

    /// <summary>
    /// Builds a closed rounded rectangle path at (x,y)-(x+width,y+height). Corner radii are
    /// clamped to the available half-size so adjacent arcs can never overlap.
    /// </summary>
    private static PathGeometry BuildRoundedGeometry(double x, double y, double width, double height,
        double topLeft, double topRight, double bottomRight, double bottomLeft)
    {
        double max = Math.Min(width, height) / 2;
        topLeft = Math.Min(topLeft, max);
        topRight = Math.Min(topRight, max);
        bottomRight = Math.Min(bottomRight, max);
        bottomLeft = Math.Min(bottomLeft, max);
        double right = x + width;
        double bottom = y + height;

        var figure = new PathFigure
        {
            StartPoint = new Point(x + topLeft, y),
            IsClosed = true,
            IsFilled = true,
        };
        if (topRight > 0)
        {
            AddLine(figure, right - topRight, y);
            AddArc(figure, right, y + topRight, topRight);
        }
        else AddLine(figure, right, y);

        if (bottomRight > 0)
        {
            AddLine(figure, right, bottom - bottomRight);
            AddArc(figure, right - bottomRight, bottom, bottomRight);
        }
        else AddLine(figure, right, bottom);

        if (bottomLeft > 0)
        {
            AddLine(figure, x + bottomLeft, bottom);
            AddArc(figure, x, bottom - bottomLeft, bottomLeft);
        }
        else AddLine(figure, x, bottom);

        if (topLeft > 0)
        {
            AddLine(figure, x, y + topLeft);
            AddArc(figure, x + topLeft, y, topLeft);
        }
        else AddLine(figure, x, y);

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }

    private static void AddLine(PathFigure figure, double x, double y) =>
        figure.Segments.Add(new LineSegment { Point = new Point(x, y) });

    private static void AddArc(PathFigure figure, double x, double y, double radius) =>
        figure.Segments.Add(new ArcSegment
        {
            Point = new Point(x, y),
            Size = new Size(radius, radius),
            RotationAngle = 0,
            IsLargeArc = false,
            SweepDirection = SweepDirection.Clockwise,
        });
}
