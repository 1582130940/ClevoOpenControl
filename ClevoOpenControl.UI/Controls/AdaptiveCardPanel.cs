// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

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
        new PropertyMetadata(12.0, OnLayoutPropertyChanged));

    public static readonly DependencyProperty MaxColumnsProperty = DependencyProperty.Register(
        nameof(MaxColumns), typeof(int), typeof(AdaptiveCardPanel),
        new PropertyMetadata(4, OnLayoutPropertyChanged));

    public static readonly DependencyProperty MinColumnWidthProperty = DependencyProperty.Register(
        nameof(MinColumnWidth), typeof(double), typeof(AdaptiveCardPanel),
        new PropertyMetadata(360.0, OnLayoutPropertyChanged));

    /// <summary>When true cards flow row by row and every card in a row gets the row's tallest height.</summary>
    public static readonly DependencyProperty StretchRowsProperty = DependencyProperty.Register(
        nameof(StretchRows), typeof(bool), typeof(AdaptiveCardPanel),
        new PropertyMetadata(false, OnLayoutPropertyChanged));

    /// <summary>Number of grid columns a child occupies (clamped to the current column count).</summary>
    public static readonly DependencyProperty SpanProperty = DependencyProperty.RegisterAttached(
        "Span", typeof(int), typeof(AdaptiveCardPanel),
        new PropertyMetadata(1, OnSpanChanged));

    private readonly Dictionary<UIElement, Rect> _placements = new();
    private readonly Dictionary<UIElement, long> _visibilityCallbacks = new();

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

    private static void OnLayoutPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((AdaptiveCardPanel)d).InvalidateMeasure();

    private static void OnSpanChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement child) return;
        if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(child) is AdaptiveCardPanel panel)
            panel.InvalidateMeasure();
        else if (child.Parent is AdaptiveCardPanel parent)
            parent.InvalidateMeasure();
    }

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
        SyncChildVisibilityCallbacks();
        _placements.Clear();
        var children = new List<UIElement>();
        foreach (UIElement child in Children)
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
            var rows = new List<List<(UIElement Child, int Column, int Span, double Height)>>();
            var row = new List<(UIElement Child, int Column, int Span, double Height)>();
            int column = 0;
            foreach (var child in children)
            {
                int span = Math.Clamp(GetSpan(child), 1, columns);
                if (column > 0 && column + span > columns)
                {
                    rows.Add(row);
                    row = new();
                    column = 0;
                }
                row.Add((child, column, span, child.DesiredSize.Height));
                column += span;
                if (column >= columns)
                {
                    rows.Add(row);
                    row = new();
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

    private void SyncChildVisibilityCallbacks()
    {
        if (_visibilityCallbacks.Count > 0)
        {
            var stale = _visibilityCallbacks.Keys.Where(child => !Children.Contains(child)).ToArray();
            foreach (var child in stale)
            {
                child.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, _visibilityCallbacks[child]);
                _visibilityCallbacks.Remove(child);
            }
        }
        foreach (UIElement child in Children)
        {
            if (_visibilityCallbacks.ContainsKey(child)) continue;
            _visibilityCallbacks[child] = child.RegisterPropertyChangedCallback(
                UIElement.VisibilityProperty, OnChildVisibilityChanged);
        }
    }

    private void OnChildVisibilityChanged(DependencyObject sender, DependencyProperty dp) => InvalidateMeasure();

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (UIElement child in Children)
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
