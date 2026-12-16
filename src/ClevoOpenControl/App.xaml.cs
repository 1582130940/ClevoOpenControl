// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;
using ClevoOpenControl.Views;

namespace ClevoOpenControl;

public partial class App : Application
{
    private Mutex? _mutex;
    private bool _ownsMutex;
    private bool _exitRequested;
    private bool _forceShow;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AppEnvironment.ParseArgs(e.Args);
        // Installer/maintenance CLI switches: run silently and exit without showing a window.
        if (e.Args.Any(a => a.Equals("--install-autostart", StringComparison.OrdinalIgnoreCase)))
        {
            AutoStartService.SetEnabled(true);
            Shutdown(0);
            return;
        }
        if (e.Args.Any(a => a.Equals("--remove-autostart", StringComparison.OrdinalIgnoreCase)))
        {
            AutoStartService.SetEnabled(false);
            Shutdown(0);
            return;
        }
        _forceShow = e.Args.Any(a => a.Equals("--show", StringComparison.OrdinalIgnoreCase));
        AppEnvironment.EnsureDirectories();
        AppEnvironment.Log($"Starting {AppEnvironment.AppName} {AppEnvironment.VersionDisplay} (safe={AppEnvironment.IsSafeMode}, autostart={AppEnvironment.IsAutoStartLaunch})");

        // Single instance per user session; safe mode uses its own mutex so UI tests can run alongside.
        var mutexName = AppEnvironment.IsSafeMode ? "Local\\ClevoOpenControl.SingleInstance.Safe" : "Local\\ClevoOpenControl.SingleInstance";
        _mutex = new Mutex(true, mutexName, out _ownsMutex);
        if (!_ownsMutex)
        {
            Shutdown(0);
            return;
        }

        DispatcherUnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, args) => { AppEnvironment.Log("Unobserved task exception", args.Exception); args.SetObserved(); };

        var settings = AppServices.Settings.Current;
        AppServices.Loc.ApplyPreference(settings.Language);

        // Import existing Control Center settings once (read-only).
        if (!settings.CcConfigImported && !AppEnvironment.IsSafeMode)
        {
            try
            {
                var snapshot = AppServices.CcCompatibility.ReadSnapshot();
                if (AppServices.CcCompatibility.ImportInto(snapshot, settings))
                {
                    settings.CcConfigImported = true;
                    AppServices.Settings.Save();
                    AppEnvironment.Log("Imported Control Center configuration");
                }
            }
            catch (Exception ex) { AppEnvironment.Log("CC config import failed", ex); }
        }

        // Default startup behavior: stop Control Center and disable its launch hooks before
        // probing hardware, then keep a lightweight guard running while the shield is enabled.
        if (!AppEnvironment.IsSafeMode)
        {
            if (settings.CcShieldEnabled)
            {
                try
                {
                    var shieldResult = await Task.Run(() => AppServices.CcCleanup.ApplyShield());
                    AppEnvironment.Log("Startup CC shield: " + string.Join("; ", shieldResult.Actions));
                    if (shieldResult.Errors.Count > 0)
                        AppEnvironment.Log("Startup CC shield errors: " + string.Join("; ", shieldResult.Errors));
                    AppServices.CcGuard.Start();
                }
                catch (Exception ex) { AppEnvironment.Log("Startup CC shield failed", ex); }
            }
            else
            {
                AppServices.CcGuard.Stop();
            }
        }

        await AppServices.Hardware.InitializeAsync();
        AppServices.Telemetry = new TelemetryService(AppServices.Hardware);
        AppServices.FanController = new FanController(AppServices.Hardware);
        if (!AppEnvironment.IsSafeMode && AppServices.Hardware.Capabilities.HasFanControl && settings.ActiveFanControl)
        {
            try
            {
                if (AppServices.Hardware.GetFanMode() == FanMode.Custom)
                    AppServices.FanController.Activate(settings.CustomFanCurves);
            }
            catch (Exception ex) { AppEnvironment.Log("Fan scheduler startup failed", ex); }
        }
        AppServices.Osd = new OsdService { Enabled = settings.OsdEnabled };

        var window = new MainWindow();
        AppServices.MainWindow = window;
        MainWindow = window;
        window.Initialize();

        AppServices.Tray = new TrayService(() => AppServices.Hardware.GetPowerMode());
        AppServices.Tray.ShowRequested += (_, _) => ShowMainWindow();
        AppServices.Tray.MenuRequested += (_, args) => ShowTrayMenu(args.ScreenX, args.ScreenY);
        AppServices.Osd.Initialize();

        // Sync autostart preference with Task Scheduler (skipped in safe mode).
        if (!AppEnvironment.IsSafeMode)
        {
            try { AutoStartService.SetEnabled(settings.AutoStart); }
            catch (Exception ex) { AppEnvironment.Log("Autostart sync failed", ex); }
        }

        bool shouldShow = _forceShow
                          || (AppEnvironment.IsAutoStartLaunch ? settings.ShowMainWindowOnStartup : !settings.StartMinimized);

        if (shouldShow)
        {
            window.ShowFromTray();
        }
        else
        {
            AppServices.Tray.ShowBalloon(AppEnvironment.AppName, AppServices.Loc["Tray.Show"]);
        }

        // Show the built-in changelog once after the application version changes.
        if (!settings.LastNotifiedVersion.Equals(AppEnvironment.VersionOnly, StringComparison.OrdinalIgnoreCase))
        {
            settings.LastNotifiedVersion = AppEnvironment.VersionOnly;
            AppServices.Settings.Save();
            try
            {
                var changelog = new ChangelogWindow();
                changelog.ShowForOwner(window.IsVisible ? window : null);
                AppEnvironment.Log($"Changelog shown for version {AppEnvironment.VersionOnly}");
            }
            catch (Exception ex) { AppEnvironment.Log("Changelog window failed", ex); }
        }

        if (AppEnvironment.IsSafeMode && e.Args.Any(a => a.Equals("--preview-tray", StringComparison.OrdinalIgnoreCase)))
            ShowTrayMenu(520, 520);
    }

    public void ShowMainWindow()
    {
        if (AppServices.MainWindow is null) return;
        AppServices.MainWindow.ShowFromTray();
    }

    private void ShowTrayMenu(int screenX, int screenY)
    {
        try
        {
            var menu = new TrayMenuWindow();
            menu.PowerModeRequested += async (_, mode) => await ApplyModeFromTrayAsync(mode);
            menu.FanModeRequested += (_, fanMode) => ApplyFanModeFromTray(fanMode);
            menu.ActiveFanControlRequested += (_, enabled) => ApplyActiveFanControlFromTray(enabled);
            menu.ShowRequested += (_, _) => ShowMainWindow();
            menu.ExitRequested += (_, _) => ExitApplication();
            menu.ShowAt(screenX, screenY);
        }
        catch (Exception ex) { AppEnvironment.Log("Tray menu failed", ex); }
    }

    private async Task ApplyModeFromTrayAsync(PowerMode mode)
    {
        bool ok = false;
        FanMode appliedFan = FanMode.Auto;
        try
        {
            ok = await Task.Run(() =>
            {
                bool result = AppServices.Hardware.SetPowerModeWithLinkedFan(mode, out var fan);
                appliedFan = fan;
                return result;
            });
        }
        catch (Exception ex) { AppEnvironment.Log("Tray power mode change failed", ex); }
        var settings = AppServices.Settings.Current;
        settings.LastPowerMode = mode;
        AppServices.Settings.Save();
        SyncFanController(appliedFan);
        AppServices.Tray?.RefreshModeChecks();
        AppServices.Osd.Show(AppServices.Loc[$"Mode.{mode}"], AppServices.Loc["Controls.PowerMode"]);
        _ = Dispatcher.BeginInvoke(() => AppServices.MainWindow?.OnPowerModeChangedExternally(mode));
        if (!ok) AppEnvironment.Log($"Tray power mode change failed: {mode}");
    }

    private void ApplyFanModeFromTray(FanMode fanMode)
    {
        var mode = AppServices.Hardware.GetPowerMode();
        bool ok = AppServices.Hardware.SetFanModeForPowerMode(mode, fanMode);
        AppServices.Settings.Save();
        SyncFanController(fanMode);
        AppServices.Osd.Show(AppServices.Loc[$"FanMode.{fanMode}"], AppServices.Loc["Controls.FanMode"]);
        _ = Dispatcher.BeginInvoke(() => AppServices.MainWindow?.OnHardwareStateChangedExternally());
        if (!ok) AppEnvironment.Log($"Tray fan mode change failed: {fanMode}");
    }

    private void ApplyActiveFanControlFromTray(bool enabled)
    {
        var settings = AppServices.Settings.Current;
        settings.ActiveFanControl = enabled;
        AppServices.Settings.Save();
        if (enabled && AppServices.Hardware.GetFanMode() == FanMode.Custom)
            SyncFanController(FanMode.Custom);
        else
            AppServices.FanController?.Deactivate();
        _ = Dispatcher.BeginInvoke(() => AppServices.MainWindow?.OnHardwareStateChangedExternally());
    }

    private static void SyncFanController(FanMode fanMode)
    {
        var controller = AppServices.FanController;
        if (controller is null) return;
        var settings = AppServices.Settings.Current;
        if (fanMode == FanMode.Custom && settings.ActiveFanControl && AppServices.Hardware.Capabilities.HasFanControl)
        {
            controller.SetCurves(settings.CustomFanCurves);
            controller.Activate(settings.CustomFanCurves);
        }
        else
        {
            controller.Deactivate();
        }
    }

    public void RequestExit() => ExitApplication();

    private void ExitApplication()
    {
        if (_exitRequested) return;
        _exitRequested = true;
        try { AppServices.CcGuard.Dispose(); } catch { }
        try { AppServices.FanController?.Dispose(); } catch { }
        try { AppServices.Telemetry?.Dispose(); } catch { }
        try { AppServices.Osd?.Dispose(); } catch { }
        try { AppServices.Tray?.Dispose(); } catch { }
        try { AppServices.Settings.Save(); } catch { }
        try { AppServices.MainWindow?.PrepareExit(); } catch { }
        Shutdown(0);
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppEnvironment.Log("Unhandled UI exception", e.Exception);
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { AppServices.CcGuard.Dispose(); } catch { }
        try { AppServices.FanController?.Dispose(); } catch { }
        try { AppServices.Telemetry?.Dispose(); } catch { }
        try { AppServices.Osd?.Dispose(); } catch { }
        try { AppServices.Tray?.Dispose(); } catch { }
        try { if (_ownsMutex) _mutex?.ReleaseMutex(); } catch { }
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
