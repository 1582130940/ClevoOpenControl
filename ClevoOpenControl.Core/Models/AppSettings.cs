// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json.Serialization;

namespace ClevoOpenControl.Models;

/// <summary>Persistent user configuration stored in %LOCALAPPDATA%\ClevoOpenControl\settings.json.</summary>
public sealed class AppSettings
{
    public string Language { get; set; } = "auto"; // auto | a code declared in Assets/Lang/languages.json
    public ThemePreference Theme { get; set; } = ThemePreference.System;

    public bool OsdEnabled { get; set; } = true;
    public int OsdOpacity { get; set; } = 50; // 0..100 percent
    public const int DefaultOsdDurationMs = 2000;
    public int OsdDurationMs { get; set; } = DefaultOsdDurationMs; // integer seconds, 1000..5000 ms (default 2 s)
    public int LogRetentionDays { get; set; } = 3; // 3 / 7 / 15 / 30 days
    public int SettingsSchema { get; set; } = 14;
    public bool FirstRunCompleted { get; set; }
    public bool StartMinimized { get; set; } = true;
    public bool AutoStart { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool TrayStatusEnabled { get; set; } = true;
    public const int DefaultTelemetryIntervalMs = 2000;
    public int TelemetryIntervalMs { get; set; } = DefaultTelemetryIntervalMs;
    /// <summary>Use LibreHardwareMonitor as a fallback for GPU sensor fields the vendor/OS interfaces omit.</summary>
    // Legacy JSON key retained so existing settings keep the chosen value.
    [JsonPropertyName("SupplementalGpuSensors")]
    public bool GpuSensorEnhancement { get; set; } = true;
    /// <summary>Show the memory chip clock or the effective data rate on the dashboard.</summary>
    public VramClockDisplayMode VramClockDisplay { get; set; } = VramClockDisplayMode.Frequency;
    public bool CcShieldEnabled { get; set; } = true;
    public bool ShowPowerTrend { get; set; } = true;
    public bool ShowTemperatureTrend { get; set; } = true;
    public bool ShowBatteryTrend { get; set; } = true;
    public int TrendRangeMinutes { get; set; } = 60;
    public UpdateChannel UpdateChannel { get; set; } = UpdateChannel.GitHubRelease;
    public const int DefaultUpdateCheckIntervalHours = 24;
    public bool AutoUpdateCheck { get; set; } = true;
    public int UpdateCheckIntervalHours { get; set; } = DefaultUpdateCheckIntervalHours; // 12 / 24 / 72 / 168 hours
    public DateTimeOffset LastUpdateCheckUtc { get; set; }
    public string LastNotifiedUpdateVersion { get; set; } = string.Empty;
    public string LastKnownUpdateVersion { get; set; } = string.Empty;
    public string LastKnownUpdateTitle { get; set; } = string.Empty;
    public string LastKnownUpdateUrl { get; set; } = string.Empty;

    public PowerMode LastPowerMode { get; set; } = PowerMode.Entertainment;
    public FanSelectionByMode FanModeByPowerMode { get; set; } = new();
    public bool ActiveFanControl { get; set; } = true;
    public bool FanOffsetEnabled { get; set; }
    public int FanOffsetPercent { get; set; }
    /// <summary>Custom fan curves stored separately per power mode and per fan (CC profile_Fan.xml layout).</summary>
    public Dictionary<PowerMode, Dictionary<int, FanCurve>> CustomFanCurvesByMode { get; set; } = CreateDefaultFanCurvesByMode();
    /// <summary>
    /// Compatibility fallback: saved 4-point curves for firmware using DCHU command 13/14
    /// instead of the modern 10-point package 40-43 table. The EC table is global, not per mode.
    /// </summary>
    public Dictionary<int, FanCurve> LegacyFanCurves { get; set; } = CreateDefaultLegacyFanCurves();

    /// <summary>Inactive per-mode edits that cannot be represented by the current fan table.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FanCurveArchive? FanCurveArchive { get; set; }

    /// <summary>Single-curve settings used before 0.0.1.9; migrated into every power mode on load.</summary>
    [JsonPropertyName("CustomFanCurves")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<int, FanCurve>? LegacyCustomFanCurves { get; set; }

    public KeyboardState Keyboard { get; set; } = new();
    /// <summary>Last lit keyboard state captured by "Turn off"; used by "Restore".</summary>
    public KeyboardState? LastLitKeyboard { get; set; }
    public LightBarSnapshot? LastLitLightBar { get; set; }
    public int Pl1Watts { get; set; }
    public int Pl2Watts { get; set; }

    public BatteryChargeMode BatteryChargeMode { get; set; } = BatteryChargeMode.Maximum;
    public int BatteryCustomStart { get; set; } = 70;
    public int BatteryCustomStop { get; set; } = 80;

    public double BlueLightLevel { get; set; } // 0..100 continuous percent
    public int Brightness { get; set; } = 80;
    public int Volume { get; set; } = 50;
    public bool Muted { get; set; }

    public string LastHardwareModel { get; set; } = string.Empty;
    public string LastHardwareBoard { get; set; } = string.Empty;
    public string LastHardwareAcpi { get; set; } = string.Empty;
    /// <summary>
    /// Snapshot of the last supported hardware capability set used to detect firmware/hardware
    /// changes and migrate saved settings even when the model and board strings are unchanged.
    /// </summary>
    public string LastHardwareCapabilitySignature { get; set; } = string.Empty;
    /// <summary>Previous fan table format (false = 10-point, true = classic 4-point) for migration direction.</summary>
    public bool LastLegacyFanTable { get; set; }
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

    public static Dictionary<PowerMode, Dictionary<int, FanCurve>> CreateDefaultFanCurvesByMode()
    {
        var result = new Dictionary<PowerMode, Dictionary<int, FanCurve>>();
        foreach (PowerMode mode in Enum.GetValues<PowerMode>())
            result[mode] = CreateDefaultFanCurves();
        return result;
    }

    public static Dictionary<int, FanCurve> CreateDefaultLegacyFanCurves()
    {
        var result = new Dictionary<int, FanCurve>();
        for (int i = 0; i < 3; i++)
            result[i] = new FanCurve { Points = FanCurve.CreateLegacyDefaultPoints() };
        return result;
    }

    // JSON nulls bypass property initializers, including inside an archived point list.
    internal static bool HasPoints(FanCurve? curve, int count) =>
        curve?.Points is { } points && points.Count == count && points.All(p => p is not null);

    /// <summary>Returns all fan curves for a power mode, filling missing fans with the built-in template.</summary>
    public Dictionary<int, FanCurve> GetFanCurves(PowerMode mode)
    {
        CustomFanCurvesByMode ??= CreateDefaultFanCurvesByMode();
        if (!CustomFanCurvesByMode.TryGetValue(mode, out var curves) || curves is null)
        {
            curves = CreateDefaultFanCurves();
            CustomFanCurvesByMode[mode] = curves;
        }
        for (int i = 0; i < 4; i++)
        {
            if (!curves.TryGetValue(i, out var curve) || !HasPoints(curve, FanCurve.PointCount))
            {
                curve = new FanCurve();
                curves[i] = curve;
            }
        }
        return curves;
    }

    public FanCurve GetFanCurve(PowerMode mode, int fanIndex)
    {
        var curves = GetFanCurves(mode);
        if (!curves.TryGetValue(fanIndex, out var curve) || !HasPoints(curve, FanCurve.PointCount))
        {
            curve = new FanCurve();
            curves[fanIndex] = curve;
        }
        return curve;
    }

    /// <summary>Stores edited curves for one power mode; untouched fans keep their previous curve.</summary>
    public void SetFanCurves(PowerMode mode, IReadOnlyDictionary<int, FanCurve> curves)
    {
        var existing = GetFanCurves(mode);
        var target = new Dictionary<int, FanCurve>();
        for (int i = 0; i < 4; i++)
        {
            if (curves.TryGetValue(i, out var curve) && HasPoints(curve, FanCurve.PointCount))
                target[i] = curve.Clone();
            else if (existing.TryGetValue(i, out var old) && old is not null)
                target[i] = old.Clone();
        }
        CustomFanCurvesByMode[mode] = target;
    }

    /// <summary>Returns the compatibility 4-point fan curves, repairing missing channels.</summary>
    public Dictionary<int, FanCurve> GetLegacyFanCurves()
    {
        LegacyFanCurves ??= CreateDefaultLegacyFanCurves();
        for (int i = 0; i < 3; i++)
        {
            if (!LegacyFanCurves.TryGetValue(i, out var curve) || !HasPoints(curve, FanCurve.LegacyPointCount))
                LegacyFanCurves[i] = new FanCurve { Points = FanCurve.CreateLegacyDefaultPoints() };
        }
        return LegacyFanCurves;
    }

    /// <summary>Stores compatibility 4-point curves; untouched fans keep their previous curve.</summary>
    public void SetLegacyFanCurves(IReadOnlyDictionary<int, FanCurve> curves)
    {
        var existing = GetLegacyFanCurves();
        var target = new Dictionary<int, FanCurve>();
        for (int i = 0; i < 3; i++)
        {
            if (curves.TryGetValue(i, out var curve) && HasPoints(curve, FanCurve.LegacyPointCount))
                target[i] = curve.Clone();
            else if (existing.TryGetValue(i, out var old) && old is not null)
                target[i] = old.Clone();
        }
        LegacyFanCurves = target;
    }
}

/// <summary>
/// Sparse, bounded backup indexed by power mode and physical fan slot. The projected global
/// table distinguishes a legacy edit from the lossy 10-to-4 conversion on a return trip.
/// </summary>
public sealed class FanCurveArchive
{
    public Dictionary<PowerMode, Dictionary<int, FanCurve>> CurvesByMode { get; set; } = [];
    public PowerMode SourceMode { get; set; } = PowerMode.Entertainment;
    public Dictionary<int, FanCurve> LegacyProjection { get; set; } = [];
}
