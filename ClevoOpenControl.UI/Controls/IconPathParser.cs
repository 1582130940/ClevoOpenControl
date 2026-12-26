// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace ClevoOpenControl.Controls;

/// <summary>Parses XAML path markup for icon controls; Fluent paths keep the SVG nonzero fill rule.</summary>
internal static class IconPathParser
{
    internal static Geometry? Parse(string? data, bool nonzero = false)
    {
        if (string.IsNullOrWhiteSpace(data)) return null;
        try
        {
            if (XamlBindingHelper.ConvertValue(typeof(Geometry), data) is not Geometry geometry) return null;
            if (!nonzero) return geometry;
            switch (geometry)
            {
                case PathGeometry path:
                    path.FillRule = FillRule.Nonzero;
                    break;
                case GeometryGroup group:
                    group.FillRule = FillRule.Nonzero;
                    break;
            }
            return geometry;
        }
        catch
        {
            return null;
        }
    }
}
