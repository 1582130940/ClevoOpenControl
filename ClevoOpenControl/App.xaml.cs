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
    private static string EventPrefix => AppEnvironment.IsSafeMode ? @"Local\ClevoOpenControl.Safe." : @"Local\ClevoOpenControl.";
    private static string ExitRequestEventName => EventPrefix + "ExitRequest";
    private static string ExitedEventName => EventPrefix + "Exited";
    private static string ShowRequestEventName => EventPrefix + "ShowRequest";

    private Mutex? _mutex;
    private EventWaitHandle? _exitRequestEvent;
    private EventWaitHandle? _showRequestEvent;
    private EventWaitHandle? _exitedEvent;
    private RegisteredWaitHandle? _exitWait;
    private RegisteredWaitHandle? _showWait;
    private bool _ownsMutex;
    private bool _exitRequested;
    private bool _forceShow;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AppEnvironment.ParseArgs(e.Args);
        // Installer/maintenance CLI switches: run silently and exit without showing a window.
        if (e.Args.Any(a => a.Equals("--exit", StringComparison.OrdinalIgnoreCase)))
        {
            RequestRunningInstanceExit();
            Shutdown(0);
            return;
        }
        if (e.Args.Any(a => a.Equals("--install-autostart", StringComparison.OrdinalIgnoreCase)))
        {
            // The installer runs this switch before showing the app; honor the saved interface
            // language so the task author/description are localized the same way.
            AppServices.Loc.ApplyPreference(AppServices.Settings.Current.Language);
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
        AppEnvironment.Log($"Starting {AppEnvironment.AppName} {AppEnvironment.VersionDisplay} (safe={AppEnvironment.IsSafeMode}, autostart={AppEnvironment.IsAutoStartLaunch}, lang={AppServices.Loc.CurrentLanguage})");

        // Single instance per user session; safe mode uses its own mutex so UI tests can run alongside.
        var mutexName = AppEnvironment.IsSafeMode ? "Local\\ClevoOpenControl.SingleInstance.Safe" : "Local\\ClevoOpenControl.SingleInstance";
        _mutex = new Mutex(true, mutexName, out _ownsMutex);
        if (!_ownsMutex)
        {
            // A manual second launch (Start Menu, desktop shortcut) brings the running window forward.
            if (!AppEnvironment.IsAutoStartLaunch)
            {
                try
                {
                    if (EventWaitHandle.TryOpenExisting(ShowRequestEventName, out var showEvent))
                    {
                        showEvent.Set();
                        showEvent.Dispose();
                    }
                }
                catch { }
            }
            Shutdown(0);
            return;
        }
        SetupInstanceEvents();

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

        // Default startup behavior: stop Control Center processes immediately (fast kill), then
        // disable its launch hooks in the background and start the hardware probe right away so
        // fan control engages as early as possible at logon.
        if (!AppEnvironment.IsSafeMode)
        {
            if (settings.CcShieldEnabled)
            {
                try
                {
                    int stopped = AppServices.CcCleanup.StopProcessesOnly();
                    if (stopped > 0) AppEnvironment.Log($"Startup CC shield stopped {stopped} process(es)");
                }
                catch (Exception ex) { AppEnvironment.Log("Startup CC process stop failed", ex); }
                AppServices.CcGuard.Start();
                _ = Task.Run(() =>
                {
                    try
                    {
                        var hooks = AppServices.CcCleanup.ApplyShieldHooks();
                        AppEnvironment.Log("Startup CC shield hooks: " + string.Join("; ", hooks.Actions));
                        if (hooks.Errors.Count > 0)
                            AppEnvironment.Log("Startup CC shield errors: " + string.Join("; ", hooks.Errors));
                    }
                    catch (Exception ex) { AppEnvironment.Log("Startup CC shield hooks failed", ex); }
                });
            }
            else
            {
                AppServices.CcGuard.Stop();
            }
        }

        var probeWatch = System.Diagnostics.Stopwatch.StartNew();
        await AppServices.Hardware.InitializeAsync();
        AppEnvironment.Log($"Hardware probe completed in {probeWatch.ElapsedMilliseconds} ms");
        AppServices.Telemetry = new TelemetryService(AppServices.Hardware) { Paused = true };
        AppServices.FanController = new FanController(AppServices.Hardware, AppServices.Settings);
        if (!AppEnvironment.IsSafeMode && AppServices.Hardware.Capabilities.HasFanControl)
        {
            try
            {
                var startupFanMode = AppServices.Hardware.GetFanMode();
                if (startupFanMode == FanMode.Custom && settings.ActiveFanControl)
                    AppServices.FanController.Activate(settings.CustomFanCurves);
                else if (startupFanMode != FanMode.Custom)
                    // Re-apply the saved mode: releases any stale C1 duty and, for Max/MaxQ,
                    // engages the 100% manual fallback on ECs that ignore the D7 mode command.
                    AppServices.Hardware.SetFanMode(startupFanMode);
                else
                    // Custom table without the active scheduler: hand channels back to firmware.
                    AppServices.Hardware.RestoreFirmwareFanAuto();
            }
            catch (Exception ex) { AppEnvironment.Log("Fan scheduler startup failed", ex); }
        }
        if (!AppEnvironment.IsSafeMode && AppServices.Hardware.Capabilities.HasKeyboardLed)
        {
            // FnKey/CC re-arm the keyboard idle-off timer at startup; this also wakes the
            // keyboard lighting MCU from its sleep state so HID lighting commands take effect.
            try { AppServices.Hardware.ReapplyKeyboardSleepTimer(); }
            catch (Exception ex) { AppEnvironment.Log("Keyboard sleep timer startup apply failed", ex); }
            // Host-driven effects (software blink and event-driven ripple/fade) must be
            // re-armed after a restart; otherwise the keyboard stays in a mode nothing drives.
            try
            {
                var kbState = AppServices.Hardware.ReadKeyboardState();
                // Keep the in-memory idle timer in sync with the firmware so preview animations
                // pause together with the keyboard (and the light bar) when it sleeps.
                settings.Keyboard.SleepTimerEnabled = kbState.SleepTimerEnabled;
                settings.Keyboard.SleepTimerSeconds = Math.Clamp(kbState.SleepTimerSeconds, 5, 43200);
                if (AppServices.Hardware.Capabilities.KeyboardBackend == KeyboardBackend.PerKey &&
                    AppServices.Hardware.Capabilities.HasPerKeyCustomColors &&
                    kbState.Effect is KeyboardEffect.Blink or KeyboardEffect.Ripple or KeyboardEffect.FadeInOut &&
                    kbState.Enabled && kbState.Brightness > 0)
                {
                    AppServices.Hardware.ApplyKeyboardState(kbState);
                }
            }
            catch (Exception ex) { AppEnvironment.Log("Keyboard effect startup apply failed", ex); }
        }
        AppServices.Osd = new OsdService { Enabled = settings.OsdEnabled, OpacityPercent = settings.OsdOpacity, DurationMs = settings.OsdDurationMs };
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnSystemPowerModeChanged;

        var window = new MainWindow();
        AppServices.MainWindow = window;
        MainWindow = window;
        window.Initialize();

        void UpdateTelemetryActivity()
        {
            if (AppServices.Telemetry is null) return;
            bool active = window.IsVisible && window.WindowState != WindowState.Minimized;
            AppServices.Telemetry.Paused = !active;
            if (active) _ = AppServices.Telemetry.PollOnceAsync();
            else AppEnvironment.TrimWorkingSet();
        }
        window.IsVisibleChanged += (_, _) => UpdateTelemetryActivity();
        window.StateChanged += (_, _) => UpdateTelemetryActivity();
        UpdateTelemetryActivity();
        // One trim after startup has settled (fonts/theme/tray initialized).
        var trimTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        trimTimer.Tick += (_, _) =>
        {
            trimTimer.Stop();
            AppEnvironment.TrimWorkingSet();
        };
        trimTimer.Start();

        AppServices.Tray = new TrayService();
        AppServices.Tray.ShowRequested += (_, _) => ShowMainWindow();
        AppServices.Tray.MenuRequested += (_, args) => ShowTrayMenu(args.ScreenX, args.ScreenY);
        AppServices.Osd.Initialize();

        // Sync autostart preference with Task Scheduler in the background (skipped in safe mode).
        // SetEnabled skips re-registration when the existing task already matches.
        if (!AppEnvironment.IsSafeMode)
        {
            _ = Task.Run(() =>
            {
                try { AutoStartService.SetEnabled(settings.AutoStart); }
                catch (Exception ex) { AppEnvironment.Log("Autostart sync failed", ex); }
            });
        }

        // First launch after installation, or the first manual launch after an update, always
        // shows the main window even if the saved startup preference is "minimize to tray".
        // Autostart launches keep honoring the saved preference.
        bool firstRun = !settings.FirstRunCompleted;
        string currentVersion = AppEnvironment.VersionOnly;
        bool versionChanged = !string.IsNullOrWhiteSpace(settings.LastNotifiedVersion) &&
            !settings.LastNotifiedVersion.Equals(currentVersion, StringComparison.OrdinalIgnoreCase);
        bool showAfterInstallOrUpdate = !AppEnvironment.IsAutoStartLaunch && (firstRun || versionChanged);
        bool shouldShow = _forceShow || !settings.StartMinimized || showAfterInstallOrUpdate;
        settings.FirstRunCompleted = true;
        AppServices.Settings.Save();

        if (shouldShow)
        {
            window.ShowFromTray();
        }
        else
        {
            AppServices.Tray.ShowBalloon(AppServices.Loc["App.Name"], AppServices.Loc["Tray.Show"]);
        }

        // Show the built-in changelog once after the application version changes (skipped on first install
        // and on autostart launches; a later manual launch will show both the window and the changelog).
        if (!firstRun && versionChanged)
        {
            if (!AppEnvironment.IsAutoStartLaunch)
            {
                settings.LastNotifiedVersion = currentVersion;
                AppServices.Settings.Save();
                try
                {
                    var changelog = new ChangelogWindow();
                    changelog.ShowForOwner(window.IsVisible ? window : null);
                    AppEnvironment.Log($"Changelog shown for version {currentVersion}");
                }
                catch (Exception ex) { AppEnvironment.Log("Changelog window failed", ex); }
            }
        }
        else if (firstRun)
        {
            settings.LastNotifiedVersion = currentVersion;
            AppServices.Settings.Save();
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
            AppServices.FanController?.Deactivate();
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
        AppServices.SyncFanController(appliedFan);
        AppServices.Osd.Show(AppServices.Loc["Controls.PowerMode"], AppServices.Loc[$"Mode.{mode}"], OsdGlyphs.PowerMode);
        _ = Dispatcher.BeginInvoke(() => AppServices.MainWindow?.OnPowerModeChangedExternally(mode));
        if (!ok) AppEnvironment.Log($"Tray power mode change failed: {mode}");
    }

    public void RequestExit() => ExitApplication();

    private void ExitApplication()
    {
        if (_exitRequested) return;
        _exitRequested = true;
        try { Microsoft.Win32.SystemEvents.PowerModeChanged -= OnSystemPowerModeChanged; } catch { }
        try { AppServices.CcGuard.Dispose(); } catch { }
        try { AppServices.FanController?.Dispose(); } catch { }
        try { AppServices.Telemetry?.Dispose(); } catch { }
        try { AppServices.Osd?.Dispose(); } catch { }
        try { AppServices.Tray?.Dispose(); } catch { }
        try { AppServices.Hardware.Dispose(); } catch { }
        try { AppServices.Settings.Save(); } catch { }
        try { AppServices.MainWindow?.PrepareExit(); } catch { }
        Shutdown(0);
    }

    private void OnSystemPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (AppEnvironment.IsSafeMode) return;
        if (e.Mode == Microsoft.Win32.PowerModes.Suspend)
        {
            // Manual C1 duties would otherwise stay active while the system sleeps.
            try { AppServices.Hardware.RestoreFirmwareFanAuto(); } catch { }
        }
        else if (e.Mode == Microsoft.Win32.PowerModes.Resume)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    var mode = AppServices.Hardware.GetFanMode();
                    if (mode is FanMode.Max or FanMode.MaxQ)
                        AppServices.Hardware.SetFanMode(mode);
                }
                catch (Exception ex) { AppEnvironment.Log("Fan resume restore failed", ex); }
            });
        }
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppEnvironment.Log("Unhandled UI exception", e.Exception);
        e.Handled = true;
    }

    private static void RequestRunningInstanceExit()
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(ExitRequestEventName, out var request)) return;
            using (request)
            {
                request.Set();
                // Wait until the running instance has finished saving settings and releasing hardware.
                if (EventWaitHandle.TryOpenExisting(ExitedEventName, out var exited))
                {
                    using (exited) exited.WaitOne(TimeSpan.FromSeconds(10));
                }
            }
        }
        catch { }
    }

    private void SetupInstanceEvents()
    {
        try
        {
            _exitRequestEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitRequestEventName);
            _showRequestEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowRequestEventName);
            _exitedEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitedEventName);
            _exitWait = ThreadPool.RegisterWaitForSingleObject(_exitRequestEvent, (_, timedOut) =>
            {
                if (!timedOut) Dispatcher.BeginInvoke(ExitApplication);
            }, null, Timeout.Infinite, executeOnlyOnce: false);
            _showWait = ThreadPool.RegisterWaitForSingleObject(_showRequestEvent, (_, timedOut) =>
            {
                if (!timedOut) Dispatcher.BeginInvoke(ShowMainWindow);
            }, null, Timeout.Infinite, executeOnlyOnce: false);
        }
        catch (Exception ex) { AppEnvironment.Log("Single-instance events failed", ex); }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _exitWait?.Unregister(null); } catch { }
        try { _showWait?.Unregister(null); } catch { }
        try { AppServices.CcGuard.Dispose(); } catch { }
        try { AppServices.FanController?.Dispose(); } catch { }
        try { AppServices.Telemetry?.Dispose(); } catch { }
        try { AppServices.Osd?.Dispose(); } catch { }
        try { AppServices.Tray?.Dispose(); } catch { }
        try { AppServices.Hardware.Dispose(); } catch { }
        try { if (_ownsMutex) _mutex?.ReleaseMutex(); } catch { }
        _mutex?.Dispose();
        // Signal the installer's closeCommand helper only after cleanup has completed.
        try { _exitedEvent?.Set(); } catch { }
        try { _exitRequestEvent?.Dispose(); } catch { }
        try { _showRequestEvent?.Dispose(); } catch { }
        try { _exitedEvent?.Dispose(); } catch { }
        base.OnExit(e);
    }
}
