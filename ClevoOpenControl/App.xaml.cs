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
    private DateTime _lastModeCycleUtc = DateTime.MinValue;
    private DateTime _lastTouchpadUtc = DateTime.MinValue;
    private DateTime _lastCameraUtc = DateTime.MinValue;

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
                }
                catch (Exception ex) { AppEnvironment.Log("Startup CC shield failed", ex); }
                // Always start the recurring guard even if the initial one-shot cleanup partially failed.
                AppServices.CcGuard.Start();
            }
            else
            {
                AppServices.CcGuard.Stop();
            }
        }

        await AppServices.Hardware.InitializeAsync();
        AppServices.Telemetry = new TelemetryService(AppServices.Hardware) { Paused = true };
        AppServices.FanController = new FanController(AppServices.Hardware, AppServices.Settings);
        if (!AppEnvironment.IsSafeMode && AppServices.Hardware.Capabilities.HasFanControl && settings.ActiveFanControl)
        {
            try
            {
                if (AppServices.Hardware.GetFanMode() == FanMode.Custom)
                    AppServices.FanController.Activate(settings.CustomFanCurves);
            }
            catch (Exception ex) { AppEnvironment.Log("Fan scheduler startup failed", ex); }
        }
        AppServices.Osd = new OsdService { Enabled = settings.OsdEnabled, OpacityPercent = settings.OsdOpacity, DurationMs = settings.OsdDurationMs };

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

        // Native Fn hotkey observer (OutLog/PowerBIOSServer_Out); disabled in safe mode.
        AppServices.FnHotkeys.HotkeyReceived += OnFnHotkey;
        if (!AppEnvironment.IsSafeMode && settings.FnHotkeysEnabled && AppServices.Hardware.Capabilities.HasFnHotkeys)
        {
            try { AppServices.FnHotkeys.Start(); }
            catch (Exception ex) { AppEnvironment.Log("Fn hotkey observer start failed", ex); }
        }

        // Sync autostart preference with Task Scheduler (skipped in safe mode).
        if (!AppEnvironment.IsSafeMode)
        {
            try { AutoStartService.SetEnabled(settings.AutoStart); }
            catch (Exception ex) { AppEnvironment.Log("Autostart sync failed", ex); }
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
            AppServices.Tray.ShowBalloon(AppEnvironment.AppName, AppServices.Loc["Tray.Show"]);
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

    private async void OnFnHotkey(object? sender, FnHotkeyEventArgs e)
    {
        try
        {
            switch (e.Code)
            {
                case 89: // F3: cycle performance mode
                {
                    if ((DateTime.UtcNow - _lastModeCycleUtc).TotalSeconds < 3) return;
                    _lastModeCycleUtc = DateTime.UtcNow;
                    bool ok = false;
                    PowerMode mode = PowerMode.Entertainment;
                    await Task.Run(() => { ok = AppServices.Hardware.CyclePowerMode(out mode); });
                    if (!ok) return;
                    var settings = AppServices.Settings.Current;
                    settings.LastPowerMode = mode;
                    AppServices.Settings.Save();
                    AppServices.SyncFanController(AppServices.Hardware.GetLinkedFanMode(mode));
                    AppServices.Osd.Show(AppServices.Loc[$"Mode.{mode}"], AppServices.Loc["Controls.PowerMode"]);
                    await Dispatcher.BeginInvoke(() => AppServices.MainWindow?.OnPowerModeChangedExternally(mode));
                    break;
                }
                case 133: // F11: airplane mode toggle
                {
                    bool enabled = false;
                    bool ok = await Task.Run(() => AppServices.Hardware.ToggleAirplaneMode(out enabled));
                    if (ok) AppServices.Osd.Show(AppServices.Loc["Osd.Airplane"],
                        AppServices.Loc[enabled ? "Osd.AirplaneOn" : "Osd.AirplaneOff"], "\uE709");
                    break;
                }
                case 252:
                case 253: // F9: touchpad toggle
                {
                    if ((DateTime.UtcNow - _lastTouchpadUtc).TotalMilliseconds < 350) return;
                    _lastTouchpadUtc = DateTime.UtcNow;
                    bool enabled = false;
                    bool ok = await Task.Run(() => AppServices.Hardware.ToggleTouchpad(out enabled));
                    if (ok) AppServices.Osd.Show(AppServices.Loc["Osd.Touchpad"],
                        AppServices.Loc[enabled ? "Osd.TouchpadOn" : "Osd.TouchpadOff"], "\uE7C9");
                    break;
                }
                case 38: // F6: microphone mute toggle
                {
                    bool muted = false;
                    bool ok = await Task.Run(() => AppServices.Hardware.ToggleMicrophone(out muted));
                    if (ok) AppServices.Osd.Show(AppServices.Loc["Osd.Microphone"],
                        AppServices.Loc[muted ? "Osd.MicrophoneMuted" : "Osd.MicrophoneOn"], "\uE720");
                    break;
                }
                case 37: // Fn lock toggle
                {
                    var (winLock, swap, fnLock) = AppServices.Hardware.ReadKeyboardSettings();
                    bool target = !fnLock;
                    bool ok = await Task.Run(() => AppServices.Hardware.WriteKeyboardSettings(winLock, swap, target));
                    if (ok) AppServices.Osd.Show(AppServices.Loc["Controls.FnKeyLock"],
                        AppServices.Loc[target ? "Osd.On" : "Osd.Off"], "\uE765");
                    break;
                }
                case 32:
                case 129: // keyboard backlight down
                case 33:
                case 130: // keyboard backlight up
                {
                    int delta = e.Code == 32 || e.Code == 129 ? -1 : 1;
                    int level = 0;
                    bool ok = await Task.Run(() => AppServices.Hardware.TryAdjustKeyboardBrightness(delta, out level));
                    if (ok) AppServices.Osd.Show(AppServices.Loc["Osd.KeyboardLight"], $"{level}", "\uE7E8");
                    break;
                }
                case 78: // F1: screen brightness down
                case 79: // F2: screen brightness up
                {
                    int delta = e.Code == 78 ? -5 : 5;
                    int brightness = 0;
                    bool ok = await Task.Run(() => AppServices.Hardware.TryAdjustBrightness(delta, out brightness));
                    if (ok)
                    {
                        AppServices.Settings.Current.Brightness = brightness;
                        AppServices.Settings.Save();
                        AppServices.Osd.Show(AppServices.Loc["Controls.Brightness"], $"{brightness}%", "\uE706");
                    }
                    break;
                }
                case >= 48 and <= 56: // screen brightness policy targets from cmd17[212..220]
                {
                    if (!DchuProtocol.TryGetBuffer(17, out var packet)) break;
                    int target = packet[212 + (e.Code - 48)];
                    if (target > 100) break;
                    bool ok = await Task.Run(() => AppServices.Hardware.Os.TrySetBrightness(target));
                    if (ok)
                    {
                        AppServices.Settings.Current.Brightness = target;
                        AppServices.Settings.Save();
                        AppServices.Osd.Show(AppServices.Loc["Controls.Brightness"], $"{target}%", "\uE706");
                    }
                    break;
                }
                case 215: // F10: internal display off with first-input wake
                {
                    AppServices.PanelWake.TurnOffAndWatch();
                    break;
                }
                case 246:
                case 247: // camera off/on report with saved-state sync
                case 248:
                case 249: // camera + microphone report
                {
                    if ((DateTime.UtcNow - _lastCameraUtc).TotalMilliseconds < 200) return;
                    _lastCameraUtc = DateTime.UtcNow;
                    bool on = e.Code == 247 || e.Code == 249;
                    await Task.Run(() =>
                    {
                        if (e.Code is 246 or 247) DchuProtocol.WriteAppLinearByte(262, on ? (byte)1 : (byte)0);
                        else if (e.Code == 249) DchuProtocol.WriteAppLinearByte(262, 1);
                    });
                    string title = AppServices.Loc["Osd.Camera"];
                    AppServices.Osd.Show(title, AppServices.Loc[on ? "Osd.CameraOn" : "Osd.CameraOff"], "\uE722");
                    break;
                }
                case 149: // open main window
                    await Dispatcher.BeginInvoke(ShowMainWindow);
                    break;
                case 84: // OLED panel wake request
                    await Task.Run(() => DchuProtocol.SetSubCommand(94, 0, 1u));
                    break;
                default:
                    AppEnvironment.Log($"Fn hotkey: unhandled Arg001^{e.Raw}");
                    break;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"Fn hotkey {e.Code} failed", ex);
        }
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
        AppServices.Osd.Show(AppServices.Loc[$"Mode.{mode}"], AppServices.Loc["Controls.PowerMode"]);
        _ = Dispatcher.BeginInvoke(() => AppServices.MainWindow?.OnPowerModeChangedExternally(mode));
        if (!ok) AppEnvironment.Log($"Tray power mode change failed: {mode}");
    }

    public void RequestExit() => ExitApplication();

    private void ExitApplication()
    {
        if (_exitRequested) return;
        _exitRequested = true;
        try { AppServices.FnHotkeys.Dispose(); } catch { }
        try { AppServices.PanelWake.Dispose(); } catch { }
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
        try { AppServices.FnHotkeys.Dispose(); } catch { }
        try { AppServices.PanelWake.Dispose(); } catch { }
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
