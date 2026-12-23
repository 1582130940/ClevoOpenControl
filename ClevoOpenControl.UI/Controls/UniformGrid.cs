// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace ClevoOpenControl.Controls;

/// <summary>Minimal WinUI UniformGrid panel.</summary>
public sealed class UniformGrid : Panel
{
    public static readonly DependencyProperty RowsProperty = DependencyProperty.Register(
        nameof(Rows), typeof(int), typeof(UniformGrid), new PropertyMetadata(0));

    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(
        nameof(Columns), typeof(int), typeof(UniformGrid), new PropertyMetadata(0));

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

    private void ResolveGrid(int count, out int rows, out int columns)
    {
        rows = Math.Max(1, Rows);
        columns = Math.Max(1, Columns);
        if (Rows == 0 && Columns == 0)
        {
            columns = (int)Math.Ceiling(Math.Sqrt(count));
            rows = (int)Math.Ceiling(count / (double)columns);
        }
        else if (Rows == 0)
        {
            rows = (int)Math.Ceiling(count / (double)columns);
        }
        else if (Columns == 0)
        {
            columns = (int)Math.Ceiling(count / (double)rows);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        int count = Children.Count;
        if (count == 0) return new Size(0, 0);
        ResolveGrid(count, out int rows, out int columns);
        bool finiteWidth = !double.IsInfinity(availableSize.Width);
        bool finiteHeight = !double.IsInfinity(availableSize.Height);
        double cellWidth = finiteWidth ? availableSize.Width / columns : double.PositiveInfinity;
        double cellHeight = finiteHeight ? availableSize.Height / rows : double.PositiveInfinity;

        var columnWidths = new double[columns];
        var rowHeights = new double[rows];
        int index = 0;
        foreach (UIElement child in Children)
        {
            child.Measure(new Size(cellWidth, cellHeight));
            if (child.Visibility == Visibility.Collapsed) continue;
            int r = index / columns, c = index % columns;
            if (r < rows)
            {
                columnWidths[c] = Math.Max(columnWidths[c], child.DesiredSize.Width);
                rowHeights[r] = Math.Max(rowHeights[r], child.DesiredSize.Height);
            }
            index++;
        }

        double width = finiteWidth ? availableSize.Width : columnWidths.Sum();
        double height = finiteHeight ? availableSize.Height : rowHeights.Sum();
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        int count = Children.Count;
        if (count == 0) return finalSize;
        ResolveGrid(count, out int rows, out int columns);
        double cellWidth = finalSize.Width / columns;
        double cellHeight = finalSize.Height / rows;
        int index = 0;
        foreach (UIElement child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            int r = index / columns, c = index % columns;
            child.Arrange(new Rect(c * cellWidth, r * cellHeight, cellWidth, cellHeight));
            index++;
        }
        return finalSize;
    }
}
