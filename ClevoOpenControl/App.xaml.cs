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
    private static string ExitKeepFanEventName => EventPrefix + "ExitKeepFan";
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
    private bool _keepFanOnExit;
    private bool _forceShow;
    private DateTime _lastModeCycleUtc = DateTime.MinValue;
    private DateTime _lastTouchpadUtc = DateTime.MinValue;
    private bool? _lastAirplaneState;
    private MainWindow? _mainWindow;
    private bool? _lastActivityActive;
    private readonly object _suspendStateGate = new();
    private PowerMode? _powerModeBeforeSuspend;
    private FanMode? _fanModeBeforeSuspend;
    private bool _fanControllerWasActiveBeforeSuspend;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            await RunStartupAsync(e);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Startup failed", ex);
            try { Shutdown(1); } catch { }
        }
    }

    private async Task RunStartupAsync(StartupEventArgs e)
    {
        AppEnvironment.ParseArgs(e.Args);
        // The manifest requires elevation, but keep a runtime fail-closed guard for hosts that
        // bypass it (for example `dotnet ClevoOpenControl.dll`). Hardware features are not
        // usable with a filtered token and must not be offered in that state.
        if (!AppEnvironment.IsAdministrator())
        {
            AppEnvironment.Log("Startup refused: administrator privileges are required");
            bool maintenanceCli = e.Args.Any(a =>
                a.Equals("--exit", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--fan-handoff-check", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--setup-logon", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--install-autostart", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--remove-autostart", StringComparison.OrdinalIgnoreCase));
            if (!maintenanceCli)
            {
                MessageBox.Show(
                    "Clevo Open Control requires administrator privileges. Run it as administrator.",
                    AppEnvironment.AppName, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            Shutdown(5);
            return;
        }
        // Installer/maintenance CLI switches: run silently and exit without showing a window.
        if (e.Args.Any(a => a.Equals("--exit", StringComparison.OrdinalIgnoreCase)))
        {
            bool keepFan = e.Args.Any(a => a.Equals("--handoff", StringComparison.OrdinalIgnoreCase));
            Shutdown(RequestRunningInstanceExit(keepFan) ? 0 : 1);
            return;
        }
        if (e.Args.Any(a => a.Equals("--fan-handoff-check", StringComparison.OrdinalIgnoreCase)))
        {
            await FanHandoffService.RestoreIfNotRunningAsync();
            Shutdown(0);
            return;
        }
        if (e.Args.Contains("--setup-logon", StringComparer.OrdinalIgnoreCase))
        {
            AppServices.Loc.ApplyPreference(AppServices.Settings.Current.Language);
            Shutdown(e.Args is ["--setup-logon", var step] &&
                AutoStartService.ApplyInstallerChoice(step, AppServices.Settings) ? 0 : 1);
            return;
        }
        // Compatibility with installers that launch the registration step directly.
        if (e.Args.Contains("--install-autostart", StringComparer.OrdinalIgnoreCase))
        {
            AppServices.Loc.ApplyPreference(AppServices.Settings.Current.Language);
            Shutdown(AutoStartService.SaveChoice(AppServices.Settings, true) ? 0 : 1);
            return;
        }
        if (e.Args.Any(a => a.Equals("--remove-autostart", StringComparison.OrdinalIgnoreCase)))
        {
            if (AppEnvironment.IsSafeMode || !RequestRunningInstanceExit(keepFan: false))
            {
                Shutdown(1);
                return;
            }
            bool removed = AutoStartService.SetEnabled(false);
            removed &= AppServices.CcCleanup.RestoreShieldHooks().Errors.Count == 0;
            try
            {
                using var hw = new HardwareService(new SettingsService());
                await hw.InitializeAsync().ConfigureAwait(true);
                if (hw.Capabilities.HasFanControl)
                {
                    if (hw.RestoreFirmwareFanAuto()) FanHandoffService.CancelRestore();
                    else removed = false;
                }
            }
            catch (Exception ex) { removed = false; AppEnvironment.Log("Uninstall fan restore failed", ex); }
            Shutdown(removed ? 0 : 1);
            return;
        }
        _forceShow = e.Args.Any(a => a.Equals("--show", StringComparison.OrdinalIgnoreCase));

        // Single instance per user session; safe mode uses its own mutex so UI tests can run alongside.
        // Acquire it before touching logs or history so a second launch cannot rewrite files the
        // running instance is appending to.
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

        AppEnvironment.EnsureDirectories();
        AppServices.Trends.Load();
        AppEnvironment.Log($"Starting {AppEnvironment.AppName} {AppEnvironment.VersionDisplay} (safe={AppEnvironment.IsSafeMode}, local={!AppEnvironment.IsInstalledCopy}, autostart={AppEnvironment.IsAutoStartLaunch}, lang={AppServices.Loc.CurrentLanguage})");

        DispatcherUnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, args) => { AppEnvironment.Log("Unobserved task exception", args.Exception); args.SetObserved(); };

        var settings = AppServices.Settings.Current;
        AppServices.Loc.ApplyPreference(settings.Language);
        // A cleared installer checkbox must not be overridden by the defaults in a new profile.
        if (!AppEnvironment.IsSafeMode && AppEnvironment.IsInstalledCopy)
        {
            bool? registered = await Task.Run(() => AutoStartService.TryReadEnabled(out var value) ? (bool?)value : null);
            if (registered is bool enabled && settings.AutoStart != enabled)
            {
                if (!AppServices.Settings.Update(s => s.AutoStart = enabled))
                    AppEnvironment.Log("Could not save the registered logon preference");
                settings = AppServices.Settings.Current;
            }
        }
        // Drop persisted samples older than the range selected in the UI right at startup.
        AppServices.Trends.GetPoints(Math.Clamp(settings.TrendRangeMinutes, 15, 180));
        AppEnvironment.LogRetentionDays = settings.LogRetentionDays;
        AppEnvironment.ApplyLogRetention();

        // Fresh installations must acknowledge the safety notice before any hardware access.
        // Declining exits immediately without touching hardware or marking first run complete.
        bool firstRun = !settings.FirstRunCompleted;
        if (firstRun && !AppEnvironment.IsSafeMode)
        {
            try
            {
                ApplicationResourceLoader.EnsureLoaded();
                var notice = new FirstRunNoticeWindow();
                ThemeService.Apply(settings.Theme, notice);
                if (notice.ShowDialog() != true)
                {
                    AppEnvironment.Log("First-run safety notice declined; exiting");
                    Shutdown(0);
                    return;
                }
            }
            catch (Exception ex)
            {
                AppEnvironment.Log("First-run safety notice failed", ex);
                Shutdown(0);
                return;
            }
            if (!AppServices.Settings.Update(s =>
            {
                s.FirstRunCompleted = true;
                s.LastNotifiedVersion = AppEnvironment.VersionOnly;
            }))
            {
                await FluentDialog.ShowAlertAsync(AppEnvironment.AppName, AppServices.Loc["Settings.SaveFailed"]);
                Shutdown(1);
                return;
            }
            settings = AppServices.Settings.Current;
        }

        await AppServices.Hardware.InitializeAsync();
        if (!AppEnvironment.IsSafeMode)
        {
            var caps = AppServices.Hardware.Capabilities;
            var hardwareReport = HardwareEnvironment.Evaluate(caps,
                settings.LastHardwareModel, settings.LastHardwareBoard, settings.LastHardwareAcpi);
            string capabilitySignature = HardwareConfigMigrator.BuildCapabilitySignature(caps);
            bool hadCapabilitySnapshot = !string.IsNullOrWhiteSpace(settings.LastHardwareCapabilitySignature);
            bool capabilityChanged = hadCapabilitySnapshot &&
                !string.Equals(settings.LastHardwareCapabilitySignature, capabilitySignature, StringComparison.Ordinal);
            bool hardwareChanged = hardwareReport.ModelChanged || hardwareReport.BoardChanged || capabilityChanged;
            bool supportedHardware = caps.IsClevoPlatform && caps.HasDchu && hardwareReport.AcpiComplete;
            if (supportedHardware && !settings.CcConfigImported)
            {
                try
                {
                    var snapshot = await Task.Run(() => AppServices.CcCompatibility.ReadSnapshot());
                    if (snapshot.Warnings.Count == 0 && AppServices.Settings.TryCommit(candidate =>
                    {
                        if (!AppServices.CcCompatibility.ImportInto(snapshot, candidate)) return false;
                        candidate.CcConfigImported = true;
                        return true;
                    })) settings = AppServices.Settings.Current;
                }
                catch (Exception ex) { AppEnvironment.Log("CC config import failed", ex); }
            }
            if (supportedHardware && settings.CcShieldEnabled)
            {
                var shield = await Task.Run(() => AppServices.CcCleanup.ApplyShield());
                if (shield.Errors.Count > 0) AppEnvironment.Log("CC shield: " + string.Join("; ", shield.Errors));
                AppServices.CcGuard.Start();
            }
            else if (!settings.CcShieldEnabled)
            {
                // Only entries with an intact journal and unchanged identity can be restored.
                var restored = await Task.Run(AppServices.CcCleanup.RestoreShieldHooks);
                if (restored.Errors.Count != 0)
                    AppEnvironment.Log("CC shield restore pending: " + string.Join("; ", restored.Errors));
            }
            HardwareConfigMigrationResult? migration = null;
            if (hardwareChanged && supportedHardware)
            {
                try
                {
                    var chargeInfo = caps.HasBatteryChargeMode ? AppServices.Hardware.GetChargeModeInfo() : null;
                    migration = HardwareConfigMigrator.Migrate(settings, caps, chargeInfo,
                        settings.LastLegacyFanTable, hadCapabilitySnapshot);
                    if (migration.Changed)
                        AppEnvironment.Log("Hardware configuration migrated: " +
                            string.Join(", ", migration.Changes.Select(c => c.Key)));
                }
                catch (Exception ex) { AppEnvironment.Log("Hardware configuration migration failed", ex); }
            }
            ShowHardwareNoticeIfNeeded(hardwareReport, settings, migration, capabilityChanged);
            settings.LastHardwareModel = caps.Model ?? string.Empty;
            settings.LastHardwareBoard = caps.BoardName ?? string.Empty;
            settings.LastHardwareAcpi = ClevoHardware.BuildSignature(hardwareReport.CurrentAcpiIds);
            if (supportedHardware)
            {
                settings.LastHardwareCapabilitySignature = capabilitySignature;
                settings.LastLegacyFanTable = caps.HasLegacyFanTable;
                settings.LastLegacyChargeMode = caps.BatteryChargeModeIsLegacy;
            }
            AppServices.Settings.Save();
        }
        AppServices.Telemetry = new TelemetryService(AppServices.Hardware,
            Math.Clamp(settings.TelemetryIntervalMs, 1000, 5000), deferNpuSampling: true)
        { Paused = true, GpuSensorEnhancementEnabled = settings.GpuSensorEnhancement };
        AppServices.FanController = new FanController(AppServices.Hardware, AppServices.Settings);
        if (!AppEnvironment.IsSafeMode && AppServices.Hardware.Capabilities.HasFanControl)
        {
            try
            {
                var startupFanMode = AppServices.Hardware.GetFanMode();
                var startupPowerMode = AppServices.Hardware.GetPowerMode();
                if (startupFanMode == FanMode.Custom)
                {
                    // The EC custom table resets on reboot; restore the saved per-mode curve
                    // before handing control to the active scheduler or back to firmware.
                    var startupCurves = AppServices.GetFanCurvesForMode(settings, startupPowerMode);
                    try
                    {
                        if (!AppServices.Hardware.WriteFanCurves(startupCurves))
                            AppEnvironment.Log("Fan curve startup restore failed");
                    }
                    catch (Exception ex) { AppEnvironment.Log("Fan curve startup restore failed", ex); }
                    if (settings.ActiveFanControl)
                        AppServices.FanController.Activate(startupCurves);
                    else
                        AppServices.Hardware.RestoreFirmwareFanAuto();
                }
                else
                {
                    // Re-apply the saved mode: releases any stale C1 duty and, for Max/MaxQ,
                    // engages the 100% fallback only when the EC ignores the D7 mode command.
                    AppServices.Hardware.SetFanMode(startupFanMode);
                }
            }
            catch (Exception ex) { AppEnvironment.Log("Fan scheduler startup failed", ex); }
        }
        if (!AppEnvironment.IsSafeMode) FanHandoffService.CancelRestore();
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
        _lastAirplaneState = AppEnvironment.IsSafeMode ? false : AppServices.Hardware.ReadAirplaneMode();
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnSystemPowerModeChanged;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        ApplySavedBlueLight();

        UpdateTelemetryActivity();
        // One trim after startup has settled (fonts/theme/tray initialized).
        var trimTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        trimTimer.Tick += (_, _) =>
        {
            trimTimer.Stop();
            _ = Task.Run(AppEnvironment.TrimWorkingSet);
        };
        trimTimer.Start();

        AppServices.Tray = new TrayService();
        AppServices.TrayStatus = new TrayStatusService(AppServices.Hardware, AppServices.Telemetry, AppServices.Settings);
        AppServices.TrayStatus.Attach(AppServices.Tray);
        AppServices.TrayStatus.SetForeground(_mainWindow is { IsVisible: true, WindowState: not WindowState.Minimized });
        AppServices.Tray.ShowRequested += (_, _) => ShowMainWindow();
        AppServices.Tray.MenuRequested += (_, args) => ShowTrayMenu(args.ScreenX, args.ScreenY);
        AppServices.Osd.Initialize();

        // Automatic update checks run only in normal mode; the About and Settings pages can
        // still look up the last known release metadata saved by a previous session.
        AppServices.UpdateScheduler.Checked += OnUpdateChecked;
        if (!AppEnvironment.IsSafeMode)
            AppServices.UpdateScheduler.Start();

        // Clevo Fn hotkeys are delivered through DCHUService's OutLog Arg001 events. Handle the
        // software-driven actions (mode cycle, airplane, touchpad, Fn lock, keyboard backlight)
        // and keep the dashboard in sync; brightness/volume keys are handled by Windows itself.
        AppServices.FnHotkeys.HotkeyReceived += OnFnHotkey;
        if (!AppEnvironment.IsSafeMode)
        {
            try { AppServices.FnHotkeys.Start(); }
            catch (Exception ex) { AppEnvironment.Log("Fn hotkey listener start failed", ex); }
        }

        // First launch after installation, or the first manual launch after an update, always
        // shows the main window even if the saved startup preference is "minimize to tray".
        // Autostart launches keep honoring the saved preference.
        settings = AppServices.Settings.Current;
        string currentVersion = AppEnvironment.VersionOnly;
        bool versionChanged = !string.IsNullOrWhiteSpace(settings.LastNotifiedVersion) &&
            !settings.LastNotifiedVersion.Equals(currentVersion, StringComparison.OrdinalIgnoreCase);
        bool showAfterInstallOrUpdate = !AppEnvironment.IsAutoStartLaunch && (firstRun || versionChanged);
        bool shouldShow = _forceShow || !settings.StartMinimized || showAfterInstallOrUpdate;

        if (shouldShow)
        {
            EnsureMainWindow().ShowFromTray(resetPlacement: firstRun || versionChanged);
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
                try
                {
                    ApplicationResourceLoader.EnsureLoaded();
                    var changelog = new ChangelogWindow();
                    changelog.ShowForOwner(_mainWindow is { IsVisible: true } owner ? owner : null);
                    if (!AppServices.Settings.Update(s => s.LastNotifiedVersion = currentVersion))
                        AppEnvironment.Log("Could not save changelog acknowledgement");
                }
                catch (Exception ex) { AppEnvironment.Log("Changelog window failed", ex); }
            }
        }

        if (AppEnvironment.IsSafeMode && e.Args.Any(a => a.Equals("--preview-tray", StringComparison.OrdinalIgnoreCase)))
            ShowTrayMenu(520, 520);
    }

    /// <summary>
    /// Creates the main window on first use. A logon/tray start keeps the process without a
    /// WPF window or page visual trees until the user actually opens it.
    /// </summary>
    private MainWindow EnsureMainWindow()
    {
        if (_mainWindow is not null) return _mainWindow;
        ApplicationResourceLoader.EnsureLoaded();
        var window = new MainWindow();
        _mainWindow = window;
        AppServices.Shell = window;
        MainWindow = window;
        window.IsVisibleChanged += (_, _) => UpdateTelemetryActivity();
        window.StateChanged += (_, _) => UpdateTelemetryActivity();
        var settings = AppServices.Settings.Current;
        if (!AppEnvironment.IsSafeMode &&
            !string.IsNullOrWhiteSpace(settings.LastKnownUpdateVersion) &&
            UpdateService.CompareVersions(settings.LastKnownUpdateVersion, AppEnvironment.VersionOnly) > 0)
        {
            window.ShowUpdateAvailable(settings.LastKnownUpdateVersion,
                settings.LastKnownUpdateTitle, settings.LastKnownUpdateUrl);
        }
        return window;
    }

    private void UpdateTelemetryActivity()
    {
        if (AppServices.Telemetry is null) return;
        bool active = _mainWindow is { IsVisible: true, WindowState: not WindowState.Minimized };
        // StateChanged fires for maximize/restore too; only react when the active state flips.
        if (_lastActivityActive == active) return;
        _lastActivityActive = active;
        AppServices.Telemetry.Paused = !active;
        AppServices.TrayStatus?.SetForeground(active);
        ProcessPowerService.SetBackgroundMode(!active);
        if (active)
        {
            // Never run hardware polling inline on the UI thread: doing so inside StateChanged
            // froze the window during maximize/restore animations.
            _ = Task.Run(() => AppServices.Telemetry.PollOnceAsync());
        }
        else
        {
            // Let the minimize animation finish before the blocking compacting GC/trim.
            _ = Task.Run(async () =>
            {
                await Task.Delay(600).ConfigureAwait(false);
                AppEnvironment.TrimWorkingSet();
            });
        }
    }

    private static string JoinHardwareIds(IEnumerable<string> ids) =>
        string.Join(AppServices.Loc["Common.ListSeparator"], ids);

    private static void ShowHardwareNoticeIfNeeded(HardwareEnvironmentReport report, AppSettings settings,
        HardwareConfigMigrationResult? migration, bool capabilityChanged)
    {
        bool missing = report.MissingAcpiIds.Count > 0;
        bool changed = report.ModelChanged || report.BoardChanged || capabilityChanged;
        if (!missing && !changed && migration is not { Changed: true }) return;
        var loc = AppServices.Loc;
        var caps = AppServices.Hardware.Capabilities;
        string title = loc["HardwareNotice.Title"];
        string heading;
        string subtitle;
        string body;
        if (caps.AcpiQueryFailed)
        {
            heading = loc["HardwareNotice.Title"];
            subtitle = loc["HardwareNotice.Subtitle.Unsupported"];
            body = loc["HardwareNotice.Body.QueryFailed"];
        }
        else if (missing && report.PreviouslyComplete)
        {
            heading = loc["HardwareNotice.Heading.Missing"];
            subtitle = loc["HardwareNotice.Subtitle.Missing"];
            body = string.Format(loc["HardwareNotice.Body.Missing"],
                JoinHardwareIds(report.PreviousAcpiIds), JoinHardwareIds(report.MissingAcpiIds));
        }
        else if (missing)
        {
            heading = loc["HardwareNotice.Heading.Unsupported"];
            subtitle = loc["HardwareNotice.Subtitle.Unsupported"];
            body = string.Format(loc["HardwareNotice.Body.Unsupported"], JoinHardwareIds(report.MissingAcpiIds));
        }
        else if (migration is { Changed: true })
        {
            heading = loc["HardwareNotice.Heading.Migrated"];
            subtitle = loc["HardwareNotice.Subtitle.Migrated"];
            var changes = migration.Changes
                .Select(c => "• " + loc["HardwareNotice.Migration." + c.Key])
                .ToArray();
            body = loc["HardwareNotice.Body.Migrated"] + Environment.NewLine + string.Join(Environment.NewLine, changes);
        }
        else if (capabilityChanged && !report.ModelChanged && !report.BoardChanged)
        {
            heading = loc["HardwareNotice.Heading.Changed"];
            subtitle = loc["HardwareNotice.Subtitle.CapabilitiesChanged"];
            body = loc["HardwareNotice.Body.CapabilitiesChanged"];
        }
        else
        {
            heading = loc["HardwareNotice.Heading.Changed"];
            subtitle = loc["HardwareNotice.Subtitle.Changed"];
            body = string.Format(loc["HardwareNotice.Body.Changed"],
                string.IsNullOrWhiteSpace(settings.LastHardwareModel) && string.IsNullOrWhiteSpace(settings.LastHardwareBoard)
                    ? loc["Common.Dash"]
                    : $"{settings.LastHardwareModel} / {settings.LastHardwareBoard}");
        }

        string currentModel = string.IsNullOrWhiteSpace(caps.Model) ? loc["Common.Dash"] : caps.Model;
        string currentBoard = string.IsNullOrWhiteSpace(caps.BoardName) ? loc["Common.Dash"] : caps.BoardName;
        string detail = string.Format(loc["HardwareNotice.Current"], currentModel, currentBoard);
        if (report.HadPreviousSnapshot)
        {
            string previousModel = string.IsNullOrWhiteSpace(settings.LastHardwareModel) ? loc["Common.Dash"] : settings.LastHardwareModel;
            string previousBoard = string.IsNullOrWhiteSpace(settings.LastHardwareBoard) ? loc["Common.Dash"] : settings.LastHardwareBoard;
            detail += Environment.NewLine + string.Format(loc["HardwareNotice.Previous"], previousModel, previousBoard);
        }
        AppEnvironment.Log(missing
            ? $"Hardware notice: missing ACPI devices [{JoinHardwareIds(report.MissingAcpiIds)}], previous [{JoinHardwareIds(report.PreviousAcpiIds)}], model={currentModel}, board={currentBoard}"
            : migration is { Changed: true }
                ? $"Hardware migration notice: model={currentModel}, board={currentBoard}, changes=[{string.Join(", ", migration.Changes.Select(c => c.Key))}]"
                : $"Hardware notice: hardware changed, model={currentModel}, board={currentBoard}");
        try
        {
            ApplicationResourceLoader.EnsureLoaded();
            var notice = new HardwareNoticeWindow(title, heading, subtitle, body, detail);
            ThemeService.Apply(settings.Theme, notice);
            notice.ShowDialog();
        }
        catch (Exception ex) { AppEnvironment.Log("Hardware notice failed", ex); }
    }

    private void OnFnHotkey(object? sender, FnHotkeyEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnFnHotkey(sender, e)));
            return;
        }
        _ = HandleFnHotkeyAsync(e);
    }

    private async Task HandleFnHotkeyAsync(FnHotkeyEventArgs e)
    {
        var loc = AppServices.Loc;
        try
        {
            switch (e.Code)
            {
                case 89: // F3: cycle performance mode
                    {
                        if ((DateTime.UtcNow - _lastModeCycleUtc).TotalSeconds < 3.0) return;
                        _lastModeCycleUtc = DateTime.UtcNow;
                        bool ok = false;
                        PowerMode before = AppServices.Hardware.GetPowerMode();
                        PowerMode mode = PowerMode.Entertainment;
                        PowerMode actual = before;
                        AppServices.FanController?.Deactivate();
                        await Task.Run(() =>
                        {
                            ok = AppServices.Hardware.CyclePowerMode(out mode);
                            actual = AppServices.Hardware.GetPowerMode();
                        });
                        if (!ok || actual != mode)
                            AppEnvironment.Log($"Fn F3: power mode cycle {before} -> {mode} incomplete (actual={actual}, ok={ok})");
                        if (!ok && actual == before) return;
                        if (!ok) mode = actual;
                        AppServices.Settings.Update(s => s.LastPowerMode = mode);
                        AppServices.SyncFanController(FanMode.Auto);
                        AppServices.Osd.Show(loc["Controls.PowerMode"], loc[$"Mode.{mode}"], OsdGlyphs.PowerMode);
                        AppServices.Shell?.OnPowerModeChangedExternally(mode);
                        break;
                    }
                case 133: // F11: airplane mode
                    {
                        // Firmware may also deliver the airplane key to Windows, which toggles the radio
                        // state and shows the native system OSD. Wait briefly and only toggle ourselves
                        // when the state did not change; feedback stays on the Windows system OSD.
                        bool before = _lastAirplaneState ?? AppServices.Hardware.ReadAirplaneMode();
                        await Task.Delay(250);
                        bool enabled;
                        bool current = AppServices.Hardware.ReadAirplaneMode();
                        if (current != before)
                        {
                            enabled = current;
                        }
                        else
                        {
                            bool toggled = false;
                            bool ok = await Task.Run(() => AppServices.Hardware.ToggleAirplaneMode(out toggled));
                            if (!ok) break;
                            enabled = toggled;
                        }
                        _lastAirplaneState = enabled;
                        AppServices.Shell?.RefreshSystemState();
                        break;
                    }
                case 252:
                case 253: // F9: touchpad toggle
                    {
                        if ((DateTime.UtcNow - _lastTouchpadUtc).TotalMilliseconds < 350) return;
                        _lastTouchpadUtc = DateTime.UtcNow;
                        bool enabled = false;
                        bool ok = await Task.Run(() => AppServices.Hardware.ToggleTouchpad(out enabled));
                        if (!ok) AppEnvironment.Log($"Fn F9: touchpad toggle failed (enabled={enabled})");
                        if (ok)
                        {
                            AppServices.Osd.Show(loc["Osd.Touchpad"], loc[enabled ? "Osd.TouchpadOn" : "Osd.TouchpadOff"], OsdGlyphs.Touchpad, !enabled);
                            AppServices.Shell?.RefreshSystemState();
                        }
                        break;
                    }
                case 38: // F6: system mute; send the media key so Windows shows its own OSD
                    AppServices.Hardware.SendMediaKey(0xAD);
                    break;
                case 37: // Fn lock toggle
                    {
                        var (winLock, swap, fnLock) = AppServices.Hardware.ReadKeyboardSettings();
                        bool target = !fnLock;
                        bool ok = await Task.Run(() => AppServices.Hardware.WriteKeyboardSettings(winLock, swap, target));
                        if (ok)
                        {
                            AppServices.Osd.Show(loc["Osd.FnLock"], loc[target ? "Osd.Locked" : "Osd.Unlocked"],
                                target ? OsdGlyphs.Lock : OsdGlyphs.Unlock, disabled: !target);
                            AppServices.Shell?.RefreshSystemState();
                        }
                        break;
                    }
                case 32:
                case 129: // keyboard backlight down
                case 33:
                case 130: // keyboard backlight up
                    {
                        int delta = e.Code is 32 or 129 ? -1 : 1;
                        int level = 0;
                        bool ok = await Task.Run(() => AppServices.Hardware.TryAdjustKeyboardBrightness(delta, out level));
                        if (ok) AppServices.Osd.Show(loc["Osd.KeyboardLight"], $"{level}", OsdGlyphs.Lighting);
                        break;
                    }
                case 78: // F1: brightness down
                case 79: // F2: brightness up
                    // Windows already applies the brightness and shows its own OSD; just mirror the value.
                    AppServices.Shell?.RefreshSystemState();
                    break;
                case 149: // open main window
                    ShowMainWindow();
                    break;
                default:
                    AppEnvironment.LogOnce($"fn-unhandled-{e.Raw}", $"Fn hotkey: unhandled Arg001^{e.Raw} (logged once)");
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
        EnsureMainWindow().ShowFromTray();
    }

    private void ShowTrayMenu(int screenX, int screenY)
    {
        try
        {
            ApplicationResourceLoader.EnsureLoaded();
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
        if (!ok)
        {
            AppEnvironment.Log($"Tray power mode change failed: {mode}");
            return;
        }
        AppServices.Settings.Update(s => s.LastPowerMode = mode);
        AppServices.SyncFanController(appliedFan);
        AppServices.Osd.Show(AppServices.Loc["Controls.PowerMode"], AppServices.Loc[$"Mode.{mode}"], OsdGlyphs.PowerMode);
        _ = Dispatcher.BeginInvoke(() => AppServices.Shell?.OnPowerModeChangedExternally(mode));
    }

    public void RequestExit() => ExitApplication();

    private void ExitApplication(bool keepFanControl = false)
    {
        if (_exitRequested) return;
        _exitRequested = true;
        try { Microsoft.Win32.SystemEvents.PowerModeChanged -= OnSystemPowerModeChanged; } catch { }
        try { Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { }
        try { AppServices.UpdateScheduler.Dispose(); } catch { }
        try { AppServices.FnHotkeys.Dispose(); } catch { }
        try { AppServices.CcGuard.Dispose(); } catch { }
        bool keepFan = keepFanControl && !AppEnvironment.IsSafeMode && AppServices.Hardware.HasManualFanOverride;
        _keepFanOnExit = keepFan;
        try { AppServices.FanController?.Dispose(restoreFirmwareAuto: !keepFan); } catch { }
        bool telemetryStopped = DisposeTelemetryAndCheckIdle();
        try { AppServices.Osd?.Dispose(); } catch { }
        try { AppServices.TrayStatus?.Dispose(); } catch { }
        try { AppServices.Tray?.Dispose(); } catch { }
        try { AppServices.Trends.Save(); } catch { }
        DisposeHardwareAfterTelemetry(restoreFanAuto: !keepFan, telemetryStopped);
        try { AppServices.Shell?.PrepareExit(); } catch { }
        if (keepFan) { try { FanHandoffService.ScheduleRestore(); } catch { } }
        Shutdown(0);
    }

    private void OnUpdateChecked(object? sender, UpdateCheckResult result)
    {
        if (AppEnvironment.IsSafeMode) return;
        Dispatcher.BeginInvoke(new Action(() => HandleUpdateResult(result)));
    }

    private void HandleUpdateResult(UpdateCheckResult result)
    {
        if (!result.Success) return;
        var window = _mainWindow;
        var settings = AppServices.Settings.Current;
        if (!result.UpdateAvailable || string.IsNullOrWhiteSpace(result.LatestVersion))
        {
            window?.HideUpdateBanner();
            return;
        }

        string latest = result.LatestVersion!;
        window?.ShowUpdateAvailable(latest, result.ReleaseTitle, result.ReleaseUrl);
        if (string.Equals(settings.LastNotifiedUpdateVersion, latest, StringComparison.OrdinalIgnoreCase))
            return;

        if (!AppServices.Settings.Update(s => s.LastNotifiedUpdateVersion = latest))
            AppEnvironment.Log("Could not save update notification acknowledgement");
        bool windowVisible = window is { IsVisible: true, WindowState: not WindowState.Minimized };
        if (!windowVisible)
        {
            AppServices.Tray?.ShowBalloon(AppServices.Loc["Update.TrayTitle"],
                string.Format(AppServices.Loc["Update.TrayMessage"], latest));
        }
    }

    private void OnSystemPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (AppEnvironment.IsSafeMode) return;
        if (e.Mode == Microsoft.Win32.PowerModes.Suspend)
        {
            // Capture the firmware state under a lock and stop the active scheduler before
            // releasing manual C1 duties, otherwise a tick racing with suspend can restore them.
            PowerMode? savedPower = null;
            FanMode? savedFan = null;
            bool controllerActive = AppServices.FanController?.IsActive == true;
            try
            {
                if (AppServices.Hardware.Capabilities.HasPowerModes)
                    savedPower = AppServices.Hardware.GetPowerMode();
                if (AppServices.Hardware.Capabilities.HasFanControl)
                    savedFan = AppServices.Hardware.GetFanMode();
            }
            catch (Exception ex) { AppEnvironment.Log("Suspend state capture failed", ex); }
            lock (_suspendStateGate)
            {
                _powerModeBeforeSuspend = savedPower;
                _fanModeBeforeSuspend = savedFan;
                _fanControllerWasActiveBeforeSuspend = controllerActive;
            }
            try { AppServices.FanController?.Deactivate(); } catch { }
            // Manual C1 duties would otherwise stay active while the system sleeps.
            try { AppServices.Hardware.RestoreFirmwareFanAuto(); } catch { }
        }
        else if (e.Mode == Microsoft.Win32.PowerModes.Resume)
        {
            PowerMode? savedPower;
            FanMode? savedFan;
            bool controllerWasActive;
            lock (_suspendStateGate)
            {
                savedPower = _powerModeBeforeSuspend;
                savedFan = _fanModeBeforeSuspend;
                controllerWasActive = _fanControllerWasActiveBeforeSuspend;
                _powerModeBeforeSuspend = null;
                _fanModeBeforeSuspend = null;
                _fanControllerWasActiveBeforeSuspend = false;
            }
            bool hasSavedState = savedPower is not null || savedFan is not null;
            _ = Task.Run(() =>
            {
                // Firmware forgets the Fn event enable (0x46) across sleep, and the ACPI
                // event handle must be registered again; do both even without fan/power state.
                try { DchuProtocol.TryEnableKeyEvents(); }
                catch (Exception ex) { AppEnvironment.Log("Fn events resume enable failed", ex); }
                try { AppServices.FnHotkeys.Restart(); }
                catch (Exception ex) { AppEnvironment.Log("Fn hotkey listener resume failed", ex); }
                if (!hasSavedState) return;
                try { RestoreStateAfterResume(savedPower, savedFan, controllerWasActive); }
                catch (Exception ex) { AppEnvironment.Log("Resume state restore failed", ex); }
            });
            try { Dispatcher.BeginInvoke(new Action(ApplySavedBlueLight)); } catch { }
        }
    }

    /// <summary>
    /// Re-applies the power and fan state captured before suspend when the firmware has reset
    /// it (some Clevo EC builds fall back to their default mode after standby). The active
    /// custom-fan scheduler was stopped on suspend and is re-armed here.
    /// </summary>
    private void RestoreStateAfterResume(PowerMode? savedPower, FanMode? savedFan, bool fanControllerWasActive)
    {
        var hw = AppServices.Hardware;
        var caps = hw.Capabilities;

        if (caps.HasPowerModes && savedPower is PowerMode power &&
            hw.GetPowerMode() != power && hw.GetAvailablePowerModes().Contains(power))
        {
            if (hw.SetPowerMode(power))
            {
                AppServices.Settings.Update(s => s.LastPowerMode = power);
                Dispatcher.BeginInvoke(new Action(() => AppServices.Shell?.OnPowerModeChangedExternally(power)));
            }
            else
            {
                AppEnvironment.Log($"Resume power mode restore failed: {power}");
            }
        }

        if (!caps.HasFanControl || savedFan is not FanMode fan) return;
        if (fan == FanMode.Custom)
        {
            bool modeReset = hw.GetFanMode() != FanMode.Custom;
            if (modeReset && !hw.SetFanMode(FanMode.Custom))
            {
                AppEnvironment.Log("Resume fan mode restore failed: Custom");
                return;
            }
            var powerMode = hw.GetPowerMode();
            var (activeControl, curves) = AppServices.Settings.Read(s =>
                (s.ActiveFanControl, AppServices.GetFanCurvesForMode(s, powerMode)));
            if (activeControl)
            {
                if (modeReset && !hw.WriteFanCurves(curves))
                {
                    AppEnvironment.Log("Fan curve resume restore failed");
                    hw.RestoreFirmwareFanAuto();
                    return;
                }
                if (modeReset || fanControllerWasActive)
                    AppServices.FanController?.Activate(curves);
            }
            else if (modeReset)
            {
                hw.RestoreFirmwareFanAuto();
            }
            return;
        }
        if (fan is FanMode.Max or FanMode.MaxQ || hw.GetFanMode() != fan)
        {
            if (!hw.SetFanMode(fan))
                AppEnvironment.Log($"Resume fan mode restore failed: {fan}");
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (AppEnvironment.IsSafeMode) return;
        try { Dispatcher.BeginInvoke(new Action(ApplySavedBlueLight)); } catch { }
    }

    /// <summary>Re-applies the saved blue-light gamma ramp after display changes or resume.</summary>
    private static void ApplySavedBlueLight()
    {
        if (AppEnvironment.IsSafeMode) return;
        try
        {
            double level = AppServices.Settings.Current.BlueLightLevel;
            if (level > 0) AppServices.Hardware.Os.TrySetBlueLightPercent(level);
        }
        catch (Exception ex) { AppEnvironment.Log("Blue light reapply failed", ex); }
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppEnvironment.Log("Unhandled UI exception", e.Exception);
        e.Handled = true;
    }

    private static bool RequestRunningInstanceExit(bool keepFan = false)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(ExitRequestEventName, out var request)) return true;
            using (request)
            {
                EventWaitHandle? keepFanEvent = null;
                if (keepFan)
                {
                    keepFanEvent = new EventWaitHandle(false, EventResetMode.ManualReset, ExitKeepFanEventName, out _);
                    keepFanEvent.Set();
                }
                try
                {
                    if (!EventWaitHandle.TryOpenExisting(ExitedEventName, out var exited)) return false;
                    using (exited) return request.Set() && exited.WaitOne(TimeSpan.FromSeconds(10));
                }
                finally { keepFanEvent?.Dispose(); }
            }
        }
        catch (Exception ex) { AppEnvironment.Log("Instance exit failed", ex); return false; }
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
                if (timedOut) return;
                bool keepFan = false;
                try
                {
                    if (EventWaitHandle.TryOpenExisting(ExitKeepFanEventName, out var keepFanEvent))
                    {
                        using (keepFanEvent) keepFan = keepFanEvent.WaitOne(0);
                    }
                }
                catch { }
                Dispatcher.BeginInvoke(() => ExitApplication(keepFan));
            }, null, Timeout.Infinite, executeOnlyOnce: false);
            _showWait = ThreadPool.RegisterWaitForSingleObject(_showRequestEvent, (_, timedOut) =>
            {
                if (!timedOut) Dispatcher.BeginInvoke(ShowMainWindow);
            }, null, Timeout.Infinite, executeOnlyOnce: false);
        }
        catch (Exception ex) { AppEnvironment.Log("Single-instance events failed", ex); }
    }

    private static bool DisposeTelemetryAndCheckIdle()
    {
        try
        {
            var telemetry = AppServices.Telemetry;
            if (telemetry is null) return true;
            telemetry.Dispose();
            return telemetry.IsIdle;
        }
        catch { return false; }
    }

    private static void DisposeHardwareAfterTelemetry(bool restoreFanAuto, bool telemetryStopped)
    {
        if (!telemetryStopped)
        {
            // Disposing PawnIO/PDH/NVML handles while a telemetry task is still using them can
            // crash the process; when a slow poll outlives the exit wait, let the OS reclaim
            // handles at process exit instead. Still release a manual fan override if needed.
            if (restoreFanAuto)
            {
                try { AppServices.Hardware.RestoreFirmwareFanAuto(); } catch { }
            }
            AppEnvironment.Log("Hardware dispose skipped: telemetry poll still active");
            return;
        }
        try { AppServices.Hardware.Dispose(restoreFanAuto: restoreFanAuto); } catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { Microsoft.Win32.SystemEvents.PowerModeChanged -= OnSystemPowerModeChanged; } catch { }
        try { Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { }
        try { _exitWait?.Unregister(null); } catch { }
        try { _showWait?.Unregister(null); } catch { }
        try { AppServices.UpdateScheduler.Dispose(); } catch { }
        try { AppServices.FnHotkeys.Dispose(); } catch { }
        try { AppServices.CcGuard.Dispose(); } catch { }
        try { AppServices.FanController?.Dispose(restoreFirmwareAuto: !_keepFanOnExit); } catch { }
        bool telemetryStopped = DisposeTelemetryAndCheckIdle();
        try { AppServices.Osd?.Dispose(); } catch { }
        try { AppServices.TrayStatus?.Dispose(); } catch { }
        try { AppServices.Tray?.Dispose(); } catch { }
        try { AppServices.Trends.Save(); } catch { }
        DisposeHardwareAfterTelemetry(restoreFanAuto: !_keepFanOnExit, telemetryStopped);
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
