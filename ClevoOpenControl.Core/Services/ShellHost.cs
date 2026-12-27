// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Services;

/// <summary>
/// Headless background runtime: tray icon/menu, native OSD, lock-key hook, Fn hotkey actions,
/// software fan scheduler and background tray telemetry. The WinUI UI process is launched on
/// demand and exits when closed to the tray; this process then takes over the background shell.
/// </summary>
public sealed class ShellHost : IDisposable
{
    private readonly SettingsService _settings = new();
    private readonly HardwareService _hardware;
    private readonly FnHotkeyService _fnHotkeys;
    private ShellUi _ui = null!;
    private readonly Mutex? _mutex;
    private readonly ManualResetEventSlim _exitSignal = new(false);
    private System.Threading.Timer? _trayTimer;
    private FanController? _fan;
    private CcShieldGuard? _ccGuard;
    private UpdateService? _updates;
    private UpdateCheckScheduler? _updatesScheduler;
    private EventWaitHandle? _uiReady;
    private RegisteredWaitHandle? _uiReadyWait;
    private readonly object _suspendGate = new();
    private volatile bool _exitRequested;
    private bool _suspended;
    private int _powerGeneration;
    private PowerMode? _acceptedBeforeSuspend;
    private PowerMode? _powerModeBeforeSuspend;
    private FanMode? _fanModeBeforeSuspend;
    private bool _fanControllerWasActiveBeforeSuspend;
    private bool? _lastAirplaneState;
    private DateTime _lastModeCycleUtc = DateTime.MinValue;
    private DateTime _lastTouchpadUtc = DateTime.MinValue;
    private DateTime _lastFanHotkeyUtc = DateTime.MinValue;
    private int _pendingCustom = -1;
    private readonly object _trayGate = new();
    private TelemetrySnapshot? _traySnapshot;
    private PowerMode? _trayPower;
    private FanMode? _trayFan;
    private long _nextModeReadMs;
    private bool _disposed;

    private static string TrayTitle => LocalizationService.Instance["App.Name"] + " " + AppEnvironment.VersionOnly;

    public ShellHost()
    {
        _hardware = new HardwareService(_settings);
        _mutex = ShellProcess.TryAcquireShellMutex();
        _fnHotkeys = new FnHotkeyService(() =>
            !AppEnvironment.IsSafeMode &&
            _hardware.Capabilities is { IsClevoPlatform: true, AcpiQueryFailed: false } caps &&
            (caps.HasDchu || caps.HasLegacyClevoWmi || caps.HasLegacyClevoEc));
    }

    /// <summary>Process entry point for <c>--shell</c>; parse args before calling.</summary>
    public static int Run(string[] args)
    {
        try
        {
            AppEnvironment.ParseArgs(args);
            AppEnvironment.EnsureDirectories();
            CoreServiceClient.EnsureStarted(AppEnvironment.SettingsFile, AppEnvironment.LogDir);
            var host = new ShellHost();
            if (host._mutex is null) return 0;
            return host.RunCore(args);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Shell startup failed", ex);
            return 1;
        }
    }

    private int RunCore(string[] args)
    {
        bool reuseCapabilities = args.Any(a =>
            a.Equals(ShellProcess.ReuseCapabilitiesSwitch, StringComparison.OrdinalIgnoreCase));
        var settings = _settings.Current;
        LocalizationService.Instance.ApplyPreference(settings.Language);
        AppEnvironment.Log($"Starting background shell {AppEnvironment.VersionDisplay} (safe={AppEnvironment.IsSafeMode}, lang={LocalizationService.Instance.CurrentLanguage})");
        ShellProcess.ResetUiReady();
        _ui = new ShellUi();
        if (!_ui.IsReady)
        {
            AppEnvironment.Log("Shell interface failed to initialize; keeping the UI fallback");
            return 1;
        }
        _ui.OpenRequested += OpenUi;
        _ui.ExitRequested += () => ExitApplication();
        _ui.PowerModeRequested += mode => _ = ApplyModeFromTrayAsync(mode);
        _ui.ConfigureOsd(settings.OsdEnabled, settings.OsdOpacity, settings.OsdDurationMs);

        // A shell launched by the UI handoff inherits the fresh capability snapshot and avoids
        // repeating the full hardware probe; a cold or manual --shell still probes normally.
        bool capabilitiesReused = reuseCapabilities && _hardware.TryLoadCapabilitySnapshot();
        if (capabilitiesReused)
        {
            AppEnvironment.Log("Shell hardware capabilities reused from runtime snapshot");
        }
        else
        {
            try { _hardware.InitializeAsync().GetAwaiter().GetResult(); }
            catch (Exception ex) { AppEnvironment.Log("Shell hardware initialization failed", ex); }
        }
        var caps = _hardware.Capabilities;
        bool supportedHardware = false;
        bool replayProfile = false;
        bool sameHardware = false;
        if (!AppEnvironment.IsSafeMode)
        {
            var report = HardwareEnvironment.Evaluate(caps, settings.LastHardwareModel, settings.LastHardwareBoard, settings.LastHardwareAcpi);
            supportedHardware = caps.IsClevoPlatform &&
                (caps.HasDchu || caps.HasLegacyClevoWmi || caps.HasLegacyClevoEc) && report.AcpiComplete;
            replayProfile = supportedHardware && caps.CanMigrateHardwareSettings;
            sameHardware = report.HadPreviousSnapshot && !report.ModelChanged && !report.BoardChanged &&
                report.CurrentAcpiIds.SequenceEqual(report.PreviousAcpiIds, StringComparer.OrdinalIgnoreCase);
        }

        if (!AppEnvironment.IsSafeMode && settings.CcShieldEnabled && supportedHardware)
        {
            try
            {
                _ccGuard = new CcShieldGuard(new CcCleanupService(), _settings);
                _ccGuard.Start();
            }
            catch (Exception ex) { AppEnvironment.Log("Shell CC guard failed", ex); }
        }

        _fan = new FanController(_hardware, _settings);
        _fan.ActiveChanged += (_, _) => { RefreshTrayStatus(force: true); };
        _hardware.FanAutoRestoreStateChanged += (_, _) => { RefreshTrayStatus(force: true); };

        if (!AppEnvironment.IsSafeMode && caps.HasFanControl)
        {
            _hardware.ConfirmTakeover = ConfirmCooling;
            if (replayProfile || _settings.Current.ActiveFanControl)
            {
                try
                {
                    if (!TryStartCooling(initializeFans: false, sameHardware)) AppEnvironment.Log("Shell fan takeover not confirmed");
                }
                catch (Exception ex) { AppEnvironment.Log("Shell fan takeover failed", ex); }
            }
        }

        _lastAirplaneState = AppEnvironment.IsSafeMode ? false : _hardware.ReadAirplaneMode();
        SystemEventService.EnsureStarted();
        SystemEventService.PowerModeChanged += OnSystemPowerModeChanged;
        SystemEventService.DisplaySettingsChanged += OnDisplaySettingsChanged;
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        _settings.SettingsChanged += OnSettingsChanged;
        ApplySavedBlueLight();
        _fnHotkeys.HotkeyReceived += OnFnHotkey;

        if (!AppEnvironment.IsSafeMode)
        {
            _updates = new UpdateService();
            _updatesScheduler = new UpdateCheckScheduler(_updates, _settings);
            _updatesScheduler.Checked += OnUpdateChecked;
            _updatesScheduler.Start();
        }

        _trayTimer = new System.Threading.Timer(_ => PollCoreTray(), null, Timeout.Infinite, Timeout.Infinite);
        _trayTimer.Change(0, TelemetryCadence.TrayIntervalMs);

        _uiReady = ShellProcess.CreateUiReadyEvent();
        _uiReadyWait = ThreadPool.RegisterWaitForSingleObject(_uiReady, (_, timedOut) =>
        {
            if (!timedOut) HandOffToUi();
        }, null, Timeout.Infinite, executeOnlyOnce: true);
        ShellProcess.SignalShellReady();

        _exitSignal.Wait();
        return 0;
    }

    private void OnUpdateChecked(object? sender, UpdateCheckResult result)
    {
        if (!result.Success || !result.UpdateAvailable || string.IsNullOrWhiteSpace(result.LatestVersion)) return;
        string latest = result.LatestVersion!;
        var settings = _settings.Current;
        if (string.Equals(settings.LastNotifiedUpdateVersion, latest, StringComparison.OrdinalIgnoreCase)) return;
        if (!_settings.Update(s => s.LastNotifiedUpdateVersion = latest))
            AppEnvironment.Log("Shell could not save update notification acknowledgement");
        _ui.ShowBalloon(LocalizationService.Instance["Update.TrayTitle"],
            string.Format(LocalizationService.Instance["Update.TrayMessage"], latest));
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => RefreshTrayStatus(force: true);

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        var settings = _settings.Current;
        _ui.ConfigureOsd(settings.OsdEnabled, settings.OsdOpacity, settings.OsdDurationMs);
        RefreshTrayStatus(force: true);
    }

    /// <summary>
    /// Polls the read-only background tray snapshot owned by the core service. The shell no
    /// longer instantiates TelemetryService or runs hardware polling loops of its own.
    /// </summary>
    private void PollCoreTray()
    {
        if (_disposed || _exitRequested) return;
        try
        {
            var loc = LocalizationService.Instance;
            var settings = _settings.Current;
            if (!settings.TrayStatusEnabled)
            {
                _ui.SetTrayText(TrayTitle, string.Empty);
                return;
            }
            if (!CoreTrayStatus.TryRead(_hardware, out var power, out var fan, out var snapshot))
            {
                lock (_trayGate)
                {
                    snapshot = _traySnapshot;
                    power = _trayPower;
                    fan = _trayFan;
                }
            }
            else
            {
                lock (_trayGate)
                {
                    _trayPower = power;
                    _trayFan = fan;
                    _traySnapshot = snapshot;
                }
            }
            long now = Environment.TickCount64;
            if (now >= _nextModeReadMs)
            {
                _nextModeReadMs = now + TelemetryCadence.TrayModeRefreshMs;
                var modes = _hardware.Capabilities.CanSwitchPowerMode
                    ? _hardware.GetAvailablePowerModes().Select(m => (m, loc[$"Mode.{m}"])).ToList()
                    : new List<(PowerMode, string)>();
                _ui.SetPowerModes(modes, power);
            }
            _ui.SetTrayText(TrayTitle,
                snapshot is null ? string.Empty : TrayStatusFormatter.BuildStatus(power, fan, snapshot));
        }
        catch (Exception ex) { AppEnvironment.Log("Shell tray status failed", ex); }
    }

    private void RefreshTrayStatus(bool force)
    {
        _ = force;
        if (_disposed) return;
        try { _trayTimer?.Change(0, TelemetryCadence.TrayIntervalMs); } catch { }
    }

    private void OpenUi()
    {
        if (_exitRequested) return;
        try
        {
            string exe = Path.Combine(AppEnvironment.BaseDirectory, "ClevoOpenControl.exe");
            if (!File.Exists(exe)) return;
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = "--show " + ShellProcess.ReuseCapabilitiesSwitch,
                WorkingDirectory = AppEnvironment.BaseDirectory,
                UseShellExecute = false,
            });
        }
        catch (Exception ex) { AppEnvironment.Log("Shell failed to open UI", ex); }
    }

    private void HandOffToUi()
    {
        if (_exitRequested) return;
        _exitRequested = true;
        ShellProcess.ResetShellReady();
        try { _uiReadyWait?.Unregister(null); } catch { }
        try { _fnHotkeys.Dispose(); } catch { }
        try { _fan?.Dispose(restoreFirmwareAuto: false); } catch { }
        try { _trayTimer?.Dispose(); } catch { }
        try { _ccGuard?.Dispose(); } catch { }
        try { _updatesScheduler?.Dispose(); } catch { }
        try { _hardware.Dispose(restoreFanAuto: false); } catch { }
        try { _ui.Dispose(); } catch { }
        ReleaseMutex();
        _exitSignal.Set();
        Environment.Exit(0);
    }

    private void ExitApplication(bool keepFanControl = false)
    {
        if (_exitRequested) return;
        _exitRequested = true;
        ShellProcess.ResetShellReady();
        try { SystemEventService.PowerModeChanged -= OnSystemPowerModeChanged; } catch { }
        try { SystemEventService.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { }
        try { LocalizationService.Instance.LanguageChanged -= OnLanguageChanged; } catch { }
        try { _settings.SettingsChanged -= OnSettingsChanged; } catch { }
        try { _updatesScheduler?.Dispose(); } catch { }
        try { _fnHotkeys.Dispose(); } catch { }
        try { _ccGuard?.Dispose(); } catch { }
        bool keepFan;
        lock (_suspendGate)
        {
            _powerGeneration++;
            keepFan = FanHandoffService.MayRetain(keepFanControl && !AppEnvironment.IsSafeMode,
                _hardware.HasManualFanOverride, _hardware.FanAutoRestorePending, FanHandoffService.ScheduleRestore);
            try { _fan?.Dispose(restoreFirmwareAuto: !keepFan); } catch { }
        }
        try { _ui.Dispose(); } catch { }
        try { _trayTimer?.Dispose(); } catch { }
        try { _hardware.Dispose(restoreFanAuto: !keepFan); } catch { }
        ShellProcess.DeleteWindowState();
        try { CoreServiceClient.Shutdown(); } catch { }
        ReleaseMutex();
        _exitSignal.Set();
        Environment.Exit(0);
    }

    private void ReleaseMutex()
    {
        try { _mutex?.ReleaseMutex(); } catch { }
        try { _mutex?.Dispose(); } catch { }
    }

    private bool ConfirmCooling(Func<bool> start)
    {
        lock (_suspendGate)
        {
            if (_exitRequested || _suspended) return false;
            bool started = false;
            bool ok = FanHandoffService.Complete(() => started = start());
            if (started && !ok && _hardware.HasManualFanOverride)
            {
                _fan?.TryDeactivate();
                if (_hardware.HasManualFanOverride) _hardware.RestoreFirmwareFanAuto();
            }
            return ok;
        }
    }

    private bool TryStartCooling(bool initializeFans, bool sameHardware)
    {
        lock (_suspendGate)
        {
            var hw = _hardware;
            if (_exitRequested || _suspended) return false;
            if (initializeFans)
            {
                return ConfirmCooling(() =>
                {
                    if (!hw.TryGetPowerMode(out var profile) || !hw.ClearFanEnhancements()) return false;
                    var result = hw.ChangeFanMode(profile, FanMode.Auto);
                    return result is (FanModeResult.Applied or FanModeResult.HandedBack) &&
                        !hw.HasManualFanOverride && !hw.FanAutoRestorePending;
                });
            }
            if (!hw.TryReadLiveFanMode(out var mode))
            {
                if (!sameHardware || !AppEnvironment.IsInstalledCopy || !hw.FanLayout.CanSchedule ||
                    !hw.TryGetPowerMode(out var current) || !hw.CanResumeSoftwareCurve(current)) return false;
                return _fan!.TryResumeSoftwareCurve(current,
                    () => TryGetFanCurvesForMode(current, out var curves) ? curves : null) &&
                    hw.HasManualFanOverride && !hw.FanAutoRestorePending;
            }
            if (mode != FanMode.Custom) return ConfirmCooling(() => hw.SetFanMode(mode) && !hw.FanAutoRestorePending);
            if (hw.FanLayout.IsIncomplete || !hw.TryGetPowerMode(out var power) ||
                !ApplyCustomFanCurvesForMode(power)) return false;
            if (!hw.FanLayout.CanSchedule || !_settings.Current.ActiveFanControl)
                return ConfirmCooling(hw.RestoreFirmwareFanAuto);
            return TrySyncFanController(mode) && hw.HasManualFanOverride && !hw.FanAutoRestorePending;
        }
    }

    private FanModeResult ChangeFanModeSimple(PowerMode expectedPower, FanMode requested)
    {
        var hw = _hardware;
        if (!hw.TryGetPowerMode(out var power) || power != expectedPower) return FanModeResult.ProfileChanged;
        if (!HardwareService.IsFanModeAllowed(power, requested)) return FanModeResult.Rejected;
        if (_fan is { IsActive: true } controller && !controller.TryDeactivate()) return FanModeResult.RestorePending;
        if (!hw.ClearFanEnhancements()) return FanModeResult.Rejected;
        var result = hw.ChangeFanMode(power, requested);
        if (result is FanModeResult.Applied or FanModeResult.HandedBack or FanModeResult.Unconfirmed)
            Volatile.Write(ref _pendingCustom, -1);
        if (hw.FanAutoRestorePending) result = FanModeResult.RestorePending;
        AppEnvironment.Log($"Shell fan change: power={expectedPower}, requested={requested}, result={result}, active={_fan?.IsActive == true}, manual={hw.HasManualFanOverride}");
        return result;
    }

    private Dictionary<int, FanCurve> GetFanCurvesForMode(AppSettings settings, PowerMode powerMode) =>
        settings.SnapshotFanCurves(powerMode, _hardware.FanLayout);

    private bool CanUseFanProfile(PowerMode mode)
    {
        var layout = _hardware.FanLayout;
        return layout.CurveMask != 0 && _settings.Read(s => s.MissingFanCurves(mode, layout) == 0);
    }

    private bool TryGetFanCurvesForMode(PowerMode mode, out Dictionary<int, FanCurve> curves)
    {
        var layout = _hardware.FanLayout;
        curves = _settings.Read(s => GetFanCurvesForMode(s, mode));
        if (curves.Count == 0) return false;
        if (!layout.IsLegacy) return true;
        var live = _hardware.ReadFanCurves();
        foreach (int slot in FanLayout.Slots(layout.FirmwareMask))
        {
            if (live is null || !live.TryGetValue(slot, out var current) || !curves.TryGetValue(slot, out var saved))
            {
                curves.Clear();
                return false;
            }
            curves[slot] = saved.WithLegacyEndpoints(current) ?? current;
        }
        return true;
    }

    private bool TrySyncFanController(FanMode fanMode)
    {
        if (fanMode != FanMode.Custom) Volatile.Write(ref _pendingCustom, -1);
        if (AppEnvironment.IsSafeMode) return true;
        var controller = _fan;
        if (fanMode != FanMode.Custom || !_hardware.FanLayout.CanSchedule || !_settings.Current.ActiveFanControl)
            return controller?.TryDeactivate() != false;
        if (controller is null) return false;
        if (_hardware.TryGetPowerMode(out var power) && _hardware.TryReadLiveFanMode(out var liveMode) &&
            liveMode == FanMode.Custom && TryGetFanCurvesForMode(power, out var curves))
            return controller.TryActivate(curves, power);
        if (!controller.TryDeactivate()) AppEnvironment.Log("Shell failed to release fan control after an unreadable mode or curve");
        return false;
    }

    private bool ApplyCustomFanCurvesForMode(PowerMode mode)
    {
        if (!_hardware.TryGetPowerMode(out var power) || power != mode ||
            !_hardware.TryReadLiveFanMode(out var fanMode) || fanMode != FanMode.Custom) return false;
        if (!CanUseFanProfile(mode)) return false;
        if (_hardware.FanLayout.IsSoftwareOnly) return true;
        if (TryGetFanCurvesForMode(mode, out var curves) && _hardware.TryWriteFanCurves(curves, out _, mode))
        {
            Volatile.Write(ref _pendingCustom, -1);
            return true;
        }
        Volatile.Write(ref _pendingCustom, (int)mode);
        AppEnvironment.Log($"Shell fan curve apply failed for power mode {mode}");
        return false;
    }

    private async Task ApplyModeFromTrayAsync(PowerMode mode)
    {
        bool ok = false;
        try
        {
            var hardware = _hardware;
            ok = await Task.Run(() => hardware.Capabilities.CanSwitchPowerMode &&
                hardware.GetAvailablePowerModes().Contains(mode) &&
                _fan?.TryDeactivate() != false &&
                hardware.SetPowerModeWithLinkedFan(mode, out var fan) && TrySyncFanController(fan));
        }
        catch (Exception ex) { AppEnvironment.Log("Shell tray power mode change failed", ex); }
        if (!ok || _exitRequested) return;
        bool saved = _settings.Update(s => s.LastPowerMode = mode);
        _ui.ShowOsd(LocalizationService.Instance["Controls.PowerMode"],
            LocalizationService.Instance[saved ? $"Mode.{mode}" : "Common.PreferenceNotSaved"], ShellOsdGlyph.Power, false);
        RefreshTrayStatus(force: true);
    }

    private void OnFnHotkey(object? sender, FnHotkeyEventArgs e)
    {
        if (_exitRequested) return;
        _ = HandleFnHotkeyAsync(e);
    }

    private ShellOsdGlyph GlyphFor(string key) => key switch
    {
        "Power" => ShellOsdGlyph.Power,
        "Fan" => ShellOsdGlyph.PulseSquare,
        "Lighting" => ShellOsdGlyph.Color,
        "Lock" => ShellOsdGlyph.Lock,
        "Touchpad" => ShellOsdGlyph.Touchpad,
        "Camera" => ShellOsdGlyph.Camera,
        "Info" => ShellOsdGlyph.Info,
        "Brightness" => ShellOsdGlyph.Brightness,
        _ => ShellOsdGlyph.None,
    };

    private void ShowOsd(string title, string subtitle, string glyph, bool disabled = false) =>
        _ui.ShowOsd(title, subtitle, GlyphFor(glyph), disabled);

    private async Task HandleFnHotkeyAsync(FnHotkeyEventArgs e)
    {
        var loc = LocalizationService.Instance;
        try
        {
            switch (e.Code)
            {
                case 89: // F3 performance cycle
                {
                    if ((DateTime.UtcNow - _lastModeCycleUtc).TotalSeconds < 3.0) return;
                    _lastModeCycleUtc = DateTime.UtcNow;
                    PowerMode mode = default;
                    bool ok = await Task.Run(() => _hardware.Capabilities.CanSwitchPowerMode &&
                        _fan?.TryDeactivate() != false &&
                        _hardware.CyclePowerMode(out mode) &&
                        _hardware.TryGetPowerMode(out var actual) && actual == mode);
                    if (!ok)
                    {
                        AppEnvironment.Log("Fn F3: power mode change was not confirmed");
                        return;
                    }
                    Volatile.Write(ref _pendingCustom, -1);
                    bool saved = _settings.Update(s => s.LastPowerMode = mode);
                    ShowOsd(loc["Controls.PowerMode"], loc[saved ? $"Mode.{mode}" : "Common.PreferenceNotSaved"], "Power");
                    RefreshTrayStatus(force: true);
                    break;
                }
                case 133:
                case 134: // F11 airplane mode
                {
                    if (_hardware.Capabilities.AirplaneHotkeyDisabled) break;
                    bool before = _lastAirplaneState ?? _hardware.ReadAirplaneMode();
                    await Task.Delay(TelemetryCadence.HotkeyAirplaneSettleMs);
                    bool enabled;
                    bool current = _hardware.ReadAirplaneMode();
                    if (current != before)
                    {
                        enabled = current;
                    }
                    else
                    {
                        bool toggled = false;
                        bool ok = await Task.Run(() => _hardware.ToggleAirplaneMode(out toggled));
                        if (!ok) break;
                        enabled = toggled;
                    }
                    _lastAirplaneState = enabled;
                    break;
                }
                case 93: // F9 touchpad
                {
                    if ((DateTime.UtcNow - _lastTouchpadUtc).TotalMilliseconds < 350) return;
                    _lastTouchpadUtc = DateTime.UtcNow;
                    bool enabled = false;
                    bool ok = await Task.Run(() => _hardware.ToggleTouchpad(out enabled));
                    if (ok) ShowOsd(loc["Osd.Touchpad"], loc[enabled ? "Osd.TouchpadOn" : "Osd.TouchpadOff"], "Touchpad", !enabled);
                    else AppEnvironment.Log($"Fn F9: touchpad toggle failed (enabled={enabled})");
                    break;
                }
                case 252:
                case 253: // explicit touchpad off/on
                {
                    if ((DateTime.UtcNow - _lastTouchpadUtc).TotalMilliseconds < 350) return;
                    _lastTouchpadUtc = DateTime.UtcNow;
                    bool enabled = e.Code == 253;
                    bool ok = await Task.Run(() => _hardware.SetTouchpad(enabled));
                    if (ok) ShowOsd(loc["Osd.Touchpad"], loc[enabled ? "Osd.TouchpadOn" : "Osd.TouchpadOff"], "Touchpad", !enabled);
                    else AppEnvironment.Log($"Fn F9: touchpad set failed (enabled={enabled})");
                    break;
                }
                case 246:
                case 247: // camera off/on
                {
                    if (!_hardware.Capabilities.HasCameraControl) break;
                    bool enabled = e.Code == 247;
                    bool ok = await Task.Run(() => _hardware.SetCamera(enabled));
                    if (!ok) { AppEnvironment.Log($"Fn camera {e.Code}: set failed"); break; }
                    ShowOsd(loc["Osd.Camera"], loc[enabled ? "Osd.CameraOn" : "Osd.CameraOff"], "Camera", !enabled);
                    break;
                }
                case 143:
                case 112: // fan maximum / automatic
                {
                    if (!_hardware.Capabilities.HasFanControl || _suspended) break;
                    if ((DateTime.UtcNow - _lastFanHotkeyUtc).TotalMilliseconds < 1500) return;
                    _lastFanHotkeyUtc = DateTime.UtcNow;
                    FanMode target = e.Code == 143 ? FanMode.Max : FanMode.Auto;
                    FanModeResult result = FanModeResult.Rejected;
                    bool ok = await Task.Run(() =>
                    {
                        if (!_hardware.TryGetPowerMode(out var power)) return false;
                        result = ChangeFanModeSimple(power, target);
                        return result is FanModeResult.Applied or FanModeResult.HandedBack or
                            FanModeResult.SoftwareControl or FanModeResult.Unconfirmed;
                    });
                    if (!ok) { AppEnvironment.Log($"Fn fan key {e.Code}: {result}"); break; }
                    if (result is FanModeResult.Applied or FanModeResult.HandedBack or FanModeResult.SoftwareControl)
                        ShowOsd(loc["Controls.FanMode"], loc[$"FanMode.{target}"], "Fan");
                    RefreshTrayStatus(force: true);
                    break;
                }
                case 38: // F6 mute
                    _hardware.SendMediaKey(0xAD);
                    break;
                case 37: // Fn lock
                {
                    var (winLock, swap, fnLock) = _hardware.ReadKeyboardSettings();
                    bool target = !fnLock;
                    bool ok = await Task.Run(() => _hardware.WriteKeyboardSettings(winLock, swap, target));
                    if (ok) ShowOsd(loc["Osd.FnLock"], loc[target ? "Osd.Locked" : "Osd.Unlocked"], "Lock", !target);
                    break;
                }
                case 32:
                case 129:
                case 33:
                case 130:
                {
                    int delta = e.Code is 32 or 129 ? -1 : 1;
                    int level = 0;
                    bool notSaved = false;
                    bool ok = await Task.Run(() => _hardware.TryAdjustKeyboardBrightness(delta, out level, out notSaved));
                    if (notSaved) ShowOsd(loc["Osd.KeyboardLight"], loc["Common.PreferenceNotSaved"], "Lighting");
                    if (ok) ShowOsd(loc["Osd.KeyboardLight"], $"{level}", "Lighting");
                    break;
                }
                case 63:
                case 159:
                {
                    int level = 0;
                    bool notSaved = false;
                    bool ok = await Task.Run(() => _hardware.TryToggleKeyboardBrightness(out level, out notSaved));
                    if (notSaved) ShowOsd(loc["Osd.KeyboardLight"], loc["Common.PreferenceNotSaved"], "Lighting");
                    if (ok) ShowOsd(loc["Osd.KeyboardLight"], $"{level}", "Lighting");
                    break;
                }
                case 138:
                {
                    int level = 0;
                    bool notSaved = false;
                    bool ok = await Task.Run(() => _hardware.SyncKeyboardBrightness(out level, out notSaved));
                    if (notSaved) ShowOsd(loc["Osd.KeyboardLight"], loc["Common.PreferenceNotSaved"], "Lighting");
                    if (ok) ShowOsd(loc["Osd.KeyboardLight"], $"{level}", "Lighting");
                    break;
                }
                case 78:
                case 79:
                    break;
                case 131:
                case 149:
                    OpenUi();
                    break;
                case 215:
                case 250:
                case 251:
                    break;
                default:
                    AppEnvironment.LogOnce($"shell-fn-unhandled-{e.Raw}", $"Fn hotkey: unhandled Arg001^{e.Raw} (logged once)");
                    break;
            }
        }
        catch (Exception ex) { AppEnvironment.Log($"Shell Fn hotkey {e.Code} failed", ex); }
    }

    private void OnSystemPowerModeChanged(object? sender, bool resume)
    {
        if (AppEnvironment.IsSafeMode || _exitRequested) return;
        lock (_suspendGate)
        {
            if (_exitRequested) return;
            DchuProtocol.InvalidateSamples();
            var hw = _hardware;
            if (!resume)
            {
                if (_suspended) return;
                _suspended = true;
                hw.CancelSoftwareCurve();
                _powerGeneration++;
                _acceptedBeforeSuspend = hw.AcceptedPowerMode;
                _powerModeBeforeSuspend = null;
                _fanModeBeforeSuspend = null;
                _fanControllerWasActiveBeforeSuspend = _fan?.IsActive == true;
                try
                {
                    if (hw.Capabilities.HasPowerModes && hw.TryGetPowerMode(out var power)) _powerModeBeforeSuspend = power;
                    if (hw.Capabilities.HasFanControl && hw.TryReadLiveFanMode(out var fan)) _fanModeBeforeSuspend = fan;
                }
                catch (Exception ex) { AppEnvironment.Log("Shell suspend state capture failed", ex); }
                try
                {
                    _fan?.TryDeactivate();
                    if ((hw.HasManualFanOverride || hw.FanAutoRestorePending) && !hw.RestoreFirmwareFanAuto())
                        AppEnvironment.Log("Shell suspend: fan release still pending");
                }
                catch (Exception ex) { AppEnvironment.Log("Shell suspend fan release failed", ex); }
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
                lock (_suspendGate)
                {
                    if (_exitRequested || generation != _powerGeneration) return;
                    if (!CoreServiceClient.IsActive)
                    {
                        try { _fnHotkeys.Restart(); } catch { }
                    }
                    try { RestoreStateAfterResume(savedPower, accepted, savedFan, controllerWasActive); }
                    catch (Exception ex) { AppEnvironment.Log("Shell resume state restore failed", ex); }
                }
            });
        }
        ApplySavedBlueLight();
        RefreshTrayStatus(force: true);
    }

    private void RestoreStateAfterResume(PowerMode? savedPower, PowerMode? accepted, FanMode? savedFan, bool wasActive)
    {
        var hw = _hardware;
        if (hw.FanAutoRestorePending && !hw.RestoreFirmwareFanAuto()) return;
        if (savedPower is PowerMode power && hw.Capabilities.HasPowerModes)
        {
            if (!hw.TryGetPowerMode(out var current) || !hw.GetAvailablePowerModes().Contains(power)) return;
            if (current != power)
            {
                if (accepted != power || hw.AcceptedPowerMode != accepted) return;
                if (!hw.SetPowerMode(power) || !hw.TryGetPowerMode(out current) || current != power)
                {
                    AppEnvironment.Log($"Shell resume power mode restore failed: {power}");
                    return;
                }
                if (!_settings.Update(s => s.LastPowerMode = power))
                    AppEnvironment.Log("Could not save the restored power mode");
            }
        }
        if (_exitRequested || !hw.Capabilities.HasFanControl) return;
        if (!hw.TryReadLiveFanMode(out var currentFan))
        {
            if (hw.TryGetPowerMode(out var softwarePower) && hw.CanResumeSoftwareCurve(softwarePower) && _fan is { } controller)
                controller.TryResumeSoftwareCurve(softwarePower,
                    () => TryGetFanCurvesForMode(softwarePower, out var curves) ? curves : null);
            return;
        }
        if (savedFan is not FanMode fan) return;
        if (fan == FanMode.Custom)
        {
            if (savedPower is not PowerMode profile || !CanUseFanProfile(profile) ||
                !hw.TryGetPowerMode(out var actual) || actual != profile) return;
            bool reset = currentFan != FanMode.Custom;
            if (reset && !hw.SetFanMode(FanMode.Custom)) return;
            if ((reset && !ApplyCustomFanCurvesForMode(profile)) ||
                ((reset || wasActive) && !TrySyncFanController(fan)))
            {
                AppEnvironment.Log("Shell custom cooling restore failed after resume");
                hw.RestoreFirmwareFanAutoIfCustom();
            }
            return;
        }
        if ((fan is FanMode.Max or FanMode.MaxQ || currentFan != fan) && !ConfirmCooling(() => hw.SetFanMode(fan)))
            AppEnvironment.Log($"Shell resume fan mode restore failed: {fan}");
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (AppEnvironment.IsSafeMode) return;
        ApplySavedBlueLight();
    }

    private void ApplySavedBlueLight()
    {
        if (AppEnvironment.IsSafeMode) return;
        try
        {
            double level = _settings.Current.BlueLightLevel;
            if (level > 0) _hardware.Os.TrySetBlueLightPercent(level);
        }
        catch (Exception ex) { AppEnvironment.Log("Shell blue light reapply failed", ex); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _uiReadyWait?.Unregister(null); } catch { }
        try { _uiReady?.Dispose(); } catch { }
        try { _ui.Dispose(); } catch { }
        try { _fnHotkeys.Dispose(); } catch { }
        try { _fan?.Dispose(); } catch { }
        try { _trayTimer?.Dispose(); } catch { }
        try { _ccGuard?.Dispose(); } catch { }
        try { _updatesScheduler?.Dispose(); } catch { }
        ReleaseMutex();
    }

}
