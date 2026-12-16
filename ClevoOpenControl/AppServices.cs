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
    public static TelemetryService Telemetry { get; set; } = null!;
    public static FanController FanController { get; set; } = null!;
    public static OsdService Osd { get; set; } = null!;
    public static FnHotkeyService FnHotkeys { get; } = new();
    public static PanelWakeService PanelWake { get; } = new();
    public static CcCompatibilityService CcCompatibility { get; } = new();
    public static CcCleanupService CcCleanup { get; } = new();
    public static CcShieldGuard CcGuard { get; } = new(CcCleanup, Settings);
    public static UpdateService Updates { get; } = new();
    public static TrayService? Tray { get; set; }
    public static MainWindow? MainWindow { get; set; }

    /// <summary>Starts or stops the active custom fan scheduler to match the selected fan mode.</summary>
    public static void SyncFanController(FanMode fanMode)
    {
        var controller = FanController;
        if (controller is null) return;
        var settings = Settings.Current;
        if (fanMode == FanMode.Custom && settings.ActiveFanControl && Hardware.Capabilities.HasFanControl)
        {
            controller.SetCurves(settings.CustomFanCurves);
            controller.Activate(settings.CustomFanCurves);
        }
        else
        {
            controller.Deactivate();
        }
    }
}
