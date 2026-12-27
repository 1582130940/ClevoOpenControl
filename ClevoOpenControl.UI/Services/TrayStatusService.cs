// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Services;

/// <summary>
/// Builds the multi-line tray icon tooltip from the unified telemetry snapshot stream.
/// Foreground and hidden-window tray snapshots are published by TelemetryService; this
/// service consumes them and refreshes the low-frequency power/fan mode labels.
/// </summary>
public sealed class TrayStatusService : IDisposable
{
    private readonly HardwareService _hardware;
    private readonly TelemetryService _telemetry;
    private readonly SettingsService _settings;
    private readonly object _gate = new();
    private TrayService? _tray;
    private bool _foreground;
    private volatile bool _disposed;
    private long _nextModeReadMs;
    private PowerMode? _powerMode;
    private FanMode? _fanMode;
    private TelemetrySnapshot? _snapshot;

    public TrayStatusService(HardwareService hardware, TelemetryService telemetry, SettingsService settings)
    {
        _hardware = hardware;
        _telemetry = telemetry;
        _settings = settings;
    }

    public void Attach(TrayService tray)
    {
        _tray = tray;
        _telemetry.Updated += OnTelemetryUpdated;
        _settings.SettingsChanged += OnSettingsChanged;
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        ApplyEnabledState();
    }

    /// <summary>Switches between full foreground snapshots and lightweight hidden-window snapshots.</summary>
    public void SetForeground(bool foreground)
    {
        if (_disposed) return;
        lock (_gate)
        {
            // Current may predate a long pause. Wait for the first fresh snapshot instead of
            // restoring GPU data from before the window was minimized.
            if (_foreground != foreground) _snapshot = null;
            _foreground = foreground;
        }
        Publish();
    }

    private void OnTelemetryUpdated(object? sender, TelemetrySnapshot snapshot)
    {
        if (_disposed || !_settings.Current.TrayStatusEnabled) return;
        lock (_gate)
        {
            // Accept foreground snapshots while visible and background snapshots while hidden.
            if (_foreground == snapshot.IsBackground) return;
            _snapshot = snapshot;
        }
        RefreshModes(force: false);
        Publish();
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => ApplyEnabledState();

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_disposed || !_settings.Current.TrayStatusEnabled) return;
        Publish();
    }

    private void ApplyEnabledState()
    {
        if (_disposed) return;
        bool enabled = _settings.Current.TrayStatusEnabled;
        lock (_gate)
        {
            if (!enabled) _snapshot = null;
        }
        // TelemetryService owns hidden-window sampling so every consumer receives one event stream.
        _telemetry.BackgroundPolling = enabled;
        Publish();
    }

    private void RefreshModes(bool force)
    {
        lock (_gate)
        {
            if (!force && Environment.TickCount64 < _nextModeReadMs) return;
            _nextModeReadMs = Environment.TickCount64 + TelemetryCadence.TrayModeRefreshMs;
        }
        PowerMode? power = null;
        FanMode? fan = null;
        try
        {
            if (_hardware.Capabilities.CanSwitchPowerMode && _hardware.TryGetPowerMode(out var mode))
                power = mode;
        }
        catch { }
        try { if (_hardware.TryGetFanMode(out var mode, out bool savedOnly) && !savedOnly) fan = mode; } catch { }
        lock (_gate)
        {
            _powerMode = power;
            _fanMode = fan;
        }
    }

    private void Publish()
    {
        if (_disposed) return;
        var tray = _tray;
        if (tray is null) return;
        if (!_settings.Current.TrayStatusEnabled)
        {
            tray.SetStatus(string.Empty);
            return;
        }
        PowerMode? power;
        FanMode? fan;
        TelemetrySnapshot? snapshot;
        lock (_gate)
        {
            power = _powerMode;
            fan = _fanMode;
            snapshot = _snapshot;
        }
        tray.SetStatus(snapshot is null ? string.Empty : BuildStatus(power, fan, snapshot));
    }

    internal static string BuildStatus(PowerMode? powerMode, FanMode? fanMode, TelemetrySnapshot snapshot) =>
        TrayStatusFormatter.BuildStatus(powerMode, fanMode, snapshot);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _telemetry.BackgroundPolling = false;
        _tray = null;
        _telemetry.Updated -= OnTelemetryUpdated;
        _settings.SettingsChanged -= OnSettingsChanged;
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
    }
}
