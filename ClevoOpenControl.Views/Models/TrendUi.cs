// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Generic;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Views;

/// <summary>Shared setup for the trend range dropdown, series definitions and selectable legends.</summary>
public static class TrendUi
{
    public static readonly IReadOnlyList<int> RangeMinutes = SettingChoices.TrendRangeMinutes;
    public static readonly Color CpuColor = Color.FromArgb(255, 0x2B, 0x7F, 0xFF);
    public static readonly Color GpuColor = Color.FromArgb(255, 0xF9, 0x73, 0x16);
    public static readonly Color FanColor = Color.FromArgb(255, 0x10, 0xB9, 0x81);
    public static readonly Color Fan2Color = Color.FromArgb(255, 0x06, 0xB6, 0xD4);
    public static readonly Color Fan3Color = Color.FromArgb(255, 0x3B, 0x82, 0xF6);
    public static readonly Color Fan4Color = Color.FromArgb(255, 0x8B, 0x5C, 0xF6);
    public static readonly Color PowerCpuColor = Color.FromArgb(255, 0x8B, 0x5C, 0xF6);
    public static readonly Color PowerIaColor = Color.FromArgb(255, 0x63, 0x66, 0xF1);
    public static readonly Color PowerGtColor = Color.FromArgb(255, 0x06, 0xB6, 0xD4);
    public static readonly Color PowerDramColor = Color.FromArgb(255, 0x10, 0xB9, 0x81);
    public static readonly Color PowerGpuColor = Color.FromArgb(255, 0xEC, 0x48, 0x99);
    public static readonly Color PowerGpuAuxColor = Color.FromArgb(255, 0xF5, 0x9E, 0x0B);
    public static readonly Color TempPchColor = Color.FromArgb(255, 0x10, 0xB9, 0x81);
    public static readonly Color TempHotspotColor = Color.FromArgb(255, 0xEF, 0x44, 0x44);
    public static readonly Color TempVramColor = Color.FromArgb(255, 0xEC, 0x48, 0x99);
    public static readonly Color TempMemColor = Color.FromArgb(255, 0x8B, 0x5C, 0xF6);
    public static readonly Color TempDiskColor = Color.FromArgb(255, 0x06, 0xB6, 0xD4);

    public static void InitializeRangeCombo(ComboBox combo)
    {
        combo.Items.Clear();
        foreach (int minutes in RangeMinutes)
            combo.Items.Add(new ComboBoxItem { Tag = minutes });
    }

    public static void ApplyLanguage(ComboBox combo, LocalizationService loc)
    {
        string[] labels = [loc["Trend.Range15"], loc["Trend.Range60"], loc["Trend.Range180"]];
        for (int i = 0; i < combo.Items.Count && i < labels.Length; i++)
        {
            if (combo.Items[i] is ComboBoxItem item) item.Content = labels[i];
        }
    }

    public static void SelectRange(ComboBox combo, int minutes)
    {
        foreach (var item in combo.Items)
        {
            if (item is ComboBoxItem { Tag: int value } && value == minutes)
            {
                combo.SelectedItem = item;
                return;
            }
        }
    }

    public static int GetSelectedRange(ComboBox combo, int fallback)
    {
        if (combo.SelectedItem is ComboBoxItem { Tag: int value }) return value;
        if (combo.SelectedItem is ComboBoxItem { Tag: string text } && int.TryParse(text, out int parsed)) return parsed;
        return fallback;
    }

    /// <summary>
    /// Populates the header series picker dropdown (when multiple series exist) and
    /// renders legend dots for only the currently visible series.
    /// </summary>
    public static void BuildSelectableLegend(
        Panel host,
        DropDownButton pickerButton,
        IReadOnlyList<(int Key, TrendSeries Series)> available,
        HashSet<int> enabledKeys,
        Action onChanged)
    {
        RenderLegendDots(host, available, enabledKeys);

        pickerButton.Content = AppServices.Loc["Trend.SelectSeries"];
        if (available.Count > 1)
        {
            if (pickerButton.Flyout is Flyout { IsOpen: true })
            {
                pickerButton.Visibility = Visibility.Visible;
                return;
            }
            var panel = new StackPanel { Spacing = 2 };
            Brush checkedBg = new SolidColorBrush(ThemeResources.AccentFillColor(pickerButton));
            Brush checkedFg = new SolidColorBrush(ThemeResources.OnAccentColor(pickerButton));
            Brush uncheckedBorder = ThemeResources.Brush(pickerButton, "ControlStrokeColorDefaultBrush", Windows.UI.Color.FromArgb(140, 180, 180, 180));
            Brush transparent = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
            foreach (var (key, series) in available)
            {
                int capturedKey = key;
                bool isChecked = enabledKeys.Contains(key);
                var checkGlyph = new FontIcon
                {
                    Glyph = "\uE73E",
                    FontSize = 11,
                    Foreground = checkedFg,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Visibility = isChecked ? Visibility.Visible : Visibility.Collapsed,
                };
                var checkBox = new Border
                {
                    Width = 18,
                    Height = 18,
                    CornerRadius = new CornerRadius(4),
                    Background = isChecked ? checkedBg : transparent,
                    BorderBrush = isChecked ? checkedBg : uncheckedBorder,
                    BorderThickness = new Thickness(isChecked ? 0 : 1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = checkGlyph,
                };
                var text = new TextBlock
                {
                    Text = series.Name,
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 0, 0),
                };
                OpticalText.SetCenter(text, true);
                var row = new Grid { VerticalAlignment = VerticalAlignment.Center };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(checkBox, 0);
                Grid.SetColumn(text, 1);
                row.Children.Add(checkBox);
                row.Children.Add(text);

                var itemBtn = new Button
                {
                    Content = row,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Background = transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(6, 5, 10, 5),
                    MinHeight = 30,
                };
                itemBtn.Click += (_, _) =>
                {
                    bool next = !enabledKeys.Contains(capturedKey);
                    if (next)
                    {
                        enabledKeys.Add(capturedKey);
                    }
                    else
                    {
                        if (enabledKeys.Count <= 1) return;
                        enabledKeys.Remove(capturedKey);
                    }
                    checkBox.Background = next ? checkedBg : transparent;
                    checkBox.BorderBrush = next ? checkedBg : uncheckedBorder;
                    checkBox.BorderThickness = new Thickness(next ? 0 : 1);
                    checkGlyph.Visibility = next ? Visibility.Visible : Visibility.Collapsed;
                    RenderLegendDots(host, available, enabledKeys);
                    onChanged();
                };
                panel.Children.Add(itemBtn);
            }
            var flyout = new Flyout
            {
                Content = panel,
                Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft,
                AreOpenCloseAnimationsEnabled = false,
            };
            if (Application.Current.Resources.TryGetValue("AppFlyoutPresenterStyle", out var styleObj) && styleObj is Style presenterStyle)
                flyout.FlyoutPresenterStyle = presenterStyle;
            pickerButton.Flyout = flyout;
            pickerButton.Visibility = Visibility.Visible;
        }
        else
        {
            pickerButton.Flyout = null;
            pickerButton.Visibility = Visibility.Collapsed;
        }
    }

    private static void RenderLegendDots(
        Panel host,
        IReadOnlyList<(int Key, TrendSeries Series)> available,
        HashSet<int> enabledKeys)
    {
        host.Children.Clear();
        Style? captionStyle = Application.Current.Resources.TryGetValue("CaptionTextStyle", out var cap) ? cap as Style : null;
        Style? dotStyle = Application.Current.Resources.TryGetValue("LegendDotStyle", out var dot) ? dot as Style : null;
        foreach (var (key, series) in available)
        {
            if (!enabledKeys.Contains(key)) continue;
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 14, 2),
                VerticalAlignment = VerticalAlignment.Center,
            };
            row.Children.Add(new Border
            {
                Style = dotStyle,
                Background = new SolidColorBrush(series.Color),
            });
            row.Children.Add(new TextBlock
            {
                Text = series.Name,
                Style = captionStyle,
                VerticalAlignment = VerticalAlignment.Center,
            });
            host.Children.Add(row);
        }
    }

    private static string FormatTemp(double v) => v.ToString("0.#", CultureInfo.CurrentCulture) + " °C";
    private static string FormatRpm(double v) => v.ToString("0", CultureInfo.CurrentCulture) + " RPM";
    private static string FormatWatt(double v) => v.ToString("0.#", CultureInfo.CurrentCulture) + " W";
    private static string FormatPercent(double v) => v.ToString("0.#", CultureInfo.CurrentCulture) + "%";

    public static TrendSeries[] PowerSeries(LocalizationService loc) =>
    [
        new TrendSeries
        {
            Name = loc["Trend.CpuPower"],
            Color = PowerCpuColor,
            Value = p => p.CpuPowerW,
            FormatValue = FormatWatt,
        },
        new TrendSeries
        {
            Name = loc["Trend.CpuIaPower"],
            Color = PowerIaColor,
            Value = p => p.CpuIaPowerW,
            FormatValue = FormatWatt,
        },
        new TrendSeries
        {
            Name = loc["Trend.CpuGtPower"],
            Color = PowerGtColor,
            Value = p => p.CpuGtPowerW,
            FormatValue = FormatWatt,
        },
        new TrendSeries
        {
            Name = loc["Trend.CpuDramPower"],
            Color = PowerDramColor,
            Value = p => p.CpuDramPowerW,
            FormatValue = FormatWatt,
        },
        new TrendSeries
        {
            Name = loc["Trend.GpuPower"],
            Color = PowerGpuColor,
            Value = p => p.GpuPowerW,
            FormatValue = FormatWatt,
        },
        new TrendSeries
        {
            Name = loc["Trend.GpuAuxPower"],
            Color = PowerGpuAuxColor,
            Value = p => p.GpuAuxPowerW,
            FormatValue = FormatWatt,
        },
    ];

    public static TrendSeries[] TemperatureSeries(LocalizationService loc) =>
    [
        new TrendSeries
        {
            Name = loc["Trend.CpuTemp"],
            Color = CpuColor,
            Value = p => p.CpuTemperatureC,
            FormatValue = FormatTemp,
        },
        new TrendSeries
        {
            Name = loc["Trend.GpuTemp"],
            Color = GpuColor,
            Value = p => p.GpuTemperatureC,
            FormatValue = FormatTemp,
        },
        new TrendSeries
        {
            Name = loc["Trend.PchTemp"],
            Color = TempPchColor,
            Value = p => p.PchTemperatureC,
            FormatValue = FormatTemp,
        },
        new TrendSeries
        {
            Name = loc["Trend.GpuHotspotTemp"],
            Color = TempHotspotColor,
            Value = p => p.GpuHotspotTemperatureC,
            FormatValue = FormatTemp,
        },
        new TrendSeries
        {
            Name = loc["Trend.GpuVramTemp"],
            Color = TempVramColor,
            Value = p => p.GpuMemoryTemperatureC,
            FormatValue = FormatTemp,
        },
        new TrendSeries
        {
            Name = loc["Trend.MemoryTemp"],
            Color = TempMemColor,
            Value = p => p.MemoryTemperatureC,
            FormatValue = FormatTemp,
        },
        new TrendSeries
        {
            Name = loc["Trend.DiskTemp"],
            Color = TempDiskColor,
            Value = p => p.DiskTemperatureC,
            FormatValue = FormatTemp,
        },
    ];

    public static TrendSeries[] FanSeries(LocalizationService loc) =>
    [
        new TrendSeries
        {
            Name = loc["Trend.CpuFan"],
            Color = FanColor,
            Value = p => p.CpuFanRpm,
            FormatValue = FormatRpm,
        },
        new TrendSeries
        {
            Name = loc["Trend.GpuFan"],
            Color = Fan2Color,
            Value = p => p.GpuFanRpm,
            FormatValue = FormatRpm,
        },
        new TrendSeries
        {
            Name = loc["Trend.GpuFan2"],
            Color = Fan3Color,
            Value = p => p.GpuFan2Rpm,
            FormatValue = FormatRpm,
        },
        new TrendSeries
        {
            Name = loc["Trend.SystemFan"],
            Color = Fan4Color,
            Value = p => p.SystemFanRpm,
            FormatValue = FormatRpm,
        },
    ];

    public static TrendSeries[] BatterySeries(LocalizationService loc) =>
    [
        new TrendSeries
        {
            Name = loc["Trend.BatteryLevel"],
            Color = CpuColor,
            Value = p => p.BatteryPercent,
            FormatValue = FormatPercent,
        },
        new TrendSeries
        {
            Name = loc["Trend.ChargePower"],
            Color = FanColor,
            RightAxis = true,
            Value = p => p.BatteryChargeW,
            FormatValue = FormatWatt,
        },
        new TrendSeries
        {
            Name = loc["Trend.DischargePower"],
            Color = GpuColor,
            RightAxis = true,
            Value = p => p.BatteryDischargeW,
            FormatValue = FormatWatt,
        },
    ];
}
