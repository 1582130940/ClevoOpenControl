// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using LibreHardwareMonitor.Hardware;

namespace ClevoOpenControl.Services.Hardware;

public sealed class LhmGpuSample
{
    public double? CoreTempC { get; init; }
    public double? HotspotTempC { get; init; }
    public double? MemoryTempC { get; init; }
    public double? CoreVoltageV { get; init; }
    public double? CoreClockMhz { get; init; }
    public double? MemoryClockMhz { get; init; }
    public double? PowerW { get; init; }
    public double? AuxPowerW { get; init; }
    public double? UsagePercent { get; init; }
    public double? MemoryUsedMb { get; init; }
    public double? MemoryTotalMb { get; init; }

    // Count recognized readings, not merely the presence of a Clock/SmallData sensor.
    internal bool HasTelemetry => CoreTempC.HasValue || HotspotTempC.HasValue || MemoryTempC.HasValue ||
        CoreClockMhz.HasValue || MemoryClockMhz.HasValue || PowerW.HasValue || AuxPowerW.HasValue ||
        UsagePercent.HasValue || MemoryUsedMb.HasValue || MemoryTotalMb.HasValue;
}

public sealed record LhmGpuEntry(string Name, HardwareType Type, LhmGpuSample Sample);

public sealed class LhmCpuSample
{
    public double? PackageTempC { get; init; }
    public IReadOnlyList<double?> CoreTempsC { get; init; } = [];
    public double? PackagePowerW { get; init; }
    public double? IaPowerW { get; init; }
    public double? GtPowerW { get; init; }
    public double? DramPowerW { get; init; }
    public double? VoltageV { get; init; }

    internal bool HasTelemetry => PackageTempC.HasValue || CoreTempsC.Any(v => v.HasValue) ||
        PackagePowerW.HasValue || IaPowerW.HasValue || GtPowerW.HasValue || DramPowerW.HasValue || VoltageV.HasValue;
}

public sealed class LhmMemorySample
{
    public int? Index { get; init; }
    public string Name { get; init; } = string.Empty;
    public double? TemperatureC { get; init; }
    public double? Temperature2C { get; init; }

    internal bool HasTelemetry => TemperatureC.HasValue || Temperature2C.HasValue;
}

public sealed class LhmStorageSample
{
    public string Name { get; init; } = string.Empty;
    public double? TemperatureC { get; init; }
    public double? Temperature2C { get; init; }

    internal bool HasTelemetry => TemperatureC.HasValue || Temperature2C.HasValue;
}

/// <summary>Sensor groups opened in one LibreHardwareMonitor pass.</summary>
[Flags]
public enum LhmSensorGroups
{
    None = 0,
    Cpu = 1,
    Gpu = 2,
    Motherboard = 4,
    Memory = 8,
    Storage = 16,
    All = Cpu | Gpu | Motherboard | Memory | Storage,
}

/// <summary>One cached LibreHardwareMonitor pass covering every supported hardware group.</summary>
public sealed class LhmSnapshot
{
    public IReadOnlyList<LhmGpuEntry> Gpus { get; init; } = [];
    public LhmCpuSample? Cpu { get; init; }
    public IReadOnlyList<LhmMemorySample> Memory { get; init; } = [];
    public IReadOnlyList<LhmStorageSample> Storage { get; init; } = [];
    public double? PchTemperatureC { get; init; }

    internal bool HasAnyTelemetry => Gpus.Any(e => e.Sample.HasTelemetry) ||
        Cpu is { HasTelemetry: true } || Memory.Any(m => m.HasTelemetry) ||
        Storage.Any(s => s.HasTelemetry) || PchTemperatureC.HasValue;
}

internal sealed class LhmSnapshotCache
{
    internal const int CacheLifetimeMs = TelemetryCadence.LhmSampleMs;
    internal const int FailureCooldownMs = TelemetryCadence.LhmFailureCooldownMs;

    private LhmSnapshot? _snapshot;
    private long _nextReadMs;
    private bool _cachedWithGpu;

    internal LhmSnapshot? GetOrRefresh(long nowMs, bool includeGpu, Func<LhmSnapshot?> read)
    {
        if (nowMs < _nextReadMs && (_snapshot is null || !includeGpu || _cachedWithGpu))
            return _snapshot;
        // Expire first: a failed/empty read must never extend the previous sample's lifetime.
        _snapshot = null;
        _cachedWithGpu = false;
        _nextReadMs = nowMs + FailureCooldownMs;
        if (read() is { HasAnyTelemetry: true } fresh)
        {
            _snapshot = fresh;
            _cachedWithGpu = includeGpu;
            _nextReadMs = nowMs + CacheLifetimeMs;
        }
        return _snapshot;
    }

    internal void Reset()
    {
        _snapshot = null;
        _cachedWithGpu = false;
        _nextReadMs = 0;
    }
}

/// <summary>
/// Sensor enrichment provider using LibreHardwareMonitorLib (MPL-2.0) with its bundled
/// PawnIO modules. CPU, GPU, memory, motherboard and storage groups run in one short-lived
/// pass; every group is optional and only fills values that the native/vendor providers did
/// not report. The Computer is always closed after sampling because LHM's NVIDIA group runs
/// a background refresh task while open, which would defeat wake-free D3 sleep detection.
/// </summary>
public sealed class LhmSensorService : IDisposable
{
    private static readonly string[] PowerSensorPriority =
    [
        "GPU Package",
        "GPU Board Power",
        "GPU Power",
        "GPU PPT",
        "GPU Core",
        "Board Power",
        "Total Graphics Power",
        "Power",
    ];
    private const int StaleGraceMs = TelemetryCadence.LhmStaleGraceMs;
    private const int SampleWatchdogMs = TelemetryCadence.LhmWatchdogMs;
    private readonly object _gate = new();
    private readonly LhmSnapshotCache _cache = new();
    private LhmSnapshot? _latest;
    private LhmSensorGroups _latestGroups;
    private long _latestExpiresMs;
    private long _retryAtMs;
    private long _sampleStartedMs;
    private long _sampleGeneration;
    private int _consecutiveFailures;
    private int _inFlightSamples;
    private bool _sampling;
    private bool _disposed;

    public LhmGpuSample? Sample()
    {
        var entries = SampleAll();
        if (entries is null || entries.Count == 0) return null;
        LhmGpuEntry best = entries[0];
        foreach (var entry in entries.Skip(1))
            if (PreferEntry(entry, best)) best = entry;
        return best.Sample;
    }

    /// <summary>Returns every GPU entry reported by LHM; names come from the hardware node.</summary>
    public IReadOnlyList<LhmGpuEntry>? SampleAll() => SampleSnapshot(includeGpu: true)?.Gpus;

    /// <summary>
    /// Returns a cached or freshly sampled snapshot. When <paramref name="includeGpu"/> is
    /// false the GPU group is not opened, so a sleeping discrete GPU is never woken by the
    /// system sensor fallback.
    /// </summary>
    public LhmSnapshot? SampleSnapshot(bool includeGpu = true)
    {
        lock (_gate)
        {
            if (_disposed || AppEnvironment.IsSafeMode) return null;
            var groups = includeGpu ? LhmSensorGroups.All : LhmSensorGroups.All & ~LhmSensorGroups.Gpu;
            return _cache.GetOrRefresh(Environment.TickCount64, includeGpu, () => ReadSamples(groups));
        }
    }

    /// <summary>
    /// Returns the latest cached snapshot immediately. An expired or missing group starts a
    /// single background sampling pass instead of blocking the telemetry poll; a slow or hung
    /// native sensor read therefore cannot freeze readings, fan control or the UI thread.
    /// </summary>
    public LhmSnapshot? GetLatestSnapshot(LhmSensorGroups groups)
    {
        if (groups == LhmSensorGroups.None) return null;
        lock (_gate)
        {
            if (_disposed || AppEnvironment.IsSafeMode) return null;
            long now = Environment.TickCount64;
            bool covers = _latest is not null && (_latestGroups & groups) == groups;
            if (covers && now < _latestExpiresMs) return _latest;
            bool stale = covers && LhmSupervisionRules.CanServeStale(now, _latestExpiresMs, StaleGraceMs);
            if (_sampling)
            {
                if (!LhmSupervisionRules.IsHung(now, _sampleStartedMs, SampleWatchdogMs))
                    return stale ? _latest : null;
                // The native pass ignored the watchdog: abandon its generation, back off and
                // let a later attempt open a fresh Computer instead of staying stuck forever.
                AppEnvironment.Log("LibreHardwareMonitor sample timed out; restarting sensor pass with backoff");
                _sampleGeneration++;
                _sampling = false;
                _consecutiveFailures++;
                _retryAtMs = now + LhmSupervisionRules.RetryDelayMs(_consecutiveFailures);
            }
            if (now < _retryAtMs || !LhmSupervisionRules.CanStartSample(_inFlightSamples))
                return stale ? _latest : null;
            StartBackgroundSampleLocked(groups, now);
            return stale ? _latest : null;
        }
    }

    private void StartBackgroundSampleLocked(LhmSensorGroups groups, long now)
    {
        _sampling = true;
        _sampleStartedMs = now;
        _inFlightSamples++;
        long generation = ++_sampleGeneration;
        _ = Task.Run(() =>
        {
            var fresh = ReadSamples(groups);
            lock (_gate)
            {
                if (_inFlightSamples > 0) _inFlightSamples--;
                if (_disposed || generation != _sampleGeneration) return;
                _sampling = false;
                if (fresh is { HasAnyTelemetry: true })
                {
                    _consecutiveFailures = 0;
                    _latest = fresh;
                    _latestGroups = groups;
                    _latestExpiresMs = Environment.TickCount64 + LhmSnapshotCache.CacheLifetimeMs;
                    _retryAtMs = 0;
                }
                else
                {
                    _consecutiveFailures++;
                    _retryAtMs = Environment.TickCount64 + LhmSupervisionRules.RetryDelayMs(_consecutiveFailures);
                }
            }
        });
    }

    /// <summary>Drops cached readings after GPU wake or resume so the next pass starts fresh.</summary>
    internal void Invalidate()
    {
        lock (_gate)
        {
            _cache.Reset();
            _latest = null;
            _latestGroups = LhmSensorGroups.None;
            _latestExpiresMs = 0;
            _retryAtMs = 0;
            _sampleGeneration++;
            _sampling = false;
            _consecutiveFailures = 0;
        }
    }

    private static LhmSnapshot? ReadSamples(LhmSensorGroups groups)
    {
        Computer? computer = null;
        try
        {
            computer = new Computer
            {
                IsCpuEnabled = groups.HasFlag(LhmSensorGroups.Cpu),
                IsGpuEnabled = groups.HasFlag(LhmSensorGroups.Gpu),
                IsMotherboardEnabled = groups.HasFlag(LhmSensorGroups.Motherboard),
                IsMemoryEnabled = groups.HasFlag(LhmSensorGroups.Memory),
                IsStorageEnabled = groups.HasFlag(LhmSensorGroups.Storage),
                IsControllerEnabled = false,
                IsNetworkEnabled = false,
                IsBatteryEnabled = false,
                IsPowerMonitorEnabled = false,
                IsPsuEnabled = false,
            };
            computer.Open();
            var hardware = new List<IHardware>();
            foreach (var root in computer.Hardware)
                CollectHardware(root, hardware);

            var gpus = new List<LhmGpuEntry>();
            var memory = new List<LhmMemorySample>();
            var storage = new List<LhmStorageSample>();
            IHardware? cpuHardware = null;
            double? pchTemp = null;
            foreach (var hw in hardware)
            {
                HardwareType type = hw.HardwareType;
                if (IsGpu(type))
                {
                    gpus.Add(new LhmGpuEntry(hw.Name?.Trim() ?? string.Empty, type, ReadGpuSample(hw)));
                    continue;
                }
                if (type == HardwareType.Cpu && cpuHardware is null)
                {
                    cpuHardware = hw;
                    continue;
                }
                if (type == HardwareType.Memory)
                {
                    var sample = ReadMemorySample(hw);
                    if (sample.HasTelemetry) memory.Add(sample);
                    continue;
                }
                if (type == HardwareType.Storage)
                {
                    var sample = ReadStorageSample(hw);
                    if (sample.HasTelemetry) storage.Add(sample);
                    continue;
                }
                if (!pchTemp.HasValue)
                    pchTemp = FindPchTemperature(hw);
            }

            LhmCpuSample? cpu = cpuHardware is null ? null : ReadCpuSample(cpuHardware);
            if (cpu is { HasTelemetry: false }) cpu = null;
            return new LhmSnapshot
            {
                Gpus = gpus,
                Cpu = cpu,
                Memory = memory,
                Storage = storage,
                PchTemperatureC = pchTemp,
            };
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("LibreHardwareMonitor sensor sample failed", ex);
            return null;
        }
        finally
        {
            try { computer?.Close(); } catch { }
        }
    }

    private static void CollectHardware(IHardware hardware, List<IHardware> result)
    {
        try { hardware.Update(); }
        catch { /* unsupported group remains empty */ }
        result.Add(hardware);
        foreach (var sub in hardware.SubHardware)
            CollectHardware(sub, result);
    }

    private static LhmCpuSample? ReadCpuSample(IHardware cpu)
    {
        double? packageTemp = null, amdTdieTemp = null, amdTctlTemp = null;
        double? packagePower = null, iaPower = null, gtPower = null, dramPower = null, voltage = null;
        var coreTemps = new List<double?>();
        foreach (var sensor in cpu.Sensors)
        {
            string name = sensor.Name ?? string.Empty;
            switch (sensor.SensorType)
            {
                case SensorType.Temperature:
                    double? temp = ReadNumber(sensor, 0.1, 150);
                    if (!temp.HasValue) break;
                    if (name.Contains("Package", StringComparison.OrdinalIgnoreCase))
                        packageTemp ??= temp;
                    else if (name.StartsWith("Core (", StringComparison.OrdinalIgnoreCase) &&
                             (name.Contains("Tctl", StringComparison.OrdinalIgnoreCase) ||
                              name.Contains("Tdie", StringComparison.OrdinalIgnoreCase)))
                    {
                        // AMD LHM exposes the aggregate die temperature as Core (Tctl/Tdie),
                        // Core (Tdie) or Core (Tctl) instead of an Intel-style Package sensor.
                        if (name.Contains("Tctl/Tdie", StringComparison.OrdinalIgnoreCase))
                            packageTemp ??= temp;
                        else if (name.Contains("Tdie", StringComparison.OrdinalIgnoreCase))
                            amdTdieTemp ??= temp;
                        else amdTctlTemp ??= temp;
                    }
                    else if (IsCoreTemperature(name))
                        coreTemps.Add(temp);
                    break;
                case SensorType.Power:
                    double? power = ReadNumber(sensor, 0, 1000);
                    if (!power.HasValue) break;
                    if (name.Contains("Package", StringComparison.OrdinalIgnoreCase))
                        packagePower ??= power;
                    else if (name.Equals("CPU Core", StringComparison.OrdinalIgnoreCase) ||
                             name.Contains("Cores", StringComparison.OrdinalIgnoreCase) ||
                             name.Contains("IA Cores", StringComparison.OrdinalIgnoreCase))
                        iaPower ??= power;
                    else if (name.Contains("Graphics", StringComparison.OrdinalIgnoreCase) ||
                             name.Contains("GT", StringComparison.OrdinalIgnoreCase))
                        gtPower ??= power;
                    else if (name.Contains("Memory", StringComparison.OrdinalIgnoreCase) ||
                             name.Contains("DRAM", StringComparison.OrdinalIgnoreCase))
                        dramPower ??= power;
                    break;
                case SensorType.Voltage:
                    double? volts = ReadNumber(sensor, 0.2, 2.5);
                    if (volts.HasValue &&
                        (name.Contains("CPU Core", StringComparison.OrdinalIgnoreCase) ||
                         name.Contains("Vcore", StringComparison.OrdinalIgnoreCase)))
                        voltage ??= volts;
                    break;
            }
        }
        return new LhmCpuSample
        {
            PackageTempC = packageTemp ?? amdTdieTemp ?? amdTctlTemp,
            CoreTempsC = coreTemps,
            PackagePowerW = packagePower,
            IaPowerW = iaPower,
            GtPowerW = gtPower,
            DramPowerW = dramPower,
            VoltageV = voltage,
        };
    }

    private static bool IsCoreTemperature(string name) =>
        !name.Contains("Max", StringComparison.OrdinalIgnoreCase) &&
        !name.Contains("Average", StringComparison.OrdinalIgnoreCase) &&
        (name.StartsWith("CPU Core #", StringComparison.OrdinalIgnoreCase) ||
         name.StartsWith("Core #", StringComparison.OrdinalIgnoreCase) ||
         name.StartsWith("P-Core #", StringComparison.OrdinalIgnoreCase) ||
         name.StartsWith("E-Core #", StringComparison.OrdinalIgnoreCase));

    private static LhmMemorySample ReadMemorySample(IHardware hardware)
    {
        double? first = null, second = null;
        foreach (var sensor in hardware.Sensors)
        {
            if (sensor.SensorType != SensorType.Temperature) continue;
            double? temp = ReadNumber(sensor, 0.1, 125);
            if (!temp.HasValue) continue;
            string name = sensor.Name ?? string.Empty;
            if (name.Contains("Warning", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Critical", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.Contains("Sensor 2", StringComparison.OrdinalIgnoreCase)) second ??= temp;
            else first ??= temp;
        }
        return new LhmMemorySample
        {
            Index = ParseIndex(hardware.Name),
            Name = hardware.Name?.Trim() ?? string.Empty,
            TemperatureC = first ?? second,
            Temperature2C = first.HasValue ? second : null,
        };
    }

    private static LhmStorageSample ReadStorageSample(IHardware hardware)
    {
        double? composite = null, sensor1 = null, sensor2 = null, generic = null;
        foreach (var sensor in hardware.Sensors)
        {
            if (sensor.SensorType != SensorType.Temperature) continue;
            double? temp = ReadNumber(sensor, 0.1, 125);
            if (!temp.HasValue) continue;
            string name = sensor.Name ?? string.Empty;
            if (name.Contains("Warning", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Critical", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.Contains("Composite", StringComparison.OrdinalIgnoreCase)) composite ??= temp;
            else if (name.Contains("Sensor 2", StringComparison.OrdinalIgnoreCase)) sensor2 ??= temp;
            else if (name.Contains("Sensor 1", StringComparison.OrdinalIgnoreCase)) sensor1 ??= temp;
            else if (name.Contains("Temperature", StringComparison.OrdinalIgnoreCase)) generic ??= temp;
        }
        double? primary = composite ?? generic ?? sensor1 ?? sensor2;
        double? secondary = null;
        if (sensor2.HasValue && primary.HasValue && Math.Abs(sensor2.Value - primary.Value) >= 0.5)
            secondary = sensor2;
        else if (composite.HasValue && sensor1.HasValue && primary == composite &&
                 Math.Abs(sensor1.Value - composite.Value) >= 0.5)
            secondary = sensor1;
        return new LhmStorageSample
        {
            Name = hardware.Name?.Trim() ?? string.Empty,
            TemperatureC = primary,
            Temperature2C = secondary,
        };
    }

    private static double? FindPchTemperature(IHardware hardware)
    {
        double? generic = null;
        foreach (var sensor in hardware.Sensors)
        {
            if (sensor.SensorType != SensorType.Temperature) continue;
            string name = sensor.Name ?? string.Empty;
            if (!name.Contains("PCH", StringComparison.OrdinalIgnoreCase) &&
                !name.Contains("Chipset", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.Contains("Warning", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Critical", StringComparison.OrdinalIgnoreCase)) continue;
            double? temp = ReadNumber(sensor, 0.1, 125);
            if (!temp.HasValue) continue;
            if (name.Equals("PCH", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("PCH Core", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Chipset Core", StringComparison.OrdinalIgnoreCase))
                return temp;
            generic ??= temp;
        }
        return generic;
    }

    private static LhmGpuSample ReadGpuSample(IHardware gpu)
    {
        double? coreTemp = null, hotspotTemp = null, memoryTemp = null, voltage = null, coreClock = null, memoryClock = null;
        double? power = null, auxPower = null, usage = null, memUsed = null, memTotal = null;
        int powerRank = int.MaxValue;
        foreach (var sensor in gpu.Sensors)
        {
            if (sensor.Value is not { } value || !double.IsFinite(value) || value < 0) continue;
            string sensorName = sensor.Name ?? string.Empty;
            switch (sensor.SensorType)
            {
                case SensorType.Temperature when value is > 0 and < SensorPlausibility.MaxGpuTemperatureC:
                    if (sensorName.Contains("Memory Junction", StringComparison.OrdinalIgnoreCase) ||
                        sensorName.Contains("VRAM", StringComparison.OrdinalIgnoreCase) ||
                        sensorName.Contains("Memory", StringComparison.OrdinalIgnoreCase))
                        memoryTemp ??= value;
                    else if (sensorName.Contains("Hot Spot", StringComparison.OrdinalIgnoreCase) ||
                             sensorName.Contains("Hotspot", StringComparison.OrdinalIgnoreCase))
                        hotspotTemp ??= value;
                    else if (sensorName.Contains("GPU Core", StringComparison.OrdinalIgnoreCase) ||
                             sensorName.Equals("GPU", StringComparison.OrdinalIgnoreCase))
                        coreTemp ??= value;
                    break;
                case SensorType.Voltage when value > 0:
                    voltage ??= value;
                    break;
                case SensorType.Clock when value > 0:
                    if (sensorName.Contains("GPU Memory", StringComparison.OrdinalIgnoreCase)) memoryClock ??= value;
                    else if (sensorName.Contains("GPU Core", StringComparison.OrdinalIgnoreCase)) coreClock ??= value;
                    break;
                case SensorType.Load when value <= 100:
                    if (sensorName.Equals("GPU Core", StringComparison.OrdinalIgnoreCase) ||
                        sensorName.Equals("GPU", StringComparison.OrdinalIgnoreCase))
                        usage ??= value;
                    break;
                case SensorType.Power:
                    if (IsAuxPowerSensor(sensorName))
                    {
                        auxPower ??= value;
                        break;
                    }
                    int rank = PowerSensorRank(sensorName);
                    if (rank < powerRank)
                    {
                        powerRank = rank;
                        power = value;
                    }
                    break;
                case SensorType.SmallData:
                    if (sensorName.Contains("GPU Memory Used", StringComparison.OrdinalIgnoreCase)) memUsed ??= value;
                    else if (value > 0 && sensorName.Contains("GPU Memory Total", StringComparison.OrdinalIgnoreCase)) memTotal ??= value;
                    break;
            }
        }
        return new LhmGpuSample
        {
            CoreTempC = coreTemp,
            HotspotTempC = hotspotTemp,
            MemoryTempC = memoryTemp,
            CoreVoltageV = voltage,
            CoreClockMhz = coreClock,
            MemoryClockMhz = memoryClock,
            PowerW = power,
            AuxPowerW = auxPower,
            UsagePercent = usage,
            MemoryUsedMb = memUsed,
            MemoryTotalMb = memTotal,
        };
    }

    private static double? ReadNumber(ISensor sensor, double min, double max)
    {
        if (sensor.Value is not { } value) return null;
        double number = value;
        return double.IsFinite(number) && number >= min && number <= max ? number : null;
    }

    private static int? ParseIndex(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        int open = name.IndexOf('[');
        int close = open >= 0 ? name.IndexOf(']', open + 1) : -1;
        if (open >= 0 && close > open + 1 && int.TryParse(name[(open + 1)..close], out int bracketed))
            return bracketed;
        int end = name.Length - 1;
        while (end >= 0 && !char.IsDigit(name[end])) end--;
        if (end < 0) return null;
        int start = end;
        while (start > 0 && char.IsDigit(name[start - 1])) start--;
        return int.TryParse(name[start..(end + 1)], out int trailing) ? trailing : null;
    }

    private static bool IsAuxPowerSensor(string name) =>
        name.Contains("12VHPWR", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("12V HPWR", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("12V-2x6", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("12V-2X6", StringComparison.OrdinalIgnoreCase);

    private static bool PreferEntry(LhmGpuEntry candidate, LhmGpuEntry current)
    {
        int candidateRank = GpuRank(candidate.Type);
        int currentRank = GpuRank(current.Type);
        if (candidateRank != currentRank) return candidateRank < currentRank;
        bool candidateDiscrete = OsHardwareProvider.IsDiscreteGpuName(candidate.Name);
        bool currentDiscrete = OsHardwareProvider.IsDiscreteGpuName(current.Name);
        return candidateDiscrete && !currentDiscrete;
    }

    private static int PowerSensorRank(string name)
    {
        for (int i = 0; i < PowerSensorPriority.Length; i++)
            if (name.Contains(PowerSensorPriority[i], StringComparison.OrdinalIgnoreCase)) return i;
        return int.MaxValue;
    }

    private static bool IsGpu(HardwareType type) =>
        type is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel;

    private static int GpuRank(HardwareType type) => type switch
    {
        HardwareType.GpuNvidia => 0,
        HardwareType.GpuAmd => 1,
        HardwareType.GpuIntel => 2,
        _ => 3,
    };

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _cache.Reset();
            _latest = null;
            _latestGroups = LhmSensorGroups.None;
            _sampleGeneration++;
        }
    }
}
