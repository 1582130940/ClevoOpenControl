// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Services;

/// <summary>
/// Builds the multi-line tray icon tooltip: current power/fan mode, CPU/GPU temperature and
/// power, and fan speed. While the main window is visible it follows the telemetry stream;
/// while hidden in the tray it refreshes a small subset of fast sensors (PawnIO MSR, EC
/// telemetry, NVML) so the tooltip stays current without starting the full polling pipeline.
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
    private bool _disposed;
    private int _busy;
    private DateTime _lastModeReadUtc = DateTime.MinValue;
    private PowerMode _powerMode = PowerMode.Entertainment;
    private FanMode _fanMode = FanMode.Auto;
    private TrayValues _values;

    private struct TrayValues
    {
        public double? CpuTempC;
        public double? CpuPowerW;
        public double? GpuTempC;
        public double? GpuPowerW;
        public int? CpuFanRpm;
        public int? GpuFanRpm;
        public int? SystemFanRpm;
    }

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
        ApplyEnabledState(forceRefresh: true);
    }

    /// <summary>Switches between live telemetry following (foreground) and lightweight tray polling.</summary>
    public void SetForeground(bool foreground)
    {
        if (_disposed) return;
        lock (_gate) _foreground = foreground;
        if (!_settings.Current.TrayStatusEnabled)
        {
            StopTimer();
            _tray?.SetStatus(string.Empty);
            return;
        }
        if (foreground)
        {
            StopTimer();
            UpdateFromSnapshot(_telemetry.Current);
            RefreshModes(force: true);
            Publish();
        }
        else
        {
            StartTimer();
        }
    }

    private void OnTelemetryUpdated(object? sender, TelemetrySnapshot snapshot)
    {
        if (_disposed || !_foreground || !_settings.Current.TrayStatusEnabled) return;
        UpdateFromSnapshot(snapshot);
        RefreshModes(force: false);
        Publish();
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        ApplyEnabledState(forceRefresh: false);
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_disposed || !_settings.Current.TrayStatusEnabled) return;
        Publish();
    }

    private void ApplyEnabledState(bool forceRefresh)
    {
        if (_disposed) return;
        bool enabled = _settings.Current.TrayStatusEnabled;
        if (!enabled)
        {
            StopTimer();
            _tray?.SetStatus(string.Empty);
            return;
        }
        bool foreground;
        lock (_gate) foreground = _foreground;
        if (foreground)
        {
            StopTimer();
            if (forceRefresh)
            {
                UpdateFromSnapshot(_telemetry.Current);
                RefreshModes(force: true);
            }
            Publish();
        }
        else
        {
            StartTimer();
        }
    }

    private void StartTimer()
    {
        if (_disposed) return;
        try { _timer.Change(1500, 5000); } catch { }
    }

    private void StopTimer()
    {
        try { _timer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
    }

    private void OnTimer()
    {
        if (_disposed || !_settings.Current.TrayStatusEnabled) return;
        bool foreground;
        lock (_gate) foreground = _foreground;
        if (foreground || AppEnvironment.IsSafeMode) return;
        if (Interlocked.Exchange(ref _busy, 1) != 0) return;
        try
        {
            var caps = _hardware.Capabilities;
            var values = PollFastSensors(caps);
            lock (_gate) _values = values;
            RefreshModes(force: true);
            Publish();
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Tray status refresh failed", ex);
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }
    }

    private TrayValues PollFastSensors(HardwareCapabilities caps)
    {
        FanStatus? fans = null;
        if (caps.HasFanControl)
        {
            try { fans = _hardware.GetFanStatus(); } catch { }
        }
        double? cpuTemp = null, cpuPower = null, gpuTemp = null, gpuPower = null;
        if (caps.HasCpuTemperature)
        {
            try { if (_hardware.TryReadCpuTemperature(out var value)) cpuTemp = value; } catch { }
        }
        if (caps.HasCpuPower)
        {
            try { if (_hardware.TryReadCpuPower(out var value)) cpuPower = value; } catch { }
        }
        if (!AppEnvironment.IsSafeMode && caps.HasNvidiaGpu)
        {
            bool awake = true;
            if (caps.HasDiscreteGpu)
            {
                try
                {
                    var state = _hardware.DiscreteGpu.GetDiscretePowerState();
                    awake = state is not (GpuPowerState.D3Sleep or GpuPowerState.Disabled);
                }
                catch { awake = false; }
            }
            if (awake && _hardware.Os.TryGetNvidiaTelemetry(out _, out _, out var temp, out var power,
                    out _, out _, out _, out _))
            {
                gpuTemp = temp;
                gpuPower = power;
            }
        }
        if (!gpuTemp.HasValue && caps.HasGpuTemperature && fans?.GpuTemperatureC is { } ecGpuTemp)
            gpuTemp = ecGpuTemp;
        return new TrayValues
        {
            CpuTempC = cpuTemp,
            CpuPowerW = cpuPower,
            GpuTempC = gpuTemp,
            GpuPowerW = gpuPower,
            CpuFanRpm = caps.HasCpuFan ? fans?.Fan1Rpm : null,
            GpuFanRpm = caps.HasGpuFan ? fans?.Fan2Rpm : null,
            SystemFanRpm = caps.HasSystemFan ? fans?.Fan4Rpm : null,
        };
    }

    private void UpdateFromSnapshot(TelemetrySnapshot snapshot)
    {
        var caps = _hardware.Capabilities;
        var values = new TrayValues
        {
            CpuTempC = snapshot.CpuTemperatureC,
            CpuPowerW = snapshot.CpuPowerW,
            GpuTempC = snapshot.GpuTemperatureC,
            GpuPowerW = snapshot.GpuPowerW,
            CpuFanRpm = caps.HasCpuFan ? snapshot.CpuFanRpm : null,
            GpuFanRpm = caps.HasGpuFan ? snapshot.GpuFanRpm : null,
            SystemFanRpm = caps.HasSystemFan ? snapshot.SystemFanRpm : null,
        };
        lock (_gate) _values = values;
    }

    private void RefreshModes(bool force)
    {
        var now = DateTime.UtcNow;
        PowerMode power;
        FanMode fan;
        lock (_gate)
        {
            if (!force && now - _lastModeReadUtc < TimeSpan.FromSeconds(3)) return;
            _lastModeReadUtc = now;
            power = _powerMode;
            fan = _fanMode;
        }
        try { power = _hardware.GetPowerMode(); } catch { }
        try { fan = _hardware.GetFanMode(); } catch { }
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
        PowerMode power;
        FanMode fan;
        TrayValues values;
        lock (_gate)
        {
            power = _powerMode;
            fan = _fanMode;
            values = _values;
        }
        tray.SetStatus(BuildStatus(power, fan, values));
    }

    private static string BuildStatus(PowerMode powerMode, FanMode fanMode, TrayValues values)
    {
        var loc = LocalizationService.Instance;
        var lines = new List<string>(3);
        lines.Add(string.Format(CultureInfo.CurrentCulture, loc["Tray.Status.State"],
            loc[$"Mode.{powerMode}"], loc[$"FanMode.{fanMode}"]));

        var environment = new List<string>(2);
        AddEnvironmentPart(environment, "CPU", values.CpuTempC, values.CpuPowerW);
        AddEnvironmentPart(environment, "GPU", values.GpuTempC, values.GpuPowerW);
        if (environment.Count > 0) lines.Add(string.Join("  ", environment));

        var fans = new List<int>(3);
        AddFan(fans, values.CpuFanRpm);
        AddFan(fans, values.GpuFanRpm);
        AddFan(fans, values.SystemFanRpm);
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
        if (!rpm.HasValue) return;
        int value = Math.Max(0, rpm.Value);
        if (!fans.Contains(value)) fans.Add(value);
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
