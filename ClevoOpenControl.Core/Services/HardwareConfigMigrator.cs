// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Services;

/// <summary>One setting adjustment or removal reported by the hardware migration layer.</summary>
public sealed record HardwareConfigChange(string Key);

/// <summary>Summary of saved settings migrated or removed for a new hardware capability set.</summary>
public sealed class HardwareConfigMigrationResult
{
    public List<HardwareConfigChange> Changes { get; } = [];
    public bool Changed => Changes.Count > 0;

    internal void Add(string key)
    {
        if (Changes.Any(c => string.Equals(c.Key, key, StringComparison.Ordinal))) return;
        Changes.Add(new HardwareConfigChange(key));
    }
}

/// <summary>
/// Compatibility and migration layer for saved settings when the machine, firmware or
/// capability set changes between runs (modern to legacy and legacy to modern firmware).
/// Converts saved fan curves and charge thresholds to the new format and resets settings
/// that the new hardware no longer exposes. The caller shows the user-facing summary.
/// </summary>
public static class HardwareConfigMigrator
{
    public const string FanCurveModernToLegacy = "FanCurveModernToLegacy";
    public const string FanCurveLegacyToModern = "FanCurveLegacyToModern";
    public const string FanCurveArchiveRestored = "FanCurveArchiveRestored";
    public const string FanCurveUnsupportedRemoved = "FanCurveUnsupportedRemoved";
    public const string FanCurveChannelsTrimmed = "FanCurveChannelsTrimmed";
    public const string FanSettingsRemoved = "FanSettingsRemoved";
    public const string FanOffsetRemoved = "FanOffsetRemoved";
    public const string FanModeAdjusted = "FanModeAdjusted";
    public const string PowerModeAdjusted = "PowerModeAdjusted";
    public const string ChargeThresholdsAdjusted = "ChargeThresholdsAdjusted";
    public const string ChargeModeAdjusted = "ChargeModeAdjusted";
    public const string ChargeSettingsRemoved = "ChargeSettingsRemoved";
    public const string PowerLimitsRemoved = "PowerLimitsRemoved";
    public const string KeyboardLightingRemoved = "KeyboardLightingRemoved";
    public const string KeyboardLightingAdjusted = "KeyboardLightingAdjusted";
    public const string PerKeyColorsRemoved = "PerKeyColorsRemoved";
    public const string LightBarRemoved = "LightBarRemoved";
    public const string LightBarAdjusted = "LightBarAdjusted";

    private const string SignatureVersion = "v=2";
    private static readonly PowerMode[] Modes = Enum.GetValues<PowerMode>();
    private static readonly int[] LegacyTemperatures = [40, 60, 80, 100];
    private static readonly int[] ModernTemperatures = [35, 40, 45, 50, 55, 60, 65, 70, 80, 90];

    /// <summary>
    /// Compare against the same probe used by Migrate. Missing and pre-versioned snapshots
    /// need one compatibility pass, even when the machine and board have not changed.
    /// </summary>
    public static bool ShouldMigrate(AppSettings settings, HardwareCapabilities caps, bool identityChanged = false)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(caps);
        return !caps.IsSafeMode && caps.IsClevoPlatform && caps.HasDchu && caps.CanMigrateHardwareSettings &&
            (identityChanged || !string.Equals(settings.LastHardwareCapabilitySignature,
                SnapshotSignature(settings, caps), StringComparison.Ordinal));
    }

    /// <summary>Do not report a new fingerprint format or newly tracked field alone as a hardware change.</summary>
    public static bool HasCapabilityChanged(AppSettings settings, HardwareCapabilities caps)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(caps);
        string previous = settings.LastHardwareCapabilitySignature;
        if (string.IsNullOrWhiteSpace(previous) || caps.IsSafeMode || !caps.CanMigrateHardwareSettings)
            return false;
        bool legacy = previous.StartsWith("clevo=", StringComparison.Ordinal);
        // Compare only keys already recorded in the previous snapshot so adding a new
        // capability field upgrades the fingerprint silently without a false hardware popup.
        var previousFields = ParseSignatureFields(previous);
        if (previousFields.Count == 0) return false;
        var currentFields = ParseSignatureFields(SnapshotSignature(settings, caps, legacy));
        foreach (var (key, value) in previousFields)
        {
            if (key == "v") continue;
            if (!currentFields.TryGetValue(key, out string? currentValue) ||
                !string.Equals(value, currentValue, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static Dictionary<string, string> ParseSignatureFields(string signature)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string item in signature.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int sep = item.IndexOf('=');
            if (sep <= 0) continue;
            fields[item[..sep]] = item[(sep + 1)..];
        }
        return fields;
    }

    private static int[] Candidates(IEnumerable<int>? values, int min, int max) =>
        (values ?? []).Where(n => n >= min && n <= max).Distinct().Order().ToArray();

    // Retain the last confirmed fields for unavailable channels. An unknown field without
    // a predecessor must also differ from a future confirmed negative result.
    private static string SnapshotSignature(AppSettings settings, HardwareCapabilities caps, bool legacy = false)
    {
        var layout = new FanLayout(caps);
        string signature = legacy ? BuildLegacySignature(caps) : BuildCapabilitySignature(caps);
        string[] previous = (settings.LastHardwareCapabilitySignature ?? "").Split(';');
        return string.Join(";", signature.Split(';').Select(field =>
        {
            string key = field[..field.IndexOf('=')];
            bool known = key switch
            {
                "fanMask" or "fanCount" => !layout.IsIncomplete,
                "fan4" or "fanPoints" or "fanCurveCh" or "fanCurveMask" =>
                    !caps.HasFanControl || (!layout.IsIncomplete && layout.FirmwareMask != 0),
                "pl" => caps.PowerLimitSupportKnown || caps.HasPl1Pl2,
                "powerModes" or "powerSaving" => caps.PowerModesKnown,
                "fanOffset" => caps.FanOffsetSupportKnown || caps.HasFanOffsetControl,
                "fanTurbo" => caps.FanTurboSupportKnown || caps.HasFanTurbo,
                "kbSleep" => caps.CanMigrateKeyboardSettings && (caps.KeyboardTimerSupportKnown || caps.HasKeyboardSleepTimer),
                "charge" or "chargeStarts" or "chargeStops" => caps.CanMigrateChargeSettings,
                "keyboard" or "keyboardLed" or "legacyRgb" or "kbMax" or "kbZones" or "kbLegacyZones"
                    or "kbPerKey" or "kbBoot" => caps.CanMigrateKeyboardSettings,
                "lightBar" => caps.CanMigrateLightBarSettings,
                _ => true,
            };
            return known ? field : previous.FirstOrDefault(old => old.StartsWith(key + "=", StringComparison.Ordinal)) ?? key + "=?";
        }));
    }

    internal static HardwareConfigMigrationResult? PrepareSnapshot(AppSettings candidate, HardwareCapabilities caps,
        HardwareEnvironmentReport report)
    {
        if (!report.AcpiComplete || !caps.IsClevoPlatform || !caps.HasDchu || caps.IsSafeMode ||
            !caps.CanMigrateHardwareSettings) return null;
        string signature = SnapshotSignature(candidate, caps);
        bool hadSnapshot = !string.IsNullOrWhiteSpace(candidate.LastHardwareCapabilitySignature);
        var result = Migrate(candidate, caps, candidate.LastLegacyFanTable, hadSnapshot);
        if (report.ModelChanged || report.BoardChanged) candidate.CoreParking = null;
        if (!string.IsNullOrWhiteSpace(caps.Model)) candidate.LastHardwareModel = caps.Model;
        if (!string.IsNullOrWhiteSpace(caps.BoardName)) candidate.LastHardwareBoard = caps.BoardName;
        candidate.LastHardwareAcpi = ClevoHardware.BuildSignature(report.CurrentAcpiIds);
        candidate.LastHardwareCapabilitySignature = signature;
        if (!new FanLayout(caps).IsIncomplete && caps.FanCurveChannelMask != 0)
            candidate.LastLegacyFanTable = caps.HasLegacyFanTable;
        return result;
    }

    private static string Bool(bool value) => value ? "1" : "0";
    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Stable policy and hardware limits only. Model/board identity is tracked separately;
    /// telemetry, current settings, probe order and localized labels are not capabilities.
    /// </summary>
    public static string BuildCapabilitySignature(HardwareCapabilities caps)
    {
        ArgumentNullException.ThrowIfNull(caps);
        var classes = (caps.ProcessorClasses ?? []).Where(c => c is not null)
            .Select(c => FormattableString.Invariant($"{c.EfficiencyClass}:{c.CoreCount}:{c.MaxMhz}:{Bool(c.IsPerformanceClass)}:{Bool(c.IsEfficiencyClass)}"))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        return string.Join(";", SignatureVersion, BuildLegacySignature(caps),
            "package=" + Bool(caps.HasPackageChannel),
            "fanPoints=" + Number(caps.FanCurvePointCount),
            "fanCurveMask=" + caps.FanCurveChannelMask.ToString("X", CultureInfo.InvariantCulture),
            "turboSwitch=" + Bool(caps.HasTurboFanSwitch),
            "noiseless=" + Bool(caps.HasNoiselessMode),
            "chargeStarts=" + string.Join(",", Candidates(caps.ChargeStartCandidates, 1, 99).Select(Number)),
            "chargeStops=" + string.Join(",", Candidates(caps.ChargeStopCandidates, 2, 100).Select(Number)),
            "kbMax=" + Number(caps.KeyboardBrightnessMax),
            "kbZones=" + Number(caps.MultiZoneCount),
            "kbLegacyZones=" + Number(caps.LegacyRgbZoneCount),
            "kbPerKey=" + Bool(caps.HasPerKeyCustomColors),
            "kbBoot=" + Bool(caps.HasKeyboardBootLight),
            "dchuLightBar=" + Bool(caps.HasDchuLightBar),
            "powerSaving=" + Bool(caps.HasPowerSavingMode),
            "dtt=" + Bool(caps.HasDtt),
            "cpuVendor=" + Number((int)caps.CpuVendor),
            "pState=" + Bool(caps.HasPStateControl),
            "epp=" + Bool(caps.HasEppControl),
            "eppMin=" + Number(caps.EppMin),
            "eppMax=" + Number(caps.EppMax),
            "eppStep=" + Number(caps.EppIncrement),
            "maxFreq=" + Bool(caps.HasMaxFrequencyControl),
            "unpark=" + Bool(caps.HasCoreUnparkControl),
            "classes=" + string.Join(",", classes));
    }

    // Preserve the exact unversioned 0.0.4.4 projection for the first comparison after upgrade.
    private static string BuildLegacySignature(HardwareCapabilities caps)
    {
        var parts = new[]
        {
            "clevo=" + Bool(caps.IsClevoPlatform),
            "dchu=" + Bool(caps.HasDchu),
            "fan=" + Bool(caps.HasFanControl),
            "fan4=" + Bool(caps.HasLegacyFanTable),
            "fanCount=" + caps.FanCount.ToString(CultureInfo.InvariantCulture),
            "fanMask=" + caps.FanChannelMask.ToString("X", CultureInfo.InvariantCulture),
            "fanCurveCh=" + caps.FanCurveChannelCount.ToString(CultureInfo.InvariantCulture),
            "fanOffset=" + Bool(caps.HasFanOffsetControl),
            "fanTurbo=" + Bool(caps.HasFanTurbo),
            "charge=" + (caps.HasBatteryChargeMode
                ? (caps.BatteryChargeModeIsLegacy ? "legacy" : "modern")
                : "none"),
            "powerModes=" + (caps.HasPowerModes
                ? caps.PowerModeMask.ToString("X", CultureInfo.InvariantCulture)
                : "none"),
            "pl=" + Bool(caps.HasPl1Pl2),
            "keyboard=" + caps.KeyboardBackend.ToString(),
            "legacyRgb=" + Bool(caps.HasLegacyRgbEffects),
            "keyboardLed=" + Bool(caps.HasKeyboardLed),
            "lightBar=" + Bool(caps.HasLightBar),
            "kbSleep=" + Bool(caps.HasKeyboardSleepTimer),
        };
        return string.Join(";", parts);
    }

    /// <summary>
    /// Migrates a supported platform's saved settings using a single capability snapshot.
    /// The caller owns platform/ACPI checks and commits the new signature only on success.
    /// </summary>
    public static HardwareConfigMigrationResult Migrate(
        AppSettings settings,
        HardwareCapabilities caps,
        bool previousLegacyFanTable,
        bool hadPreviousCapabilitySnapshot)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(caps);
        var result = new HardwareConfigMigrationResult();
        if (caps.IsSafeMode || !caps.CanMigrateHardwareSettings) return result;

        settings.FanModeByPowerMode ??= new FanSelectionByMode();
        settings.Keyboard ??= new KeyboardState();

        var layout = new FanLayout(caps);
        if (!layout.IsIncomplete)
        {
            if (hadPreviousCapabilitySnapshot) DiscardUnusedTemplates(settings, layout);
            MigrateFanCurves(settings, caps, previousLegacyFanTable, hadPreviousCapabilitySnapshot, result);
        }
        if (caps.CanMigrateChargeSettings) MigrateChargeSettings(settings, caps, result);
        MigratePowerAndFanSelections(settings, caps, result);
        MigratePowerLimits(settings, caps, result);
        MigrateLightingSettings(settings, caps, result);
        return result;
    }

    // ---------------------------------------------------------------------
    // Fan curves: modern 10-point package 40-43 <-> classic 4-point DCHU 13/14
    // ---------------------------------------------------------------------
    // Older releases serialized four slots even on a single-fan machine. A template in
    // a previously absent slot is not a saved curve for newly detected hardware.
    private static void DiscardUnusedTemplates(AppSettings settings, FanLayout layout)
    {
        var entry = settings.LastHardwareCapabilitySignature?.Split(';')
            .FirstOrDefault(field => field.StartsWith("fanMask=", StringComparison.Ordinal));
        if (entry is null || !int.TryParse(entry.AsSpan(8), NumberStyles.HexNumber,
                CultureInfo.InvariantCulture, out int previous) || previous is < 0 or > 15) return;
        foreach (int slot in FanLayout.Slots(layout.CurveMask & ~previous))
        {
            foreach (var mode in Modes)
            {
                var curves = settings.GetFanCurves(mode);
                if (curves.GetValueOrDefault(slot) is { } curve && (curve.IsBuiltInTemplate() || curve.IsControlCenterDefault()))
                    curves.Remove(slot);
            }
            if (slot < 3 && IsDefaultLegacyCurve(settings.GetLegacyFanCurves().GetValueOrDefault(slot)))
                settings.GetLegacyFanCurves().Remove(slot);
        }
    }

    private static void MigrateFanCurves(AppSettings settings, HardwareCapabilities caps,
        bool previousLegacyFanTable, bool hadPreviousCapabilitySnapshot,
        HardwareConfigMigrationResult result)
    {
        if (!caps.HasFanControl)
        {
            bool archived = ArchiveModernChannels(settings, 0x0F);
            bool legacyEdits = settings.GetLegacyFanCurves().Values.Any(c => !IsDefaultLegacyCurve(c));
            if (legacyEdits) settings.LegacyFanCurves = [];
            if (archived || legacyEdits) result.Add(FanSettingsRemoved);
            return;
        }

        // RPM presence and fan count do not establish which physical slots have writable
        // curves. An unconfirmed table, including an empty projection, is not evidence of loss.
        int expectedPoints = caps.HasLegacyFanTable ? FanCurve.LegacyPointCount : FanCurve.PointCount;
        int mask = caps.FanCurveChannelMask & (caps.HasLegacyFanTable ? 0x07 : 0x0F);
        if (new FanLayout(caps).IsSoftwareOnly)
        {
            foreach (int slot in FanLayout.Slots(caps.FanChannelMask))
                if (RestoreModernChannel(settings, slot)) result.Add(FanCurveArchiveRestored);
            return;
        }
        if (caps.FanCurvePointCount != expectedPoints || mask == 0) return;

        var legacy = settings.GetLegacyFanCurves();
        bool legacyCustom = legacy.Values.Any(c => !IsDefaultLegacyCurve(c));
        if (caps.HasLegacyFanTable)
        {
            // With no snapshot prefer edits already in the target format. Otherwise project
            // one whole power mode, preferring the last mode with edits on a usable channel.
            var source = FindModernSourceMode(settings, mask);
            bool convert = source.HasValue && (hadPreviousCapabilitySnapshot ? !previousLegacyFanTable : !legacyCustom);
            // A sparse modern profile must not inherit preinitialized classic templates
            // just because none of its remaining channels differ from the factory curve.
            bool fromModern = hadPreviousCapabilitySnapshot && !previousLegacyFanTable;
            var selected = source ?? settings.LastPowerMode;
            for (int fan = 0; fan < 3; fan++)
            {
                if ((mask & (1 << fan)) == 0)
                {
                    settings.FanCurveArchive?.LegacyProjection?.Remove(fan);
                    if (IsDefaultLegacyCurve(legacy.GetValueOrDefault(fan))) continue;
                    legacy.Remove(fan);
                    result.Add(FanCurveChannelsTrimmed);
                }
                else if (convert || fromModern)
                {
                    var input = settings.GetFanCurves(selected).GetValueOrDefault(fan);
                    if (!AppSettings.UsableCurve(input, false))
                    {
                        if (IsDefaultLegacyCurve(legacy.GetValueOrDefault(fan))) legacy.Remove(fan);
                    }
                    else if (convert) legacy[fan] = ConvertModernToLegacy(input!);
                }
            }

            if (ArchiveModernChannels(settings, 0x0F))
            {
                var archive = settings.FanCurveArchive!;
                archive.SourceMode = source ?? PowerMode.Entertainment;
                archive.LegacyProjection = legacy.Where(p => p.Key is >= 0 and < 3 && (mask & (1 << p.Key)) != 0 &&
                        AppSettings.UsableCurve(p.Value, true))
                    .ToDictionary(p => p.Key, p => p.Value.Clone());
                result.Add(convert ? FanCurveModernToLegacy : FanCurveUnsupportedRemoved);
                if (archive.CurvesByMode.Values.Any(curves => curves?.Keys.Any(fan => (mask & (1 << fan)) == 0) == true))
                    result.Add(FanCurveChannelsTrimmed);
            }
            return;
        }

        bool useLegacy = hadPreviousCapabilitySnapshot ? previousLegacyFanTable : FindModernSourceMode(settings, mask) is null;
        var saved = settings.FanCurveArchive;
        for (int fan = 0; fan < 4; fan++)
        {
            if ((mask & (1 << fan)) == 0) continue;
            bool restored = RestoreModernChannel(settings, fan);
            if (restored) result.Add(FanCurveArchiveRestored);
            if (!useLegacy || fan >= 3 || !AppSettings.UsableCurve(legacy.GetValueOrDefault(fan), true)) continue;

            if (saved?.LegacyProjection?.TryGetValue(fan, out var projected) == true &&
                AppSettings.UsableCurve(projected, true))
            {
                // Only the two middle points are user-writable. Do not round-trip the lossy
                // projection; a genuine edit on legacy updates only the mode that supplied it.
                if (SameEditablePoints(projected, legacy[fan])) continue;
                var mode = Enum.IsDefined(saved.SourceMode) ? saved.SourceMode : PowerMode.Entertainment;
                settings.GetFanCurves(mode)[fan] = ConvertLegacyToModern(legacy[fan]);
            }
            else
            {
                if (restored || IsDefaultLegacyCurve(legacy[fan])) continue;
                var converted = ConvertLegacyToModern(legacy[fan]);
                foreach (PowerMode mode in Modes) settings.GetFanCurves(mode)[fan] = converted.Clone();
            }
            result.Add(FanCurveLegacyToModern);
        }
        if (saved is not null)
        {
            saved.LegacyProjection = [];
            if (saved.CurvesByMode is not { Count: > 0 }) settings.FanCurveArchive = null;
        }
        if (legacyCustom)
        {
            settings.LegacyFanCurves = [];
            if (!useLegacy) result.Add(FanCurveUnsupportedRemoved);
            else if (Enumerable.Range(0, 3).Any(i => (mask & (1 << i)) == 0 && !IsDefaultLegacyCurve(legacy.GetValueOrDefault(i))))
                result.Add(FanCurveChannelsTrimmed);
        }
        if (ArchiveModernChannels(settings, ~mask)) result.Add(FanCurveChannelsTrimmed);
    }

    private static PowerMode? FindModernSourceMode(AppSettings settings, int mask)
    {
        foreach (var mode in Modes.OrderByDescending(m => m == settings.LastPowerMode))
        {
            var curves = settings.GetFanCurves(mode);
            for (int fan = 0; fan < 4; fan++)
                if ((mask & (1 << fan)) != 0 && !IsDefaultModernCurve(curves.GetValueOrDefault(fan))) return mode;
        }
        return null;
    }

    // Archive only edited slots and merge with any still-inaccessible channels from a
    // previous transition. Never replace an archived channel with an executable template.
    private static bool ArchiveModernChannels(AppSettings settings, int mask)
    {
        bool archived = false;
        foreach (var mode in Modes)
        {
            var curves = settings.GetFanCurves(mode);
            for (int fan = 0; fan < 4; fan++)
            {
                if ((mask & (1 << fan)) == 0 || IsDefaultModernCurve(curves.GetValueOrDefault(fan))) continue;
                var archive = settings.FanCurveArchive ??= new FanCurveArchive();
                archive.CurvesByMode ??= [];
                if (!archive.CurvesByMode.TryGetValue(mode, out var saved) || saved is null)
                    archive.CurvesByMode[mode] = saved = [];
                saved[fan] = curves[fan].Clone();
                curves.Remove(fan);
                archived = true;
            }
        }
        return archived;
    }

    private static bool RestoreModernChannel(AppSettings settings, int fan)
    {
        if (settings.FanCurveArchive?.CurvesByMode is not { } archive) return false;
        bool restored = false;
        foreach (var mode in Modes)
        {
            if (!archive.TryGetValue(mode, out var curves) || curves is null || !curves.TryGetValue(fan, out var curve) ||
                !AppSettings.UsableCurve(curve, false)) continue;
            var target = settings.GetFanCurves(mode);
            if (!IsDefaultModernCurve(target.GetValueOrDefault(fan))) continue;
            target[fan] = curve.Clone();
            curves.Remove(fan);
            if (curves.Count == 0) archive.Remove(mode);
            restored = true;
        }
        return restored;
    }

    private static bool SameEditablePoints(FanCurve a, FanCurve b) =>
        a.Points[1].Temperature == b.Points[1].Temperature && a.Points[1].Duty == b.Points[1].Duty &&
        a.Points[2].Temperature == b.Points[2].Temperature && a.Points[2].Duty == b.Points[2].Duty;

    private static bool IsDefaultModernCurve(FanCurve? curve)
    {
        if (curve is null || !AppSettings.UsableCurve(curve, false)) return true;
        return curve.IsBuiltInTemplate() || curve.IsControlCenterDefault();
    }

    private static bool IsDefaultLegacyCurve(FanCurve? curve)
    {
        if (curve is null || !AppSettings.UsableCurve(curve, true)) return true;
        var defaults = FanCurve.CreateLegacyDefaultPoints();
        for (int i = 0; i < FanCurve.LegacyPointCount; i++)
        {
            if (curve.Points[i].Temperature != defaults[i].Temperature ||
                curve.Points[i].Duty != defaults[i].Duty)
                return false;
        }
        return true;
    }

    private static FanCurve ConvertModernToLegacy(FanCurve source)
    {
        if (IsDefaultModernCurve(source))
            return new FanCurve { Points = FanCurve.CreateLegacyDefaultPoints() };
        var normalized = source.Normalized();
        var points = new List<FanCurvePoint>(FanCurve.LegacyPointCount);
        int previousDuty = 0;
        foreach (int temperature in LegacyTemperatures)
        {
            int duty = (int)Math.Round(normalized.Evaluate(temperature), MidpointRounding.AwayFromZero);
            duty = SettingRanges.FanCurveDuty.Clamp(duty);
            if (duty < previousDuty) duty = previousDuty;
            previousDuty = duty;
            points.Add(new FanCurvePoint { Temperature = temperature, Duty = duty });
        }
        return new FanCurve { Points = points };
    }

    private static FanCurve ConvertLegacyToModern(FanCurve source)
    {
        if (IsDefaultLegacyCurve(source)) return new FanCurve();
        var points = new List<FanCurvePoint>(FanCurve.PointCount);
        foreach (int temperature in ModernTemperatures)
        {
            double raw = source.EvaluateLegacyLinear(temperature);
            int duty = Math.Clamp((int)Math.Round(raw, MidpointRounding.AwayFromZero),
                FanCurve.MinDutyPercent, SettingRanges.FanCurveDuty.Max);
            points.Add(new FanCurvePoint { Temperature = temperature, Duty = duty });
        }
        return new FanCurve { Points = points }.Normalized();
    }

    // ---------------------------------------------------------------------
    // Battery charge thresholds: modern package 30/31 <-> legacy DCHU 118
    // ---------------------------------------------------------------------
    private static void MigrateChargeSettings(AppSettings settings, HardwareCapabilities caps,
        HardwareConfigMigrationResult result)
    {
        if (!caps.HasBatteryChargeMode)
        {
            if (settings.BatteryChargeMode != BatteryChargeMode.Maximum ||
                settings.BatteryCustomStart != 70 || settings.BatteryCustomStop != 80)
            {
                settings.BatteryChargeMode = BatteryChargeMode.Maximum;
                settings.BatteryCustomStart = 70;
                settings.BatteryCustomStop = 80;
                result.Add(ChargeSettingsRemoved);
            }
            return;
        }
        if (!Enum.IsDefined(typeof(BatteryChargeMode), settings.BatteryChargeMode))
        {
            settings.BatteryChargeMode = BatteryChargeMode.Maximum;
            result.Add(ChargeModeAdjusted);
            return;
        }

        var starts = Candidates(caps.ChargeStartCandidates, 1, 99);
        var stops = Candidates(caps.ChargeStopCandidates, 2, 100);
        if (starts.Length == 0 || stops.Length == 0 || starts[0] >= stops[^1]) return;

        if (settings.BatteryChargeMode == BatteryChargeMode.Recommended)
        {
            bool supported = starts.Contains(70) && stops.Contains(80);
            if (supported) return;
            if (TrySnapCustom(70, 80, starts, stops, out int customStart, out int customStop))
            {
                settings.BatteryChargeMode = BatteryChargeMode.Custom;
                settings.BatteryCustomStart = customStart;
                settings.BatteryCustomStop = customStop;
                result.Add(ChargeModeAdjusted);
            }
            else
            {
                settings.BatteryChargeMode = BatteryChargeMode.Maximum;
                result.Add(ChargeModeAdjusted);
            }
            return;
        }

        if (settings.BatteryChargeMode != BatteryChargeMode.Custom) return;
        int currentStart = settings.BatteryCustomStart;
        int currentStop = settings.BatteryCustomStop;
        if (TrySnapCustom(currentStart, currentStop, starts, stops, out int snappedStart, out int snappedStop))
        {
            if (snappedStart == currentStart && snappedStop == currentStop) return;
            settings.BatteryCustomStart = snappedStart;
            settings.BatteryCustomStop = snappedStop;
            result.Add(ChargeThresholdsAdjusted);
        }
        else
        {
            settings.BatteryChargeMode = BatteryChargeMode.Maximum;
            result.Add(ChargeModeAdjusted);
        }
    }

    private static bool TrySnapCustom(int start, int stop, int[] starts, int[] stops,
        out int newStart, out int newStop)
    {
        var best = (from a in starts
                    from b in stops
                    where a < b
                    orderby Math.Abs((long)a - start) + Math.Abs((long)b - stop), a, b
                    select (a, b)).FirstOrDefault();
        (newStart, newStop) = best;
        return newStart < newStop;
    }

    // ---------------------------------------------------------------------
    // Power modes, fan modes and fan offset
    // ---------------------------------------------------------------------
    private static void MigratePowerAndFanSelections(AppSettings settings, HardwareCapabilities caps,
        HardwareConfigMigrationResult result)
    {
        PowerMode[] available = caps.HasPowerModes
            ? PowerRulesNative.AvailablePowerModes(caps.PowerModeMask)
                .Where(m => Enum.IsDefined(typeof(PowerMode), m))
                .Select(m => (PowerMode)m)
                .ToArray()
            : [];
        if (caps.PowerModesKnown && available.Length > 0)
        {
            if (!available.Contains(settings.LastPowerMode))
            {
                settings.LastPowerMode = available[0];
                result.Add(PowerModeAdjusted);
            }
        }
        else if (caps.PowerModesKnown && settings.LastPowerMode != PowerMode.Entertainment)
        {
            settings.LastPowerMode = PowerMode.Entertainment;
            result.Add(PowerModeAdjusted);
        }

        bool fanModeAdjusted = false;
        foreach (PowerMode mode in Enum.GetValues<PowerMode>())
        {
            var current = settings.FanModeByPowerMode.Get(mode);
            bool valid = caps.HasFanControl && (!caps.PowerModesKnown || available.Contains(mode)) &&
                         FanRulesNative.IsModeAllowed((int)mode, (int)current);
            if (valid && current == FanMode.MaxQ && caps.FanTurboSupportKnown && !caps.HasFanTurbo) valid = false;
            if (valid) continue;
            var replacement = current == FanMode.MaxQ && caps.HasFanControl &&
                              available.Contains(mode) &&
                              FanRulesNative.IsModeAllowed((int)mode, (int)FanMode.Max)
                ? FanMode.Max
                : FanMode.Auto;
            if (replacement == current) continue;
            settings.FanModeByPowerMode.Set(mode, replacement);
            fanModeAdjusted = true;
        }
        if (fanModeAdjusted) result.Add(FanModeAdjusted);

        if (caps.FanOffsetSupportKnown && !caps.HasFanOffsetControl && (settings.FanOffsetEnabled || settings.FanOffsetPercent != 0))
        {
            settings.FanOffsetEnabled = false;
            settings.FanOffsetPercent = 0;
            result.Add(FanOffsetRemoved);
        }
    }

    private static void MigratePowerLimits(AppSettings settings, HardwareCapabilities caps,
        HardwareConfigMigrationResult result)
    {
        if (caps.PowerLimitSupportKnown && !caps.HasPl1Pl2 && (settings.Pl1Watts != 0 || settings.Pl2Watts != 0))
        {
            settings.Pl1Watts = 0;
            settings.Pl2Watts = 0;
            result.Add(PowerLimitsRemoved);
        }
    }

    // ---------------------------------------------------------------------
    // Keyboard lighting and light bar
    // ---------------------------------------------------------------------
    private static void MigrateLightingSettings(AppSettings settings, HardwareCapabilities caps,
        HardwareConfigMigrationResult result)
    {
        if (caps.CanMigrateKeyboardSettings)
        {
            if (caps.HasKeyboardLed)
            {
                NormalizeKeyboard(settings.Keyboard, caps, result);
                if (settings.LastLitKeyboard is { } last) NormalizeKeyboard(last, caps, result);
            }
            else if (!IsDefaultKeyboardPart(settings.Keyboard) || settings.LastLitKeyboard is not null)
            {
                ResetKeyboardPart(settings.Keyboard);
                settings.LastLitKeyboard = null;
                result.Add(KeyboardLightingRemoved);
            }
        }
        if (!caps.CanMigrateLightBarSettings) return;
        var state = settings.Keyboard;
        if (!caps.HasLightBar)
        {
            if (!IsDefaultLightBar(state) || settings.LastLitLightBar is not null)
            {
                ResetLightBarPart(state);
                settings.LastLitLightBar = null;
                result.Add(LightBarRemoved);
            }
            return;
        }
        if (!Enum.IsDefined(state.LightBarEffect) || (caps.HasDchuLightBar && state.LightBarEffect != LightBarEffect.Static) ||
            !SettingRanges.LightBarBrightness.Contains(state.LightBarBrightness) ||
            !SettingRanges.LightBarSpeed.Contains(state.LightBarSpeed) || state.LightBarColor is < 0 or > 0xFFFFFF)
        {
            if (!Enum.IsDefined(state.LightBarEffect) || caps.HasDchuLightBar) state.LightBarEffect = LightBarEffect.Static;
            state.LightBarBrightness = SettingRanges.LightBarBrightness.Clamp(state.LightBarBrightness);
            state.LightBarSpeed = SettingRanges.LightBarSpeed.Clamp(state.LightBarSpeed);
            state.LightBarColor &= 0xFFFFFF;
            result.Add(LightBarAdjusted);
        }
        if (settings.LastLitLightBar is { } bar && (!Enum.IsDefined(bar.Effect) ||
            (caps.HasDchuLightBar && bar.Effect != LightBarEffect.Static) ||
            !SettingRanges.LightBarSnapshotBrightness.Contains(bar.Brightness) ||
            !SettingRanges.LightBarSpeed.Contains(bar.Speed) || bar.Color is < 0 or > 0xFFFFFF))
        {
            if (!Enum.IsDefined(bar.Effect) || caps.HasDchuLightBar) bar.Effect = LightBarEffect.Static;
            bar.Brightness = SettingRanges.LightBarSnapshotBrightness.Clamp(bar.Brightness);
            bar.Speed = SettingRanges.LightBarSpeed.Clamp(bar.Speed);
            bar.Color &= 0xFFFFFF;
            result.Add(LightBarAdjusted);
        }
    }

    private static void NormalizeKeyboard(KeyboardState state, HardwareCapabilities caps, HardwareConfigMigrationResult result)
    {
        if ((!caps.HasPerKeyCustomColors && !IsDefaultPerKeyColors(state.PerKeyColors)) ||
            state.PerKeyColors is not { Length: 120 })
        {
            state.PerKeyColors = new KeyboardState().PerKeyColors;
            result.Add(PerKeyColorsRemoved);
        }
        bool white = caps.KeyboardBackend == KeyboardBackend.WhiteOnly;
        var effect = Enum.IsDefined(state.Effect) && IsEffectSupported(caps, state.Effect) ? state.Effect
            : white || caps.LegacyRgbKeyboard ? KeyboardEffect.Custom : KeyboardEffect.Wave;
        int speed = white ? 1 : SettingRanges.KeyboardSpeed.Clamp(state.Speed);
        int level = Math.Clamp(state.Brightness, SettingRanges.KeyboardBrightness.Min,
            SettingRanges.KeyboardBrightnessMax.Clamp(caps.KeyboardBrightnessMax));
        int seconds = SettingRanges.KeyboardSleepSeconds.Clamp(state.SleepTimerSeconds);
        bool timer = !white && (caps.HasKeyboardSleepTimer || !caps.KeyboardTimerSupportKnown) && state.SleepTimerEnabled;
        bool bootLight = caps.HasKeyboardBootLight ? state.BootLightEnabled : true;
        int count = Math.Clamp(Math.Max(caps.MultiZoneCount, caps.LegacyRgbZoneCount), 0, 6);
        var zones = new KeyboardState().ZoneColors;
        for (int i = 0; i < count && i < (state.ZoneColors?.Count ?? 0); i++)
            zones[i] = state.ZoneColors![i] & 0xFFFFFF;
        if (effect == state.Effect && speed == state.Speed && level == state.Brightness &&
            seconds == state.SleepTimerSeconds && timer == state.SleepTimerEnabled &&
            bootLight == state.BootLightEnabled &&
            state.ZoneColors is not null && zones.SequenceEqual(state.ZoneColors)) return;
        state.Effect = effect;
        state.Speed = speed;
        state.Brightness = level;
        state.SleepTimerSeconds = seconds;
        state.SleepTimerEnabled = timer;
        state.BootLightEnabled = bootLight;
        state.ZoneColors = zones;
        result.Add(KeyboardLightingAdjusted);
    }

    private static bool IsEffectSupported(HardwareCapabilities caps, KeyboardEffect effect)
    {
        if (caps.KeyboardBackend is KeyboardBackend.LegacySingleZone or KeyboardBackend.LegacyMultiZone)
        {
            if (!caps.HasLegacyRgbEffects) return effect == KeyboardEffect.Custom;
            return effect is KeyboardEffect.Custom or KeyboardEffect.Breathe or KeyboardEffect.Wave or
                KeyboardEffect.Random or KeyboardEffect.FadeInOut or KeyboardEffect.Scan or KeyboardEffect.Blink;
        }
        if (caps.KeyboardBackend == KeyboardBackend.MultiZone)
            return effect is not (KeyboardEffect.Blink or KeyboardEffect.Fn or KeyboardEffect.FadeInOut);
        if (caps.KeyboardBackend == KeyboardBackend.WhiteOnly)
            return effect == KeyboardEffect.Custom;
        return caps.KeyboardBackend == KeyboardBackend.PerKey;
    }

    private static bool IsDefaultKeyboardPart(KeyboardState state)
    {
        var defaults = new KeyboardState();
        if (state.Effect != defaults.Effect ||
            state.Speed != defaults.Speed ||
            state.Brightness != defaults.Brightness ||
            state.Enabled != defaults.Enabled ||
            state.SleepTimerEnabled != defaults.SleepTimerEnabled ||
            state.SleepTimerSeconds != defaults.SleepTimerSeconds ||
            state.BootLightEnabled != defaults.BootLightEnabled ||
            state.BreatheCustom != defaults.BreatheCustom ||
            state.BreatheColor != defaults.BreatheColor ||
            state.BlinkCustom != defaults.BlinkCustom ||
            state.BlinkColor != defaults.BlinkColor ||
            state.RippleCustom != defaults.RippleCustom ||
            state.RippleColor != defaults.RippleColor ||
            state.FadeCustom != defaults.FadeCustom ||
            state.FadeColor != defaults.FadeColor ||
            state.FnColor != defaults.FnColor ||
            state.DefaultColor != defaults.DefaultColor)
            return false;
        if (!IsDefaultPerKeyColors(state.PerKeyColors)) return false;
        if (state.ZoneColors is null || state.ZoneColors.Count != defaults.ZoneColors.Count ||
            !state.ZoneColors.SequenceEqual(defaults.ZoneColors))
            return false;
        return true;
    }

    private static void ResetKeyboardPart(KeyboardState state)
    {
        var defaults = new KeyboardState();
        state.Effect = defaults.Effect;
        state.Speed = defaults.Speed;
        state.Brightness = defaults.Brightness;
        state.Enabled = defaults.Enabled;
        state.SleepTimerEnabled = defaults.SleepTimerEnabled;
        state.SleepTimerSeconds = defaults.SleepTimerSeconds;
        state.BootLightEnabled = defaults.BootLightEnabled;
        state.PerKeyColors = [.. defaults.PerKeyColors];
        state.BreatheCustom = defaults.BreatheCustom;
        state.BreatheColor = defaults.BreatheColor;
        state.BlinkCustom = defaults.BlinkCustom;
        state.BlinkColor = defaults.BlinkColor;
        state.RippleCustom = defaults.RippleCustom;
        state.RippleColor = defaults.RippleColor;
        state.FadeCustom = defaults.FadeCustom;
        state.FadeColor = defaults.FadeColor;
        state.FnColor = defaults.FnColor;
        state.DefaultColor = defaults.DefaultColor;
        state.ZoneColors = [.. defaults.ZoneColors];
    }

    private static bool IsDefaultPerKeyColors(int[]? colors) =>
        colors is { Length: 120 } && colors.All(c => c == 0x0000FF);

    private static bool IsDefaultLightBar(KeyboardState state)
    {
        var defaults = new KeyboardState();
        if (state.LightBarEffect != defaults.LightBarEffect ||
            state.LightBarBrightness != defaults.LightBarBrightness ||
            state.LightBarSpeed != defaults.LightBarSpeed ||
            state.LightBarColor != defaults.LightBarColor)
            return false;
        if (state.LightBarColorsByEffect is null) return false;
        if (state.LightBarColorsByEffect.Count != defaults.LightBarColorsByEffect.Count) return false;
        foreach (var (effect, color) in defaults.LightBarColorsByEffect)
        {
            if (!state.LightBarColorsByEffect.TryGetValue(effect, out int saved) || saved != color)
                return false;
        }
        return true;
    }

    private static void ResetLightBarPart(KeyboardState state)
    {
        var defaults = new KeyboardState();
        state.LightBarEffect = defaults.LightBarEffect;
        state.LightBarBrightness = defaults.LightBarBrightness;
        state.LightBarSpeed = defaults.LightBarSpeed;
        state.LightBarColor = defaults.LightBarColor;
        state.LightBarColorsByEffect = KeyboardState.CreateDefaultLightBarColors();
    }
}
