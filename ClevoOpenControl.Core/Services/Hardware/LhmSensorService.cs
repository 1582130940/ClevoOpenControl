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
}

/// <summary>
/// Optional GPU sensor enhancement provider using LibreHardwareMonitorLib (MPL-2.0).
/// Only the GPU group is opened; its NVAPI backend exposes the GPU memory junction
/// temperature (VRAM) that nvidia-smi does not report on many laptop GPUs.
/// On hybrid systems one GPU is selected by priority (NVIDIA, AMD, Intel) so the integrated
/// GPU's sensors are never mixed into the discrete GPU fields.
/// A Computer session is opened, sampled and closed on every call: LHM's NVIDIA group runs a
/// one-second background refresh task for as long as it stays open, so keeping it open would
/// keep polling NVAPI and defeat the wake-free D3 sleep detection.
/// </summary>
public sealed class LhmSensorService : IDisposable
{
    private static readonly TimeSpan FailureCooldown = TimeSpan.FromMinutes(2);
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
    private DateTime _lastFailureUtc = DateTime.MinValue;
    private bool _disposed;

    public LhmGpuSample? Sample()
    {
        lock (_gate)
        {
            if (_disposed || AppEnvironment.IsSafeMode) return null;
            if (DateTime.UtcNow - _lastFailureUtc < FailureCooldown) return null;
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
                if (gpu is null)
                {
                    _lastFailureUtc = DateTime.UtcNow;
                    return null;
                }
                gpu.Update();
                double? coreTemp = null, memoryTemp = null, voltage = null, coreClock = null, memoryClock = null;
                double? power = null, usage = null, memUsed = null, memTotal = null;
                int powerRank = int.MaxValue;
                bool any = false;
                foreach (var sensor in gpu.Sensors)
                {
                    if (!sensor.Value.HasValue) continue;
                    double value = sensor.Value.Value;
                    if (!double.IsFinite(value)) continue;
                    switch (sensor.SensorType)
                    {
                        case SensorType.Temperature:
                            if (sensor.Name.Contains("Memory Junction", StringComparison.OrdinalIgnoreCase) ||
                                sensor.Name.Contains("VRAM", StringComparison.OrdinalIgnoreCase))
                            {
                                memoryTemp = value;
                                any = true;
                            }
                            else if (sensor.Name.Contains("GPU Core", StringComparison.OrdinalIgnoreCase) ||
                                     sensor.Name.Equals("GPU", StringComparison.OrdinalIgnoreCase))
                            {
                                coreTemp ??= value;
                                any = true;
                            }
                            else if (memoryTemp is null && sensor.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase))
                            {
                                memoryTemp = value;
                                any = true;
                            }
                            break;
                        case SensorType.Voltage:
                            voltage ??= value;
                            any = true;
                            break;
                        case SensorType.Clock:
                            if (sensor.Name.Contains("GPU Memory", StringComparison.OrdinalIgnoreCase)) memoryClock ??= value;
                            else if (sensor.Name.Contains("GPU Core", StringComparison.OrdinalIgnoreCase)) coreClock ??= value;
                            any = true;
                            break;
                        case SensorType.Load:
                            if (sensor.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase) ||
                                sensor.Name.Equals("GPU", StringComparison.OrdinalIgnoreCase))
                            {
                                usage ??= value;
                                any = true;
                            }
                            break;
                        case SensorType.Power:
                            int rank = PowerSensorRank(sensor.Name);
                            if (rank < powerRank)
                            {
                                powerRank = rank;
                                power = value;
                                any = true;
                            }
                            break;
                        case SensorType.SmallData:
                            if (sensor.Name.Contains("GPU Memory Used", StringComparison.OrdinalIgnoreCase)) memUsed ??= value;
                            else if (sensor.Name.Contains("GPU Memory Total", StringComparison.OrdinalIgnoreCase)) memTotal ??= value;
                            any = true;
                            break;
                    }
                }
                foreach (var sub in gpu.SubHardware) UpdateSubHardware(sub);
                if (!any) return null;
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
                _lastFailureUtc = DateTime.UtcNow;
                AppEnvironment.Log("LibreHardwareMonitor GPU sample failed", ex);
                return null;
            }
            finally
            {
                if (computer is not null)
                {
                    try { computer.Close(); } catch { }
                }
            }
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

    private static void UpdateSubHardware(IHardware hardware)
    {
        try
        {
            hardware.Update();
            foreach (var sub in hardware.SubHardware) UpdateSubHardware(sub);
        }
        catch { }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }
    }
}
