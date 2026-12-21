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
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private const long MaxSettingsBytes = 4 * 1024 * 1024;
    private readonly object _gate = new();
    private volatile AppSettings _current;

    public event EventHandler? SettingsChanged;

    public SettingsService()
    {
        _current = AppEnvironment.IsSafeMode ? new AppSettings() : Load();
    }

    public AppSettings Current => _current;

    private static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppEnvironment.SettingsFile))
            {
                if (AppEnvironment.IsReparsePointOrParent(AppEnvironment.SettingsFile))
                {
                    AppEnvironment.Log("Settings file ignored: reparse point");
                    return new AppSettings();
                }
                var info = new FileInfo(AppEnvironment.SettingsFile);
                if (!info.Exists) return new AppSettings();
                if (info.Length > MaxSettingsBytes)
                {
                    AppEnvironment.Log($"Settings file ignored: {info.Length} bytes exceeds {MaxSettingsBytes}");
                    return new AppSettings();
                }
                var json = File.ReadAllText(AppEnvironment.SettingsFile);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    // Schema 2 marker (0.0.0.9).
                    if (loaded.SettingsSchema < 2)
                        loaded.SettingsSchema = 2;
                    // Schema 3 (0.0.0.10): OSD duration uses whole seconds; the old 1.2 s default becomes 2 s.
                    if (loaded.SettingsSchema < 3)
                    {
                        int seconds = loaded.OsdDurationMs == 1200
                            ? 2
                            : (int)Math.Round(loaded.OsdDurationMs / 1000.0);
                        loaded.OsdDurationMs = Math.Clamp(seconds, 1, 5) * 1000;
                        loaded.SettingsSchema = 3;
                    }
                    // Schema 4 (0.0.0.11): repair OSD values written with the wrong slider unit.
                    if (loaded.SettingsSchema < 4)
                    {
                        if (loaded.OsdOpacity < 0 || loaded.OsdOpacity > 100) loaded.OsdOpacity = 50;
                        if (loaded.OsdDurationMs < 1000 || loaded.OsdDurationMs > 5000 || loaded.OsdDurationMs % 1000 != 0)
                            loaded.OsdDurationMs = 2000;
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
                                    if (curve.Points.Count != FanCurve.PointCount) { curves[index] = new FanCurve(); continue; }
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
                    // Schema 12 (0.0.3.5): GPU sensor enhancement is opt-out.
                    if (loaded.SettingsSchema < 12)
                    {
                        loaded.GpuSensorEnhancement = true;
                        loaded.SettingsSchema = 12;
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
                    if (loaded.LastHardwareModel is null) loaded.LastHardwareModel = string.Empty;
                    if (loaded.LastHardwareBoard is null) loaded.LastHardwareBoard = string.Empty;
                    if (loaded.LastHardwareAcpi is null) loaded.LastHardwareAcpi = string.Empty;
                    if (loaded.LastHardwareCapabilitySignature is null) loaded.LastHardwareCapabilitySignature = string.Empty;
                    if (loaded.LogRetentionDays is not (3 or 7 or 15 or 30))
                        loaded.LogRetentionDays = 3;
                    if (loaded.UpdateCheckIntervalHours is not (12 or 24 or 72 or 168))
                        loaded.UpdateCheckIntervalHours = AppSettings.DefaultUpdateCheckIntervalHours;
                    if (loaded.OsdOpacity < 0 || loaded.OsdOpacity > 100)
                        loaded.OsdOpacity = 50;
                    if (!Enum.IsDefined(loaded.VramClockDisplay))
                        loaded.VramClockDisplay = VramClockDisplayMode.Frequency;
                    loaded.LegacyCustomFanCurves = null;
                    // Explicit JSON nulls can bypass non-nullable defaults; repair the object graph
                    // so later hardware and UI code can rely on these instances.
                    if (loaded.FanModeByPowerMode is null) loaded.FanModeByPowerMode = new FanSelectionByMode();
                    if (loaded.Keyboard is null) loaded.Keyboard = new KeyboardState();
                    if (loaded.Keyboard.PerKeyColors is null || loaded.Keyboard.PerKeyColors.Length != 120)
                        loaded.Keyboard.PerKeyColors = Enumerable.Repeat(0x0000FF, 120).ToArray();
                    if (loaded.Keyboard.ZoneColors is null || loaded.Keyboard.ZoneColors.Count < 6)
                    {
                        loaded.Keyboard.ZoneColors ??= [];
                        while (loaded.Keyboard.ZoneColors.Count < 6) loaded.Keyboard.ZoneColors.Add(0);
                    }
                    if (loaded.CustomFanCurvesByMode is null || loaded.CustomFanCurvesByMode.Count == 0)
                        loaded.CustomFanCurvesByMode = AppSettings.CreateDefaultFanCurvesByMode();
                    foreach (PowerMode mode in Enum.GetValues<PowerMode>())
                        _ = loaded.GetFanCurves(mode);
                    // Compatibility fallback curves for older 4-point DCHU command 13/14 tables.
                    _ = loaded.GetLegacyFanCurves();
                    return loaded;
                }
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Failed to load settings, using defaults", ex);
            try { File.Copy(AppEnvironment.SettingsFile, AppEnvironment.SettingsFile + ".broken", true); } catch { }
        }
        return new AppSettings();
    }

    public bool Save()
    {
        if (AppEnvironment.IsSafeMode) return true;
        lock (_gate) { if (!TryPersist(_current, WriteSettings)) return false; }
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

    private static void WriteSettings(string json)
    {
        AppEnvironment.EnsureDirectories();
        AppEnvironment.WriteAllTextAtomic(AppEnvironment.SettingsFile, json);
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
        return TryCommit(prepare, WriteSettings);
    }

    internal bool TryCommit(Func<AppSettings, bool> prepare, Action<string> write)
    {
        lock (_gate)
        {
            var candidate = JsonSerializer.Deserialize<AppSettings>(
                JsonSerializer.SerializeToUtf8Bytes(_current, JsonOptions), JsonOptions)!;
            if (!prepare(candidate) || !TryPersist(candidate, write)) return false;
            _current = candidate;
        }
        NotifyChanged();
        return true;
    }

    public bool Replace(AppSettings settings)
    {
        if (AppEnvironment.IsSafeMode)
        {
            lock (_gate) _current = settings;
            return true;
        }
        return Replace(settings, WriteSettings);
    }

    internal bool Replace(AppSettings settings, Action<string> write)
    {
        lock (_gate)
        {
            if (!TryPersist(settings, write)) return false;
            _current = settings;
        }
        NotifyChanged();
        return true;
    }

    public bool Update(Action<AppSettings> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        if (AppEnvironment.IsSafeMode)
        {
            lock (_gate) mutate(_current);
            return true;
        }
        return TryCommit(s => { mutate(s); return true; }, WriteSettings);
    }

    /// <summary>Reads a consistent settings value under the save lock (for background snapshots).</summary>
    public T Read<T>(Func<AppSettings, T> read)
    {
        lock (_gate) return read(_current);
    }
}
