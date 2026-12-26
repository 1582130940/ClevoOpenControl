// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Generic;
using System.Globalization;
using Microsoft.UI.Xaml.Controls;
using Windows.UI;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Views;

/// <summary>Shared setup for the trend range dropdown and series definitions.</summary>
public static class TrendUi
{
    public static readonly IReadOnlyList<int> RangeMinutes = SettingChoices.TrendRangeMinutes;
    public static readonly Color CpuColor = Color.FromArgb(255, 0x2B, 0x7F, 0xFF);
    public static readonly Color GpuColor = Color.FromArgb(255, 0xF9, 0x73, 0x16);
    public static readonly Color FanColor = Color.FromArgb(255, 0x10, 0xB9, 0x81);
    public static readonly Color Fan2Color = Color.FromArgb(255, 0x06, 0xB6, 0xD4);
    public static readonly Color PowerCpuColor = Color.FromArgb(255, 0x8B, 0x5C, 0xF6);
    public static readonly Color PowerGpuColor = Color.FromArgb(255, 0xEC, 0x48, 0x99);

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
            Name = loc["Trend.GpuPower"],
            Color = PowerGpuColor,
            Value = p => p.GpuPowerW,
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
            Name = loc["Trend.CpuFan"],
            Color = FanColor,
            RightAxis = true,
            Value = p => p.CpuFanRpm,
            FormatValue = FormatRpm,
        },
        new TrendSeries
        {
            Name = loc["Trend.GpuFan"],
            Color = Fan2Color,
            RightAxis = true,
            Value = p => p.GpuFanRpm,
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
