// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace ClevoOpenControl.Controls;

/// <summary>Minimal WinUI WrapPanel.</summary>
public sealed class WrapPanel : Panel
{
    private readonly Dictionary<UIElement, long> _visibilityCallbacks = new();

    public static readonly DependencyProperty OrientationProperty = DependencyProperty.Register(
        nameof(Orientation), typeof(Orientation), typeof(WrapPanel),
        new PropertyMetadata(Orientation.Horizontal, OnOrientationChanged));

    public Orientation Orientation
    {
        get => (Orientation)GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    private static void OnOrientationChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((WrapPanel)d).InvalidateMeasure();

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

    protected override Size MeasureOverride(Size availableSize)
    {
        SyncChildVisibilityCallbacks();
        bool horizontal = Orientation == Orientation.Horizontal;
        double lineSize = 0, lineExtent = 0;
        double totalWidth = 0, totalHeight = 0;
        double availableLine = horizontal ? availableSize.Width : availableSize.Height;
        // Use a large finite main-axis constraint: WinUI text/content presenters can report
        // a collapsed desired width when measured with infinity.
        var childConstraint = horizontal
            ? new Size(100000, availableSize.Height)
            : new Size(availableSize.Width, 100000);
        foreach (UIElement child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            child.Measure(childConstraint);
            var desired = child.DesiredSize;
            if (horizontal)
            {
                if (lineSize + desired.Width > availableLine + 0.5 && lineSize > 0)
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
                if (lineSize + desired.Height > availableLine + 0.5 && lineSize > 0)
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
                // A non-stretched WrapPanel is arranged at exactly its desired width; a
                // fractional rounding difference must not push the last child to a new line.
                if (linePos + desired.Width > finalSize.Width + 0.5 && linePos > 0)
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
                if (linePos + desired.Height > finalSize.Height + 0.5 && linePos > 0)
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
