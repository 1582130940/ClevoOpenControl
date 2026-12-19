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
    private readonly DgpuPowerService _dgpu = new();
    private LhmSensorService? _lhm;
    private int _intervalMs = 2000;
    private DateTime _lastBatteryPoll = DateTime.MinValue;
    private DateTime _lastFanPoll = DateTime.MinValue;
    private DateTime _lastLhmPoll = DateTime.MinValue;
    private DateTime _lhmPollNotBefore = DateTime.UtcNow.AddSeconds(5);
    private LhmGpuSample? _cachedLhmSample;
    private DateTime _lastNpuPoll = DateTime.MinValue;
    // The first GPU Engine counter query loads the Windows provider (~0.3-1 s CPU); the app
    // defers it briefly so opening the app or starting at logon stays quiet.
    private DateTime _npuPollNotBefore = DateTime.MinValue;
    private volatile bool _gpuSensorEnhancementEnabled = true;
    private FanStatus _cachedFans = new();
    private volatile bool _disposed;
    private volatile bool _paused;
    private int _timerPollActive;

    private TelemetrySnapshot _current = new();
    public TelemetrySnapshot Current => Volatile.Read(ref _current);
    /// <summary>True when no poll is currently using hardware providers (safe to dispose them).</summary>
    public bool IsIdle => _gate.CurrentCount != 0;
    public event EventHandler<TelemetrySnapshot>? Updated;
    /// <summary>When the main window is hidden/minimized, expensive polling is skipped.</summary>
    public bool Paused { get => _paused; set => _paused = value; }
    /// <summary>Use LibreHardwareMonitor as a fallback for GPU fields missing from vendor/OS interfaces.</summary>
    public bool GpuSensorEnhancementEnabled
    {
        get => _gpuSensorEnhancementEnabled;
        set => _gpuSensorEnhancementEnabled = value;
    }

    public TelemetryService(HardwareService hardware, int intervalMs = 2000, bool deferNpuSampling = false)
    {
        _hardware = hardware;
        _intervalMs = Math.Clamp(intervalMs, 500, 10000);
        if (deferNpuSampling) _npuPollNotBefore = DateTime.UtcNow.AddSeconds(8);
        SeedNames();
        _timer = new System.Threading.Timer(_ => _ = TimerPollAsync(), null, 300, _intervalMs);
    }

    /// <summary>Changes the telemetry polling interval at runtime (500..10000 ms).</summary>
    public void SetInterval(int intervalMs)
    {
        int value = Math.Clamp(intervalMs, 500, 10000);
        if (value == _intervalMs || _disposed) return;
        _intervalMs = value;
        try { _timer.Change(300, value); } catch { }
    }

    private void SeedNames()
    {
        var c = _hardware.Capabilities;
        Volatile.Write(ref _current, new TelemetrySnapshot
        {
            CpuName = string.IsNullOrWhiteSpace(c.CpuName) ? _hardware.Os.GetCpuName() : c.CpuName,
            GpuName = string.IsNullOrWhiteSpace(c.GpuName) ? _hardware.Os.GetGpuName() : c.GpuName,
            NpuName = c.NpuName,
        });
    }

    public async Task PollOnceAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed || Paused) return;
            var os = _hardware.Os;
            var caps = _hardware.Capabilities;
            // Work on a private copy and publish it in one reference swap so readers never
            // observe a half-updated snapshot.
            var snap = Clone(Current);
            snap.Timestamp = DateTime.Now;

            if (caps.IsSafeMode)
            {
                PollFanStatus(snap, caps);
                ApplyMockTelemetry(snap);
            }
            else
            {
                snap.CpuUsagePercent = os.GetCpuUsagePercent();
                snap.CpuFrequencyMhz = os.GetCpuFrequencyMhz();
                // Independent subsystems (GPU counters/vendor telemetry, EC/PawnIO hardware
                // sensors, WMI/disk/battery) have their own locks and caches, so poll them
                // concurrently instead of adding up their latencies serially.
                var gpuTask = Task.Run(() => PollGpu(snap, caps, os));
                var hardwareTask = Task.Run(() => PollHardware(snap, caps));
                var osTask = Task.Run(() => PollOs(snap, os, caps));
                await Task.WhenAll(gpuTask, hardwareTask, osTask).ConfigureAwait(false);
                bool gpuSleeping = gpuTask.Result;
                var memReadings = hardwareTask.Result;
                var memInfo = osTask.Result;

                if (!gpuSleeping && caps.HasGpuTemperature && snap.GpuTemperatureC is null &&
                    _cachedFans.GpuTemperatureC is { } ecGpuTemp)
                    snap.GpuTemperatureC = ecGpuTemp;

                var memoryModules = new List<MemoryModuleTelemetry>();
                var details = memInfo?.ModuleDetails ?? [];
                if (details.Count > 0)
                {
                    for (int i = 0; i < details.Count; i++)
                    {
                        memoryModules.Add(new MemoryModuleTelemetry
                        {
                            Locator = details[i].Locator,
                            BankLabel = details[i].BankLabel,
                            CapacityGb = details[i].CapacityGb,
                            SpeedMts = details[i].SpeedMts,
                            TemperatureC = memReadings.Count > 0 && i < memReadings.Count ? memReadings[i].TemperatureC : null,
                        });
                    }
                }
                else if (memReadings.Count > 0)
                {
                    for (int i = 0; i < memReadings.Count; i++)
                        memoryModules.Add(new MemoryModuleTelemetry { TemperatureC = memReadings[i].TemperatureC });
                }
                snap.MemoryModules = memoryModules;
                snap.MemoryTemperatureC = memReadings.Count > 0 ? memReadings.Max(r => r.TemperatureC) : null;
            }

            if (_disposed) return;
            Volatile.Write(ref _current, snap);
            Updated?.Invoke(this, snap);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void PollFanStatus(TelemetrySnapshot snap, HardwareCapabilities caps)
    {
        snap.CpuFanRpm = null;
        snap.GpuFanRpm = null;
        snap.SystemFanRpm = null;
        // Fan RPM comes from the EC telemetry package; throttle it so the EC is read at most every 5 s.
        if (caps.HasFanControl && (DateTime.UtcNow - _lastFanPoll).TotalMilliseconds >= 5000)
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
    }

    /// <summary>Polls GPU vendor/OS telemetry, LHM fallback and NPU usage. Returns true while asleep.</summary>
    private bool PollGpu(TelemetrySnapshot snap, HardwareCapabilities caps, OsHardwareProvider os)
    {
        // Query the dGPU power state without waking it (CfgMgr32 DEVPKEY_Device_PowerData).
        // While the dGPU is in D3 sleep or disabled, skip vendor telemetry and LHM GPU
        // polling so the telemetry timer never wakes a sleeping hybrid GPU.
        var gpuState = caps.HasDiscreteGpu ? _dgpu.GetState() : GpuPowerState.Unknown;
        snap.GpuPowerState = gpuState;
        bool gpuSleeping = caps.HasDiscreteGpu &&
                           gpuState is GpuPowerState.D3Sleep or GpuPowerState.Disabled;
        if (gpuSleeping)
        {
            // Reset the cached LHM sample so waking the dGPU refreshes promptly.
            _cachedLhmSample = null;
            _lastLhmPoll = DateTime.MinValue;
            snap.GpuUsagePercent = null;
            snap.GpuClockMhz = null;
            snap.GpuMemoryClockMhz = null;
            snap.GpuMemoryClockEffectiveMhz = null;
            snap.GpuTemperatureC = null;
            snap.GpuMemoryTemperatureC = null;
            snap.GpuPowerW = null;
            snap.GpuMemoryUsedMb = null;
            snap.GpuMemoryTotalMb = null;
            return true;
        }

        snap.GpuUsagePercent = null;
        snap.GpuClockMhz = null;
        snap.GpuMemoryClockMhz = null;
        snap.GpuMemoryClockEffectiveMhz = null;
        snap.GpuTemperatureC = null;
        snap.GpuMemoryTemperatureC = null;
        snap.GpuPowerW = null;
        snap.GpuMemoryUsedMb = null;
        snap.GpuMemoryTotalMb = null;
        // NVIDIA's read-only SMI/NVML interface gives temp/power/VRAM when an NVIDIA GPU
        // is present; AMD/Intel-only machines skip it and use Windows/LHM sources.
        double? gpuUsage = null, gpuClock = null, gpuTemp = null, gpuPower = null, gpuUsed = null, gpuTotal = null;
        double? gpuMemClock = null, gpuMemTemp = null;
        bool nvidiaTelemetry = caps.HasNvidiaGpu &&
            os.TryGetNvidiaTelemetry(out gpuUsage, out gpuClock, out gpuTemp, out gpuPower, out gpuUsed, out gpuTotal, out gpuMemClock, out gpuMemTemp);
        if (nvidiaTelemetry)
        {
            snap.GpuUsagePercent = gpuUsage;
            snap.GpuClockMhz = gpuClock;
            os.GetNvidiaMemoryMetadata(out var maxMemClockMhz, out var memBusWidthBits);
            var memoryClocks = OsHardwareProvider.NormalizeNvidiaMemoryClock(gpuMemClock, maxMemClockMhz, memBusWidthBits);
            snap.GpuMemoryClockMhz = memoryClocks.FrequencyMhz;
            snap.GpuMemoryClockEffectiveMhz = memoryClocks.EffectiveMhz;
            snap.GpuTemperatureC = gpuTemp;
            snap.GpuMemoryTemperatureC = gpuMemTemp;
            snap.GpuPowerW = gpuPower;
            snap.GpuMemoryUsedMb = gpuUsed;
            snap.GpuMemoryTotalMb = gpuTotal;
            _hardware.ConfirmGpuCapabilitiesAfterWake(true, gpuTemp, gpuPower);
        }
        else
        {
            // Windows performance counters (Task Manager data source) filtered to the
            // selected adapter so iGPU/NPU engines are not mixed into the GPU reading.
            var adapter = os.FindGpuAdapter(snap.GpuName);
            snap.GpuUsagePercent = os.SampleGpuUtilization(adapter);
            snap.GpuMemoryTotalMb = os.GetGpuMemoryTotalMb(snap.GpuName);
            double? usedBytes = adapter is { Luid: not null }
                ? os.TryGetPerfCounterSum("GPU Adapter Memory", "Dedicated Usage", isBytes: true,
                    adapter.MatchesPerfCounterInstance)
                : os.TryGetPerfCounterSum("GPU Adapter Memory", "Dedicated Usage", isBytes: true);
            snap.GpuMemoryUsedMb = usedBytes.HasValue ? usedBytes.Value / (1024.0 * 1024.0) : null;
        }

        // LibreHardwareMonitorLib supplements missing vendor telemetry (VRAM junction
        // temperature, clocks or power). Opening a Computer session takes ~200 ms and
        // allocates heavily, so reuse one sample for 10 s and only create the provider
        // when a field is actually missing.
        if (!GpuSensorEnhancementEnabled)
        {
            _cachedLhmSample = null;
        }
        bool needsLhm = GpuSensorEnhancementEnabled &&
                        (!snap.GpuTemperatureC.HasValue || !snap.GpuMemoryTemperatureC.HasValue ||
                         !snap.GpuClockMhz.HasValue || !snap.GpuPowerW.HasValue ||
                         !snap.GpuUsagePercent.HasValue || !snap.GpuMemoryUsedMb.HasValue ||
                         !snap.GpuMemoryTotalMb.HasValue);
        if ((caps.HasDiscreteGpu || caps.HasIntegratedGpu) && needsLhm)
        {
            var now = DateTime.UtcNow;
            if (now >= _lhmPollNotBefore && (_cachedLhmSample is null || (now - _lastLhmPoll).TotalSeconds >= 10))
            {
                _lastLhmPoll = now;
                _lhm ??= new LhmSensorService();
                var fresh = _lhm.Sample();
                if (fresh is not null) _cachedLhmSample = fresh;
            }
            var lhm = _cachedLhmSample;
            if (lhm is not null)
            {
                if (!snap.GpuTemperatureC.HasValue) snap.GpuTemperatureC = lhm.CoreTempC;
                if (!snap.GpuMemoryTemperatureC.HasValue) snap.GpuMemoryTemperatureC = lhm.MemoryTempC;
                if (!snap.GpuClockMhz.HasValue) snap.GpuClockMhz = lhm.CoreClockMhz;
                if (!snap.GpuMemoryClockMhz.HasValue && lhm.MemoryClockMhz.HasValue)
                {
                    if (caps.HasNvidiaGpu)
                    {
                        // LHM's NVIDIA backend reports the same NVML-style clock.
                        var memoryClocks = OsHardwareProvider.NormalizeNvidiaMemoryClock(lhm.MemoryClockMhz, null, null);
                        snap.GpuMemoryClockMhz = memoryClocks.FrequencyMhz;
                        snap.GpuMemoryClockEffectiveMhz = memoryClocks.EffectiveMhz;
                    }
                    else
                    {
                        snap.GpuMemoryClockMhz = lhm.MemoryClockMhz;
                    }
                }
                if (!snap.GpuPowerW.HasValue) snap.GpuPowerW = lhm.PowerW;
                if (!snap.GpuUsagePercent.HasValue) snap.GpuUsagePercent = lhm.UsagePercent;
                if (!snap.GpuMemoryUsedMb.HasValue) snap.GpuMemoryUsedMb = lhm.MemoryUsedMb;
                if (!snap.GpuMemoryTotalMb.HasValue) snap.GpuMemoryTotalMb = lhm.MemoryTotalMb;
            }
        }
        if (!caps.HasDiscreteGpu)
        {
            // Integrated-only systems share system memory; keep the core clock and
            // temperature when the EC or LHM provided them, but not dedicated VRAM fields.
            snap.GpuMemoryClockMhz = null;
            snap.GpuMemoryClockEffectiveMhz = null;
            snap.GpuMemoryTemperatureC = null;
            snap.GpuPowerW = null;
            snap.GpuMemoryUsedMb = null;
            snap.GpuMemoryTotalMb = null;
        }
        if (caps.HasNpu)
        {
            var nowNpu = DateTime.UtcNow;
            if (nowNpu >= _npuPollNotBefore && (nowNpu - _lastNpuPoll).TotalSeconds >= 10)
            {
                _lastNpuPoll = nowNpu;
                snap.NpuUsagePercent = os.TryGetNpuUsagePercent();
            }
        }
        return false;
    }

    /// <summary>Polls EC/PawnIO/MSR sensors and returns per-DIMM memory temperature readings.</summary>
    private List<MemoryTemperatureReading> PollHardware(TelemetrySnapshot snap, HardwareCapabilities caps)
    {
        PollFanStatus(snap, caps);
        // CPU temperature, per-core readings, voltage and package power are PawnIO-first.
        if (caps.HasCpuTemperature)
            snap.CpuTemperatureC = _hardware.TryReadCpuTemperature(out var cpuTemp) ? cpuTemp : null;
        if (caps.HasCpuTemperature && _hardware.TryReadCpuCoreTemperatures(out var coreTemps))
            snap.CpuCoreTemperaturesC = coreTemps.Select(t => double.IsNaN(t) ? (double?)null : t).ToList();
        else
            snap.CpuCoreTemperaturesC = [];
        snap.CpuVoltageV = _hardware.TryReadCpuVoltage(out var cpuVolts) ? cpuVolts : null;
        if (caps.HasCpuPower)
            snap.CpuPowerW = _hardware.TryReadCpuPower(out var cpuPower) ? cpuPower : null;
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
        List<MemoryTemperatureReading> memReadings = [];
        _hardware.TryReadMemoryTemperatures(out memReadings);
        return memReadings;
    }

    /// <summary>Polls WMI/disk/battery telemetry and returns cached memory hardware details.</summary>
    private MemoryHardwareInfo? PollOs(TelemetrySnapshot snap, OsHardwareProvider os, HardwareCapabilities caps)
    {
        // Detailed battery WMI queries are comparatively expensive; refresh every 10 s.
        if ((DateTime.UtcNow - _lastBatteryPoll).TotalSeconds >= 10)
        {
            _lastBatteryPoll = DateTime.UtcNow;
            var battery = os.GetBatteryDetails();
            if (battery is not null)
            {
                snap.BatteryPercent = battery.Percent;
                snap.BatteryStatus = battery.StatusText;
                snap.BatteryChargeW = battery.ChargeRateW;
                snap.BatteryDischargeW = battery.DischargeRateW;
                snap.BatteryVoltageV = battery.VoltageV;
            }
        }
        if (os.TryGetMemoryStatus(out var memUsed, out var memTotal, out var memUsagePercent))
        {
            snap.MemoryUsedGb = memUsed;
            snap.MemoryTotalGb = memTotal;
            snap.MemoryUsagePercent = memUsagePercent;
        }
        else
        {
            snap.MemoryUsedGb = null;
            snap.MemoryTotalGb = null;
            snap.MemoryUsagePercent = null;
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
        snap.Disks = os.GetDiskTelemetry();
        snap.DiskTemperatureC = caps.HasDiskTemperature ? os.GetDiskTemperatureC() : null;
        return memInfo;
    }

    private static TelemetrySnapshot Clone(TelemetrySnapshot s) => new()
    {
        CpuName = s.CpuName,
        CpuUsagePercent = s.CpuUsagePercent,
        CpuFrequencyMhz = s.CpuFrequencyMhz,
        CpuFanRpm = s.CpuFanRpm,
        SystemFanRpm = s.SystemFanRpm,
        CpuTemperatureC = s.CpuTemperatureC,
        CpuPowerW = s.CpuPowerW,
        CpuVoltageV = s.CpuVoltageV,
        CpuCoreTemperaturesC = [.. s.CpuCoreTemperaturesC],
        GpuName = s.GpuName,
        GpuPowerState = s.GpuPowerState,
        GpuUsagePercent = s.GpuUsagePercent,
        GpuClockMhz = s.GpuClockMhz,
        GpuMemoryClockMhz = s.GpuMemoryClockMhz,
        GpuMemoryClockEffectiveMhz = s.GpuMemoryClockEffectiveMhz,
        GpuFanRpm = s.GpuFanRpm,
        GpuTemperatureC = s.GpuTemperatureC,
        GpuMemoryTemperatureC = s.GpuMemoryTemperatureC,
        GpuPowerW = s.GpuPowerW,
        GpuMemoryUsedMb = s.GpuMemoryUsedMb,
        GpuMemoryTotalMb = s.GpuMemoryTotalMb,
        NpuName = s.NpuName,
        NpuUsagePercent = s.NpuUsagePercent,
        PchTemperatureC = s.PchTemperatureC,
        PchTemperatureSource = s.PchTemperatureSource,
        BatteryStatus = s.BatteryStatus,
        BatteryPercent = s.BatteryPercent,
        BatteryChargeW = s.BatteryChargeW,
        BatteryDischargeW = s.BatteryDischargeW,
        BatteryVoltageV = s.BatteryVoltageV,
        MemoryUsagePercent = s.MemoryUsagePercent,
        MemoryUsedGb = s.MemoryUsedGb,
        MemoryTotalGb = s.MemoryTotalGb,
        MemoryModuleCount = s.MemoryModuleCount,
        MemorySlotCount = s.MemorySlotCount,
        MemoryType = s.MemoryType,
        MemorySpeedMts = s.MemorySpeedMts,
        MemoryTemperatureC = s.MemoryTemperatureC,
        MemoryModules = [.. s.MemoryModules],
        DiskUsagePercent = s.DiskUsagePercent,
        DiskUsedGb = s.DiskUsedGb,
        DiskTotalGb = s.DiskTotalGb,
        DiskTemperatureC = s.DiskTemperatureC,
        Disks = [.. s.Disks],
        Timestamp = s.Timestamp,
    };

    private static void ApplyMockTelemetry(TelemetrySnapshot snap)
    {
        snap.GpuPowerState = GpuPowerState.Active;
        snap.CpuUsagePercent = 23.5;
        snap.CpuFrequencyMhz = 4680;
        snap.CpuTemperatureC = 54;
        snap.CpuPowerW = 42;
        snap.CpuVoltageV = 1.235;
        snap.CpuCoreTemperaturesC = [52, 54, 53, 55, 51, 56, 58, 54];
        snap.GpuUsagePercent = 17;
        snap.GpuClockMhz = 2100;
        snap.GpuMemoryClockMhz = 1750;
        snap.GpuMemoryClockEffectiveMhz = 28002;
        snap.GpuTemperatureC = 46;
        snap.GpuMemoryTemperatureC = 58;
        snap.GpuPowerW = 28;
        snap.GpuMemoryUsedMb = 1536;
        snap.GpuMemoryTotalMb = 24576;
        snap.NpuUsagePercent = snap.NpuName is null ? null : 4.5;
        snap.PchTemperatureC = 45;
        snap.SystemFanRpm = null;
        snap.BatteryPercent = 69;
        snap.BatteryStatus = "OnAc";
        snap.BatteryChargeW = 0;
        snap.BatteryDischargeW = 12.5;
        snap.BatteryVoltageV = 15.18;
        snap.MemoryUsagePercent = 38.4;
        snap.MemoryUsedGb = 12.3;
        snap.MemoryTotalGb = 32;
        snap.MemoryModuleCount = 2;
        snap.MemorySlotCount = 4;
        snap.MemoryType = "DDR5";
        snap.MemorySpeedMts = 4800;
        snap.MemoryTemperatureC = 43;
        snap.MemoryModules =
        [
            new MemoryModuleTelemetry { Locator = "Controller0-ChannelA-DIMM1", BankLabel = "BANK 0", CapacityGb = 24, SpeedMts = 5600, TemperatureC = 43 },
            new MemoryModuleTelemetry { Locator = "Controller0-ChannelB-DIMM1", BankLabel = "BANK 1", CapacityGb = 24, SpeedMts = 5600, TemperatureC = 41 },
        ];
        snap.DiskUsagePercent = 61.2;
        snap.DiskUsedGb = 610.4;
        snap.DiskTotalGb = 1000;
        snap.DiskTemperatureC = 39;
        snap.Disks =
        [
            new DiskTelemetry { Index = 1, Model = "NVMe SSD 1 (safe mode)", Interface = "NVMe", SizeGb = 1024, TemperatureC = 39 },
            new DiskTelemetry { Index = 2, Model = "NVMe SSD 2 (safe mode)", Interface = "NVMe", SizeGb = 2048, TemperatureC = 36 },
        ];
    }

    private async Task TimerPollAsync()
    {
        // A slow poll (nvidia-smi/LHM) can take longer than a 1 s interval; never queue
        // overlapping timer callbacks. Explicit PollOnceAsync calls still wait for the gate.
        if (_disposed || _paused) return;
        if (Interlocked.Exchange(ref _timerPollActive, 1) != 0) return;
        try { await PollOnceAsync().ConfigureAwait(false); }
        catch (Exception ex) { AppEnvironment.Log("Telemetry poll failed", ex); }
        finally { Volatile.Write(ref _timerPollActive, 0); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _timer.Dispose(); } catch { }
        bool locked = false;
        try { locked = _gate.Wait(5000); } catch { }
        if (!locked)
        {
            // A poll is still using these resources; never dispose them concurrently.
            AppEnvironment.Log("Telemetry dispose skipped: poll still active");
            return;
        }
        try
        {
            try { _lhm?.Dispose(); } catch { }
            try { _dgpu.Dispose(); } catch { }
        }
        finally
        {
            // Keep the semaphore alive: a late timer callback may still be unwinding.
            try { _gate.Release(); } catch { }
        }
    }
}
