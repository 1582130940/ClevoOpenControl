// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace ClevoOpenControl.Controls;

/// <summary>Minimal WinUI UniformGrid panel.</summary>
public sealed class UniformGrid : Panel
{
    private readonly Dictionary<UIElement, long> _visibilityCallbacks = new();

    public static readonly DependencyProperty RowsProperty = DependencyProperty.Register(
        nameof(Rows), typeof(int), typeof(UniformGrid), new PropertyMetadata(0, OnLayoutPropertyChanged));

    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(
        nameof(Columns), typeof(int), typeof(UniformGrid), new PropertyMetadata(0, OnLayoutPropertyChanged));

    public int Rows
    {
        get => (int)GetValue(RowsProperty);
        set => SetValue(RowsProperty, value);
    }

    public int Columns
    {
        get => (int)GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    private static void OnLayoutPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((UniformGrid)d).InvalidateMeasure();

    private List<UIElement> VisibleChildren() =>
        Children.Where(child => child.Visibility != Visibility.Collapsed).ToList();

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

    private static void ResolveGrid(int rowsSetting, int columnsSetting, int count, out int rows, out int columns)
    {
        rows = Math.Max(1, rowsSetting);
        columns = Math.Max(1, columnsSetting);
        if (rowsSetting == 0 && columnsSetting == 0)
        {
            columns = (int)Math.Ceiling(Math.Sqrt(count));
            rows = (int)Math.Ceiling(count / (double)columns);
        }
        else if (rowsSetting == 0)
        {
            rows = (int)Math.Ceiling(count / (double)columns);
        }
        else if (columnsSetting == 0)
        {
            columns = (int)Math.Ceiling(count / (double)rows);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        SyncChildVisibilityCallbacks();
        var children = VisibleChildren();
        int count = children.Count;
        if (count == 0) return new Size(0, 0);
        ResolveGrid(Rows, Columns, count, out int rows, out int columns);

        // Measure each child unconstrained first to find the widest natural cell. This keeps
        // left-aligned button groups compact and gives every equal-width column enough room
        // for its content instead of squeezing a cell below its desired width.
        double maxWidth = 0;
        foreach (var child in children)
        {
            // A finite wide constraint avoids a WinUI quirk where controls with a centered
            // ContentPresenter collapse their text desired width under an infinite measure.
            child.Measure(new Size(100000, double.PositiveInfinity));
            maxWidth = Math.Max(maxWidth, child.DesiredSize.Width);
        }

        bool stretch = HorizontalAlignment == HorizontalAlignment.Stretch;
        bool finiteWidth = !double.IsInfinity(availableSize.Width);
        double cellWidth = stretch && finiteWidth
            ? Math.Max(0, availableSize.Width / columns)
            : maxWidth;
        if (cellWidth <= 0) cellWidth = maxWidth;

        var rowHeights = new double[rows];
        int index = 0;
        foreach (var child in children)
        {
            child.Measure(new Size(cellWidth, double.PositiveInfinity));
            int r = index / columns;
            if (r < rows) rowHeights[r] = Math.Max(rowHeights[r], child.DesiredSize.Height);
            index++;
        }

        double width = stretch && finiteWidth ? availableSize.Width : cellWidth * columns;
        if (finiteWidth) width = Math.Min(width, availableSize.Width);
        // Arrange divides the final height equally between rows, so use the tallest row for every slot.
        double height = (rowHeights.Length == 0 ? 0 : rowHeights.Max()) * rows;
        if (!double.IsInfinity(availableSize.Height))
            height = Math.Min(height, Math.Max(0, availableSize.Height));
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var children = VisibleChildren();
        int count = children.Count;
        if (count == 0) return finalSize;
        ResolveGrid(Rows, Columns, count, out int rows, out int columns);
        double cellWidth = finalSize.Width / columns;
        double cellHeight = finalSize.Height / rows;
        int index = 0;
        foreach (var child in children)
        {
            int r = index / columns, c = index % columns;
            child.Arrange(new Rect(c * cellWidth, r * cellHeight, cellWidth, cellHeight));
            index++;
        }
        return finalSize;
    }
}
