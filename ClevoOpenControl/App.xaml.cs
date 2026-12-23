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
    private bool _setupProfileOnly;
    private volatile bool _exitRequested;
    private int _powerGeneration;
    private bool _suspended;
    private PowerMode? _acceptedBeforeSuspend;
    private bool _keepFanOnExit;
    private bool _fnSupported;
    private bool _forceShow;
    private DateTime _lastModeCycleUtc = DateTime.MinValue;
    private DateTime _lastTouchpadUtc = DateTime.MinValue;
    private bool? _lastAirplaneState;
    private MainWindow? _mainWindow;
    private TrayMenuWindow? _trayMenu;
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
        // Handle even malformed combinations before other CLI actions. Setup only stages a
        // marker next to this executable; the normal application services must never run here.
        _setupProfileOnly = e.Args.Contains(ProfileInstallation.SetupSwitch, StringComparer.OrdinalIgnoreCase);
        if (_setupProfileOnly)
        {
            if (!AppEnvironment.IsAdministrator()) { Shutdown(5); return; }
            Shutdown(!AppEnvironment.IsSafeMode && ProfileInstallation.Record(e.Args) ? 0 : 1);
            return;
        }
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
            Shutdown(await FanHandoffService.RecoverAsync(e.Args) ? 0 : 1);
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
                    removed &= await Task.Run(() => FanHandoffService.Complete(hw.RestoreFirmwareFanAuto));
                }
                else if (!hw.Capabilities.CanMigrateHardwareSettings) removed = false;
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
        bool replayProfile = false;
        bool noCcSettingsToImport = false;
        bool initializeFans = false;
        bool sameHardware = false;
        if (!AppEnvironment.IsSafeMode)
        {
            var caps = AppServices.Hardware.Capabilities;
            var hardwareReport = HardwareEnvironment.Evaluate(caps,
                settings.LastHardwareModel, settings.LastHardwareBoard, settings.LastHardwareAcpi);
            bool identityChanged = hardwareReport.ModelChanged || hardwareReport.BoardChanged;
            bool capabilityChanged = HardwareConfigMigrator.HasCapabilityChanged(settings, caps);
            bool supportedHardware = caps.IsClevoPlatform && caps.HasDchu && hardwareReport.AcpiComplete;
            _fnSupported = supportedHardware;
            if (supportedHardware && !settings.CcConfigImported && !hardwareReport.HadPreviousSnapshot)
            {
                try
                {
                    var snapshot = await Task.Run(() => AppServices.CcCompatibility.ReadSnapshot());
                    if (snapshot.Warnings.Count == 0 && AppServices.Settings.TryCommit(candidate =>
                    {
                        if (!AppServices.CcCompatibility.ImportInto(snapshot, candidate))
                        {
                            // An empty, warning-free snapshot needs no commit. A failed read or save
                            // must instead defer the pending installation until a later startup.
                            noCcSettingsToImport = true;
                            return false;
                        }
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
            var previous = settings;
            replayProfile = supportedHardware && caps.CanMigrateHardwareSettings;
            bool bridgeChanged = !hardwareReport.CurrentAcpiIds.SequenceEqual(hardwareReport.PreviousAcpiIds,
                StringComparer.OrdinalIgnoreCase);
            if (replayProfile && HardwareConfigMigrator.ShouldMigrate(settings, caps, identityChanged || bridgeChanged))
            {
                replayProfile = false;
                try
                {
                    HardwareConfigMigrationResult? prepared = null;
                    replayProfile = await Task.Run(() => AppServices.Settings.TryCommit(candidate =>
                    {
                        prepared = HardwareConfigMigrator.PrepareSnapshot(candidate, caps, hardwareReport);
                        return prepared is not null;
                    }));
                    if (replayProfile)
                    {
                        settings = AppServices.Settings.Current;
                        if (!firstRun || hardwareReport.HadPreviousSnapshot) migration = prepared;
                    }
                    else AppEnvironment.Log("Hardware profile not saved; retrying on next launch");
                }
                catch (Exception ex) { AppEnvironment.Log("Hardware configuration migration failed", ex); }
            }
            sameHardware = hardwareReport.HadPreviousSnapshot && !identityChanged && !bridgeChanged;
            initializeFans = AppEnvironment.IsInstalledCopy && ProfileInstallation.NeedsInitialAuto(firstRun,
                hardwareReport.HadPreviousSnapshot, settings.CcConfigImported || noCcSettingsToImport, settings, caps);
            ShowHardwareNoticeIfNeeded(hardwareReport, previous, migration, replayProfile && capabilityChanged);
        }
        AppServices.Telemetry = new TelemetryService(AppServices.Hardware,
            Math.Clamp(settings.TelemetryIntervalMs, 1000, 5000), deferNpuSampling: true)
        { Paused = true, GpuSensorEnhancementEnabled = settings.GpuSensorEnhancement };
        AppServices.FanController = new FanController(AppServices.Hardware, AppServices.Settings);
        AppServices.FanController.ActiveChanged += OnFanActivityChanged;
        AppServices.Hardware.FanAutoRestoreStateChanged += OnFanActivityChanged;
        if (!AppEnvironment.IsSafeMode && AppServices.Hardware.Capabilities.HasFanControl)
        {
            AppServices.Hardware.ConfirmTakeover = ConfirmCooling;
            if (replayProfile)
            {
                bool confirmed = await Task.Run(() => TryStartCooling(initializeFans, sameHardware));
                if (!confirmed) AppEnvironment.Log("Fan takeover not confirmed; retaining any scheduled recovery");
                if (_exitRequested) return;
            }
        }
        if (replayProfile && sameHardware && settings.CoreParking is not null && !_exitRequested)
        {
            await Task.Run(() =>
            {
                lock (_suspendStateGate)
                {
                    if (_exitRequested || _suspended) return;
                    try { WindowsProcessorPolicyService.RestoreCoreParking(AppServices.Hardware.Capabilities, AppServices.Settings); }
                    catch (Exception ex) { AppEnvironment.Log("Core parking restore failed", ex); }
                }
            });
            if (_exitRequested) return;
        }
        if (replayProfile && AppServices.Hardware.Capabilities.HasKeyboardLed)
        {
            // FnKey/CC re-arm the keyboard idle-off timer at startup; this also wakes the
            // keyboard lighting MCU from its sleep state so HID lighting commands take effect.
            await Task.Run(() =>
            {
                var hardware = AppServices.Hardware;
                try
                {
                    if (hardware.Capabilities.HasKeyboardSleepTimer) hardware.ReapplyKeyboardSleepTimer();
                    if (!hardware.Capabilities.HasPerKeyCustomColors) return;
                    var kb = hardware.ReadKeyboardState();
                    if (kb.Enabled && kb.Brightness > 0 &&
                        kb.Effect is KeyboardEffect.Blink or KeyboardEffect.Ripple or KeyboardEffect.FadeInOut)
                        hardware.ApplyKeyboardState(kb);
                }
                catch (Exception ex) { AppEnvironment.Log("Keyboard startup restore failed", ex); }
            });
        }
        AppServices.Osd = new OsdService { Enabled = settings.OsdEnabled, OpacityPercent = settings.OsdOpacity, DurationMs = settings.OsdDurationMs };
        _lastAirplaneState = AppEnvironment.IsSafeMode ? false : AppServices.Hardware.ReadAirplaneMode();
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnSystemPowerModeChanged;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        ApplySavedBlueLight();

        UpdateTelemetryActivity();
        // One trim after startup has settled (fonts/theme/tray initialized).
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

        // FnHotkeyService observes Clevo Fn hotkeys through the ACPI event device, with an
        // OutLog Arg001 fallback. Handle the software-driven actions (mode cycle, airplane,
        // touchpad, Fn lock, keyboard backlight) and keep the dashboard in sync; brightness and
        // volume keys are handled by Windows itself.
        AppServices.FnHotkeys.HotkeyReceived += OnFnHotkey;
        if (_fnSupported)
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

    private void OnFanActivityChanged(object? sender, EventArgs e)
    {
        if (!_exitRequested) Dispatcher.BeginInvoke(new Action(UpdateTelemetryActivity));
    }

    private void UpdateTelemetryActivity()
    {
        if (AppServices.Telemetry is null || _exitRequested) return;
        bool active = _mainWindow is { IsVisible: true, WindowState: not WindowState.Minimized };
        // The fan scheduler shares this process. Do not throttle it when hiding the UI.
        if (!AppEnvironment.IsSafeMode)
            ProcessPowerService.SetBackgroundMode(ProcessPowerService.ShouldThrottle(active,
                AppServices.FanController?.IsActive == true, AppServices.Hardware.FanAutoRestorePending));
        if (_lastActivityActive == active) return;
        _lastActivityActive = active;
        AppServices.Telemetry.Paused = !active;
        AppServices.TrayStatus?.SetForeground(active);
        if (active) _ = Task.Run(() => AppServices.Telemetry.PollOnceAsync());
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
                        PowerMode mode = default;
                        bool ok = await Task.Run(() => AppServices.Hardware.Capabilities.CanSwitchPowerMode &&
                            AppServices.FanController?.TryDeactivate() != false &&
                            AppServices.Hardware.CyclePowerMode(out mode) &&
                            AppServices.Hardware.TryGetPowerMode(out var actual) && actual == mode);
                        if (!ok)
                        {
                            AppEnvironment.Log("Fn F3: power mode change was not confirmed");
                            return;
                        }
                        AppServices.ClearPendingCustom();
                        bool saved = AppServices.Settings.Update(s => s.LastPowerMode = mode);
                        AppServices.Osd.Show(loc["Controls.PowerMode"], loc[saved ? $"Mode.{mode}" : "Common.PreferenceNotSaved"], OsdGlyphs.PowerMode);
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
                        bool notSaved = false;
                        bool ok = await Task.Run(() => AppServices.Hardware.TryAdjustKeyboardBrightness(delta, out level, out notSaved));
                        if (notSaved) AppServices.Osd.Show(loc["Osd.KeyboardLight"], loc["Common.PreferenceNotSaved"], OsdGlyphs.Lighting);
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
            if (_exitRequested) return;
            _trayMenu?.Close();
            ApplicationResourceLoader.EnsureLoaded();
            var menu = new TrayMenuWindow();
            if (_mainWindow is null)
                menu.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ThemesDictionary
                {
                    Theme = ThemeService.Resolve(AppServices.Settings.Current.Theme),
                });
            _trayMenu = menu;
            menu.Closed += (_, _) => { if (_trayMenu == menu) _trayMenu = null; };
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
        try
        {
            // Recheck the row before releasing fan control in case capabilities changed.
            var hardware = AppServices.Hardware;
            ok = await Task.Run(() => hardware.Capabilities.CanSwitchPowerMode &&
                hardware.GetAvailablePowerModes().Contains(mode) &&
                AppServices.FanController?.TryDeactivate() != false &&
                hardware.SetPowerModeWithLinkedFan(mode, out var fan) && AppServices.TrySyncFanController(fan));
        }
        catch (Exception ex) { AppEnvironment.Log("Tray power mode change failed", ex); }
        if (!ok)
        {
            AppEnvironment.Log($"Tray power mode change failed: {mode}");
            return;
        }
        bool saved = AppServices.Settings.Update(s => s.LastPowerMode = mode);
        AppServices.Osd.Show(AppServices.Loc["Controls.PowerMode"],
            AppServices.Loc[saved ? $"Mode.{mode}" : "Common.PreferenceNotSaved"], OsdGlyphs.PowerMode);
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
        bool keepFan;
        lock (_suspendStateGate)
        {
            _powerGeneration++;
            var hw = AppServices.Hardware;
            hw.FanAutoRestoreStateChanged -= OnFanActivityChanged;
            if (AppServices.FanController is { } controller) controller.ActiveChanged -= OnFanActivityChanged;
            keepFan = FanHandoffService.MayRetain(keepFanControl && !AppEnvironment.IsSafeMode,
                hw.HasManualFanOverride, hw.FanAutoRestorePending, FanHandoffService.ScheduleRestore);
            _keepFanOnExit = keepFan;
            try { AppServices.FanController?.Dispose(restoreFirmwareAuto: !keepFan); }
            catch (Exception ex) { AppEnvironment.Log("Fan scheduler disposal failed", ex); }
        }
        bool telemetryStopped = DisposeTelemetryAndCheckIdle();
        try { AppServices.Osd?.Dispose(); } catch { }
        try { AppServices.TrayStatus?.Dispose(); } catch { }
        try { AppServices.Tray?.Dispose(); } catch { }
        try { AppServices.Trends.Save(); } catch { }
        DisposeHardwareAfterTelemetry(restoreFanAuto: !keepFan, telemetryStopped);
        try { AppServices.Shell?.PrepareExit(); } catch { }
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

    private bool ConfirmCooling(Func<bool> start)
    {
        lock (_suspendStateGate)
        {
            if (_exitRequested || _suspended) return false;
            bool started = false;
            bool ok = FanHandoffService.Complete(() => started = start());
            if (started && !ok && AppServices.Hardware.HasManualFanOverride)
            {
                AppServices.FanController.TryDeactivate();
                if (AppServices.Hardware.HasManualFanOverride) AppServices.Hardware.RestoreFirmwareFanAuto();
            }
            return ok;
        }
    }

    private bool TryStartCooling(bool initializeFans, bool sameHardware)
    {
        lock (_suspendStateGate)
        {
            var hw = AppServices.Hardware;
            if (_exitRequested || _suspended) return false;
            if (initializeFans)
            {
                return ConfirmCooling(() =>
                {
                    if (!hw.TryGetPowerMode(out var profile) || !hw.ClearFanEnhancements()) return false;
                    var result = hw.ChangeFanMode(profile, FanMode.Auto);
                    AppEnvironment.Log($"Initial fan mode: power={profile}, requested=Auto, result={result}");
                    return result is (FanModeResult.Applied or FanModeResult.HandedBack) &&
                        !hw.HasManualFanOverride && !hw.FanAutoRestorePending;
                });
            }
            if (!hw.TryReadLiveFanMode(out var mode))
            {
                // With no live bitmap, resume the saved software curve when the profile,
                // active control and EC selection bytes still agree. This covers both an
                // installer handoff and a normal launch or reboot without manual re-entry.
                if (!sameHardware || !AppEnvironment.IsInstalledCopy || !hw.FanLayout.CanSchedule ||
                    !hw.TryGetPowerMode(out var current) || !hw.CanResumeSoftwareCurve(current)) return false;
                return AppServices.FanController.TryResumeSoftwareCurve(current,
                    () => AppServices.TryGetFanCurvesForMode(current, out var curves) ? curves : null) &&
                    hw.HasManualFanOverride && !hw.FanAutoRestorePending;
            }
            if (mode != FanMode.Custom) return ConfirmCooling(() => hw.SetFanMode(mode) && !hw.FanAutoRestorePending);
            if (hw.FanLayout.IsIncomplete || !hw.TryGetPowerMode(out var power) ||
                !AppServices.ApplyCustomFanCurvesForMode(power)) return false;
            if (!hw.FanLayout.CanSchedule || !AppServices.Settings.Current.ActiveFanControl)
                return ConfirmCooling(hw.RestoreFirmwareFanAuto);
            return AppServices.TrySyncFanController(mode) && hw.HasManualFanOverride && !hw.FanAutoRestorePending;
        }
    }

    private void OnSystemPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (AppEnvironment.IsSafeMode || _exitRequested ||
            e.Mode is not (Microsoft.Win32.PowerModes.Suspend or Microsoft.Win32.PowerModes.Resume)) return;
        lock (_suspendStateGate)
        {
            if (_exitRequested) return;
            DchuProtocol.InvalidateSamples();
            var hw = AppServices.Hardware;
            if (e.Mode == Microsoft.Win32.PowerModes.Suspend)
            {
                if (_suspended) return;
                _suspended = true;
                hw.CancelSoftwareCurve();
                _powerGeneration++;
                _acceptedBeforeSuspend = hw.AcceptedPowerMode;
                _powerModeBeforeSuspend = null;
                _fanModeBeforeSuspend = null;
                _fanControllerWasActiveBeforeSuspend = AppServices.FanController?.IsActive == true;
                try
                {
                    if (hw.Capabilities.HasPowerModes && hw.TryGetPowerMode(out var power)) _powerModeBeforeSuspend = power;
                    if (hw.Capabilities.HasFanControl && hw.TryReadLiveFanMode(out var fan)) _fanModeBeforeSuspend = fan;
                }
                catch (Exception ex) { AppEnvironment.Log("Suspend state capture failed", ex); }
                try
                {
                    AppServices.FanController?.TryDeactivate();
                    if ((hw.HasManualFanOverride || hw.FanAutoRestorePending) && !hw.RestoreFirmwareFanAuto())
                        AppEnvironment.Log("Suspend: fan release still pending");
                }
                catch (Exception ex) { AppEnvironment.Log("Suspend fan release failed", ex); }
                return;
            }
            _suspended = false;
            var accepted = _acceptedBeforeSuspend;
            _acceptedBeforeSuspend = null;
            var generation = _powerGeneration;
            var savedPower = _powerModeBeforeSuspend;
            var savedFan = _fanModeBeforeSuspend;
            bool controllerWasActive = _fanControllerWasActiveBeforeSuspend;
            _powerModeBeforeSuspend = null;
            _fanModeBeforeSuspend = null;
            _fanControllerWasActiveBeforeSuspend = false;
            _ = Task.Run(() =>
            {
                lock (_suspendStateGate)
                {
                    if (_exitRequested || generation != _powerGeneration) return;
                    if (_fnSupported)
                    {
                        try { AppServices.FnHotkeys.Restart(); }
                        catch (Exception ex) { AppEnvironment.Log("Fn hotkey listener resume failed", ex); }
                    }
                    try { RestoreStateAfterResume(savedPower, accepted, savedFan, controllerWasActive); }
                    catch (Exception ex) { AppEnvironment.Log("Resume state restore failed", ex); }
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!_exitRequested && !_suspended && generation == _powerGeneration)
                            _mainWindow?.RefreshFanSelection();
                    }));
                }
            });
        }
        Dispatcher.BeginInvoke(new Action(() => { if (!_exitRequested) ApplySavedBlueLight(); }));
    }

    private void RestoreStateAfterResume(PowerMode? savedPower, PowerMode? accepted, FanMode? savedFan, bool wasActive)
    {
        var hw = AppServices.Hardware;
        if (hw.FanAutoRestorePending && !hw.RestoreFirmwareFanAuto()) return;
        if (savedPower is PowerMode power && hw.Capabilities.HasPowerModes)
        {
            if (!hw.TryGetPowerMode(out var current) || !hw.GetAvailablePowerModes().Contains(power)) return;
            if (current != power)
            {
                // A page-1 read selects the profile. Only a command accepted in this
                // process can authorize changing power mode after resume.
                if (accepted != power || hw.AcceptedPowerMode != accepted) return;
                if (!hw.SetPowerMode(power) || !hw.TryGetPowerMode(out current) || current != power)
                {
                    AppEnvironment.Log($"Resume power mode restore failed: {power}");
                    return;
                }
                if (!AppServices.Settings.Update(s => s.LastPowerMode = power))
                    AppEnvironment.Log("Could not save the restored power mode");
                Dispatcher.BeginInvoke(new Action(() => AppServices.Shell?.OnPowerModeChangedExternally(power)));
            }
        }
        if (_exitRequested || !hw.Capabilities.HasFanControl) return;
        if (!hw.TryReadLiveFanMode(out var currentFan))
        {
            // Controllers without a live mode bitmap drop the scheduler on suspend. Restore
            // the configured software curve after resume when the saved state still matches.
            if (hw.TryGetPowerMode(out var softwarePower) && hw.CanResumeSoftwareCurve(softwarePower) &&
                AppServices.FanController is { } controller)
                controller.TryResumeSoftwareCurve(softwarePower,
                    () => AppServices.TryGetFanCurvesForMode(softwarePower, out var curves) ? curves : null);
            return;
        }
        if (savedFan is not FanMode fan) return;
        if (fan == FanMode.Custom)
        {
            if (savedPower is not PowerMode profile || !AppServices.CanUseFanProfile(profile) ||
                !hw.TryGetPowerMode(out var actual) || actual != profile) return;
            bool reset = currentFan != FanMode.Custom;
            if (reset && !hw.SetFanMode(FanMode.Custom)) return;
            if ((reset && !AppServices.ApplyCustomFanCurvesForMode(profile)) ||
                ((reset || wasActive) && !AppServices.TrySyncFanController(fan)))
            {
                AppEnvironment.Log("Custom cooling restore failed after resume");
                hw.RestoreFirmwareFanAutoIfCustom();
            }
            return;
        }
        if ((fan is FanMode.Max or FanMode.MaxQ || currentFan != fan) && !ConfirmCooling(() => hw.SetFanMode(fan)))
            AppEnvironment.Log($"Resume fan mode restore failed: {fan}");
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
        if (!telemetryStopped || AppServices.FanController is { IsIdle: false })
        {
            // Disposing PawnIO/PDH/NVML handles while a telemetry task is still using them can
            // crash the process; when a slow poll outlives the exit wait, let the OS reclaim
            // handles at process exit instead. Still release a manual fan override if needed.
            if (restoreFanAuto)
            {
                try { AppServices.Hardware.RestoreFirmwareFanAuto(); } catch { }
            }
            AppEnvironment.Log("Hardware dispose skipped: sensor work still active");
            return;
        }
        try { AppServices.Hardware.Dispose(restoreFanAuto: restoreFanAuto); } catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_setupProfileOnly)
        {
            // Normal cleanup would initialize AppServices and dispose hardware during setup.
            base.OnExit(e);
            return;
        }
        _exitRequested = true;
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
