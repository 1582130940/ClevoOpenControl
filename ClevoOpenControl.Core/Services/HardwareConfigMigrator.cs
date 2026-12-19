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

    private static readonly int[] LegacyChargeStarts = [40, 50, 60, 70, 80, 90, 95];
    private static readonly int[] LegacyChargeStops = [50, 60, 70, 80, 90, 100];
    private static readonly int[] LegacyTemperatures = [40, 60, 80, 100];
    private static readonly int[] ModernTemperatures = [35, 40, 45, 50, 55, 60, 65, 70, 80, 90];

    /// <summary>
    /// Builds a compact fingerprint of hardware capabilities that affect saved settings.
    /// Model/board identity is tracked separately so same-model firmware changes also migrate.
    /// </summary>
    public static string BuildCapabilitySignature(HardwareCapabilities caps)
    {
        ArgumentNullException.ThrowIfNull(caps);
        static string Bool(bool value) => value ? "1" : "0";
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
    /// Migrates saved settings toward the current capability set. Must only be called when a
    /// supported Clevo platform is present and a previous snapshot (or changed model/board)
    /// indicates hardware may have changed.
    /// </summary>
    public static HardwareConfigMigrationResult Migrate(
        AppSettings settings,
        HardwareCapabilities caps,
        ChargeModeInfo? chargeInfo,
        bool previousLegacyFanTable,
        bool hadPreviousCapabilitySnapshot)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(caps);
        var result = new HardwareConfigMigrationResult();
        if (settings.CustomFanCurvesByMode is null)
            settings.CustomFanCurvesByMode = AppSettings.CreateDefaultFanCurvesByMode();
        if (settings.LegacyFanCurves is null)
            settings.LegacyFanCurves = AppSettings.CreateDefaultLegacyFanCurves();
        if (settings.FanModeByPowerMode is null)
            settings.FanModeByPowerMode = new FanSelectionByMode();
        if (settings.Keyboard is null)
            settings.Keyboard = new KeyboardState();

        MigrateFanCurves(settings, caps, previousLegacyFanTable, hadPreviousCapabilitySnapshot, result);
        MigrateChargeSettings(settings, caps, chargeInfo, result);
        MigratePowerAndFanSelections(settings, caps, result);
        MigratePowerLimits(settings, caps, result);
        MigrateLightingSettings(settings, caps, result);
        return result;
    }

    // ---------------------------------------------------------------------
    // Fan curves: modern 10-point package 40-43 <-> classic 4-point DCHU 13/14
    // ---------------------------------------------------------------------
    private static void MigrateFanCurves(AppSettings settings, HardwareCapabilities caps,
        bool previousLegacyFanTable, bool hadPreviousCapabilitySnapshot,
        HardwareConfigMigrationResult result)
    {
        if (!caps.HasFanControl)
        {
            bool changed = false;
            if (HasCustomModernFanCurves(settings))
            {
                settings.CustomFanCurvesByMode = AppSettings.CreateDefaultFanCurvesByMode();
                changed = true;
            }
            if (HasCustomLegacyFanCurves(settings))
            {
                settings.LegacyFanCurves = AppSettings.CreateDefaultLegacyFanCurves();
                changed = true;
            }
            if (changed) result.Add(FanSettingsRemoved);
            return;
        }

        if (caps.HasLegacyFanTable)
        {
            bool modernCustom = HasCustomModernFanCurves(settings);
            bool legacyCustom = HasCustomLegacyFanCurves(settings);
            // Direction: with a previous snapshot, trust the previous table format. For
            // installs upgrading from a build without a snapshot, migrate when only the
            // modern curves hold user edits; otherwise keep the curves already in the
            // legacy slot.
            bool convert = modernCustom && (hadPreviousCapabilitySnapshot
                ? !previousLegacyFanTable
                : !legacyCustom);
            bool extraModernChannel = HasCustomModernChannel(settings, 3);
            if (convert)
            {
                var sourceMode = FindModernSourceMode(settings);
                if (sourceMode.HasValue)
                {
                    var converted = new Dictionary<int, FanCurve>();
                    for (int fan = 0; fan < 3; fan++)
                        converted[fan] = ConvertModernToLegacy(settings.GetFanCurve(sourceMode.Value, fan));
                    settings.SetLegacyFanCurves(converted);
                    result.Add(FanCurveModernToLegacy);
                }
            }
            if (modernCustom)
            {
                // 10-point per-mode curves are not used by legacy firmware.
                settings.CustomFanCurvesByMode = AppSettings.CreateDefaultFanCurvesByMode();
                if (!convert) result.Add(FanCurveUnsupportedRemoved);
            }
            if (extraModernChannel) result.Add(FanCurveChannelsTrimmed);

            int maxChannels = Math.Clamp(caps.FanCurveChannelCount, 1, 3);
            var legacy = settings.GetLegacyFanCurves();
            bool trimmed = false;
            for (int fan = maxChannels; fan < 3; fan++)
            {
                if (IsDefaultLegacyCurve(legacy[fan])) continue;
                legacy[fan] = new FanCurve { Points = FanCurve.CreateLegacyDefaultPoints() };
                trimmed = true;
            }
            if (trimmed) result.Add(FanCurveChannelsTrimmed);
            return;
        }

        bool legacyEdits = HasCustomLegacyFanCurves(settings);
        bool modernEdits = HasCustomModernFanCurves(settings);
        bool convertLegacy = legacyEdits && (hadPreviousCapabilitySnapshot
            ? previousLegacyFanTable
            : !modernEdits);
        if (convertLegacy)
        {
            var legacy = settings.GetLegacyFanCurves();
            var converted = new FanCurve[3];
            for (int fan = 0; fan < 3; fan++)
                converted[fan] = ConvertLegacyToModern(legacy[fan]);
            foreach (PowerMode mode in Enum.GetValues<PowerMode>())
            {
                var curves = settings.GetFanCurves(mode);
                for (int fan = 0; fan < 3; fan++)
                    curves[fan] = converted[fan].Clone();
                settings.SetFanCurves(mode, curves);
            }
            settings.LegacyFanCurves = AppSettings.CreateDefaultLegacyFanCurves();
            result.Add(FanCurveLegacyToModern);
        }
        else if (legacyEdits)
        {
            // Modern curves already hold the active configuration; legacy data is stale.
            settings.LegacyFanCurves = AppSettings.CreateDefaultLegacyFanCurves();
            result.Add(FanCurveUnsupportedRemoved);
        }

        int maxModernChannels = Math.Clamp(caps.FanCount, 1, 4);
        bool modernTrimmed = false;
        foreach (PowerMode mode in Enum.GetValues<PowerMode>())
        {
            var curves = settings.GetFanCurves(mode);
            bool modeChanged = false;
            for (int fan = maxModernChannels; fan < 4; fan++)
            {
                if (IsDefaultModernCurve(curves[fan])) continue;
                curves[fan] = new FanCurve();
                modeChanged = true;
            }
            if (!modeChanged) continue;
            settings.SetFanCurves(mode, curves);
            modernTrimmed = true;
        }
        if (modernTrimmed) result.Add(FanCurveChannelsTrimmed);
    }

    private static bool HasCustomModernFanCurves(AppSettings settings)
    {
        if (HasCustomModernChannel(settings, 0) || HasCustomModernChannel(settings, 1) ||
            HasCustomModernChannel(settings, 2) || HasCustomModernChannel(settings, 3))
            return true;
        return false;
    }

    private static bool HasCustomModernChannel(AppSettings settings, int fan)
    {
        foreach (PowerMode mode in Enum.GetValues<PowerMode>())
        {
            var curves = settings.GetFanCurves(mode);
            if (curves.TryGetValue(fan, out var curve) && !IsDefaultModernCurve(curve)) return true;
        }
        return false;
    }

    private static bool HasCustomLegacyFanCurves(AppSettings settings)
    {
        var legacy = settings.GetLegacyFanCurves();
        return legacy.Values.Any(c => !IsDefaultLegacyCurve(c));
    }

    private static PowerMode? FindModernSourceMode(AppSettings settings)
    {
        if (IsModernModeCustom(settings, settings.LastPowerMode)) return settings.LastPowerMode;
        foreach (PowerMode mode in Enum.GetValues<PowerMode>())
            if (IsModernModeCustom(settings, mode)) return mode;
        return null;
    }

    private static bool IsModernModeCustom(AppSettings settings, PowerMode mode)
    {
        var curves = settings.GetFanCurves(mode);
        return curves.Values.Any(c => !IsDefaultModernCurve(c));
    }

    private static bool IsDefaultModernCurve(FanCurve? curve)
    {
        if (curve?.Points is null || curve.Points.Count != FanCurve.PointCount || curve.Points.Any(p => p is null))
            return true;
        return curve.IsBuiltInTemplate() || curve.IsControlCenterDefault();
    }

    private static bool IsDefaultLegacyCurve(FanCurve? curve)
    {
        if (curve?.Points is null || curve.Points.Count != FanCurve.LegacyPointCount || curve.Points.Any(p => p is null))
            return true;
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
            duty = Math.Clamp(duty, 0, 100);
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
                FanCurve.MinDutyPercent, 100);
            points.Add(new FanCurvePoint { Temperature = temperature, Duty = duty });
        }
        return new FanCurve { Points = points }.Normalized();
    }

    // ---------------------------------------------------------------------
    // Battery charge thresholds: modern package 30/31 <-> legacy DCHU 118
    // ---------------------------------------------------------------------
    private static void MigrateChargeSettings(AppSettings settings, HardwareCapabilities caps,
        ChargeModeInfo? chargeInfo, HardwareConfigMigrationResult result)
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

        int[]? starts = null;
        int[]? stops = null;
        if (caps.BatteryChargeModeIsLegacy || chargeInfo?.IsLegacy == true)
        {
            starts = LegacyChargeStarts;
            stops = LegacyChargeStops;
        }
        else if (chargeInfo is not null &&
                 chargeInfo.AllowedStarts.Count > 0 && chargeInfo.AllowedStops.Count > 0)
        {
            starts = chargeInfo.AllowedStarts.Distinct().OrderBy(v => v).ToArray();
            stops = chargeInfo.AllowedStops.Distinct().OrderBy(v => v).ToArray();
        }

        if (settings.BatteryChargeMode == BatteryChargeMode.Recommended)
        {
            bool supported = (starts is null || starts.Contains(70)) &&
                             (stops is null || stops.Contains(80));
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

    private static bool TrySnapCustom(int start, int stop, int[]? starts, int[]? stops,
        out int newStart, out int newStop)
    {
        int[]? allowedStarts = starts is { Length: > 0 }
            ? starts.Where(v => v is >= 1 and <= 99).Distinct().OrderBy(v => v).ToArray()
            : null;
        int[]? allowedStops = stops is { Length: > 0 }
            ? stops.Where(v => v is >= 2 and <= 100).Distinct().OrderBy(v => v).ToArray()
            : null;
        if (allowedStarts is { Length: 0 }) allowedStarts = null;
        if (allowedStops is { Length: 0 }) allowedStops = null;

        newStart = allowedStarts is not null
            ? Nearest(allowedStarts, start)
            : Math.Clamp(start, 1, 99);
        newStop = allowedStops is not null
            ? Nearest(allowedStops, stop)
            : Math.Clamp(stop, 2, 100);
        if (newStart < newStop) return true;

        int chosenStart = newStart;
        int chosenStop = newStop;
        if (allowedStops is not null)
        {
            int higher = allowedStops.FirstOrDefault(v => v > chosenStart);
            if (higher != 0)
            {
                newStop = higher;
                return true;
            }
        }
        if (allowedStarts is not null)
        {
            int lower = allowedStarts.LastOrDefault(v => v < chosenStop);
            if (lower != 0)
            {
                newStart = lower;
                return true;
            }
        }
        if (allowedStarts is not null || allowedStops is not null) return false;
        newStart = Math.Clamp(newStop - 1, 1, 99);
        return newStart < newStop;
    }

    private static int Nearest(IReadOnlyList<int> allowed, int target) =>
        allowed.OrderBy(v => Math.Abs(v - target)).ThenBy(v => v).First();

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
        if (available.Length > 0)
        {
            if (!available.Contains(settings.LastPowerMode))
            {
                settings.LastPowerMode = available[0];
                result.Add(PowerModeAdjusted);
            }
        }
        else if (settings.LastPowerMode != PowerMode.Entertainment)
        {
            settings.LastPowerMode = PowerMode.Entertainment;
            result.Add(PowerModeAdjusted);
        }

        bool fanModeAdjusted = false;
        foreach (PowerMode mode in Enum.GetValues<PowerMode>())
        {
            var current = settings.FanModeByPowerMode.Get(mode);
            bool valid = caps.HasFanControl && available.Contains(mode) &&
                         FanRulesNative.IsModeAllowed((int)mode, (int)current);
            if (valid && current == FanMode.MaxQ && !caps.HasFanTurbo) valid = false;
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

        if (!caps.HasFanOffsetControl && (settings.FanOffsetEnabled || settings.FanOffsetPercent != 0))
        {
            settings.FanOffsetEnabled = false;
            settings.FanOffsetPercent = 0;
            result.Add(FanOffsetRemoved);
        }
    }

    private static void MigratePowerLimits(AppSettings settings, HardwareCapabilities caps,
        HardwareConfigMigrationResult result)
    {
        if (!caps.HasPl1Pl2 && (settings.Pl1Watts != 0 || settings.Pl2Watts != 0))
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
        if (!caps.HasKeyboardLed)
        {
            bool changed = !IsDefaultKeyboardPart(settings.Keyboard) || settings.LastLitKeyboard is not null;
            if (changed)
            {
                ResetKeyboardPart(settings.Keyboard);
                settings.LastLitKeyboard = null;
                result.Add(KeyboardLightingRemoved);
            }
        }
        else
        {
            bool adjusted = false;
            if (caps.KeyboardBackend != KeyboardBackend.PerKey &&
                !IsDefaultPerKeyColors(settings.Keyboard.PerKeyColors))
            {
                settings.Keyboard.PerKeyColors = Enumerable.Repeat(0x0000FF, 120).ToArray();
                result.Add(PerKeyColorsRemoved);
            }
            if (!Enum.IsDefined(typeof(KeyboardEffect), settings.Keyboard.Effect) ||
                !IsEffectSupported(caps, settings.Keyboard.Effect))
            {
                settings.Keyboard.Effect = caps.KeyboardBackend is KeyboardBackend.LegacySingleZone
                    or KeyboardBackend.LegacyMultiZone or KeyboardBackend.WhiteOnly
                    ? KeyboardEffect.Custom
                    : KeyboardEffect.Wave;
                adjusted = true;
            }
            if (caps.KeyboardBackend == KeyboardBackend.WhiteOnly &&
                settings.Keyboard.Speed != 1)
            {
                settings.Keyboard.Speed = 1;
                adjusted = true;
            }
            int maxBrightness = Math.Clamp(caps.KeyboardBrightnessMax, 1, 5);
            if (settings.Keyboard.Brightness > maxBrightness)
            {
                settings.Keyboard.Brightness = maxBrightness;
                adjusted = true;
            }
            if (!caps.HasKeyboardSleepTimer && settings.Keyboard.SleepTimerEnabled)
            {
                settings.Keyboard.SleepTimerEnabled = false;
                adjusted = true;
            }
            if (adjusted) result.Add(KeyboardLightingAdjusted);
        }

        if (!caps.HasLightBar)
        {
            bool changed = !IsDefaultLightBar(settings.Keyboard) || settings.LastLitLightBar is not null;
            if (changed)
            {
                ResetLightBarPart(settings.Keyboard);
                settings.LastLitLightBar = null;
                result.Add(LightBarRemoved);
            }
        }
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
