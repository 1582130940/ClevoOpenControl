// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace ClevoOpenControl.Controls;

/// <summary>
/// Responsive card panel inspired by WinUI's UniformGridLayout / LinedFlowLayout concepts:
/// the column count follows the available width, wide ("hero") cards can span several columns
/// via <see cref="SpanProperty"/>, and cards are packed without stretching them into horizontal
/// strips. In the default masonry mode cards keep their natural height and fill the shortest
/// column; with <see cref="StretchRows"/> cards flow left-to-right in equal-height rows.
/// </summary>
public sealed class AdaptiveCardPanel : Panel
{
    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(AdaptiveCardPanel),
        new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty MaxColumnsProperty = DependencyProperty.Register(
        nameof(MaxColumns), typeof(int), typeof(AdaptiveCardPanel),
        new FrameworkPropertyMetadata(4, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty MinColumnWidthProperty = DependencyProperty.Register(
        nameof(MinColumnWidth), typeof(double), typeof(AdaptiveCardPanel),
        new FrameworkPropertyMetadata(360.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>When true cards flow row by row and every card in a row gets the row's tallest height.</summary>
    public static readonly DependencyProperty StretchRowsProperty = DependencyProperty.Register(
        nameof(StretchRows), typeof(bool), typeof(AdaptiveCardPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>Number of grid columns a child occupies (clamped to the current column count).</summary>
    public static readonly DependencyProperty SpanProperty = DependencyProperty.RegisterAttached(
        "Span", typeof(int), typeof(AdaptiveCardPanel),
        new FrameworkPropertyMetadata(1, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    private readonly Dictionary<UIElement, Rect> _placements = new();

    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    public int MaxColumns
    {
        get => (int)GetValue(MaxColumnsProperty);
        set => SetValue(MaxColumnsProperty, value);
    }

    public double MinColumnWidth
    {
        get => (double)GetValue(MinColumnWidthProperty);
        set => SetValue(MinColumnWidthProperty, value);
    }

    public bool StretchRows
    {
        get => (bool)GetValue(StretchRowsProperty);
        set => SetValue(StretchRowsProperty, value);
    }

    public static int GetSpan(DependencyObject element) => (int)element.GetValue(SpanProperty);

    public static void SetSpan(DependencyObject element, int value) => element.SetValue(SpanProperty, value);

    /// <summary>Computes how many columns fit into <paramref name="width"/>.</summary>
    public static int ComputeColumnCount(double width, double spacing, double minColumnWidth, int maxColumns)
    {
        int max = Math.Clamp(maxColumns, 1, 8);
        if (max <= 1) return 1;
        if (double.IsInfinity(width)) return max;
        double s = Math.Max(0, spacing);
        double minimum = Math.Max(1, minColumnWidth);
        int columns = (int)Math.Floor((Math.Max(0, width) + s) / (minimum + s));
        return Math.Clamp(columns, 1, max);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _placements.Clear();
        var children = new List<UIElement>();
        foreach (UIElement child in InternalChildren)
            if (child.Visibility != Visibility.Collapsed) children.Add(child);
        if (children.Count == 0) return new Size(0, 0);

        double spacing = Math.Max(0, Spacing);
        int maxColumns = Math.Clamp(MaxColumns, 1, 8);
        double minimum = Math.Max(1, MinColumnWidth);
        double width = double.IsInfinity(availableSize.Width)
            ? minimum * maxColumns + spacing * (maxColumns - 1)
            : Math.Max(0, availableSize.Width);

        int columns = ComputeColumnCount(width, spacing, minimum, maxColumns);
        if (children.All(child => Math.Clamp(GetSpan(child), 1, columns) == 1))
            columns = Math.Min(columns, children.Count);
        double columnWidth = Math.Max(0, (width - spacing * (columns - 1)) / columns);

        foreach (var child in children)
        {
            int span = Math.Clamp(GetSpan(child), 1, columns);
            double childWidth = span * columnWidth + (span - 1) * spacing;
            child.Measure(new Size(childWidth, double.PositiveInfinity));
        }

        if (StretchRows)
        {
            // Row-major flow: every child keeps its span, rows wrap at the column count and all
            // cards in a row take the tallest desired height (like a Grid row).
            var rows = new List<List<(UIElement Child, int Column, int Span, double Height)>>();
            var row = new List<(UIElement Child, int Column, int Span, double Height)>();
            int column = 0;
            foreach (var child in children)
            {
                int span = Math.Clamp(GetSpan(child), 1, columns);
                if (column > 0 && column + span > columns)
                {
                    rows.Add(row);
                    row = [];
                    column = 0;
                }
                row.Add((child, column, span, child.DesiredSize.Height));
                column += span;
                if (column >= columns)
                {
                    rows.Add(row);
                    row = [];
                    column = 0;
                }
            }
            if (row.Count > 0) rows.Add(row);

            double y = 0;
            foreach (var currentRow in rows)
            {
                double rowHeight = 0;
                foreach (var item in currentRow)
                    rowHeight = Math.Max(rowHeight, item.Height);
                foreach (var item in currentRow)
                {
                    double x = item.Column * (columnWidth + spacing);
                    double childWidth = item.Span * columnWidth + (item.Span - 1) * spacing;
                    _placements[item.Child] = new Rect(x, y, childWidth, rowHeight);
                }
                y += rowHeight + spacing;
            }
            if (rows.Count > 0) y -= spacing;
            return new Size(width, Math.Max(0, y));
        }

        // Masonry packing: each child is placed in the shortest column that can hold its span.
        var ordered = children
            .OrderByDescending(child => Math.Clamp(GetSpan(child), 1, columns))
            .ToList();
        var heights = new double[columns];
        double totalHeight = 0;
        foreach (var child in ordered)
        {
            int span = Math.Clamp(GetSpan(child), 1, columns);
            int bestColumn = 0;
            double bestY = double.PositiveInfinity;
            for (int start = 0; start <= columns - span; start++)
            {
                double y = 0;
                for (int k = start; k < start + span; k++)
                    y = Math.Max(y, heights[k]);
                if (y < bestY - 0.01)
                {
                    bestY = y;
                    bestColumn = start;
                }
            }

            double height = child.DesiredSize.Height;
            double childWidth = span * columnWidth + (span - 1) * spacing;
            _placements[child] = new Rect(bestColumn * (columnWidth + spacing), bestY, childWidth, height);
            for (int k = bestColumn; k < bestColumn + span; k++)
                heights[k] = bestY + height + spacing;
            totalHeight = Math.Max(totalHeight, bestY + height);
        }

        return new Size(width, totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            if (_placements.TryGetValue(child, out var rect))
            {
                child.Arrange(rect);
            }
            else
            {
                child.Measure(new Size(finalSize.Width, double.PositiveInfinity));
                child.Arrange(new Rect(0, 0, finalSize.Width, child.DesiredSize.Height));
            }
        }
        return finalSize;
    }
}
