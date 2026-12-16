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

    private readonly object _gate = new();
    private AppSettings _current;

    public event EventHandler? SettingsChanged;

    public SettingsService()
    {
        _current = Load();
    }

    public AppSettings Current => _current;

    private static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppEnvironment.SettingsFile))
            {
                var json = File.ReadAllText(AppEnvironment.SettingsFile);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    if (loaded.CustomFanCurves.Count == 0)
                        loaded.CustomFanCurves = AppSettings.CreateDefaultFanCurves();
                    // Schema 2 (0.0.0.9): Fn hotkey monitoring is opt-in and off by default.
                    if (loaded.SettingsSchema < 2)
                    {
                        loaded.FnHotkeysEnabled = false;
                        loaded.SettingsSchema = 2;
                    }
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
                        if (loaded.OsdOpacity < 20 || loaded.OsdOpacity > 100) loaded.OsdOpacity = 50;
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
                    // Schema 6 (0.0.1.0): per-fan defaults and the Control Center Power Saving mode.
                    if (loaded.SettingsSchema < 6)
                    {
                        loaded.FanDefaults ??= new Dictionary<int, FanCurve>();
                        loaded.SettingsSchema = 6;
                    }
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

    public void Save()
    {
        lock (_gate)
        {
            try
            {
                AppEnvironment.EnsureDirectories();
                var json = JsonSerializer.Serialize(_current, JsonOptions);
                var tmp = AppEnvironment.SettingsFile + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, AppEnvironment.SettingsFile, true);
            }
            catch (Exception ex)
            {
                AppEnvironment.Log("Failed to save settings", ex);
            }
        }
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Replace(AppSettings settings)
    {
        _current = settings;
        Save();
    }
}
