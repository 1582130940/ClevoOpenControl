// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Views;

public sealed class FanPointRow : ObservableObject
{
    private int _temperature;
    private int _duty;
    private int _offsetPercent;
    public event EventHandler? Changed;
    public int Index { get; init; }
    public string TemperatureLabel { get; init; } = string.Empty;
    public string DutyLabel { get; init; } = string.Empty;
    /// <summary>Compatibility fallback: legacy 4-point curves keep the first and last points firmware-owned.</summary>
    public bool IsReadOnly { get; init; }
    public int Temperature
    {
        get => _temperature;
        set { if (SetProperty(ref _temperature, Math.Clamp(value, 0, FanCurve.MaxTemperatureC))) Changed?.Invoke(this, EventArgs.Empty); }
    }
    public int Duty
    {
        get => _duty;
        set
        {
            if (!SetProperty(ref _duty, SettingRanges.FanCurveDuty.Clamp(value))) return;
            OnPropertyChanged(nameof(EffectiveDuty));
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
    /// <summary>Curve duty after the EC fan offset is applied, capped at 100%.</summary>
    public int EffectiveDuty => SettingRanges.FanCurveDuty.Clamp(_duty + _offsetPercent);
    public bool OffsetActive => _offsetPercent > 0;
    public int OffsetPercent
    {
        get => _offsetPercent;
        set
        {
            int clamped = SettingRanges.FanCurveDuty.Clamp(value);
            if (!SetProperty(ref _offsetPercent, clamped)) return;
            OnPropertyChanged(nameof(EffectiveDuty));
            OnPropertyChanged(nameof(OffsetActive));
        }
    }
}

public sealed class FanOption
{
    public FanMode Mode { get; init; }
    public string Label { get; init; } = string.Empty;
    public override string ToString() => Label;
}

public static class FanOptionBuilder
{
    // Unconfirmed choices are display-only. Leaving the selector empty lets the user
    // pick the same mode again with mouse or keyboard, without an extra Apply action.
    internal static void Select(ComboBox combo, TextBlock placeholder, FanMode? current, bool pending)
    {
        var item = combo.Items.OfType<FanOption>().FirstOrDefault(o => o.Mode == current);
        combo.SelectedItem = pending ? null : item;
        placeholder.Text = item?.Label ?? (current.HasValue ? AppServices.Loc[$"FanMode.{current}"] : AppServices.Loc["Common.Unknown"]);
        placeholder.Visibility = combo.SelectedItem is null ? Visibility.Visible : Visibility.Collapsed;
    }

    public static List<FanOption> Build(PowerMode powerMode, LocalizationService loc, HardwareCapabilities caps)
    {
        var options = new List<FanOption> { new() { Mode = FanMode.Auto, Label = loc["FanMode.Auto"] } };
        if (caps.HasLegacyClevoEc)
        {
            // The legacy EC only accepts Auto and full-speed Max.
            options.Add(new FanOption { Mode = FanMode.Max, Label = loc["FanMode.Max"] });
            return options;
        }
        bool hasTurbo = caps.HasFanTurbo;
        switch (powerMode)
        {
            case PowerMode.Performance:
                options.Add(new FanOption { Mode = FanMode.Max, Label = loc["FanMode.Max"] });
                options.Add(new FanOption { Mode = FanMode.Custom, Label = loc["FanMode.Custom"] });
                if (hasTurbo) options.Add(new FanOption { Mode = FanMode.MaxQ, Label = loc["FanMode.Turbo"] });
                break;
            case PowerMode.Entertainment:
            case PowerMode.PowerSaving:
                options.Add(new FanOption { Mode = FanMode.Silent, Label = loc["FanMode.Silent"] });
                options.Add(new FanOption { Mode = FanMode.Max, Label = loc["FanMode.Max"] });
                options.Add(new FanOption { Mode = FanMode.Custom, Label = loc["FanMode.Custom"] });
                break;
            default:
                options.Add(new FanOption { Mode = FanMode.Max, Label = loc["FanMode.Max"] });
                options.Add(new FanOption { Mode = FanMode.Custom, Label = loc["FanMode.Custom"] });
                break;
        }
        return options;
    }
}
