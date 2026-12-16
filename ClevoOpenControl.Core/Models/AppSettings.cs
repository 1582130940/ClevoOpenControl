// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Models;

/// <summary>Persistent user configuration stored in %LOCALAPPDATA%\ClevoOpenControl\settings.json.</summary>
public sealed class AppSettings
{
    public string Language { get; set; } = "auto"; // auto | en | zh-CN | zh-TW
    public ThemePreference Theme { get; set; } = ThemePreference.System;

    public bool OsdEnabled { get; set; } = true;
    public int OsdOpacity { get; set; } = 50; // 20..100 percent
    public int OsdDurationMs { get; set; } = 2000; // integer seconds, 1000..5000 ms (default 2 s)
    public bool FnHotkeysEnabled { get; set; } // Fn hotkey monitoring is opt-in (default off)
    public int SettingsSchema { get; set; } = 6;
    public bool FirstRunCompleted { get; set; }
    public bool StartMinimized { get; set; } = true;
    public bool AutoStart { get; set; } = true;
    public bool CcShieldEnabled { get; set; } = true;
    public UpdateChannel UpdateChannel { get; set; } = UpdateChannel.GitHubRelease;

    public PowerMode LastPowerMode { get; set; } = PowerMode.Entertainment;
    public FanSelectionByMode FanModeByPowerMode { get; set; } = new();
    public bool ActiveFanControl { get; set; } = true;
    public int FanOffsetPercent { get; set; }
    public Dictionary<int, FanCurve> CustomFanCurves { get; set; } = CreateDefaultFanCurves();
    /// <summary>Per-fan firmware/EC default curves captured before custom tables overwrite them.</summary>
    public Dictionary<int, FanCurve> FanDefaults { get; set; } = new();

    public KeyboardState Keyboard { get; set; } = new();
    public int Pl1Watts { get; set; }
    public int Pl2Watts { get; set; }

    public BatteryChargeMode BatteryChargeMode { get; set; } = BatteryChargeMode.Maximum;
    public int BatteryCustomStart { get; set; } = 70;
    public int BatteryCustomStop { get; set; } = 80;

    public double BlueLightLevel { get; set; } // 0..100 continuous percent
    public int Brightness { get; set; } = 80;
    public int Volume { get; set; } = 50;
    public bool Muted { get; set; }

    public string LastNotifiedVersion { get; set; } = string.Empty;
    public bool CcConfigImported { get; set; }
    public bool UnsupportedConfigsCleaned { get; set; }
    public string UpdateChannelName => UpdateChannel.ToString();

    public static Dictionary<int, FanCurve> CreateDefaultFanCurves()
    {
        var result = new Dictionary<int, FanCurve>();
        for (int i = 0; i < 4; i++) result[i] = new FanCurve();
        return result;
    }

    public FanCurve GetFanCurve(int fanIndex)
    {
        if (!CustomFanCurves.TryGetValue(fanIndex, out var curve) || curve.Points.Count != FanCurve.PointCount)
        {
            curve = new FanCurve();
            CustomFanCurves[fanIndex] = curve;
        }
        return curve;
    }

    public FanCurve? GetFanDefault(int fanIndex) =>
        FanDefaults.TryGetValue(fanIndex, out var curve) && curve.Points.Count == FanCurve.PointCount ? curve : null;
}
