// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl;

/// <summary>Simple composition root shared by pages (no DI container needed for this app size).</summary>
public static class AppServices
{
    public static LocalizationService Loc => LocalizationService.Instance;
    public static SettingsService Settings { get; } = new();
    public static HardwareService Hardware { get; } = new(Settings);
    private static TelemetryService? _telemetry;
    public static TrendHistoryService Trends { get; } = new();
    public static TelemetryService Telemetry
    {
        get => _telemetry!;
        set
        {
            _telemetry = value;
            if (value is not null) Trends.Attach(value);
        }
    }
    public static FanController FanController { get; set; } = null!;
    public static OsdService Osd { get; set; } = null!;
    public static FnHotkeyService FnHotkeys { get; } = new();
    public static CcCompatibilityService CcCompatibility { get; } = new();
    public static CcCleanupService CcCleanup { get; } = new();
    public static CcShieldGuard CcGuard { get; } = new(CcCleanup, Settings);
    public static UpdateService Updates { get; } = new();
    public static UpdateCheckScheduler UpdateScheduler { get; } = new(Updates, Settings);
    public static TrayService? Tray { get; set; }
    public static TrayStatusService? TrayStatus { get; set; }
    public static IShellWindow? Shell { get; set; }

    /// <summary>Starts or stops the active custom fan scheduler to match the selected fan mode.</summary>
    public static void SyncFanController(FanMode fanMode)
    {
        var controller = FanController;
        if (controller is null) return;
        var settings = Settings.Current;
        if (fanMode == FanMode.Custom && settings.ActiveFanControl && Hardware.Capabilities.HasFanControl)
        {
            var curves = settings.GetFanCurves(Hardware.GetPowerMode());
            controller.SetCurves(curves);
            controller.Activate(curves);
        }
        else
        {
            controller.Deactivate();
        }
    }

    /// <summary>
    /// Applies the saved custom fan table for a power mode to the EC. Called when the user
    /// selects the Custom fan mode so the firmware table matches that mode's saved curve.
    /// </summary>
    public static bool ApplyCustomFanCurvesForMode(PowerMode mode)
    {
        bool ok = Hardware.WriteFanCurves(Settings.Current.GetFanCurves(mode));
        if (!ok) AppEnvironment.Log($"Fan curve apply failed for power mode {mode}");
        return ok;
    }
}
