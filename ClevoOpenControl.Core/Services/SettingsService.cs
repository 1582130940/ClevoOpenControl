// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services;

/// <summary>Loads/saves AppSettings with safe defaults if the file is missing or damaged.</summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = AppJson.Options;

    // Only disk input needs per-curve error isolation. An invalid value in one
    // slot must not discard unrelated fan profiles, lighting or charge settings.
    private static readonly JsonSerializerOptions LoadOptions = new(JsonOptions)
    {
        Converters = { new SavedCurveReader() },
    };

    private sealed class SavedCurveReader : JsonConverter<FanCurve>
    {
        public override FanCurve Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            using var value = JsonDocument.ParseValue(ref reader);
            try { return value.RootElement.Deserialize<FanCurve>(JsonOptions) ?? new FanCurve([]); }
            catch (JsonException) { return new FanCurve([]); }
        }

        public override void Write(Utf8JsonWriter writer, FanCurve value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value, JsonOptions);
    }

    private const long MaxSettingsBytes = AppFile.MaxConfigBytes;

    // Removed or derived profile properties that older builds wrote. Their presence is
    // enough to re-save the normalized profile even when the schema marker is current.
    private static readonly string[] RetiredProfileKeys =
    [
        "SupplementalGpuSensors",
        "GpuSensorEnhancement",
        "LastLegacyChargeMode",
        "FnHotkeysEnabled",
        "FanDefaults",
        "SidebarCollapsed",
        "ShowMainWindowOnStartup",
        "UpdateChannelName",
        "CustomFanCurves",
    ];

    private readonly object _gate = new();
    private readonly bool _readOnly;
    private volatile AppSettings _current;
    private long _generation;
    private long _revision;

    public event EventHandler? SettingsChanged;

    /// <summary>In-process snapshot revision; incremented whenever the settings object is replaced or mutated.</summary>
    public long Revision
    {
        get { lock (_gate) return _revision; }
    }

    public SettingsService(bool readOnly = false)
    {
        _readOnly = readOnly;
        _current = AppEnvironment.IsSafeMode ? new AppSettings() : Load();
    }

    public AppSettings Current => _current;

    private AppSettings Load()
    {
        try
        {
            if (CoreServiceClient.IsActive && !AppEnvironment.IsSafeMode &&
                CoreServiceClient.TryLoadSettings(out var remoteStatus, out string remoteJson, out long generation))
            {
                _generation = generation;
                switch (remoteStatus)
                {
                    case FileReadStatus.Ok:
                        if (_readOnly) return ParseProfile(remoteJson, out _);
                        try { return ParseAndPersist(remoteJson, WriteSettings); }
                        catch (SettingsConflictException)
                        {
                            AppEnvironment.Log("Settings migration conflicted with another writer; reloading current settings");
                            if (ReloadFromCoreLocked()) return _current;
                            return ParseProfile(remoteJson, out _);
                        }
                    case FileReadStatus.Missing:
                        return new AppSettings();
                    case FileReadStatus.Unsafe:
                        AppEnvironment.Log("Settings file ignored by core service: reparse point");
                        return UnavailableProfile();
                    case FileReadStatus.TooLarge:
                        AppEnvironment.Log($"Settings file ignored by core service: exceeds {MaxSettingsBytes} bytes");
                        return UnavailableProfile();
                    default:
                        throw new IOException("settings read failed in core service");
                }
            }
            _generation = 0;
            var status = AppFile.TryReadText(AppEnvironment.SettingsFile, out string json, MaxSettingsBytes, checkReparse: true);
            switch (status)
            {
                case FileReadStatus.Ok:
                    return _readOnly ? ParseProfile(json, out _) : ParseAndPersist(json, WriteSettings);
                case FileReadStatus.Missing:
                    return new AppSettings();
                case FileReadStatus.Unsafe:
                    AppEnvironment.Log("Settings file ignored: reparse point");
                    return UnavailableProfile();
                case FileReadStatus.TooLarge:
                    AppEnvironment.Log($"Settings file ignored: exceeds {MaxSettingsBytes} bytes");
                    return UnavailableProfile();
                default:
                    throw new IOException("settings read failed");
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Failed to load settings; automatic curve replay disabled", ex);
            if (!_readOnly)
            {
                try
                {
                    // Guard against symlinks/junctions before writing from an elevated process.
                    string broken = AppEnvironment.SettingsFile + ".broken";
                    if (File.Exists(AppEnvironment.SettingsFile) &&
                        !AppEnvironment.IsReparsePointOrParent(AppEnvironment.SettingsFile) &&
                        !AppEnvironment.IsReparsePoint(broken))
                        File.Copy(AppEnvironment.SettingsFile, broken, true);
                }
                catch { }
            }
            return UnavailableProfile();
        }
    }

    /// <summary>Parses a profile and persists it once when a migration or cleanup changed it.</summary>
    internal static AppSettings ParseAndPersist(string json, Action<string> write, out bool changed)
    {
        var loaded = ParseProfile(json, out changed);
        if (changed) TryPersist(loaded, write);
        return loaded;
    }

    internal static AppSettings ParseAndPersist(string json, Action<string> write) =>
        ParseAndPersist(json, write, out _);

    private static AppSettings UnavailableProfile() => new()
    {
        ActiveFanControl = false,
        CustomFanCurvesByMode = [],
        LegacyFanCurves = [],
    };

    internal static AppSettings ParseProfile(string json) => ParseProfile(json, out _);

    internal static AppSettings ParseProfile(string json, out bool changed)
    {
        changed = false;
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });
        var loaded = document.RootElement.Deserialize<AppSettings>(LoadOptions);
        if (loaded is null) return UnavailableProfile();
        loaded.CustomFanCurvesByMode ??= [];
        loaded.LegacyFanCurves ??= [];

        bool schemaPresent = false;
        bool retiredPresent = false;
        bool efficiencyPresent = false;
        bool crossFanAssistPresent = false;
        if (document.RootElement.ValueKind == JsonValueKind.Object)
        {
            schemaPresent = document.RootElement.TryGetProperty(nameof(AppSettings.SettingsSchema), out _);
            efficiencyPresent = document.RootElement.TryGetProperty(nameof(AppSettings.EfficiencyMode), out _);
            crossFanAssistPresent = document.RootElement.TryGetProperty(nameof(AppSettings.CrossFanAssist), out _);
            foreach (string key in RetiredProfileKeys)
            {
                if (!document.RootElement.TryGetProperty(key, out _)) continue;
                retiredPresent = true;
                break;
            }
        }
        // Efficiency mode and cross-fan assist are on by default for profiles saved before the fields existed.
        if (!efficiencyPresent) loaded.EfficiencyMode = true;
        if (!crossFanAssistPresent) loaded.CrossFanAssist = true;
        // Profiles from before schema 2 omitted SettingsSchema and inherited the current
        // default from the property initializer. Treat a missing marker as schema 1 so
        // the one-time migrations below still run instead of being skipped.
        if (!schemaPresent) loaded.SettingsSchema = 1;
        int originalSchema = loaded.SettingsSchema;

        // Schema 2 marker (0.0.0.9).
        if (loaded.SettingsSchema < 2)
            loaded.SettingsSchema = 2;
        // Schema 3 (0.0.0.10): OSD duration uses whole seconds; the old 1.2 s default becomes 2 s.
        if (loaded.SettingsSchema < 3)
        {
            int seconds = loaded.OsdDurationMs == 1200
                ? 2
                : (int)Math.Round(loaded.OsdDurationMs / 1000.0);
            loaded.OsdDurationMs = SettingRanges.OsdDurationMs.Clamp(seconds * 1000);
            loaded.SettingsSchema = 3;
        }
        // Schema 4 (0.0.0.11): repair OSD values written with the wrong slider unit.
        if (loaded.SettingsSchema < 4)
        {
            if (!SettingRanges.OsdOpacityPercent.Contains(loaded.OsdOpacity))
                loaded.OsdOpacity = SettingRanges.OsdOpacityPercent.Default;
            if (!SettingRanges.IsValidOsdDurationMs(loaded.OsdDurationMs))
                loaded.OsdDurationMs = SettingRanges.OsdDurationMs.Default;
            loaded.SettingsSchema = 4;
        }
        // Schema 5 (0.0.0.12): existing installs keep their minimized startup; only a fresh
        // installation shows the main window on first launch.
        if (loaded.SettingsSchema < 5)
        {
            loaded.FirstRunCompleted = true;
            loaded.SettingsSchema = 5;
        }
        // Schema 6 (0.0.1.0): Control Center Power Saving mode marker.
        if (loaded.SettingsSchema < 6)
            loaded.SettingsSchema = 6;
        // Schema 7 (0.0.1.2): the fan offset became opt-in (off by default).
        if (loaded.SettingsSchema < 7)
        {
            loaded.FanOffsetEnabled = false;
            loaded.FanOffsetPercent = 0;
            loaded.SettingsSchema = 7;
        }
        // Schema 8 (0.0.1.9): custom fan curves are stored per power mode, matching
        // Control Center's profile_Fan.xml. The previous single fan-indexed set is
        // copied into every mode; untouched CC default tables are upgraded to the
        // built-in smooth template while user-edited curves are preserved.
        if (loaded.SettingsSchema < 8)
        {
            if (loaded.LegacyCustomFanCurves is { Count: > 0 } legacy)
            {
                foreach (PowerMode mode in Enum.GetValues<PowerMode>())
                {
                    var curves = new Dictionary<int, FanCurve>();
                    foreach (var (index, curve) in legacy)
                    {
                        if (index is < 0 or > 3 || curve is null) continue;
                        if (!AppSettings.UsableCurve(curve, false)) continue;
                        curves[index] = curve.IsControlCenterDefault() ? new FanCurve() : curve.Clone();
                    }
                    if (curves.Count > 0) loaded.CustomFanCurvesByMode[mode] = curves;
                }
            }
            loaded.LegacyCustomFanCurves = null;
            loaded.SettingsSchema = 8;
        }
        // Schema 9 (0.0.2.9): log retention is configurable (default 3 days).
        if (loaded.SettingsSchema < 9)
        {
            loaded.SettingsSchema = 9;
        }
        // Schema 10 (0.0.2.10): remember the last detected model and ACPI devices
        // so startup can warn when hardware has changed or the ACPI bridge disappeared.
        if (loaded.SettingsSchema < 10)
        {
            loaded.SettingsSchema = 10;
        }
        // Schema 11 (0.0.2.12): automatic update checks are enabled by default.
        if (loaded.SettingsSchema < 11)
        {
            loaded.AutoUpdateCheck = true;
            loaded.UpdateCheckIntervalHours = AppSettings.DefaultUpdateCheckIntervalHours;
            loaded.SettingsSchema = 11;
        }
        // Schema 13 (0.0.3.19): tray status tooltip is enabled by default.
        if (loaded.SettingsSchema < 13)
        {
            loaded.TrayStatusEnabled = true;
            loaded.SettingsSchema = 13;
        }
        // Schema 14 (0.0.4.4): hardware capability snapshot for configuration migration.
        if (loaded.SettingsSchema < 14)
        {
            loaded.SettingsSchema = 14;
        }
        // Schema 15 (0.0.7.3): Chinese language codes moved from zh-CN/zh-TW to zh-Hans/zh-Hant.
        // Legacy values are normalized on every load so older profiles migrate without a reset.
        if (loaded.SettingsSchema < 15)
        {
            loaded.SettingsSchema = 15;
        }
        // Schema 16 (0.0.8.0): migrate retired fields and out-of-range values, then persist
        // the normalized profile once so obsolete properties disappear from settings.json.
        if (loaded.SettingsSchema < AppSettings.CurrentSettingsSchema)
            loaded.SettingsSchema = AppSettings.CurrentSettingsSchema;

        bool dirty = retiredPresent || !efficiencyPresent || !crossFanAssistPresent || originalSchema != loaded.SettingsSchema;

        string language = LanguageCatalog.NormalizePreference(loaded.Language);
        if (!string.Equals(language, loaded.Language, StringComparison.Ordinal))
        {
            loaded.Language = language;
            dirty = true;
        }
        if (loaded.LastHardwareModel is null) { loaded.LastHardwareModel = string.Empty; dirty = true; }
        if (loaded.LastHardwareBoard is null) { loaded.LastHardwareBoard = string.Empty; dirty = true; }
        if (loaded.LastHardwareAcpi is null) { loaded.LastHardwareAcpi = string.Empty; dirty = true; }
        if (loaded.LastHardwareCapabilitySignature is null)
        {
            loaded.LastHardwareCapabilitySignature = string.Empty;
            dirty = true;
        }
        if (loaded.LastNotifiedVersion is null) { loaded.LastNotifiedVersion = string.Empty; dirty = true; }
        if (loaded.LastNotifiedUpdateVersion is null) { loaded.LastNotifiedUpdateVersion = string.Empty; dirty = true; }
        if (loaded.LastKnownUpdateVersion is null) { loaded.LastKnownUpdateVersion = string.Empty; dirty = true; }
        if (loaded.LastKnownUpdateTitle is null) { loaded.LastKnownUpdateTitle = string.Empty; dirty = true; }
        if (loaded.LastKnownUpdateUrl is null) { loaded.LastKnownUpdateUrl = string.Empty; dirty = true; }
        if (!Enum.IsDefined(loaded.Theme)) { loaded.Theme = ThemePreference.System; dirty = true; }
        if (!Enum.IsDefined(loaded.VramClockDisplay)) { loaded.VramClockDisplay = VramClockDisplayMode.Frequency; dirty = true; }
        if (!Enum.IsDefined(loaded.UpdateChannel)) { loaded.UpdateChannel = UpdateChannel.GitHubRelease; dirty = true; }
        if (!Enum.IsDefined(loaded.LastPowerMode)) { loaded.LastPowerMode = PowerMode.Entertainment; dirty = true; }
        if (!Enum.IsDefined(loaded.BatteryChargeMode)) { loaded.BatteryChargeMode = BatteryChargeMode.Maximum; dirty = true; }
        if (!Enum.IsDefined(loaded.PcieAspm)) { loaded.PcieAspm = PcieAspmPreference.Auto; dirty = true; }
        if (!SettingChoices.Contains(SettingChoices.LogRetentionDays, loaded.LogRetentionDays))
        {
            loaded.LogRetentionDays = SettingChoices.LogRetentionDays[0];
            dirty = true;
        }
        if (!SettingChoices.Contains(SettingChoices.UpdateCheckIntervalHours, loaded.UpdateCheckIntervalHours))
        {
            loaded.UpdateCheckIntervalHours = AppSettings.DefaultUpdateCheckIntervalHours;
            dirty = true;
        }
        if (!SettingRanges.OsdOpacityPercent.Contains(loaded.OsdOpacity))
        {
            loaded.OsdOpacity = SettingRanges.OsdOpacityPercent.Default;
            dirty = true;
        }
        if (!SettingRanges.IsValidOsdDurationMs(loaded.OsdDurationMs))
        {
            loaded.OsdDurationMs = SettingRanges.OsdDurationMs.Default;
            dirty = true;
        }
        if (!SettingRanges.TelemetryIntervalMs.Contains(loaded.TelemetryIntervalMs))
        {
            loaded.TelemetryIntervalMs = SettingRanges.TelemetryIntervalMs.Default;
            dirty = true;
        }
        if (!SettingChoices.Contains(SettingChoices.TrendRangeMinutes, loaded.TrendRangeMinutes))
        {
            loaded.TrendRangeMinutes = SettingChoices.TrendRangeMinutes[1];
            dirty = true;
        }
        if (!SettingRanges.FanOffsetPercent.Contains(loaded.FanOffsetPercent))
        {
            loaded.FanOffsetPercent = SettingRanges.FanOffsetPercent.Clamp(loaded.FanOffsetPercent);
            dirty = true;
        }
        if (loaded.Pl1Watts < 0) { loaded.Pl1Watts = 0; dirty = true; }
        if (loaded.Pl2Watts < 0) { loaded.Pl2Watts = 0; dirty = true; }
        if (!SettingRanges.BatteryCustomStart.Contains(loaded.BatteryCustomStart) ||
            !SettingRanges.BatteryCustomStop.Contains(loaded.BatteryCustomStop) ||
            loaded.BatteryCustomStart >= loaded.BatteryCustomStop)
        {
            loaded.BatteryCustomStart = SettingRanges.BatteryCustomStart.Default;
            loaded.BatteryCustomStop = SettingRanges.BatteryCustomStop.Default;
            dirty = true;
        }
        if (!double.IsFinite(loaded.BlueLightLevel) || !SettingRanges.BlueLight.Contains(loaded.BlueLightLevel))
        {
            loaded.BlueLightLevel = double.IsFinite(loaded.BlueLightLevel)
                ? SettingRanges.BlueLight.Clamp(loaded.BlueLightLevel) : SettingRanges.BlueLight.Default;
            dirty = true;
        }
        if (!SettingRanges.Brightness.Contains(loaded.Brightness))
        {
            loaded.Brightness = SettingRanges.Brightness.Clamp(loaded.Brightness);
            dirty = true;
        }
        if (!SettingRanges.Volume.Contains(loaded.Volume))
        {
            loaded.Volume = SettingRanges.Volume.Clamp(loaded.Volume);
            dirty = true;
        }
        loaded.LegacyCustomFanCurves = null;
        // Explicit JSON nulls can bypass non-nullable defaults; repair the object graph
        // so later hardware and UI code can rely on these instances.
        if (loaded.FanModeByPowerMode is null)
        {
            loaded.FanModeByPowerMode = new FanSelectionByMode();
            dirty = true;
        }
        else if (loaded.FanModeByPowerMode.Normalize()) dirty = true;
        if (loaded.Keyboard is null)
        {
            loaded.Keyboard = new KeyboardState();
            dirty = true;
        }
        else if (NormalizeKeyboardState(loaded.Keyboard)) dirty = true;
        if (loaded.LastLitKeyboard is { } lastKeyboard && NormalizeKeyboardState(lastKeyboard)) dirty = true;
        if (loaded.LastLitLightBar is { } lastBar && NormalizeLightBarSnapshot(lastBar)) dirty = true;
        if (loaded.CoreParking is { } parking)
        {
            if (parking.Topology is null)
            {
                loaded.CoreParking = parking with { Topology = string.Empty };
                dirty = true;
            }
            if (loaded.CoreParking is { Class0: null, Class1: null })
            {
                loaded.CoreParking = null;
                dirty = true;
            }
        }
        if (loaded.FanCurveArchive is { } archive)
        {
            bool archiveChanged = false;
            if (archive.CurvesByMode is null) { archive.CurvesByMode = []; archiveChanged = true; }
            if (archive.LegacyProjection is null) { archive.LegacyProjection = []; archiveChanged = true; }
            if (!Enum.IsDefined(archive.SourceMode))
            {
                archive.SourceMode = PowerMode.Entertainment;
                archiveChanged = true;
            }
            if (archive.CurvesByMode.Count == 0 && archive.LegacyProjection.Count == 0)
            {
                loaded.FanCurveArchive = null;
                dirty = true;
            }
            else if (archiveChanged) dirty = true;
        }
        changed = dirty;
        return loaded;
    }

    private static bool NormalizeKeyboardState(KeyboardState state)
    {
        bool changed = false;
        static int Mask(int color) => color & 0xFFFFFF;
        if (!Enum.IsDefined(state.Effect))
        {
            state.Effect = KeyboardEffect.Wave;
            changed = true;
        }
        if (!Enum.IsDefined(state.LightBarEffect))
        {
            state.LightBarEffect = LightBarEffect.Static;
            changed = true;
        }
        int speed = SettingRanges.KeyboardSpeed.Normalize(state.Speed, out bool speedChanged);
        if (speedChanged) { state.Speed = speed; changed = true; }
        int brightness = SettingRanges.KeyboardBrightness.Normalize(state.Brightness, out bool brightnessChanged);
        if (brightnessChanged) { state.Brightness = brightness; changed = true; }
        int timer = SettingRanges.KeyboardSleepSeconds.Normalize(state.SleepTimerSeconds, out bool timerChanged);
        if (timerChanged) { state.SleepTimerSeconds = timer; changed = true; }

        if (state.PerKeyColors is not { Length: 120 })
        {
            state.PerKeyColors = Enumerable.Repeat(0x0000FF, 120).ToArray();
            changed = true;
        }
        else
        {
            for (int i = 0; i < state.PerKeyColors.Length; i++)
            {
                int masked = Mask(state.PerKeyColors[i]);
                if (masked == state.PerKeyColors[i]) continue;
                state.PerKeyColors[i] = masked;
                changed = true;
            }
        }
        state.ZoneColors ??= [];
        if (state.ZoneColors.Count < 6)
        {
            while (state.ZoneColors.Count < 6) state.ZoneColors.Add(0);
            changed = true;
        }
        else if (state.ZoneColors.Count > 6)
        {
            state.ZoneColors.RemoveRange(6, state.ZoneColors.Count - 6);
            changed = true;
        }
        for (int i = 0; i < state.ZoneColors.Count; i++)
        {
            int masked = Mask(state.ZoneColors[i]);
            if (masked == state.ZoneColors[i]) continue;
            state.ZoneColors[i] = masked;
            changed = true;
        }

        if (state.BreatheColor != Mask(state.BreatheColor)) { state.BreatheColor = Mask(state.BreatheColor); changed = true; }
        if (state.BlinkColor != Mask(state.BlinkColor)) { state.BlinkColor = Mask(state.BlinkColor); changed = true; }
        if (state.RippleColor != Mask(state.RippleColor)) { state.RippleColor = Mask(state.RippleColor); changed = true; }
        if (state.FadeColor != Mask(state.FadeColor)) { state.FadeColor = Mask(state.FadeColor); changed = true; }
        if (state.FnColor != Mask(state.FnColor)) { state.FnColor = Mask(state.FnColor); changed = true; }
        if (state.DefaultColor != Mask(state.DefaultColor)) { state.DefaultColor = Mask(state.DefaultColor); changed = true; }

        int barBrightness = SettingRanges.LightBarBrightness.Normalize(state.LightBarBrightness, out bool barBrightnessChanged);
        if (barBrightnessChanged) { state.LightBarBrightness = barBrightness; changed = true; }
        int barSpeed = SettingRanges.LightBarSpeed.Normalize(state.LightBarSpeed, out bool barSpeedChanged);
        if (barSpeedChanged) { state.LightBarSpeed = barSpeed; changed = true; }
        if (state.LightBarColor != Mask(state.LightBarColor))
        {
            state.LightBarColor = Mask(state.LightBarColor);
            changed = true;
        }

        var defaults = KeyboardState.CreateDefaultLightBarColors();
        var colors = new Dictionary<LightBarEffect, int>();
        foreach (var (effect, fallback) in defaults)
        {
            int saved = state.LightBarColorsByEffect is not null &&
                        state.LightBarColorsByEffect.TryGetValue(effect, out int value) ? value : fallback;
            colors[effect] = Mask(saved);
        }
        bool colorsMatch = state.LightBarColorsByEffect is not null &&
            state.LightBarColorsByEffect.Count == colors.Count &&
            colors.All(pair => state.LightBarColorsByEffect.TryGetValue(pair.Key, out int existing) && existing == pair.Value);
        if (!colorsMatch)
        {
            state.LightBarColorsByEffect = colors;
            changed = true;
        }
        return changed;
    }

    private static bool NormalizeLightBarSnapshot(LightBarSnapshot bar)
    {
        bool changed = false;
        if (!Enum.IsDefined(bar.Effect))
        {
            bar.Effect = LightBarEffect.Static;
            changed = true;
        }
        int brightness = SettingRanges.LightBarSnapshotBrightness.Normalize(bar.Brightness, out bool brightnessChanged);
        if (brightnessChanged) { bar.Brightness = brightness; changed = true; }
        int speed = SettingRanges.LightBarSpeed.Normalize(bar.Speed, out bool speedChanged);
        if (speedChanged) { bar.Speed = speed; changed = true; }
        int color = bar.Color & 0xFFFFFF;
        if (color != bar.Color) { bar.Color = color; changed = true; }
        return changed;
    }

    public bool Save()
    {
        if (AppEnvironment.IsSafeMode) return true;
        lock (_gate)
        {
            try
            {
                if (!TryPersist(_current, WriteSettings)) return false;
            }
            catch (SettingsConflictException)
            {
                AppEnvironment.Log("Settings save conflicted with another writer");
                return false;
            }
        }
        NotifyChanged();
        return true;
    }

    private void NotifyChanged()
    {
        if (SettingsChanged is not { } listeners) return;
        foreach (EventHandler listener in listeners.GetInvocationList())
        {
            try { listener(this, EventArgs.Empty); }
            catch (Exception ex) { AppEnvironment.Log("Settings observer failed after commit", ex); }
        }
    }

    private sealed class SettingsConflictException : IOException
    {
    }

    private void WriteSettings(string json)
    {
        if (!AppEnvironment.IsSafeMode && (CoreServiceClient.IsActive || CoreServiceClient.EverActive))
        {
            if (!CoreServiceClient.IsActive)
                throw new IOException("core service settings owner is disconnected");
            if (!CoreServiceClient.TrySaveSettings(json, _generation, out long generation, out bool conflict))
                throw conflict
                    ? new SettingsConflictException()
                    : new IOException("core service settings write failed");
            _generation = generation;
            return;
        }
        AppEnvironment.EnsureDirectories();
        AppEnvironment.WriteAllTextAtomic(AppEnvironment.SettingsFile, json);
    }

    private bool ReloadFromCoreLocked()
    {
        if (!CoreServiceClient.IsActive || AppEnvironment.IsSafeMode) return false;
        try
        {
            if (!CoreServiceClient.TryLoadSettings(out var status, out string json, out long generation))
                return false;
            _generation = generation;
            switch (status)
            {
                case FileReadStatus.Ok:
                    _current = ParseProfile(json, out _);
                    _revision++;
                    return true;
                case FileReadStatus.Missing:
                    _current = new AppSettings();
                    _revision++;
                    return true;
                default:
                    return false;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Failed to reload settings after a write conflict", ex);
            return false;
        }
    }

    private static bool TryPersist(AppSettings settings, Action<string> write)
    {
        try
        {
            string json = JsonSerializer.Serialize(settings, JsonOptions);
            if (System.Text.Encoding.UTF8.GetByteCount(json) > MaxSettingsBytes)
                throw new InvalidDataException("Settings exceed the supported size");
            write(json);
            return true;
        }
        catch (SettingsConflictException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (!AppEnvironment.IsSafeMode) AppEnvironment.Log("Failed to save settings", ex);
            return false;
        }
    }

    // Only publish an imported profile or a migration snapshot after the atomic replace.
    public bool TryCommit(Func<AppSettings, bool> prepare)
    {
        if (AppEnvironment.IsSafeMode) return false;
        return TryCommitWithConflictRetry(prepare);
    }

    private static AppSettings CloneSettings(AppSettings settings) =>
        JsonSerializer.Deserialize<AppSettings>(
            JsonSerializer.SerializeToUtf8Bytes(settings, JsonOptions), JsonOptions)!;

    private bool TryCommitWithConflictRetry(Func<AppSettings, bool> prepare)
    {
        int conflicts = 0;
        while (true)
        {
            lock (_gate)
            {
                try
                {
                    var candidate = CloneSettings(_current);
                    if (!prepare(candidate) || !TryPersist(candidate, WriteSettings)) return false;
                    _current = candidate;
                    _revision++;
                }
                catch (SettingsConflictException)
                {
                    if (conflicts++ >= 1 || !ReloadFromCoreLocked()) return false;
                    continue;
                }
            }
            NotifyChanged();
            return true;
        }
    }

    internal bool TryCommit(Func<AppSettings, bool> prepare, Action<string> write)
    {
        lock (_gate)
        {
            var candidate = CloneSettings(_current);
            if (!prepare(candidate) || !TryPersist(candidate, write)) return false;
            _current = candidate;
            _revision++;
        }
        NotifyChanged();
        return true;
    }

    public bool Replace(AppSettings settings)
    {
        if (AppEnvironment.IsSafeMode)
        {
            lock (_gate) { _current = settings; _revision++; }
            return true;
        }
        int conflicts = 0;
        while (true)
        {
            lock (_gate)
            {
                try
                {
                    if (!TryPersist(settings, WriteSettings)) return false;
                    _current = settings;
                    _revision++;
                }
                catch (SettingsConflictException)
                {
                    if (conflicts++ >= 1 || !ReloadFromCoreLocked()) return false;
                    continue;
                }
            }
            NotifyChanged();
            return true;
        }
    }

    internal bool Replace(AppSettings settings, Action<string> write)
    {
        lock (_gate)
        {
            if (!TryPersist(settings, write)) return false;
            _current = settings;
            _revision++;
        }
        NotifyChanged();
        return true;
    }

    public bool Update(Action<AppSettings> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        if (AppEnvironment.IsSafeMode)
        {
            lock (_gate)
            {
                mutate(_current);
                _revision++;
            }
            return true;
        }
        return TryCommitWithConflictRetry(s => { mutate(s); return true; });
    }

    /// <summary>
    /// Atomic read-modify-write of the in-memory snapshot without disk persistence or change
    /// notification. Returns false and leaves the snapshot and revision unchanged when
    /// <paramref name="mutate"/> reports no change. Use <see cref="TryCommit"/> to persist.
    /// </summary>
    public bool Mutate(Func<AppSettings, bool> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        lock (_gate)
        {
            var candidate = CloneSettings(_current);
            if (!mutate(candidate)) return false;
            _current = candidate;
            _revision++;
            return true;
        }
    }

    /// <summary>Reads a consistent settings value under the save lock (for background snapshots).</summary>
    public T Read<T>(Func<AppSettings, T> read)
    {
        lock (_gate) return read(_current);
    }
}
