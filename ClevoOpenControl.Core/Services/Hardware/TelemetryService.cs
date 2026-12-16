// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>Polls safe read-only telemetry on a background timer and publishes snapshots.</summary>
public sealed class TelemetryService : IDisposable
{
    private readonly HardwareService _hardware;
    private readonly System.Threading.Timer _timer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _lastBatteryPoll = DateTime.MinValue;
    private DateTime _lastFanPoll = DateTime.MinValue;
    private FanStatus _cachedFans = new();
    private bool _disposed;

    public TelemetrySnapshot Current { get; private set; } = new();
    public event EventHandler<TelemetrySnapshot>? Updated;
    /// <summary>When the main window is hidden/minimized, expensive polling is skipped.</summary>
    public bool Paused { get; set; }

    public TelemetryService(HardwareService hardware)
    {
        _hardware = hardware;
        SeedNames();
        _timer = new System.Threading.Timer(_ => _ = PollAsync(), null, 300, 2000);
    }

    private void SeedNames()
    {
        var c = _hardware.Capabilities;
        Current = new TelemetrySnapshot
        {
            CpuName = string.IsNullOrWhiteSpace(c.CpuName) ? _hardware.Os.GetCpuName() : c.CpuName,
            GpuName = string.IsNullOrWhiteSpace(c.GpuName) ? _hardware.Os.GetGpuName() : c.GpuName,
            NpuName = c.NpuName,
        };
    }

    public async Task PollOnceAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed || Paused) return;
            var os = _hardware.Os;
            var snap = Current;
            snap.Timestamp = DateTime.Now;

            snap.CpuUsagePercent = os.GetCpuUsagePercent();
            snap.CpuFrequencyMhz = os.GetCpuFrequencyMhz();

            var caps = _hardware.Capabilities;
            snap.CpuFanRpm = null;
            snap.GpuFanRpm = null;
            snap.SystemFanRpm = null;
            // Fan RPM comes from the EC telemetry package; throttle it so the EC is read at most every 3 s.
            if (caps.HasFanControl && (DateTime.UtcNow - _lastFanPoll).TotalMilliseconds >= 3000)
            {
                _lastFanPoll = DateTime.UtcNow;
                _cachedFans = _hardware.GetFanStatus();
            }
            if (caps.HasFanControl)
            {
                var fans = _cachedFans;
                if (caps.HasCpuFan) snap.CpuFanRpm = fans.Fan1Rpm;
                if (caps.HasGpuFan) snap.GpuFanRpm = fans.Fan2Rpm;
                if (caps.HasSystemFan) snap.SystemFanRpm = fans.Fan4Rpm;
            }

            if (_hardware.Capabilities.IsSafeMode)
            {
                ApplyMockTelemetry(snap);
            }
            else
            {
                // NVIDIA's read-only SMI interface gives temp/power/VRAM when present.
                double? gpuUsage = null, gpuClock = null, gpuTemp = null, gpuPower = null, gpuUsed = null, gpuTotal = null;
                if (os.TryGetNvidiaTelemetry(out gpuUsage, out gpuClock, out gpuTemp, out gpuPower, out gpuUsed, out gpuTotal))
                {
                    snap.GpuUsagePercent = gpuUsage;
                    snap.GpuClockMhz = gpuClock;
                    snap.GpuTemperatureC = gpuTemp;
                    snap.GpuPowerW = gpuPower;
                    snap.GpuMemoryUsedMb = gpuUsed;
                    snap.GpuMemoryTotalMb = gpuTotal;
                }
                else
                {
                    // Windows performance counters (Task Manager data source) as fallback.
                    try
                    {
                        var cat = new PerformanceCounterCategory("GPU Engine");
                        var instances = cat.GetInstanceNames();
                        double max = 0;
                        bool any = false;
                        foreach (var inst in instances)
                        {
                            try
                            {
                                using var pc = new PerformanceCounter("GPU Engine", "Utilization Percentage", inst, true);
                                var v = pc.NextValue();
                                if (v > max) max = v;
                                any = true;
                            }
                            catch { }
                        }
                        snap.GpuUsagePercent = any ? max : null;
                    }
                    catch { snap.GpuUsagePercent = null; }
                    snap.GpuMemoryTotalMb = os.GetGpuMemoryTotalMb(snap.GpuName);
                    snap.GpuMemoryUsedMb = os.TryGetPerfCounterSum("GPU Adapter Memory", "Dedicated Usage", isBytes: true) is { } bytes ? bytes / (1024.0 * 1024.0) : null;
                }

                // CPU temperature and package power are PawnIO-first (IntelMSR / RAPL).
                if (caps.HasCpuTemperature)
                    snap.CpuTemperatureC = _hardware.TryReadCpuTemperature(out var cpuTemp) ? cpuTemp : null;
                if (caps.HasCpuPower)
                    snap.CpuPowerW = _hardware.TryReadCpuPower(out var cpuPower) ? cpuPower : null;
                if (caps.HasGpuTemperature && snap.GpuTemperatureC is null && _cachedFans.GpuTemperatureC is { } ecGpuTemp)
                    snap.GpuTemperatureC = ecGpuTemp;
                if (!_hardware.Capabilities.HasDiscreteGpu)
                {
                    // Integrated-only systems share system memory and do not expose dGPU telemetry.
                    snap.GpuClockMhz = null;
                    snap.GpuPowerW = null;
                    snap.GpuMemoryUsedMb = null;
                    snap.GpuMemoryTotalMb = null;
                }
                if (caps.HasNpu) snap.NpuUsagePercent = os.TryGetNpuUsagePercent();
                if (caps.HasPchTemperature &&
                    _hardware.TryReadPchTemperature(out var pch, out var pchSource))
                {
                    snap.PchTemperatureC = pch;
                    snap.PchTemperatureSource = pchSource;
                }
                else
                {
                    snap.PchTemperatureC = null;
                    snap.PchTemperatureSource = null;
                }

                // Detailed battery WMI queries are comparatively expensive; refresh every 10 s.
                if ((DateTime.UtcNow - _lastBatteryPoll).TotalSeconds >= 10)
                {
                    _lastBatteryPoll = DateTime.UtcNow;
                    var battery = os.GetBatteryDetails();
                    if (battery is not null)
                    {
                        snap.BatteryPercent = battery.Percent;
                        snap.BatteryStatus = battery.StatusText;
                    }
                }
                snap.MemoryUsagePercent = os.GetMemoryUsagePercent();
                if (os.TryGetMemoryCapacity(out var memUsed, out var memTotal))
                {
                    snap.MemoryUsedGb = memUsed;
                    snap.MemoryTotalGb = memTotal;
                }
                var memInfo = os.GetMemoryHardwareInfo();
                if (memInfo is not null)
                {
                    snap.MemoryModuleCount = memInfo.Modules;
                    snap.MemorySlotCount = memInfo.Slots;
                    snap.MemoryType = memInfo.Type;
                    snap.MemorySpeedMts = memInfo.SpeedMts > 0 ? memInfo.SpeedMts : null;
                }
                snap.DiskUsagePercent = os.GetDiskUsagePercent("C:\\");
                if (os.TryGetDiskCapacity("C:\\", out var diskUsed, out var diskTotal))
                {
                    snap.DiskUsedGb = diskUsed;
                    snap.DiskTotalGb = diskTotal;
                }
                if (caps.HasDiskTemperature) snap.DiskTemperatureC = os.GetDiskTemperatureC();
                if (caps.HasMemoryTemperature)
                    snap.MemoryTemperatureC = _hardware.TryReadMemoryTemperature(out var memTemp, out _) ? memTemp : null;
            }

            Updated?.Invoke(this, snap);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void ApplyMockTelemetry(TelemetrySnapshot snap)
    {
        snap.CpuUsagePercent = 23.5;
        snap.CpuFrequencyMhz = 4680;
        snap.CpuTemperatureC = 54;
        snap.CpuPowerW = 42;
        snap.GpuUsagePercent = 17;
        snap.GpuClockMhz = 2100;
        snap.GpuTemperatureC = 46;
        snap.GpuPowerW = 28;
        snap.GpuMemoryUsedMb = 1536;
        snap.GpuMemoryTotalMb = 24576;
        snap.NpuUsagePercent = snap.NpuName is null ? null : 4.5;
        snap.PchTemperatureC = 45;
        snap.SystemFanRpm = null;
        snap.BatteryPercent = 69;
        snap.BatteryStatus = "OnAc";
        snap.MemoryUsagePercent = 38.4;
        snap.MemoryUsedGb = 12.3;
        snap.MemoryTotalGb = 32;
        snap.MemoryModuleCount = 2;
        snap.MemorySlotCount = 4;
        snap.MemoryType = "DDR5";
        snap.MemorySpeedMts = 4800;
        snap.MemoryTemperatureC = 43;
        snap.DiskUsagePercent = 61.2;
        snap.DiskUsedGb = 610.4;
        snap.DiskTotalGb = 1000;
        snap.DiskTemperatureC = 39;
    }

    private async Task PollAsync()
    {
        try { await PollOnceAsync().ConfigureAwait(false); }
        catch (Exception ex) { AppEnvironment.Log("Telemetry poll failed", ex); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Dispose();
        _gate.Dispose();
    }
}
