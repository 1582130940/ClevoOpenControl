// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>Polls safe read-only telemetry on a background timer and publishes snapshots.</summary>
public sealed class TelemetryService : IDisposable
{
    private readonly HardwareService _hardware;
    private readonly System.Threading.Timer _timer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly bool _periodic;
    private readonly object _timerGate = new();
    private LhmSensorService? _lhm;
    private int _intervalMs = AppSettings.DefaultTelemetryIntervalMs;
    private long _nextBatteryPollMs;
    private BatteryDetailedInfo? _cachedBattery;
    private FanStatus? _cachedFans;
    private bool _gpuWasSleeping;
    private readonly long _lhmPollNotBeforeMs = Environment.TickCount64 + TelemetryCadence.LhmInitialDelayMs;
    // The first GPU Engine counter query loads the Windows provider (~0.3-1 s CPU); the app
    // defers it briefly so opening the app or starting at logon stays quiet.
    private long _nextNpuPollMs;
    private double? _cachedNpuUsage;
    private volatile bool _disposed;
    private volatile bool _paused;
    private volatile bool _backgroundPolling;
    private int _timerPollActive;
    private int _sensorCacheReset;

    private TelemetrySnapshot _current = new();
    public TelemetrySnapshot Current => Volatile.Read(ref _current);
    /// <summary>True when no poll is currently using hardware providers (safe to dispose them).</summary>
    public bool IsIdle => _gate.CurrentCount != 0;
    public event EventHandler<TelemetrySnapshot>? Updated;
    /// <summary>When the main window is hidden/minimized, full polling is skipped.</summary>
    public bool Paused
    {
        get => _paused;
        set
        {
            if (_paused == value) return;
            _paused = value;
            ScheduleTimer();
        }
    }
    /// <summary>
    /// When true while <see cref="Paused"/>, the same timer emits lightweight tray snapshots
    /// at <see cref="TelemetryCadence.TrayIntervalMs"/> on the shared <see cref="Updated"/> stream.
    /// </summary>
    public bool BackgroundPolling
    {
        get => _backgroundPolling;
        set
        {
            if (_backgroundPolling == value) return;
            _backgroundPolling = value;
            ScheduleTimer();
        }
    }

    public TelemetryService(HardwareService hardware, int intervalMs = AppSettings.DefaultTelemetryIntervalMs, bool deferNpuSampling = false, bool periodic = true)
    {
        _hardware = hardware;
        _periodic = periodic;
        _intervalMs = SettingRanges.TelemetryRuntimeIntervalMs.Clamp(intervalMs);
        if (deferNpuSampling) _nextNpuPollMs = Environment.TickCount64 + TelemetryCadence.NpuInitialDelayMs;
        SeedNames();
        _timer = new System.Threading.Timer(_ => _ = TimerPollAsync(), null, periodic ? TelemetryCadence.TelemetryInitialDelayMs : Timeout.Infinite, _intervalMs);
    }

    /// <summary>Changes the foreground telemetry polling interval at runtime (500..10000 ms).</summary>
    public void SetInterval(int intervalMs)
    {
        int value = SettingRanges.TelemetryRuntimeIntervalMs.Clamp(intervalMs);
        if (value == _intervalMs || _disposed) return;
        _intervalMs = value;
        if (!_paused) ScheduleTimer();
    }

    private void ScheduleTimer()
    {
        if (!_periodic || _disposed) return;
        lock (_timerGate)
        {
            try
            {
                if (_disposed) return;
                if (!_paused) _timer.Change(_intervalMs, _intervalMs);
                else if (_backgroundPolling)
                    _timer.Change(TelemetryCadence.TrayInitialDelayMs, TelemetryCadence.TrayIntervalMs);
                else _timer.Change(Timeout.Infinite, Timeout.Infinite);
            }
            catch (ObjectDisposedException) { }
        }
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

    // Only identity survives a poll unconditionally. Slow sensors have their own bounded
    // caches; copying every live field/list would silently retain stale values on failure.
    internal static TelemetrySnapshot NewSnapshot(TelemetrySnapshot previous, GpuPowerState state) => new()
    {
        CpuName = previous.CpuName,
        GpuName = previous.GpuName,
        NpuName = previous.NpuName,
        GpuPowerState = state,
    };

    public static bool NeedsCounterWarmup(HardwareCapabilities caps, TelemetrySnapshot sample) =>
        !caps.IsSafeMode && (sample.CpuUsagePercent is null || sample.CpuFrequencyMhz is null ||
            (caps.HasNpu && sample.NpuUsagePercent is null) ||
            ((caps.HasDiscreteGpu || caps.HasIntegratedGpu) && !IsSleeping(sample.GpuPowerState) &&
                sample.GpuUsagePercent is null));

    private static bool IsSleeping(GpuPowerState state) => state is GpuPowerState.D3Sleep or GpuPowerState.Disabled;

    private TelemetrySnapshot BeginSnapshot(HardwareCapabilities caps)
    {
        // CfgMgr32 reads the device power state without waking it, for all dGPU vendors.
        var state = caps.HasDiscreteGpu && !caps.IsSafeMode
            ? _hardware.DiscreteGpu.GetDiscretePowerState() : GpuPowerState.Unknown;
        bool sleeping = IsSleeping(state);
        if (sleeping)
        {
            _hardware.Os.InvalidateNvidiaTelemetry();
        }
        else if (_gpuWasSleeping)
        {
            _hardware.Os.RefreshGpuOnWake();
            // Drop any LibreHardwareMonitor snapshot taken while the GPU was inactive so the
            // first wake poll reads fresh adapter sensors. Sleeping polls skip the GPU group
            // anyway and reuse the non-GPU cache.
            _lhm?.Invalidate();
        }
        _gpuWasSleeping = sleeping;
        return NewSnapshot(Current, state);
    }

    public async Task PollOnceAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ResetCachedReadingsLocked();
            if (_disposed || Paused) return;
            var os = _hardware.Os;
            var caps = _hardware.Capabilities;
            var snap = BeginSnapshot(caps);
            if (caps.IsSafeMode)
            {
                // A preview can switch profiles between polls. Limit even cached fan data
                // to the simulated physical slots without changing published capabilities.
                caps = caps.CloneForUpdate();
                caps.HasFanControl &= caps.HasDchu;
                caps.HasCpuFan &= (caps.FanChannelMask & CapabilityMasks.FanChannelCpu) != 0;
                caps.HasGpuFan &= (caps.FanChannelMask & CapabilityMasks.FanChannelGpu) != 0;
                caps.HasSystemFan &= (caps.FanChannelMask & CapabilityMasks.FanChannelSystem) != 0;
                caps.HasGpuTemperature &= caps.HasDiscreteGpu || caps.HasIntegratedGpu;
                PollFanStatus(caps);
                ApplyMockTelemetry(snap, caps);
            }
            else
            {
                // Independent subsystems populate disjoint fields on a private snapshot.
                var gpuTask = Task.Run(() => PollGpu(snap, caps, os));
                var hardwareTask = Task.Run(() => PollHardware(snap, caps));
                var osTask = Task.Run(() => PollOs(snap, os, caps));
                await Task.WhenAll(gpuTask, hardwareTask, osTask).ConfigureAwait(false);
                var memReadings = hardwareTask.Result;
                var memInfo = osTask.Result;

                var details = memInfo?.ModuleDetails ?? [];
                if (details.Count > 0)
                {
                    for (int i = 0; i < details.Count; i++)
                    {
                        snap.MemoryModules.Add(new MemoryModuleTelemetry
                        {
                            Locator = details[i].Locator,
                            BankLabel = details[i].BankLabel,
                            CapacityGb = details[i].CapacityGb,
                            SpeedMts = details[i].SpeedMts,
                            TemperatureC = i < memReadings.Count ? memReadings[i].TemperatureC : null,
                        });
                    }
                }
                else
                {
                    foreach (var reading in memReadings)
                        snap.MemoryModules.Add(new MemoryModuleTelemetry { TemperatureC = reading.TemperatureC });
                }
                snap.MemoryTemperatureC = memReadings.Count > 0 ? memReadings.Max(r => r.TemperatureC) : null;
            }
            ApplyFanStatus(snap, caps, _hardware.IsCurrentFanSample(_cachedFans) ? _cachedFans : null);
            if (!caps.IsSafeMode)
            {
                bool anyDiscreteSleeping = snap.GpuReadings.Any(r => r.IsDiscrete && r.IsSleeping) ||
                    (snap.GpuReadings.Count == 0 && caps.HasDiscreteGpu && IsSleeping(snap.GpuPowerState));
                ApplyLhmEnrichment(snap, caps, skipGpu: anyDiscreteSleeping);
            }
            if (_disposed || Paused) return;
            Volatile.Write(ref _current, snap);
            Updated?.Invoke(this, snap);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Lightweight hidden-window poll for the tray. It shares the fast sensor caches with the
    /// foreground poll, publishes on the same <see cref="Updated"/> event stream with
    /// <see cref="TelemetrySnapshot.IsBackground"/> set, and never starts PDH, LHM or full telemetry.
    /// </summary>
    internal async Task PollBackgroundOnceAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ResetCachedReadingsLocked();
            if (_disposed || !_paused || !_backgroundPolling) return;
            var caps = _hardware.Capabilities;
            if (caps.IsSafeMode) return;
            var os = _hardware.Os;
            var snap = BeginSnapshot(caps);
            snap.IsBackground = true;
            PollFastSensors(snap, caps);
            if (!IsSleeping(snap.GpuPowerState) && caps.HasNvidiaGpu)
            {
                var gpu = os.GetNvidiaTelemetrySample();
                snap.GpuTemperatureC = gpu.TempC;
                snap.GpuPowerW = gpu.PowerW;
            }
            ApplyFanStatus(snap, caps, _hardware.IsCurrentFanSample(_cachedFans) ? _cachedFans : null);
            if (_disposed || !_paused || !_backgroundPolling) return;
            // Keep Current warm with fresh fast-sensor readings (while preserving IsBackground = false
            // and all full-poll metadata) so reopening the window never flashes stale pre-hide values.
            RefreshCurrentFromBackgroundLocked(snap);
            Updated?.Invoke(this, snap);
        }
        finally { _gate.Release(); }
    }

    private void RefreshCurrentFromBackgroundLocked(TelemetrySnapshot bg)
    {
        var merged = Volatile.Read(ref _current).Clone();
        bool sleeping = IsSleeping(bg.GpuPowerState);
        merged.Timestamp = bg.Timestamp;
        merged.IsBackground = false;
        if (bg.CpuTemperatureC.HasValue) merged.CpuTemperatureC = bg.CpuTemperatureC;
        if (bg.CpuPowerW.HasValue) merged.CpuPowerW = bg.CpuPowerW;
        merged.GpuPowerState = bg.GpuPowerState;
        if (sleeping)
        {
            merged.GpuTemperatureC = null;
            merged.GpuHotspotTemperatureC = null;
            merged.GpuMemoryTemperatureC = null;
            merged.GpuUsagePercent = null;
            merged.GpuClockMhz = null;
            merged.GpuMemoryClockMhz = null;
            merged.GpuMemoryClockEffectiveMhz = null;
            merged.GpuMemoryUsedMb = null;
            merged.GpuPowerW = null;
            merged.GpuAuxPowerW = null;
        }
        else
        {
            if (bg.GpuTemperatureC.HasValue) merged.GpuTemperatureC = bg.GpuTemperatureC;
            if (bg.GpuPowerW.HasValue) merged.GpuPowerW = bg.GpuPowerW;
        }
        merged.CpuFanRpm = bg.CpuFanRpm;
        merged.GpuFanRpm = bg.GpuFanRpm;
        merged.GpuFan2Rpm = bg.GpuFan2Rpm;
        merged.SystemFanRpm = bg.SystemFanRpm;
        merged.FanReadings = bg.FanReadings;
        merged.FanChannels = [.. bg.FanChannels];
        Volatile.Write(ref _current, merged);
    }

    private void PollFanStatus(HardwareCapabilities caps)
    {
        // EC buffer 12 is a single cheap DCHU read. Sample it on every telemetry tick so fan
        // speed stays in step with temperatures instead of lagging behind a separate 5 s cache.
        int mask = caps.HasFanControl ? caps.FanChannelMask : 0;
        if (mask == 0)
        {
            _cachedFans = null;
            return;
        }
        _cachedFans = _hardware.TryGetFanStatus(out var fans) && _hardware.IsCurrentFanSample(fans) ? fans : null;
        _hardware.ObserveFullDuty(_cachedFans);
    }

    internal static void ApplyFanStatus(TelemetrySnapshot snap, HardwareCapabilities caps, FanStatus? fans)
    {
        if (!caps.HasFanControl) fans = null;
        snap.FanReadings = fans;
        snap.FanChannels.Clear();
        if (fans is null)
        {
            snap.CpuFanRpm = null;
            snap.GpuFanRpm = null;
            snap.GpuFan2Rpm = null;
            snap.SystemFanRpm = null;
            return;
        }
        bool sleeping = IsSleeping(snap.GpuPowerState);
        int mask = caps.FanChannelMask & fans.ReportedMask & CapabilityMasks.FanChannelAll;
        foreach (int slot in FanLayout.Slots(mask))
        {
            // GPU fan channels follow the discrete GPU sleep state on every page.
            if (sleeping && slot is 1 or 2) continue;
            int duty = fans.GetDuty(slot);
            if (!SettingRanges.FanCurveDuty.Contains(duty)) continue;
            snap.FanChannels.Add(new FanChannelTelemetry
            {
                Slot = slot,
                Role = slot switch
                {
                    0 => FanChannelRole.Cpu,
                    1 => FanChannelRole.Gpu,
                    2 => FanChannelRole.Gpu2,
                    _ => FanChannelRole.System,
                },
                Rpm = fans.HasRpm ? fans.GetRpm(slot) : null,
                Duty = duty,
            });
        }
        int? ChannelRpm(int slot) => snap.FanChannels.FirstOrDefault(c => c.Slot == slot)?.Rpm;
        snap.CpuFanRpm = caps.HasCpuFan ? ChannelRpm(0) : null;
        snap.SystemFanRpm = caps.HasSystemFan ? ChannelRpm(3) : null;
        if (sleeping) return;
        // Physical fan slots: bit 1 = Fan 2 (GPU1), bit 2 = Fan 3 (GPU2/GPU 2). A sparse
        // mask may expose only slot 2; three-fan models expose both and must report both.
        bool hasFan2 = (caps.FanChannelMask & CapabilityMasks.FanChannel2) != 0;
        bool hasFan3 = (caps.FanChannelMask & CapabilityMasks.FanChannel3) != 0;
        bool useGpu2 = !hasFan2 && hasFan3;
        if (caps.HasGpuFan)
        {
            if (hasFan2)
            {
                snap.GpuFanRpm = ChannelRpm(1);
                if (hasFan3) snap.GpuFan2Rpm = ChannelRpm(2);
            }
            else if (hasFan3)
            {
                snap.GpuFanRpm = ChannelRpm(2);
            }
        }
        if (caps.HasGpuTemperature) snap.GpuTemperatureC ??= useGpu2 ? fans.Gpu2TemperatureC : fans.GpuTemperatureC;
    }

    private void PollFastSensors(TelemetrySnapshot snap, HardwareCapabilities caps)
    {
        PollFanStatus(caps);
        if (caps.HasCpuTemperature && _hardware.TryReadCpuTemperature(out var cpuTemp)) snap.CpuTemperatureC = cpuTemp;
        if (caps.HasCpuPower && _hardware.TryReadCpuPower(out var cpuPower)) snap.CpuPowerW = cpuPower;
    }

    private void PollGpu(TelemetrySnapshot snap, HardwareCapabilities caps, OsHardwareProvider os)
    {
        if (!(caps.HasDiscreteGpu || caps.HasIntegratedGpu || caps.Gpus.Count > 0)) return;
        var gpus = new List<GpuDeviceInfo>(caps.Gpus);
        if (gpus.Count == 0)
        {
            // Fallback for capability snapshots without the adapter list (tests and old profiles).
            if (caps.HasDiscreteGpu)
                gpus.Add(new GpuDeviceInfo
                {
                    Id = "discrete:" + caps.DiscreteGpuName, Name = caps.DiscreteGpuName, IsDiscrete = true,
                    Vendor = OsHardwareProvider.VendorFromName(caps.DiscreteGpuName), NvidiaIndex = 0,
                });
            if (caps.HasIntegratedGpu)
                gpus.Add(new GpuDeviceInfo
                {
                    Id = "integrated:" + caps.IntegratedGpuName, Name = caps.IntegratedGpuName, IsDiscrete = false,
                    Vendor = OsHardwareProvider.VendorFromName(caps.IntegratedGpuName),
                });
        }
        var readings = new List<GpuTelemetryReading>(gpus.Count);
        foreach (var gpu in gpus)
        {
            var state = _hardware.DiscreteGpu.GetAdapterPowerState(gpu);
            readings.Add(new GpuTelemetryReading
            {
                Id = gpu.Id,
                Name = gpu.Name,
                IsDiscrete = gpu.IsDiscrete,
                Vendor = gpu.Vendor,
                PowerState = state,
            });
        }
        snap.GpuReadings = readings;
        var primaryGpu = gpus.FirstOrDefault(g => !string.IsNullOrWhiteSpace(caps.GpuName) &&
                                                  OsHardwareProvider.GpuNamesMatch(g.Name, caps.GpuName))
                         ?? gpus.FirstOrDefault(g => g.IsDiscrete) ?? gpus.FirstOrDefault();
        var primaryReading = primaryGpu is null
            ? null
            : readings.FirstOrDefault(r => string.Equals(r.Id, primaryGpu.Id, StringComparison.OrdinalIgnoreCase));
        if (primaryReading is not null)
            snap.GpuPowerState = caps.HasDiscreteGpu ? primaryReading.PowerState : GpuPowerState.Unknown;

        for (int i = 0; i < gpus.Count; i++)
        {
            var gpu = gpus[i];
            var reading = readings[i];
            if (reading.IsSleeping) continue;

            var nv = gpu.Vendor == GpuVendor.Nvidia && gpu.IsDiscrete
                ? os.GetNvidiaTelemetrySample(gpu.NvidiaIndex >= 0 ? gpu.NvidiaIndex : 0)
                : default;
            if (nv.HasAny)
            {
                reading.UsagePercent = nv.Usage;
                reading.ClockMhz = nv.ClockMhz;
                reading.TemperatureC = nv.TempC;
                if (gpu.IsDiscrete)
                {
                    (reading.MemoryClockMhz, reading.MemoryClockEffectiveMhz) =
                        OsHardwareProvider.NormalizeNvidiaMemoryClock(nv.MemClockMhz, nv.MaxMemClockMhz, nv.MemBusWidthBits);
                    reading.MemoryTemperatureC = nv.MemTempC;
                    reading.PowerW = nv.PowerW;
                    reading.MemoryUsedMb = nv.MemUsedMb;
                    reading.MemoryTotalMb = nv.MemTotalMb;
                }
                if (ReferenceEquals(reading, primaryReading))
                    _hardware.ConfirmGpuCapabilitiesAfterWake(true, nv.TempC, NormalizeGpuPowerW(nv.PowerW, gpu.Name));
            }
            // Windows GPU counters are LUID-scoped and work for Intel, AMD and NVIDIA adapters.
            // Neither usage nor dedicated memory may come from an unfiltered wildcard.
            var adapter = os.FindGpuAdapter(gpu.Id, gpu.Name);
            reading.UsagePercent ??= os.SampleGpuUtilization(adapter);
            if (gpu.IsDiscrete)
            {
                reading.MemoryTotalMb ??= os.GetGpuMemoryTotalMb(gpu.Name,
                    gpu.Vendor == GpuVendor.Nvidia ? gpu.NvidiaIndex : null);
                reading.MemoryUsedMb ??= os.SampleGpuMemoryUsedMb(adapter);
            }
        }

        // Reject physically implausible power samples (for example the 593 W NVML wake
        // artefact on laptop GPUs) while keeping real 250-260 W sustained readings.
        for (int i = 0; i < gpus.Count; i++)
        {
            readings[i].PowerW = NormalizeGpuPowerW(readings[i].PowerW, gpus[i].Name);
            readings[i].AuxPowerW = NormalizeGpuPowerW(readings[i].AuxPowerW, gpus[i].Name);
        }

        if (primaryReading is null || primaryReading.IsSleeping) return;
        snap.GpuName = primaryReading.Name;
        snap.GpuUsagePercent = primaryReading.UsagePercent;
        snap.GpuClockMhz = primaryReading.ClockMhz;
        snap.GpuMemoryClockMhz = primaryReading.MemoryClockMhz;
        snap.GpuMemoryClockEffectiveMhz = primaryReading.MemoryClockEffectiveMhz;
        snap.GpuTemperatureC = primaryReading.TemperatureC;
        snap.GpuHotspotTemperatureC = primaryReading.HotspotTemperatureC;
        snap.GpuMemoryTemperatureC = primaryReading.MemoryTemperatureC;
        snap.GpuPowerW = primaryReading.PowerW;
        snap.GpuAuxPowerW = primaryReading.AuxPowerW;
        snap.GpuMemoryUsedMb = primaryReading.MemoryUsedMb;
        snap.GpuMemoryTotalMb = primaryReading.MemoryTotalMb;
    }

    /// <summary>Drops out-of-range GPU power samples; laptop GPUs use a 500 W ceiling, desktop 2000 W.</summary>
    internal static double? NormalizeGpuPowerW(double? watts, string? gpuModel)
    {
        if (watts is not double value || !double.IsFinite(value) || value <= 0) return null;
        bool laptop = gpuModel?.Contains("Laptop", StringComparison.OrdinalIgnoreCase) == true;
        double limit = laptop ? SensorPlausibility.MaxGpuPowerLaptopW : SensorPlausibility.MaxGpuPowerDesktopW;
        return value <= limit ? Math.Round(value, 1) : null;
    }

    /// <summary>Drops cached sensor readings after sleep/resume so the next poll starts fresh.</summary>
    public void InvalidateSensorCaches()
    {
        if (AppEnvironment.IsSafeMode) return;
        Interlocked.Exchange(ref _sensorCacheReset, 1);
        _hardware.Os.InvalidateNvidiaTelemetry();
        _lhm?.Invalidate();
    }

    private void ResetCachedReadingsLocked()
    {
        if (Interlocked.Exchange(ref _sensorCacheReset, 0) == 0) return;
        _cachedBattery = null;
        _cachedFans = null;
        _cachedNpuUsage = null;
        _nextBatteryPollMs = 0;
        _nextNpuPollMs = 0;
    }

    /// <summary>
    /// Merges LibreHardwareMonitor fallback readings for every hardware group it can read.
    /// Native PawnIO/NVML/Windows values always win; only missing fields are filled.
    /// </summary>
    private void ApplyLhmEnrichment(TelemetrySnapshot snap, HardwareCapabilities caps, bool skipGpu)
    {
        if (_disposed || Paused || Environment.TickCount64 < _lhmPollNotBeforeMs) return;
        var groups = LhmSensorGroups.None;
        if (!snap.CpuTemperatureC.HasValue || snap.CpuCoreTemperaturesC.Count == 0 || !snap.CpuPowerW.HasValue)
            groups |= LhmSensorGroups.Cpu;
        if (!skipGpu && NeedsLhmGpu(snap))
            groups |= LhmSensorGroups.Gpu;
        if (!snap.MemoryTemperatureC.HasValue || snap.MemoryModules.Any(m => !m.TemperatureC.HasValue))
            groups |= LhmSensorGroups.Memory;
        if (!snap.PchTemperatureC.HasValue)
            groups |= LhmSensorGroups.Motherboard;
        if (snap.Disks.Count == 0 || snap.Disks.Any(d => !d.TemperatureC.HasValue))
            groups |= LhmSensorGroups.Storage;
        if (groups == LhmSensorGroups.None) return;
        _lhm ??= new LhmSensorService();
        var lhm = _lhm.GetLatestSnapshot(groups);
        if (lhm is null) return;

        bool cpuTemp = false, cpuPower = false, gpuTemp = false, gpuPower = false;
        bool memoryTemp = false, diskTemp = false, pchTemp = false;

        if (lhm.Cpu is { } cpu)
        {
            if (!snap.CpuTemperatureC.HasValue && cpu.PackageTempC is { } packageTemp)
            {
                snap.CpuTemperatureC = packageTemp;
                cpuTemp = true;
            }
            if (cpu.CoreTempsC.Count > 0)
            {
                while (snap.CpuCoreTemperaturesC.Count < cpu.CoreTempsC.Count)
                    snap.CpuCoreTemperaturesC.Add(null);
                for (int i = 0; i < cpu.CoreTempsC.Count; i++)
                {
                    if (snap.CpuCoreTemperaturesC[i] is null && cpu.CoreTempsC[i] is { } coreTemp)
                    {
                        snap.CpuCoreTemperaturesC[i] = coreTemp;
                        cpuTemp = true;
                    }
                }
            }
            if (!snap.CpuPowerW.HasValue && cpu.PackagePowerW is { } packagePower)
            {
                snap.CpuPowerW = packagePower;
                cpuPower = true;
            }
            if (!snap.CpuIAPowerW.HasValue && cpu.IaPowerW is { } iaPower)
            {
                snap.CpuIAPowerW = iaPower;
                cpuPower = true;
            }
            if (!snap.CpuGtPowerW.HasValue && cpu.GtPowerW is { } gtPower)
            {
                snap.CpuGtPowerW = gtPower;
                cpuPower = true;
            }
            if (!snap.CpuDramPowerW.HasValue && cpu.DramPowerW is { } dramPower)
            {
                snap.CpuDramPowerW = dramPower;
                cpuPower = true;
            }
            if (!snap.CpuVoltageV.HasValue && cpu.VoltageV is { } voltage)
                snap.CpuVoltageV = voltage;
        }

        if (lhm.Memory.Count > 0)
        {
            if (snap.MemoryModules.Count == 0)
            {
                foreach (var sample in lhm.Memory)
                {
                    if (!sample.HasTelemetry) continue;
                    snap.MemoryModules.Add(new MemoryModuleTelemetry
                    {
                        Locator = string.Empty,
                        TemperatureC = sample.TemperatureC,
                    });
                    memoryTemp = true;
                }
            }
            else
            {
                for (int i = 0; i < lhm.Memory.Count; i++)
                {
                    var sample = lhm.Memory[i];
                    MemoryModuleTelemetry? target = null;
                    if (sample.Index is int index && index >= 0 && index < snap.MemoryModules.Count)
                        target = snap.MemoryModules[index];
                    else if (snap.MemoryModules.Count == lhm.Memory.Count)
                        target = snap.MemoryModules[i];
                    else if (!string.IsNullOrWhiteSpace(sample.Name))
                        target = snap.MemoryModules.FirstOrDefault(m =>
                            string.Equals(m.Locator, sample.Name, StringComparison.OrdinalIgnoreCase));
                    if (target is null) continue;
                    if (!target.TemperatureC.HasValue && sample.TemperatureC is { } temp)
                    {
                        target.TemperatureC = temp;
                        memoryTemp = true;
                    }
                }
            }
            var moduleTemps = snap.MemoryModules
                .Where(m => m.TemperatureC.HasValue)
                .Select(m => m.TemperatureC!.Value)
                .ToList();
            if (moduleTemps.Count > 0)
            {
                double highest = moduleTemps.Max();
                if (!snap.MemoryTemperatureC.HasValue || highest > snap.MemoryTemperatureC.Value)
                    snap.MemoryTemperatureC = highest;
                memoryTemp = true;
            }
        }

        if (lhm.Storage.Count > 0)
        {
            foreach (var sample in lhm.Storage)
            {
                if (!sample.HasTelemetry) continue;
                DiskTelemetry? target = snap.Disks.FirstOrDefault(d => DiskNamesMatch(d.Model, sample.Name));
                if (target is null && snap.Disks.Count == 1 && lhm.Storage.Count == 1)
                    target = snap.Disks[0];
                if (target is null) continue;
                if (!target.TemperatureC.HasValue && sample.TemperatureC is { } temp)
                {
                    target.TemperatureC = temp;
                    diskTemp = true;
                }
                if (!target.Temperature2C.HasValue && sample.Temperature2C is { } second)
                {
                    target.Temperature2C = second;
                    diskTemp = true;
                }
            }
            var diskTemps = snap.Disks
                .SelectMany(d => new[] { d.TemperatureC, d.Temperature2C })
                .Where(v => v.HasValue)
                .Select(v => v!.Value)
                .ToList();
            if (diskTemps.Count > 0)
            {
                double highest = diskTemps.Max();
                if (!snap.DiskTemperatureC.HasValue || highest > snap.DiskTemperatureC.Value)
                    snap.DiskTemperatureC = highest;
                diskTemp = true;
            }
        }

        if (!snap.PchTemperatureC.HasValue && lhm.PchTemperatureC is { } pch)
        {
            snap.PchTemperatureC = pch;
            snap.PchTemperatureSource = "LibreHardwareMonitor";
            pchTemp = true;
        }

        if (!skipGpu && lhm.Gpus.Count > 0)
        {
            var os = _hardware.Os;
            var used = new HashSet<int>();
            foreach (var reading in snap.GpuReadings)
            {
                if (reading.IsSleeping) continue;
                int index = GpuSelectionRules.MatchLhmEntry(lhm.Gpus, used, reading.Name);
                if (index < 0) continue;
                used.Add(index);
                ApplyLhmGpu(reading, lhm.Gpus[index].Sample, caps, os, ref gpuTemp, ref gpuPower);
            }
            if (snap.GpuReadings.Count == 0)
            {
                var entry = lhm.Gpus.FirstOrDefault(e =>
                                !string.IsNullOrWhiteSpace(caps.GpuName) &&
                                OsHardwareProvider.GpuNamesMatch(e.Name, caps.GpuName))
                            ?? lhm.Gpus.FirstOrDefault(e => OsHardwareProvider.IsDiscreteGpuName(e.Name))
                            ?? lhm.Gpus[0];
                if (!IsSleeping(snap.GpuPowerState))
                {
                    if (!snap.GpuTemperatureC.HasValue && entry.Sample.CoreTempC is { } core)
                    {
                        snap.GpuTemperatureC = core;
                        gpuTemp = true;
                    }
                    if (!snap.GpuHotspotTemperatureC.HasValue && entry.Sample.HotspotTempC is { } hotspot)
                    {
                        snap.GpuHotspotTemperatureC = hotspot;
                        gpuTemp = true;
                    }
                    if (!snap.GpuMemoryTemperatureC.HasValue && entry.Sample.MemoryTempC is { } memory)
                    {
                        snap.GpuMemoryTemperatureC = memory;
                        gpuTemp = true;
                    }
                    if (!snap.GpuPowerW.HasValue && NormalizeGpuPowerW(entry.Sample.PowerW, entry.Name) is { } power)
                    {
                        snap.GpuPowerW = power;
                        gpuPower = true;
                    }
                    if (!snap.GpuAuxPowerW.HasValue && NormalizeGpuPowerW(entry.Sample.AuxPowerW, entry.Name) is { } aux)
                    {
                        snap.GpuAuxPowerW = aux;
                        gpuPower = true;
                    }
                }
            }
            else
            {
                foreach (var reading in snap.GpuReadings)
                {
                    reading.PowerW = NormalizeGpuPowerW(reading.PowerW, reading.Name);
                    reading.AuxPowerW = NormalizeGpuPowerW(reading.AuxPowerW, reading.Name);
                }
                var primary = snap.GpuReadings.FirstOrDefault(r =>
                                  !string.IsNullOrWhiteSpace(caps.GpuName) &&
                                  OsHardwareProvider.GpuNamesMatch(r.Name, caps.GpuName))
                              ?? snap.GpuReadings.FirstOrDefault(r => r.IsDiscrete)
                              ?? snap.GpuReadings[0];
                if (!primary.IsSleeping)
                {
                    if (!snap.GpuTemperatureC.HasValue && primary.TemperatureC is { } core)
                    {
                        snap.GpuTemperatureC = core;
                        gpuTemp = true;
                    }
                    if (!snap.GpuHotspotTemperatureC.HasValue && primary.HotspotTemperatureC is { } hotspot)
                    {
                        snap.GpuHotspotTemperatureC = hotspot;
                        gpuTemp = true;
                    }
                    if (!snap.GpuMemoryTemperatureC.HasValue && primary.MemoryTemperatureC is { } memory)
                    {
                        snap.GpuMemoryTemperatureC = memory;
                        gpuTemp = true;
                    }
                    if (!snap.GpuPowerW.HasValue && primary.PowerW is { } power)
                    {
                        snap.GpuPowerW = power;
                        gpuPower = true;
                    }
                    if (!snap.GpuAuxPowerW.HasValue && primary.AuxPowerW is { } aux)
                    {
                        snap.GpuAuxPowerW = aux;
                        gpuPower = true;
                    }
                }
            }
        }

        if (cpuTemp || cpuPower || gpuTemp || gpuPower || memoryTemp || diskTemp || pchTemp)
        {
            _hardware.ConfirmTelemetryCapabilities(
                cpuTemp, cpuPower, gpuTemp, gpuPower, memoryTemp, diskTemp, pchTemp);
        }
    }

    private static bool NeedsLhmGpu(TelemetrySnapshot snap)
    {
        if (snap.GpuReadings.Count == 0)
            return !snap.GpuTemperatureC.HasValue || !snap.GpuHotspotTemperatureC.HasValue ||
                   !snap.GpuPowerW.HasValue || !snap.GpuUsagePercent.HasValue || !snap.GpuClockMhz.HasValue;
        foreach (var gpu in snap.GpuReadings)
        {
            if (gpu.IsSleeping) continue;
            if (!gpu.TemperatureC.HasValue || !gpu.HotspotTemperatureC.HasValue || !gpu.PowerW.HasValue ||
                !gpu.ClockMhz.HasValue || !gpu.UsagePercent.HasValue) return true;
            if (gpu.IsDiscrete && (!gpu.MemoryTemperatureC.HasValue || !gpu.MemoryClockMhz.HasValue ||
                !gpu.AuxPowerW.HasValue || !gpu.MemoryUsedMb.HasValue || !gpu.MemoryTotalMb.HasValue)) return true;
        }
        return false;
    }

    private static void ApplyLhmGpu(GpuTelemetryReading reading, LhmGpuSample lhm,
        HardwareCapabilities caps, OsHardwareProvider os, ref bool gpuTemp, ref bool gpuPower)
    {
        if (!reading.TemperatureC.HasValue && lhm.CoreTempC is { } core)
        {
            reading.TemperatureC = core;
            gpuTemp = true;
        }
        if (!reading.HotspotTemperatureC.HasValue && lhm.HotspotTempC is { } hotspot)
        {
            reading.HotspotTemperatureC = hotspot;
            gpuTemp = true;
        }
        if (!reading.ClockMhz.HasValue && lhm.CoreClockMhz is { } clock)
            reading.ClockMhz = clock;
        if (!reading.UsagePercent.HasValue && lhm.UsagePercent is { } usage)
            reading.UsagePercent = usage;
        if (reading.IsDiscrete)
        {
            if (!reading.MemoryTemperatureC.HasValue && lhm.MemoryTempC is { } memory)
            {
                reading.MemoryTemperatureC = memory;
                gpuTemp = true;
            }
            if (!reading.MemoryClockMhz.HasValue && lhm.MemoryClockMhz is { } memClock)
            {
                if (reading.Vendor == GpuVendor.Nvidia)
                {
                    var device = caps.Gpus.FirstOrDefault(g =>
                        string.Equals(g.Id, reading.Id, StringComparison.OrdinalIgnoreCase));
                    int nvidiaIndex = device is { NvidiaIndex: >= 0 } ? device.NvidiaIndex : 0;
                    var nv = os.GetNvidiaTelemetrySample(nvidiaIndex);
                    (reading.MemoryClockMhz, reading.MemoryClockEffectiveMhz) =
                        OsHardwareProvider.NormalizeNvidiaMemoryClock(memClock, nv.MaxMemClockMhz, nv.MemBusWidthBits);
                }
                else reading.MemoryClockMhz = memClock;
            }
            if (!reading.AuxPowerW.HasValue && NormalizeGpuPowerW(lhm.AuxPowerW, reading.Name) is { } aux)
            {
                reading.AuxPowerW = aux;
                gpuPower = true;
            }
        }
        if (!reading.PowerW.HasValue && NormalizeGpuPowerW(lhm.PowerW, reading.Name) is { } power)
        {
            reading.PowerW = power;
            gpuPower = true;
        }
        if (!reading.MemoryUsedMb.HasValue && lhm.MemoryUsedMb is { } used)
            reading.MemoryUsedMb = used;
        if (!reading.MemoryTotalMb.HasValue && lhm.MemoryTotalMb is { } total)
            reading.MemoryTotalMb = total;
    }

    private static bool DiskNamesMatch(string? left, string? right)
    {
        string a = NormalizeHardwareName(left), b = NormalizeHardwareName(right);
        if (a.Length == 0 || b.Length == 0) return false;
        if (string.Equals(a, b, StringComparison.Ordinal)) return true;
        return (a.Length >= 4 && b.Contains(a, StringComparison.Ordinal)) ||
               (b.Length >= 4 && a.Contains(b, StringComparison.Ordinal));
    }

    private static string NormalizeHardwareName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var builder = new System.Text.StringBuilder(value.Length);
        foreach (char c in value)
            if (char.IsLetterOrDigit(c)) builder.Append(char.ToLowerInvariant(c));
        return builder.ToString();
    }

    /// <summary>Polls EC/PawnIO/MSR sensors and returns per-DIMM memory temperature readings.</summary>
    private List<MemoryTemperatureReading> PollHardware(TelemetrySnapshot snap, HardwareCapabilities caps)
    {
        PollFastSensors(snap, caps);
        if (caps.HasCpuPower && _hardware.TryReadCpuPowerDomains(out var cpuPower))
        {
            snap.CpuPowerW = cpuPower.PackageW ?? snap.CpuPowerW;
            snap.CpuIAPowerW = cpuPower.IaW;
            snap.CpuGtPowerW = cpuPower.GtW;
            snap.CpuDramPowerW = cpuPower.DramW;
        }
        if (caps.HasCpuTemperature && _hardware.TryReadCpuCoreTemperatures(out var coreTemps))
            snap.CpuCoreTemperaturesC = coreTemps.Select(t => double.IsNaN(t) ? (double?)null : t).ToList();
        snap.CpuVoltageV = _hardware.TryReadCpuVoltage(out var cpuVolts) ? cpuVolts : null;
        if (caps.HasPchTemperature && _hardware.TryReadPchTemperature(out var pch, out var pchSource))
        {
            snap.PchTemperatureC = pch;
            snap.PchTemperatureSource = pchSource;
        }
        _hardware.TryReadMemoryTemperatures(out var memReadings);
        return memReadings;
    }

    /// <summary>Polls OS telemetry independently of the dGPU's sleep state.</summary>
    private MemoryHardwareInfo? PollOs(TelemetrySnapshot snap, OsHardwareProvider os, HardwareCapabilities caps)
    {
        (snap.CpuUsagePercent, snap.CpuFrequencyMhz) = os.GetCpuTelemetry();
        if (caps.HasNpu)
        {
            if (Environment.TickCount64 >= _nextNpuPollMs)
            {
                _cachedNpuUsage = os.TryGetNpuUsagePercent(out bool warmingUp);
                // Retry a rate-counter baseline on the very next poll, not ten seconds later.
                _nextNpuPollMs = warmingUp ? 0 : Environment.TickCount64 + TelemetryCadence.NpuUsageMs;
            }
            snap.NpuUsagePercent = _cachedNpuUsage;
        }
        if (caps.HasBattery)
        {
            if (Environment.TickCount64 >= _nextBatteryPollMs)
            {
                _cachedBattery = os.GetBatteryDetails();
                _nextBatteryPollMs = Environment.TickCount64 + TelemetryCadence.BatteryMs;
            }
            ApplyBattery(snap, _cachedBattery);
        }
        if (os.TryGetMemoryStatus(out var memUsed, out var memTotal, out var memUsagePercent))
        {
            snap.MemoryUsedGb = memUsed;
            snap.MemoryTotalGb = memTotal;
            snap.MemoryUsagePercent = memUsagePercent;
        }
        var memInfo = os.GetMemoryHardwareInfo();
        if (memInfo is not null)
        {
            snap.MemoryModuleCount = memInfo.Modules > 0 ? memInfo.Modules : null;
            snap.MemorySlotCount = memInfo.Slots > 0 ? memInfo.Slots : null;
            snap.MemoryType = memInfo.Type;
            snap.MemorySpeedMts = memInfo.SpeedMts > 0 ? memInfo.SpeedMts : null;
        }
        if (OsHardwareProvider.TryGetDiskStatus("C:\\", out var diskUsed, out var diskTotal, out var diskUsage))
        {
            snap.DiskUsedGb = diskUsed;
            snap.DiskTotalGb = diskTotal;
            snap.DiskUsagePercent = diskUsage;
        }
        snap.Disks = os.GetDiskTelemetry(out var highestTemperatureC);
        snap.DiskTemperatureC = caps.HasDiskTemperature ? highestTemperatureC : null;
        return memInfo;
    }

    internal static void ApplyBattery(TelemetrySnapshot snap, BatteryDetailedInfo? battery)
    {
        snap.BatteryPercent = battery?.Percent;
        snap.BatteryStatus = battery?.StatusText ?? "—";
        snap.BatteryChargeW = battery?.ChargeRateW;
        snap.BatteryDischargeW = battery?.DischargeRateW;
        snap.BatteryVoltageV = battery?.VoltageV;
    }

    private static void ApplyMockTelemetry(TelemetrySnapshot snap, HardwareCapabilities caps)
    {
        bool intelSensors = caps.CpuVendor == CpuVendor.Intel && caps.HasPawnIo;
        snap.CpuName = SafeModeData.CpuName;
        snap.CpuUsagePercent = 23.5;
        snap.CpuFrequencyMhz = 4680;
        if (caps.HasCpuTemperature)
        {
            snap.CpuTemperatureC = 54;
            if (intelSensors) snap.CpuCoreTemperaturesC = [52, 54, 53, 55, 51, 56, 58, 54];
        }
        if (caps.HasCpuPower && caps.HasPawnIo && caps.CpuVendor is CpuVendor.Intel or CpuVendor.Amd)
        {
            snap.CpuPowerW = 42;
            snap.CpuIAPowerW = 32.4;
            snap.CpuGtPowerW = 4.8;
            snap.CpuDramPowerW = 2.4;
            snap.CpuVoltageV = 1.235;
        }
        if (intelSensors && caps.HasPchTemperature)
        {
            snap.PchTemperatureC = 45;
            snap.PchTemperatureSource = "Safe mode";
        }

        snap.GpuName = caps.HasDiscreteGpu ? SafeModeData.GpuName :
            caps.HasIntegratedGpu ? SafeModeData.IntegratedGpuName : "—";
        if (caps.HasDiscreteGpu || caps.HasIntegratedGpu) snap.GpuUsagePercent = 17;
        if (caps.HasGpuTemperature) snap.GpuTemperatureC = 46;
        if (caps.HasDiscreteGpu)
        {
            snap.GpuPowerState = GpuPowerState.Active;
            snap.GpuClockMhz = 2100;
            snap.GpuMemoryClockMhz = 1750;
            if (caps.HasNvidiaGpu) snap.GpuMemoryClockEffectiveMhz = 28002;
            if (caps.HasGpuTemperature)
            {
                snap.GpuHotspotTemperatureC = 51;
                snap.GpuMemoryTemperatureC = 58;
            }
            if (caps.HasGpuPower)
            {
                snap.GpuPowerW = 28;
                snap.GpuAuxPowerW = 22.9;
            }
            snap.GpuMemoryUsedMb = 1536;
            snap.GpuMemoryTotalMb = 24576;
        }
        var mockReadings = new List<GpuTelemetryReading>();
        if (caps.HasDiscreteGpu)
        {
            mockReadings.Add(new GpuTelemetryReading
            {
                Id = caps.Gpus.FirstOrDefault(g => g.IsDiscrete)?.Id ?? "safe:discrete",
                Name = SafeModeData.GpuName,
                IsDiscrete = true,
                Vendor = GpuVendor.Nvidia,
                PowerState = GpuPowerState.Active,
                UsagePercent = 17,
                ClockMhz = 2100,
                MemoryClockMhz = 1750,
                MemoryClockEffectiveMhz = caps.HasNvidiaGpu ? 28002 : null,
                TemperatureC = caps.HasGpuTemperature ? 46 : null,
                HotspotTemperatureC = caps.HasGpuTemperature ? 51 : null,
                MemoryTemperatureC = caps.HasGpuTemperature ? 58 : null,
                PowerW = caps.HasGpuPower ? 28 : null,
                AuxPowerW = caps.HasGpuPower ? 22.9 : null,
                MemoryUsedMb = 1536,
                MemoryTotalMb = 24576,
            });
        }
        if (caps.HasIntegratedGpu)
        {
            mockReadings.Add(new GpuTelemetryReading
            {
                Id = caps.Gpus.FirstOrDefault(g => !g.IsDiscrete)?.Id ?? "safe:integrated",
                Name = SafeModeData.IntegratedGpuName,
                IsDiscrete = false,
                Vendor = caps.HasAmdGpu ? GpuVendor.Amd : GpuVendor.Intel,
                PowerState = GpuPowerState.Active,
                UsagePercent = 17,
                ClockMhz = caps.HasGpuTemperature ? 1200 : null,
                TemperatureC = caps.HasGpuTemperature ? 45 : null,
            });
        }
        snap.GpuReadings = mockReadings;
        snap.NpuName = caps.HasNpu ? SafeModeData.NpuName : null;
        if (caps.HasNpu && caps.HasNpuUsage) snap.NpuUsagePercent = 4.5;
        if (caps.HasBattery) ApplyBattery(snap, SafeModeData.CreateBatteryDetails());

        bool dimmSensors = intelSensors && caps.HasMemoryTemperature;
        snap.MemoryUsagePercent = 38.4;
        snap.MemoryUsedGb = 12.3;
        snap.MemoryTotalGb = 32;
        snap.MemoryModuleCount = 2;
        snap.MemorySlotCount = 4;
        snap.MemoryType = "DDR5";
        snap.MemorySpeedMts = 4800;
        snap.MemoryModules =
        [
            new MemoryModuleTelemetry { Locator = "Controller0-ChannelA-DIMM1", BankLabel = "BANK 0", CapacityGb = 16, SpeedMts = 4800, TemperatureC = dimmSensors ? 43 : null },
            new MemoryModuleTelemetry { Locator = "Controller0-ChannelB-DIMM1", BankLabel = "BANK 1", CapacityGb = 16, SpeedMts = 4800, TemperatureC = dimmSensors ? 41 : null },
        ];
        snap.MemoryTemperatureC = snap.MemoryModules.Max(m => m.TemperatureC);
        snap.DiskUsagePercent = 61.2;
        snap.DiskUsedGb = 610.4;
        snap.DiskTotalGb = 1000;
        snap.Disks =
        [
            new DiskTelemetry { Index = 1, Model = "NVMe SSD 1 (safe mode)", Interface = "NVMe", SizeGb = 1024, TemperatureC = caps.HasDiskTemperature ? 39 : null, Temperature2C = caps.HasDiskTemperature ? 31 : null },
            new DiskTelemetry { Index = 2, Model = "NVMe SSD 2 (safe mode)", Interface = "NVMe", SizeGb = 2048, TemperatureC = caps.HasDiskTemperature ? 36 : null, Temperature2C = caps.HasDiskTemperature ? 29 : null },
        ];
        snap.DiskTemperatureC = snap.Disks.Max(d => d.TemperatureC);
    }

    private async Task TimerPollAsync()
    {
        // A slow poll (nvidia-smi/LHM) can take longer than a 1 s interval; never queue
        // overlapping timer callbacks. Explicit PollOnceAsync calls still wait for the gate.
        if (_disposed) return;
        bool background = _paused;
        if (background && !_backgroundPolling) return;
        if (Interlocked.Exchange(ref _timerPollActive, 1) != 0) return;
        try
        {
            if (background) await PollBackgroundOnceAsync().ConfigureAwait(false);
            else await PollOnceAsync().ConfigureAwait(false);
        }
        catch (Exception ex) { AppEnvironment.Log("Telemetry poll failed", ex); }
        finally { Volatile.Write(ref _timerPollActive, 0); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _timer.Dispose(); } catch { }
        bool locked = false;
        try { locked = _gate.Wait(TelemetryCadence.DisposeGateWaitMs); } catch { }
        if (!locked)
        {
            // A poll is still using these resources; never dispose them concurrently.
            AppEnvironment.Log("Telemetry dispose skipped: poll still active");
            return;
        }
        try
        {
            try { _lhm?.Dispose(); } catch { }
        }
        finally
        {
            // Keep the semaphore alive: a late timer callback may still be unwinding.
            try { _gate.Release(); } catch { }
        }
    }
}
