// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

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

        // Single instance per user session.
        _mutex = new Mutex(true, "Local\\ClevoOpenControl.SingleInstance", out _ownsMutex);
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

        await AppServices.Hardware.InitializeAsync();
        AppServices.Telemetry = new TelemetryService(AppServices.Hardware);
        AppServices.Osd = new OsdService { Enabled = settings.OsdEnabled };

        var window = new MainWindow();
        AppServices.MainWindow = window;
        MainWindow = window;
        window.Initialize();

        AppServices.Tray = new TrayService(() => AppServices.Hardware.GetPowerMode());
        AppServices.Tray.ShowRequested += (_, _) => ShowMainWindow();
        AppServices.Tray.ModeRequested += async (_, mode) => await ApplyModeFromTrayAsync(mode);
        AppServices.Tray.ExitRequested += (_, _) => ExitApplication();
        AppServices.Osd.Initialize();

        // Sync autostart preference with Task Scheduler (skipped in safe mode).
        if (!AppEnvironment.IsSafeMode)
        {
            try { AutoStartService.SetEnabled(settings.AutoStart); }
            catch (Exception ex) { AppEnvironment.Log("Autostart sync failed", ex); }
        }

        // Apply CC shield in background when enabled.
        if (settings.CcShieldEnabled && !AppEnvironment.IsSafeMode)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    var result = AppServices.CcCleanup.ApplyShield();
                    AppEnvironment.Log("CC shield: " + string.Join("; ", result.Actions));
                    if (result.Errors.Count > 0) AppEnvironment.Log("CC shield errors: " + string.Join("; ", result.Errors));
                }
                catch (Exception ex) { AppEnvironment.Log("CC shield failed", ex); }
            });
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
    }

    public void ShowMainWindow()
    {
        if (AppServices.MainWindow is null) return;
        AppServices.MainWindow.ShowFromTray();
    }

    private async Task ApplyModeFromTrayAsync(PowerMode mode)
    {
        await Task.Run(() => AppServices.Hardware.SetPowerMode(mode));
        var settings = AppServices.Settings.Current;
        settings.LastPowerMode = mode;
        AppServices.Settings.Save();
        AppServices.Tray?.RefreshModeChecks();
        AppServices.Osd.Show(AppServices.Loc[$"Mode.{mode}"], AppServices.Loc["Controls.PowerMode"]);
        AppServices.MainWindow?.OnPowerModeChangedExternally(mode);
    }

    public void RequestExit() => ExitApplication();

    private void ExitApplication()
    {
        if (_exitRequested) return;
        _exitRequested = true;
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
        try { AppServices.Telemetry?.Dispose(); } catch { }
        try { AppServices.Osd?.Dispose(); } catch { }
        try { AppServices.Tray?.Dispose(); } catch { }
        try { if (_ownsMutex) _mutex?.ReleaseMutex(); } catch { }
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
