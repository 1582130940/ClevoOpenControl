// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Views;

public sealed class FanPointRow : ObservableObject
{
    private int _temperature;
    private int _duty;
    public event EventHandler? Changed;
    public int Index { get; init; }
    public int Temperature
    {
        get => _temperature;
        set { if (SetProperty(ref _temperature, Math.Clamp(value, 0, 120))) Changed?.Invoke(this, EventArgs.Empty); }
    }
    public int Duty
    {
        get => _duty;
        set { if (SetProperty(ref _duty, Math.Clamp(value, 0, 100))) Changed?.Invoke(this, EventArgs.Empty); }
    }
}

public sealed class FanOption
{
    public FanMode Mode { get; init; }
    public string Label { get; init; } = string.Empty;
    public bool IsEnabled { get; init; } = true;
    public string? ToolTip { get; init; }
    public override string ToString() => Label;
}

public static class FanOptionBuilder
{
    public static List<FanOption> Build(PowerMode powerMode, LocalizationService loc, bool hasTurbo, bool turboFanOn = false)
    {
        FanOption Custom() => new()
        {
            Mode = FanMode.Custom,
            Label = loc["FanMode.Custom"],
            IsEnabled = !turboFanOn,
            ToolTip = turboFanOn ? loc["Fan.Custom.TurboOn"] : null,
        };
        var options = new List<FanOption> { new() { Mode = FanMode.Auto, Label = loc["FanMode.Auto"] } };
        switch (powerMode)
        {
            case PowerMode.Performance:
                options.Add(new FanOption { Mode = FanMode.Max, Label = loc["FanMode.Max"] });
                options.Add(Custom());
                if (hasTurbo) options.Add(new FanOption { Mode = FanMode.MaxQ, Label = loc["FanMode.Turbo"] });
                break;
            case PowerMode.Entertainment:
            case PowerMode.PowerSaving:
                options.Add(new FanOption { Mode = FanMode.Silent, Label = loc["FanMode.Silent"] });
                options.Add(new FanOption { Mode = FanMode.Max, Label = loc["FanMode.Max"] });
                options.Add(Custom());
                break;
            default:
                options.Add(new FanOption { Mode = FanMode.Max, Label = loc["FanMode.Max"] });
                options.Add(Custom());
                break;
        }
        return options;
    }
}
