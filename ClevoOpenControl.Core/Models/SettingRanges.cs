// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace ClevoOpenControl.Models;

/// <summary>
/// Inclusive numeric bounds and default for a persisted setting or hardware value.
/// Clamp and Contains are pure: callers keep assigning each result independently across
/// multiple edits instead of sharing mutable state through the range.
/// </summary>
public readonly record struct ValueRange(int Min, int Max, int Default)
{
    public bool Contains(int value) => value >= Min && value <= Max;

    public bool Contains(double value) => value >= Min && value <= Max;

    public int Clamp(int value) => Math.Clamp(value, Min, Max);

    public double Clamp(double value) => Math.Clamp(value, Min, Max);

    public int Normalize(int value, out bool changed)
    {
        int clamped = Clamp(value);
        changed = clamped != value;
        return clamped;
    }
}

/// <summary>Single source of truth for ranges reused by settings validation, hardware I/O and pages.</summary>
public static class SettingRanges
{
    public static readonly ValueRange Percent = new(0, 100, 50);
    public static readonly ValueRange Brightness = new(0, 100, 80);
    public static readonly ValueRange Volume = new(0, 100, 50);
    public static readonly ValueRange BlueLight = new(0, 100, 0);
    public static readonly ValueRange OsdOpacityPercent = new(0, 100, 50);
    public static readonly ValueRange OsdDurationMs = new(1000, 5000, AppSettings.DefaultOsdDurationMs);
    public static readonly ValueRange TelemetryIntervalMs = new(1000, 5000, AppSettings.DefaultTelemetryIntervalMs);
    public static readonly ValueRange TelemetryRuntimeIntervalMs = new(500, 10000, AppSettings.DefaultTelemetryIntervalMs);
    public static readonly ValueRange TrendRangeMinutes = new(15, 180, 60);
    public static readonly ValueRange FanOffsetPercent = new(0, 100, 0);
    public static readonly ValueRange FanCurveDuty = new(0, 100, 0);
    public static readonly ValueRange FanCurveTemperature = new(0, FanCurve.MaxTemperatureC, 0);
    public static readonly ValueRange BatteryCustomStart = new(1, 99, 70);
    public static readonly ValueRange BatteryCustomStop = new(2, 100, 80);
    public static readonly ValueRange KeyboardBrightness = new(0, 5, 2);
    public static readonly ValueRange KeyboardBrightnessMax = new(1, 5, 5);
    public static readonly ValueRange KeyboardBrightnessIndex = new(0, 4, 2);
    public static readonly ValueRange KeyboardSpeed = new(1, 3, 2);
    public static readonly ValueRange KeyboardSpeedIndex = new(0, 2, 1);
    public static readonly ValueRange KeyboardSleepSeconds = new(5, 43200, 30);
    public static readonly ValueRange LightBarBrightness = new(0, 4, 2);
    public static readonly ValueRange LightBarSnapshotBrightness = new(1, 4, 2);
    public static readonly ValueRange LightBarSpeed = new(1, 3, 2);

    /// <summary>OSD duration persists as whole seconds in the persisted range.</summary>
    public static bool IsValidOsdDurationMs(int milliseconds) =>
        milliseconds % 1000 == 0 && OsdDurationMs.Contains(milliseconds);
}

/// <summary>Discrete dropdown choices for settings that are not a continuous range.</summary>
public static class SettingChoices
{
    public static IReadOnlyList<int> LogRetentionDays { get; } = [3, 7, 15, 30];
    public static IReadOnlyList<int> UpdateCheckIntervalHours { get; } = [12, 24, 72, 168];
    public static IReadOnlyList<int> TelemetryIntervalMs { get; } = [1000, 2000, 3000, 5000];
    public static IReadOnlyList<int> OsdDurationSeconds { get; } = [1, 2, 3, 4, 5];
    public static IReadOnlyList<int> TrendRangeMinutes { get; } = [15, 60, 180];

    public static bool Contains(IReadOnlyList<int> choices, int value)
    {
        for (int i = 0; i < choices.Count; i++)
            if (choices[i] == value) return true;
        return false;
    }
}
