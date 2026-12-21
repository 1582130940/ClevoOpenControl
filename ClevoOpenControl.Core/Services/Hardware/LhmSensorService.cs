// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using LibreHardwareMonitor.Hardware;

namespace ClevoOpenControl.Services.Hardware;

public sealed class LhmGpuSample
{
    public double? CoreTempC { get; init; }
    public double? MemoryTempC { get; init; }
    public double? CoreVoltageV { get; init; }
    public double? CoreClockMhz { get; init; }
    public double? MemoryClockMhz { get; init; }
    public double? PowerW { get; init; }
    public double? UsagePercent { get; init; }
    public double? MemoryUsedMb { get; init; }
    public double? MemoryTotalMb { get; init; }

    // Count recognized readings, not merely the presence of a Clock/SmallData sensor.
    internal bool HasTelemetry => CoreTempC.HasValue || MemoryTempC.HasValue || CoreClockMhz.HasValue ||
        MemoryClockMhz.HasValue || PowerW.HasValue || UsagePercent.HasValue || MemoryUsedMb.HasValue || MemoryTotalMb.HasValue;
}

internal sealed class LhmSampleCache
{
    private LhmGpuSample? _sample;
    private long _nextReadMs;

    internal LhmGpuSample? GetOrRefresh(long nowMs, Func<LhmGpuSample?> read)
    {
        if (nowMs < _nextReadMs) return _sample;
        // Expire first: a failed/empty read must never extend the previous sample's lifetime.
        _sample = null;
        _nextReadMs = nowMs + 120_000;
        if (read() is { HasTelemetry: true } fresh)
        {
            _sample = fresh;
            _nextReadMs = nowMs + 10_000;
        }
        return _sample;
    }

    internal void Invalidate()
    {
        // Sleep/disable invalidates live readings, not an ongoing failure cooldown.
        if (_sample is null) return;
        _sample = null;
        _nextReadMs = 0;
    }
}

/// <summary>
/// Optional GPU sensor enhancement provider using LibreHardwareMonitorLib (MPL-2.0).
/// Only the GPU group is opened; its NVAPI backend exposes the GPU memory junction
/// temperature (VRAM) that nvidia-smi does not report on many laptop GPUs.
/// On hybrid systems one GPU is selected by priority (NVIDIA, AMD, Intel) so the integrated
/// GPU's sensors are never mixed into the discrete GPU fields.
/// Cache the sample, not the Computer: LHM's NVIDIA group runs a one-second background
/// refresh task for as long as it stays open, defeating wake-free D3 sleep detection.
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
    private readonly object _gate = new();
    private readonly LhmSampleCache _cache = new();
    private bool _disposed;

    public LhmGpuSample? Sample()
    {
        lock (_gate)
        {
            if (_disposed || AppEnvironment.IsSafeMode) return null;
            return _cache.GetOrRefresh(Environment.TickCount64, ReadSample);
        }
    }

    internal void Invalidate()
    {
        lock (_gate) _cache.Invalidate();
    }

    private static LhmGpuSample? ReadSample()
    {
        Computer? computer = null;
        try
        {
            computer = new Computer
            {
                IsCpuEnabled = false,
                IsGpuEnabled = true,
                IsMotherboardEnabled = false,
                IsMemoryEnabled = false,
                IsStorageEnabled = false,
                IsControllerEnabled = false,
                IsNetworkEnabled = false,
                IsBatteryEnabled = false,
                IsPowerMonitorEnabled = false,
                IsPsuEnabled = false,
            };
            computer.Open();
            IHardware? gpu = null;
            foreach (var hardware in computer.Hardware)
            {
                if (!IsGpu(hardware.HardwareType)) continue;
                if (gpu is null || PreferGpu(hardware, gpu)) gpu = hardware;
            }
            if (gpu is null) return null;
            gpu.Update();
            double? coreTemp = null, memoryTemp = null, voltage = null, coreClock = null, memoryClock = null;
            double? power = null, usage = null, memUsed = null, memTotal = null;
            int powerRank = int.MaxValue;
            foreach (var sensor in gpu.Sensors)
            {
                if (sensor.Value is not { } value || !double.IsFinite(value) || value < 0) continue;
                switch (sensor.SensorType)
                {
                    case SensorType.Temperature when value is > 0 and < 150:
                        if (sensor.Name.Contains("Memory Junction", StringComparison.OrdinalIgnoreCase) ||
                            sensor.Name.Contains("VRAM", StringComparison.OrdinalIgnoreCase))
                            memoryTemp = value;
                        else if (sensor.Name.Contains("GPU Core", StringComparison.OrdinalIgnoreCase) ||
                                 sensor.Name.Equals("GPU", StringComparison.OrdinalIgnoreCase))
                            coreTemp ??= value;
                        else if (sensor.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase))
                            memoryTemp ??= value;
                        break;
                    case SensorType.Voltage when value > 0:
                        voltage ??= value;
                        break;
                    case SensorType.Clock when value > 0:
                        if (sensor.Name.Contains("GPU Memory", StringComparison.OrdinalIgnoreCase)) memoryClock ??= value;
                        else if (sensor.Name.Contains("GPU Core", StringComparison.OrdinalIgnoreCase)) coreClock ??= value;
                        break;
                    case SensorType.Load when value <= 100:
                        if (sensor.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase) ||
                            sensor.Name.Equals("GPU", StringComparison.OrdinalIgnoreCase))
                            usage ??= value;
                        break;
                    case SensorType.Power:
                        int rank = PowerSensorRank(sensor.Name);
                        if (rank < powerRank)
                        {
                            powerRank = rank;
                            power = value;
                        }
                        break;
                    case SensorType.SmallData:
                        if (sensor.Name.Contains("GPU Memory Used", StringComparison.OrdinalIgnoreCase)) memUsed ??= value;
                        else if (value > 0 && sensor.Name.Contains("GPU Memory Total", StringComparison.OrdinalIgnoreCase)) memTotal ??= value;
                        break;
                }
            }
            return new LhmGpuSample
            {
                CoreTempC = coreTemp,
                MemoryTempC = memoryTemp,
                CoreVoltageV = voltage,
                CoreClockMhz = coreClock,
                MemoryClockMhz = memoryClock,
                PowerW = power,
                UsagePercent = usage,
                MemoryUsedMb = memUsed,
                MemoryTotalMb = memTotal,
            };
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("LibreHardwareMonitor GPU sample failed", ex);
            return null;
        }
        finally
        {
            try { computer?.Close(); } catch { }
        }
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

    private static bool PreferGpu(IHardware candidate, IHardware current)
    {
        int candidateRank = GpuRank(candidate.HardwareType);
        int currentRank = GpuRank(current.HardwareType);
        if (candidateRank != currentRank) return candidateRank < currentRank;
        // Same vendor family (for example AMD dGPU + AMD iGPU): prefer the discrete adapter.
        bool candidateDiscrete = OsHardwareProvider.IsDiscreteGpuName(candidate.Name);
        bool currentDiscrete = OsHardwareProvider.IsDiscreteGpuName(current.Name);
        return candidateDiscrete && !currentDiscrete;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _cache.Invalidate();
        }
    }
}
