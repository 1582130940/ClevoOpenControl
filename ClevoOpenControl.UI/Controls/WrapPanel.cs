// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace ClevoOpenControl.Controls;

/// <summary>Minimal WinUI WrapPanel.</summary>
public sealed class WrapPanel : Panel
{
    public static readonly DependencyProperty OrientationProperty = DependencyProperty.Register(
        nameof(Orientation), typeof(Orientation), typeof(WrapPanel),
        new PropertyMetadata(Orientation.Horizontal));

    public Orientation Orientation
    {
        get => (Orientation)GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        bool horizontal = Orientation == Orientation.Horizontal;
        double lineSize = 0, lineExtent = 0;
        double totalWidth = 0, totalHeight = 0;
        foreach (UIElement child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            child.Measure(availableSize);
            var desired = child.DesiredSize;
            if (horizontal)
            {
                if (lineSize + desired.Width > availableSize.Width && lineSize > 0)
                {
                    totalWidth = Math.Max(totalWidth, lineSize);
                    totalHeight += lineExtent;
                    lineSize = 0;
                    lineExtent = 0;
                }
                lineSize += desired.Width;
                lineExtent = Math.Max(lineExtent, desired.Height);
            }
            else
            {
                if (lineSize + desired.Height > availableSize.Height && lineSize > 0)
                {
                    totalHeight = Math.Max(totalHeight, lineSize);
                    totalWidth += lineExtent;
                    lineSize = 0;
                    lineExtent = 0;
                }
                lineSize += desired.Height;
                lineExtent = Math.Max(lineExtent, desired.Width);
            }
        }
        if (horizontal)
        {
            totalWidth = Math.Max(totalWidth, lineSize);
            totalHeight += lineExtent;
        }
        else
        {
            totalHeight = Math.Max(totalHeight, lineSize);
            totalWidth += lineExtent;
        }
        return new Size(totalWidth, totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        bool horizontal = Orientation == Orientation.Horizontal;
        double linePos = 0, crossPos = 0, lineThickness = 0;
        foreach (UIElement child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            var desired = child.DesiredSize;
            if (horizontal)
            {
                if (linePos + desired.Width > finalSize.Width && linePos > 0)
                {
                    linePos = 0;
                    crossPos += lineThickness;
                    lineThickness = 0;
                }
                child.Arrange(new Rect(linePos, crossPos, desired.Width, desired.Height));
                linePos += desired.Width;
                lineThickness = Math.Max(lineThickness, desired.Height);
            }
            else
            {
                if (linePos + desired.Height > finalSize.Height && linePos > 0)
                {
                    linePos = 0;
                    crossPos += lineThickness;
                    lineThickness = 0;
                }
                child.Arrange(new Rect(crossPos, linePos, desired.Width, desired.Height));
                linePos += desired.Height;
                lineThickness = Math.Max(lineThickness, desired.Width);
            }
        }
        return finalSize;
    }
}
