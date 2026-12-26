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
    private LhmSensorService? _lhm;
    private int _intervalMs = 2000;
    private long _nextBatteryPollMs;
    private BatteryDetailedInfo? _cachedBattery;
    private long _nextFanPollMs;
    private FanStatus? _cachedFans;
    private bool _gpuWasSleeping;
    private readonly long _lhmPollNotBeforeMs = Environment.TickCount64 + 5000;
    // The first GPU Engine counter query loads the Windows provider (~0.3-1 s CPU); the app
    // defers it briefly so opening the app or starting at logon stays quiet.
    private long _nextNpuPollMs;
    private double? _cachedNpuUsage;
    private volatile bool _gpuSensorEnhancementEnabled = true;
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

    public TelemetryService(HardwareService hardware, int intervalMs = 2000, bool deferNpuSampling = false, bool periodic = true)
    {
        _hardware = hardware;
        _intervalMs = Math.Clamp(intervalMs, 500, 10000);
        if (deferNpuSampling) _nextNpuPollMs = Environment.TickCount64 + 8000;
        SeedNames();
        _timer = new System.Threading.Timer(_ => _ = TimerPollAsync(), null, periodic ? 300 : Timeout.Infinite, _intervalMs);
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
            _lhm?.Invalidate();
        }
        else if (_gpuWasSleeping)
        {
            _hardware.Os.RefreshGpuOnWake();
            // Never use EC temperatures/RPM cached before or during sleep on the first wake poll.
            _nextFanPollMs = 0;
        }
        _gpuWasSleeping = sleeping;
        return NewSnapshot(Current, state);
    }

    public async Task PollOnceAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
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
                caps.HasCpuFan &= (caps.FanChannelMask & 1) != 0;
                caps.HasGpuFan &= (caps.FanChannelMask & 6) != 0;
                caps.HasSystemFan &= (caps.FanChannelMask & 8) != 0;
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
            if (_disposed || Paused) return;
            Volatile.Write(ref _current, snap);
            Updated?.Invoke(this, snap);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Lightweight background-only read for the tray. Never starts PDH, LHM or full telemetry.</summary>
    public TelemetrySnapshot? ReadTraySnapshot()
    {
        if (_disposed || !Paused || !_gate.Wait(0)) return null;
        try
        {
            if (_disposed || !Paused) return null;
            var caps = _hardware.Capabilities;
            if (caps.IsSafeMode) return null;
            var snap = BeginSnapshot(caps);
            PollFastSensors(snap, caps);
            if (!IsSleeping(snap.GpuPowerState) && caps.HasNvidiaGpu)
            {
                var gpu = _hardware.Os.GetNvidiaTelemetrySample();
                snap.GpuTemperatureC = gpu.TempC;
                snap.GpuPowerW = gpu.PowerW;
            }
            ApplyFanStatus(snap, caps, _hardware.IsCurrentFanSample(_cachedFans) ? _cachedFans : null);
            if (_disposed) return null;
            // This partial sample is for the tray alone. Do not replace a full foreground
            // snapshot or publish an update to history and page subscribers.
            if (!Paused) return null;
            return snap;
        }
        finally { _gate.Release(); }
    }

    private int _fanGeneration = -1;
    private int _fanMask;

    private void PollFanStatus(HardwareCapabilities caps)
    {
        int generation = _hardware.FanControlGeneration;
        int mask = caps.HasFanControl ? caps.FanChannelMask : 0;
        if (mask == 0)
        {
            _cachedFans = null;
            _fanMask = 0;
            return;
        }
        if (mask == _fanMask && generation == _fanGeneration && Environment.TickCount64 < _nextFanPollMs) return;
        _fanMask = mask;
        _fanGeneration = generation;
        _cachedFans = _hardware.TryGetFanStatus(out var fans) && _hardware.IsCurrentFanSample(fans) ? fans : null;
        _hardware.ObserveFullDuty(_cachedFans);
        _nextFanPollMs = Environment.TickCount64 + (_hardware.HasManualFanOverride ? 1000 : 5000);
    }

    internal static void ApplyFanStatus(TelemetrySnapshot snap, HardwareCapabilities caps, FanStatus? fans)
    {
        if (!caps.HasFanControl) fans = null;
        snap.FanReadings = fans;
        int? Rpm(int slot) => fans is { HasRpm: true } && (fans.ReportedMask & (1 << slot)) != 0 ? fans.GetRpm(slot) : null;
        snap.CpuFanRpm = caps.HasCpuFan ? Rpm(0) : null;
        snap.SystemFanRpm = caps.HasSystemFan ? Rpm(3) : null;
        if (IsSleeping(snap.GpuPowerState)) return;
        // Physical fan slots: bit 1 = Fan 2 (GPU1), bit 2 = Fan 3 (GPU2/GPU 2). A sparse
        // mask may expose only slot 2; three-fan models expose both and must report both.
        bool hasFan2 = (caps.FanChannelMask & 0x02) != 0;
        bool hasFan3 = (caps.FanChannelMask & 0x04) != 0;
        bool useGpu2 = !hasFan2 && hasFan3;
        if (caps.HasGpuFan)
        {
            if (hasFan2)
            {
                snap.GpuFanRpm = Rpm(1);
                if (hasFan3) snap.GpuFan2Rpm = Rpm(2);
            }
            else if (hasFan3)
            {
                snap.GpuFanRpm = Rpm(2);
            }
        }
        if (caps.HasGpuTemperature) snap.GpuTemperatureC ??= useGpu2 ? fans?.Gpu2TemperatureC : fans?.GpuTemperatureC;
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
        bool anyDiscreteSleeping = false;
        foreach (var gpu in gpus)
        {
            var state = _hardware.DiscreteGpu.GetAdapterPowerState(gpu);
            if (gpu.IsDiscrete && IsSleeping(state)) anyDiscreteSleeping = true;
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

        if (!GpuSensorEnhancementEnabled)
        {
            _lhm?.Invalidate();
        }
        else if (!anyDiscreteSleeping && Environment.TickCount64 >= _lhmPollNotBeforeMs &&
                 readings.Any(r => !r.IsSleeping && NeedsLhm(r)))
        {
            _lhm ??= new LhmSensorService();
            if (_lhm.SampleAll() is { Count: > 0 } entries)
            {
                var used = new HashSet<int>();
                for (int i = 0; i < gpus.Count; i++)
                {
                    var gpu = gpus[i];
                    var reading = readings[i];
                    if (reading.IsSleeping) continue;
                    int index = GpuSelectionRules.MatchLhmEntry(entries, used, gpu.Name);
                    if (index < 0) continue;
                    used.Add(index);
                    var lhm = entries[index].Sample;
                    reading.TemperatureC ??= lhm.CoreTempC;
                    reading.HotspotTemperatureC ??= lhm.HotspotTempC;
                    reading.ClockMhz ??= lhm.CoreClockMhz;
                    reading.UsagePercent ??= lhm.UsagePercent;
                    if (gpu.IsDiscrete)
                    {
                        reading.MemoryTemperatureC ??= lhm.MemoryTempC;
                        reading.AuxPowerW ??= lhm.AuxPowerW;
                        if (!reading.MemoryClockMhz.HasValue && lhm.MemoryClockMhz.HasValue)
                        {
                            if (gpu.Vendor == GpuVendor.Nvidia)
                            {
                                var nv = os.GetNvidiaTelemetrySample(gpu.NvidiaIndex >= 0 ? gpu.NvidiaIndex : 0);
                                (reading.MemoryClockMhz, reading.MemoryClockEffectiveMhz) =
                                    OsHardwareProvider.NormalizeNvidiaMemoryClock(lhm.MemoryClockMhz,
                                        nv.MaxMemClockMhz, nv.MemBusWidthBits);
                            }
                            else reading.MemoryClockMhz = lhm.MemoryClockMhz;
                        }
                    }
                    reading.PowerW ??= lhm.PowerW;
                    reading.MemoryUsedMb ??= lhm.MemoryUsedMb;
                    reading.MemoryTotalMb ??= lhm.MemoryTotalMb;
                }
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
        double limit = laptop ? 500 : 2000;
        return value <= limit ? Math.Round(value, 1) : null;
    }

    private static bool NeedsLhm(GpuTelemetryReading reading) =>
        !reading.TemperatureC.HasValue || !reading.ClockMhz.HasValue || !reading.UsagePercent.HasValue ||
        (reading.IsDiscrete && (!reading.HotspotTemperatureC.HasValue || !reading.MemoryTemperatureC.HasValue ||
            !reading.MemoryClockMhz.HasValue || !reading.PowerW.HasValue || !reading.AuxPowerW.HasValue ||
            !reading.MemoryUsedMb.HasValue || !reading.MemoryTotalMb.HasValue));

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
                _nextNpuPollMs = warmingUp ? 0 : Environment.TickCount64 + 10_000;
            }
            snap.NpuUsagePercent = _cachedNpuUsage;
        }
        if (caps.HasBattery)
        {
            if (Environment.TickCount64 >= _nextBatteryPollMs)
            {
                _cachedBattery = os.GetBatteryDetails();
                _nextBatteryPollMs = Environment.TickCount64 + 10_000;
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
        }
        finally
        {
            // Keep the semaphore alive: a late timer callback may still be unwinding.
            try { _gate.Release(); } catch { }
        }
    }
}
