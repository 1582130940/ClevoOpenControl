// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json.Serialization;

namespace ClevoOpenControl.Models;

/// <summary>Persistent user configuration stored in %LOCALAPPDATA%\ClevoOpenControl\settings.json.</summary>
public sealed class AppSettings : IJsonOnDeserializing
{
    public string Language { get; set; } = "auto"; // auto | a code declared in Assets/Lang/languages.json
    public ThemePreference Theme { get; set; } = ThemePreference.System;

    public bool OsdEnabled { get; set; } = true;
    public int OsdOpacity { get; set; } = 50; // 0..100 percent
    public const int DefaultOsdDurationMs = 2000;
    public int OsdDurationMs { get; set; } = DefaultOsdDurationMs; // integer seconds, 1000..5000 ms (default 2 s)
    public int LogRetentionDays { get; set; } = 3; // 3 / 7 / 15 / 30 days
    public const int CurrentSettingsSchema = 16;
    public int SettingsSchema { get; set; } = CurrentSettingsSchema;
    public bool FirstRunCompleted { get; set; }
    public bool StartMinimized { get; set; } = true;
    public bool AutoStart { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool TrayStatusEnabled { get; set; } = true;
    /// <summary>Use Windows Efficiency Mode when inactive and trim unused memory while idle.</summary>
    public bool EfficiencyMode { get; set; } = true;
    public const int DefaultTelemetryIntervalMs = 2000;
    public int TelemetryIntervalMs { get; set; } = DefaultTelemetryIntervalMs;
    /// <summary>Show the memory chip clock or the effective data rate on the dashboard.</summary>
    public VramClockDisplayMode VramClockDisplay { get; set; } = VramClockDisplayMode.Frequency;
    public bool CcShieldEnabled { get; set; } = true;
    public bool ShowPowerTrend { get; set; } = true;
    public PcieAspmPreference PcieAspm { get; set; } = PcieAspmPreference.Auto;
    public bool ShowTemperatureTrend { get; set; } = true;
    public bool ShowFanTrend { get; set; } = true;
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
    /// <summary>Boost other fans smoothly when one channel runs near full load under software fan control.</summary>
    public bool CrossFanAssist { get; set; } = true;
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
    // Null classes belong to Windows: never infer a user preference from the observed percentages.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CoreParkingPreference? CoreParking { get; set; }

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

    // Only a new installation gets a full set of templates. A missing JSON property
    // in an existing profile (including a failed migration) is not a factory reset.
    void IJsonOnDeserializing.OnDeserializing()
    {
        CustomFanCurvesByMode = [];
        LegacyFanCurves = [];
    }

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

    // New profiles have defaults. Existing profiles stay sparse: a missing channel is
    // not permission to replay a freshly generated template on the next startup.
    public Dictionary<int, FanCurve> GetFanCurves(PowerMode mode)
    {
        CustomFanCurvesByMode ??= [];
        if (!CustomFanCurvesByMode.TryGetValue(mode, out var curves) || curves is null)
            CustomFanCurvesByMode[mode] = curves = [];
        return curves;
    }

    public FanCurve GetFanCurve(PowerMode mode, int fanIndex) => GetFanCurves(mode)[fanIndex];

    public Dictionary<int, FanCurve> GetLegacyFanCurves() => LegacyFanCurves ??= [];

    public void SetFanCurves(PowerMode mode, IReadOnlyDictionary<int, FanCurve> curves)
    {
        var existing = GetFanCurves(mode);
        foreach (var (slot, curve) in curves)
            if (slot is >= 0 and < 4 && HasPoints(curve, FanCurve.PointCount)) existing[slot] = curve.Clone();
    }

    public void SetLegacyFanCurves(IReadOnlyDictionary<int, FanCurve> curves)
    {
        var existing = GetLegacyFanCurves();
        foreach (var (slot, curve) in curves)
            if (slot is >= 0 and < 3 && HasPoints(curve, FanCurve.LegacyPointCount)) existing[slot] = curve.Clone();
    }

    internal static bool UsableCurve(FanCurve? curve, bool legacy)
    {
        if (!HasPoints(curve, legacy ? FanCurve.LegacyPointCount : FanCurve.PointCount)) return false;
        var points = curve!.Points;
        if (points.Any(p => !SettingRanges.FanCurveDuty.Contains(p.Duty) ||
                            !SettingRanges.FanCurveTemperature.Contains(p.Temperature))) return false;
        if (legacy) return curve.NormalizeLegacy() is not null;
        for (int i = 1; i < points.Count; ++i)
            if (points[i].Temperature <= points[i - 1].Temperature) return false;
        return true;
    }

    public int MissingFanCurves(PowerMode mode, FanLayout layout)
    {
        var curves = layout.IsLegacy ? LegacyFanCurves : CustomFanCurvesByMode?.GetValueOrDefault(mode);
        int missing = 0;
        foreach (int slot in FanLayout.Slots(layout.CurveMask))
            if (!UsableCurve(curves?.GetValueOrDefault(slot), layout.IsLegacy)) missing |= 1 << slot;
        return missing;
    }

    public Dictionary<int, FanCurve> SnapshotFanCurves(PowerMode mode, FanLayout layout)
    {
        if (layout.CurveMask == 0 || MissingFanCurves(mode, layout) != 0) return [];
        var curves = layout.IsLegacy ? LegacyFanCurves : CustomFanCurvesByMode[mode];
        return FanLayout.Slots(layout.CurveMask).ToDictionary(slot => slot, slot => curves[slot].Clone());
    }

    // Explicit user recovery only. No I/O or partial updates if a source channel is unavailable.
    public bool RepairFanCurves(PowerMode mode, FanLayout layout, int expectedMissing,
        IReadOnlyDictionary<int, FanCurve>? firmware)
    {
        if (expectedMissing == 0 || layout.IsIncomplete || MissingFanCurves(mode, layout) != expectedMissing) return false;
        var repaired = new Dictionary<int, FanCurve>();
        foreach (int slot in FanLayout.Slots(expectedMissing))
        {
            if (layout.IsSoftwareOnly) repaired[slot] = new FanCurve();
            else if (firmware is not null && firmware.TryGetValue(slot, out var live) && UsableCurve(live, layout.IsLegacy))
                repaired[slot] = layout.IsLegacy ? live.Clone() : live.Normalized();
            else return false;
        }
        if (layout.IsLegacy) SetLegacyFanCurves(repaired);
        else SetFanCurves(mode, repaired);
        return true;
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

public sealed record CoreParkingPreference(string Topology, bool? Class0, bool? Class1, Guid InstallationId, bool? Class2 = null);
