// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Services;

/// <summary>
/// Builds the multi-line tray icon tooltip. Follow the published telemetry snapshot in the
/// foreground and request just the fast sensors from the same service while hidden.
/// </summary>
public sealed class TrayStatusService : IDisposable
{
    private readonly HardwareService _hardware;
    private readonly TelemetryService _telemetry;
    private readonly SettingsService _settings;
    private readonly System.Threading.Timer _timer;
    private readonly object _gate = new();
    private TrayService? _tray;
    private bool _foreground;
    private volatile bool _disposed;
    private int _busy;
    private long _nextModeReadMs;
    private PowerMode? _powerMode;
    private FanMode? _fanMode;
    private TelemetrySnapshot? _snapshot;

    public TrayStatusService(HardwareService hardware, TelemetryService telemetry, SettingsService settings)
    {
        _hardware = hardware;
        _telemetry = telemetry;
        _settings = settings;
        _timer = new System.Threading.Timer(_ => OnTimer(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Attach(TrayService tray)
    {
        _tray = tray;
        _telemetry.Updated += OnTelemetryUpdated;
        _settings.SettingsChanged += OnSettingsChanged;
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        ApplyEnabledState();
    }

    /// <summary>Switches between live telemetry following (foreground) and lightweight tray polling.</summary>
    public void SetForeground(bool foreground)
    {
        if (_disposed) return;
        lock (_gate)
        {
            // Current may predate a long pause. Wait for the first fresh poll instead of
            // restoring GPU data from before the window was minimized.
            if (_foreground != foreground) _snapshot = null;
            _foreground = foreground;
        }
        ApplyEnabledState();
    }

    private void OnTelemetryUpdated(object? sender, TelemetrySnapshot snapshot)
    {
        if (_disposed || !_settings.Current.TrayStatusEnabled) return;
        lock (_gate)
        {
            if (!_foreground) return;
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
        bool foreground;
        lock (_gate)
        {
            foreground = _foreground;
            if (!enabled) _snapshot = null;
        }
        try
        {
            if (enabled && !foreground) _timer.Change(1500, 5000);
            else _timer.Change(Timeout.Infinite, Timeout.Infinite);
        }
        catch (ObjectDisposedException) { }
        Publish();
    }

    private void OnTimer()
    {
        if (_disposed || !_settings.Current.TrayStatusEnabled || AppEnvironment.IsSafeMode) return;
        lock (_gate) { if (_foreground) return; }
        if (Interlocked.Exchange(ref _busy, 1) != 0) return;
        try
        {
            var snapshot = _telemetry.ReadTraySnapshot();
            if (snapshot is null) return;
            lock (_gate)
            {
                // A full foreground poll may already have superseded this in-flight tray read.
                if (_foreground || _disposed || !_settings.Current.TrayStatusEnabled) return;
                _snapshot = snapshot;
            }
            RefreshModes(force: true);
            Publish();
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Tray status refresh failed", ex);
            lock (_gate)
            {
                if (_foreground || _disposed) return;
                _snapshot = null;
            }
            _tray?.SetStatus(string.Empty);
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }
    }

    private void RefreshModes(bool force)
    {
        lock (_gate)
        {
            if (!force && Environment.TickCount64 < _nextModeReadMs) return;
            _nextModeReadMs = Environment.TickCount64 + 3000;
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

    internal static string BuildStatus(PowerMode? powerMode, FanMode? fanMode, TelemetrySnapshot snapshot)
    {
        var loc = LocalizationService.Instance;
        var lines = new List<string>(3);
        lines.Add(string.Format(CultureInfo.CurrentCulture, loc["Tray.Status.State"],
            powerMode.HasValue ? loc[$"Mode.{powerMode}"] : loc["Common.Unknown"],
            fanMode.HasValue ? loc[$"FanMode.{fanMode}"] : loc["Common.Unknown"]));

        bool gpuAwake = snapshot.GpuPowerState is not (GpuPowerState.D3Sleep or GpuPowerState.Disabled);
        var environment = new List<string>(2);
        AddEnvironmentPart(environment, "CPU", snapshot.CpuTemperatureC, snapshot.CpuPowerW);
        if (gpuAwake) AddEnvironmentPart(environment, "GPU", snapshot.GpuTemperatureC, snapshot.GpuPowerW);
        if (environment.Count > 0) lines.Add(string.Join("  ", environment));

        var fans = new List<int>(3);
        AddFan(fans, snapshot.CpuFanRpm);
        if (gpuAwake) AddFan(fans, snapshot.GpuFanRpm);
        AddFan(fans, snapshot.SystemFanRpm);
        if (fans.Count > 0)
        {
            string fanText = string.Join(" / ", fans.Select(static rpm => rpm.ToString("0", CultureInfo.InvariantCulture)));
            lines.Add(string.Format(CultureInfo.CurrentCulture, loc["Tray.Status.Fan"], fanText));
        }
        return string.Join("\n", lines);
    }

    private static void AddEnvironmentPart(List<string> parts, string label, double? temperatureC, double? powerW)
    {
        if (!temperatureC.HasValue && !powerW.HasValue) return;
        var tokens = new List<string>(3) { label };
        if (temperatureC.HasValue) tokens.Add(FormatValue(temperatureC.Value) + "°C");
        if (powerW.HasValue) tokens.Add(FormatValue(powerW.Value) + "W");
        parts.Add(string.Join(" ", tokens));
    }

    private static void AddFan(List<int> fans, int? rpm)
    {
        if (rpm is >= 0) fans.Add(rpm.Value);
    }

    private static string FormatValue(double value) =>
        Math.Abs(value) >= 100 ? value.ToString("0", CultureInfo.InvariantCulture) : value.ToString("0.#", CultureInfo.InvariantCulture);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _timer.Dispose(); } catch { }
        // Wait briefly for an in-flight lightweight poll so it cannot touch hardware or the
        // tray window after their own disposal.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (Volatile.Read(ref _busy) != 0 && watch.ElapsedMilliseconds < 1000)
            Thread.Sleep(10);
        _tray = null;
        _telemetry.Updated -= OnTelemetryUpdated;
        _settings.SettingsChanged -= OnSettingsChanged;
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
    }
}
