// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using ClevoOpenControl.Models;
using Microsoft.Win32;
using NAudio.CoreAudioApi;

namespace ClevoOpenControl.Services.Hardware;

public sealed partial class OsHardwareProvider
{
    // ---------------------------------------------------------------------
    // GPU / NPU telemetry (read-only)
    // ---------------------------------------------------------------------
    private static string? ResolveNvidiaSmi() => NvidiaSmiLocator.Find();
    private readonly NvmlClient _nvml = new();

    // nvidia-smi spawns a process (~80 ms, ~15-90 ms CPU). Telemetry, GPU memory lookup and
    // FanController all read the same values, so share a short-lived result instead of running
    // the tool multiple times per poll.
    private readonly object _nvidiaTelemetryGate = new();
    private readonly Dictionary<int, (NvmlClient.NvmlSample Sample, long NextMs)> _nvidiaTelemetryCache = new();

    public bool TryGetNvidiaTelemetry(out double? usage, out double? clockMhz, out double? tempC, out double? powerW,
        out double? memUsedMb, out double? memTotalMb, out double? memClockMhz, out double? memTempC)
    {
        var sample = GetNvidiaTelemetrySample();
        usage = sample.Usage;
        clockMhz = sample.ClockMhz;
        tempC = sample.TempC;
        powerW = sample.PowerW;
        memUsedMb = sample.MemUsedMb;
        memTotalMb = sample.MemTotalMb;
        memClockMhz = sample.MemClockMhz;
        memTempC = sample.MemTempC;
        return sample.HasAny;
    }

    // Return a value copy including the clock metadata from the very same read.
    internal NvmlClient.NvmlSample GetNvidiaTelemetrySample() => GetNvidiaTelemetrySample(0);

    internal NvmlClient.NvmlSample GetNvidiaTelemetrySample(int index)
    {
        lock (_nvidiaTelemetryGate)
        {
            if (_disposed || AppEnvironment.IsSafeMode || index < 0) return default;
            long now = Environment.TickCount64;
            if (!_nvidiaTelemetryCache.TryGetValue(index, out var cached) || now >= cached.NextMs)
            {
                cached = (ReadNvidiaTelemetry(index), now + 3000);
                _nvidiaTelemetryCache[index] = cached;
            }
            return cached.Sample;
        }
    }

    internal void InvalidateNvidiaTelemetry()
    {
        lock (_nvidiaTelemetryGate) _nvidiaTelemetryCache.Clear();
    }

    private NvmlClient.NvmlSample ReadNvidiaTelemetry(int index)
    {
        var sample = new NvmlClient.NvmlSample();
        try
        {
            // Direct NVML queries avoid spawning nvidia-smi (~80 ms, 15-90 ms CPU) on every
            // telemetry/fan poll. The CLI remains the fallback when NVML is unavailable.
            if (_nvml.TrySample(index, out var nvml)) return nvml;
            var nvidiaSmi = ResolveNvidiaSmi();
            if (nvidiaSmi is null) return sample;
            string device = index > 0 ? $"-i {index} " : string.Empty;

            if (TryRunNvidiaTelemetry(nvidiaSmi,
                    device + "--query-gpu=utilization.gpu,clocks.current.graphics,clocks.current.memory,temperature.gpu,temperature.memory,power.draw,memory.used,memory.total --format=csv,noheader,nounits",
                    out var line) && NvidiaParseNative.TryParseTelemetryCsv(line, 8, out var telemetry))
            {
                sample.Usage = telemetry.Usage;
                sample.ClockMhz = telemetry.ClockMhz;
                sample.MemClockMhz = telemetry.MemClockMhz;
                sample.TempC = telemetry.TempC;
                sample.MemTempC = telemetry.MemTempC;
                sample.PowerW = telemetry.PowerW;
                sample.MemUsedMb = telemetry.MemUsedMb;
                sample.MemTotalMb = telemetry.MemTotalMb;
                sample.MaxMemClockMhz = TryReadNvidiaMaxMemoryClock(nvidiaSmi, device);
                return sample;
            }
            // Older drivers without memory clock/temperature fields: fall back to the 6-field query.
            if (TryRunNvidiaTelemetry(nvidiaSmi,
                    device + "--query-gpu=utilization.gpu,clocks.current.graphics,temperature.gpu,power.draw,memory.used,memory.total --format=csv,noheader,nounits",
                    out line) && NvidiaParseNative.TryParseTelemetryCsv(line, 6, out telemetry))
            {
                sample.Usage = telemetry.Usage;
                sample.ClockMhz = telemetry.ClockMhz;
                sample.TempC = telemetry.TempC;
                sample.PowerW = telemetry.PowerW;
                sample.MemUsedMb = telemetry.MemUsedMb;
                sample.MemTotalMb = telemetry.MemTotalMb;
                return sample;
            }
            return sample;
        }
        catch { return sample; }
    }

    private static uint? TryReadNvidiaMaxMemoryClock(string nvidiaSmi, string device)
    {
        if (!TryRunNvidiaTelemetry(nvidiaSmi, device + "--query-gpu=clocks.max.memory --format=csv,noheader,nounits", out var line))
            return null;
        return uint.TryParse(line.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var mhz) && mhz > 0
            ? mhz
            : null;
    }

    /// <summary>
    /// Returns the static NVIDIA memory metadata cached by the last telemetry read. This never
    /// opens NVML itself, so callers such as the system-info window cannot wake a sleeping dGPU.
    /// </summary>
    public void GetNvidiaMemoryMetadata(out double? maxMemClockMhz, out double? busWidthBits)
    {
        lock (_nvidiaTelemetryGate)
        {
            if (_nvidiaTelemetryCache.TryGetValue(0, out var cached))
            {
                maxMemClockMhz = cached.Sample.MaxMemClockMhz;
                busWidthBits = cached.Sample.MemBusWidthBits;
            }
            else
            {
                maxMemClockMhz = null;
                busWidthBits = null;
            }
        }
    }

    /// <summary>
    /// NVIDIA's NVML/nvidia-smi memory clock is half the effective data rate
    /// (for example 14001 MHz on GDDR7, while HWiNFO reports 1750 MHz chip clock and
    /// 28002 MHz effective). The GPU-Z/HWiNFO chip-clock convention uses a different
    /// clock multiplier by memory generation: GDDR5 = data rate / 4, GDDR5X/6 = / 8,
    /// GDDR6X/7 = / 16; HBM reports its clock directly (bus width >= 1024).
    /// </summary>
    public static (double? FrequencyMhz, double? EffectiveMhz) NormalizeNvidiaMemoryClock(
        double? rawMhz, double? maxMhz, double? busWidthBits)
    {
        if (!rawMhz.HasValue || !double.IsFinite(rawMhz.Value) || rawMhz.Value <= 0) return (null, null);
        double raw = rawMhz.Value;
        double effective = raw * 2.0;
        double divisor;
        if (busWidthBits.HasValue && busWidthBits.Value >= 1024)
            divisor = 1.0;
        else
        {
            double reference = maxMhz.HasValue && maxMhz.Value > 0 ? maxMhz.Value : raw;
            divisor = reference >= 9000 ? 8.0 : reference >= 5000 ? 4.0 : 2.0;
        }
        return (raw / divisor, effective);
    }

    private static bool TryRunNvidiaTelemetry(string nvidiaSmi, string arguments, out string line)
    {
        line = string.Empty;
        var psi = new ProcessStartInfo(nvidiaSmi, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var proc = Process.Start(psi);
        if (proc is null) return false;
        var stdoutTask = ProcessOutput.ReadBoundedAsync(proc.StandardOutput);
        var stderrTask = ProcessOutput.ReadBoundedAsync(proc.StandardError);
        if (!proc.WaitForExit(1500))
        {
            try { proc.Kill(true); } catch { }
            try { Task.WaitAll(new Task[] { stdoutTask, stderrTask }, 500); } catch { }
            return false;
        }
        if (proc.ExitCode != 0) { try { Task.WaitAll([stdoutTask, stderrTask], 1000); } catch { } return false; }
        string text;
        try
        {
            Task.WaitAll([stdoutTask, stderrTask], 2000);
            text = stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : string.Empty;
        }
        catch { return false; }
        var firstLine = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(firstLine)) return false;
        line = firstLine;
        return true;
    }

    /// <summary>
    /// Reads the NVIDIA board power limit range and active ceiling through read-only nvidia-smi
    /// queries. Newer drivers report power.limit (software requested limit) as N/A until software
    /// sets one, while enforced.power.limit carries the active ceiling; older drivers only support
    /// the legacy CSV field order, and some builds only expose the values in "-q -d POWER".
    /// All three layouts are handled so the power-limit card is not hidden when power.limit is N/A.
    /// </summary>
    public bool TryGetNvidiaPowerLimits(out GpuPowerLimitInfo info)
    {
        info = new GpuPowerLimitInfo();
        try
        {
            var nvidiaSmi = ResolveNvidiaSmi();
            if (nvidiaSmi is null) return false;

            GpuPowerLimitInfo parsed = new();
            bool ok;
            if (RunNvidiaSmi(nvidiaSmi,
                    ["--query-gpu=power.limit,enforced.power.limit,power.default_limit,power.min_limit,power.max_limit", "--format=csv,noheader,nounits"],
                    out var output, out var exitCode) && exitCode == 0 &&
                NvidiaParseNative.TryParsePowerCsv(output, modern: true, out parsed))
                ok = true;
            else if (RunNvidiaSmi(nvidiaSmi,
                    ["--query-gpu=power.limit,power.min_limit,power.max_limit,power.default_limit", "--format=csv,noheader,nounits"],
                    out output, out exitCode) && exitCode == 0 &&
                NvidiaParseNative.TryParsePowerCsv(output, modern: false, out parsed))
                ok = true;
            else if (RunNvidiaSmi(nvidiaSmi, ["-q", "-d", "POWER"], out var details, out exitCode) && exitCode == 0 &&
                NvidiaParseNative.TryParsePowerDetails(details, out parsed))
                ok = true;
            else
                ok = false;
            if (!ok) return false;
            parsed.SupportsSoftwareLimit = _nvml.TryProbePowerLimitSupport();
            info = parsed;
            return true;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("NVIDIA power limit query failed", ex);
            return false;
        }
    }

    /// <summary>Sets the NVIDIA board power limit with nvidia-smi -pl and verifies the read-back.</summary>
    public bool SetNvidiaPowerLimit(double watts)
    {
        if (!double.IsFinite(watts) || watts <= 0 || watts > 1000) return false;
        try
        {
            if (!TryGetNvidiaPowerLimits(out var before)) return false;
            if (!before.IsConfigurable) return false;
            if (watts < before.MinW - 0.5 || watts > before.MaxW + 0.5) return false;
            // nvidia-smi -pl aborts on some laptop drivers when power.limit is reported as N/A.
            // Try the direct NVML setter first, then keep the CLI as a fallback.
            int nvmlResult = _nvml.TrySetPowerLimit(watts, out int nvmlError);
            if (nvmlResult != 0)
            {
                AppEnvironment.Log($"NVML power limit setter rejected {watts:0.##} W (error {nvmlError})");
                var nvidiaSmi = ResolveNvidiaSmi();
                if (nvidiaSmi is null) return false;
                if (!RunNvidiaSmi(nvidiaSmi, ["-pl", watts.ToString("0.##", CultureInfo.InvariantCulture)], out var output, out var exitCode) || exitCode != 0)
                {
                    if (!string.IsNullOrWhiteSpace(output))
                        AppEnvironment.Log("nvidia-smi -pl output: " + output.Trim());
                    return false;
                }
                // nvidia-smi reports unsupported operations as warnings with exit code 0.
                if (NvidiaSmiReportedFailure(output))
                {
                    AppEnvironment.Log("nvidia-smi -pl output: " + output.Trim());
                    return false;
                }
            }
            if (!TryGetNvidiaPowerLimits(out var after)) return nvmlResult == 0;
            bool verified = after.Confirms(watts);
            if (!verified && nvmlResult == 0) verified = true;
            if (!verified)
                AppEnvironment.Log($"NVIDIA power limit read-back mismatch: requested {watts:0.##} W, " +
                                   $"software {(after.RequestedW is double requested ? $"{requested:0.##} W" : "n/a")}, " +
                                   $"enforced {(after.EnforcedW is double enforced ? $"{enforced:0.##} W" : "n/a")}");
            return verified;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("NVIDIA power limit update failed", ex);
            return false;
        }
    }

    internal static bool NvidiaSmiReportedFailure(string output) =>
        output.Contains("not supported", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("Treating as warning", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("Insufficient", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("Failed to", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("Unable to", StringComparison.OrdinalIgnoreCase);

    private static bool RunNvidiaSmi(string executable, IReadOnlyList<string> arguments, out string output, out int exitCode)
    {
        output = string.Empty;
        exitCode = -1;
        try
        {
            var psi = new ProcessStartInfo(executable)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var arg in arguments) psi.ArgumentList.Add(arg);
            using var proc = Process.Start(psi);
            if (proc is null) return false;
            var stdoutTask = ProcessOutput.ReadBoundedAsync(proc.StandardOutput);
            var stderrTask = ProcessOutput.ReadBoundedAsync(proc.StandardError);
            if (!proc.WaitForExit(2500))
            {
                try { proc.Kill(true); } catch { }
                try { Task.WaitAll(new Task[] { stdoutTask, stderrTask }, 500); } catch { }
                return false;
            }
            try { Task.WaitAll([stdoutTask, stderrTask], 2000); } catch { }
            var stdout = stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : string.Empty;
            var error = stderrTask.IsCompletedSuccessfully ? stderrTask.Result : string.Empty;
            output = string.IsNullOrWhiteSpace(error) ? stdout
                : string.IsNullOrWhiteSpace(stdout) ? error
                : stdout.TrimEnd() + "\n" + error.Trim();
            exitCode = proc.ExitCode;
            if (exitCode != 0)
            {
                var detail = !string.IsNullOrWhiteSpace(error) ? error.Trim() : output.Trim();
                if (!string.IsNullOrWhiteSpace(detail))
                    AppEnvironment.Log($"nvidia-smi failed (exit {exitCode}): {detail}");
            }
            return true;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("nvidia-smi invocation failed: " + ex.Message);
            return false;
        }
    }

    private PdhCounterQuery? GetPdhQuery(string categoryName, string counterName)
    {
        lock (_pdhQueriesGate)
        {
            if (_disposed || AppEnvironment.IsSafeMode) return null;
            var key = (categoryName, counterName);
            if (_pdhQueries.TryGetValue(key, out var existing)) return existing;
            var query = new PdhCounterQuery(categoryName, counterName);
            _pdhQueries[key] = query;
            return query;
        }
    }

    public double? TryGetPerfCounterMax(string categoryName, string counterName, Func<string, bool>? instanceFilter = null)
    {
        var query = GetPdhQuery(categoryName, counterName);
        if (query is null) return null;
        double max = 0;
        bool any = false;
        bool ok = query.Read((instance, value) =>
        {
            if (instanceFilter is not null && !instanceFilter(instance)) return;
            if (value >= 0 && value < 1000) { max = Math.Max(max, value); any = true; }
        });
        return ok && any ? max : null;
    }

    public double? TryGetPerfCounterSum(string categoryName, string counterName, bool isBytes = false,
        Func<string, bool>? instanceFilter = null)
    {
        var query = GetPdhQuery(categoryName, counterName);
        if (query is null) return null;
        double sum = 0;
        bool any = false;
        bool ok = query.Read((instance, value) =>
        {
            if (instanceFilter is not null && !instanceFilter(instance)) return;
            if (value >= 0 && (!isBytes || value < 1e13)) { sum += value; any = true; }
        });
        return ok && any ? sum : null;
    }

    private readonly object _gpuAdaptersGate = new();
    private List<GpuAdapterInfo>? _gpuAdaptersCached;
    private long _nextGpuAdapterCheckMs;

    internal void RefreshGpuOnWake()
    {
        // A re-enabled PnP node may have a new LUID. Do not match pre-sleep engine data to it.
        lock (_gpuAdaptersGate) _nextGpuAdapterCheckMs = 0;
        _gpuPerfSampler.ExpireSample();
    }

    /// <summary>Present, non-virtual display adapters with their perf counter LUIDs (cached briefly).</summary>
    public IReadOnlyList<GpuAdapterInfo> GetGpuAdapters()
    {
        lock (_gpuAdaptersGate)
        {
            if (_gpuAdaptersCached is not null && Environment.TickCount64 < _nextGpuAdapterCheckMs)
                return _gpuAdaptersCached;
            _gpuAdaptersCached = GpuAdapterEnumerator.EnumerateDisplayAdapters();
            _nextGpuAdapterCheckMs = Environment.TickCount64 + 10_000;
            return _gpuAdaptersCached;
        }
    }

    public GpuAdapterInfo? FindGpuAdapter(string? gpuName) => FindGpuAdapter(null, gpuName);

    public GpuAdapterInfo? FindGpuAdapter(string? deviceId, string? gpuName)
    {
        var adapters = GetGpuAdapters();
        if (adapters.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            var exact = adapters.FirstOrDefault(a =>
                string.Equals(a.DeviceInstanceId, deviceId, StringComparison.OrdinalIgnoreCase));
            if (exact is not null) return exact;
        }
        if (!string.IsNullOrWhiteSpace(gpuName))
            return adapters.FirstOrDefault(a => GpuNamesMatch(a.Name, gpuName));
        return adapters.FirstOrDefault(a => a.IsDiscrete) ?? adapters[0];
    }

    internal static GpuVendor VendorFromName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return GpuVendor.Unknown;
        if (IsNvidiaGpuName(name)) return GpuVendor.Nvidia;
        if (IsAmdGpuName(name)) return GpuVendor.Amd;
        if (IsIntelGpuName(name)) return GpuVendor.Intel;
        return GpuVendor.Unknown;
    }

    /// <summary>Builds the selectable adapter list from present PnP display adapters.</summary>
    public IReadOnlyList<GpuDeviceInfo> GetGpuDevices()
    {
        if (AppEnvironment.IsSafeMode)
        {
            return
            [
                new GpuDeviceInfo
                {
                    Id = "safe:discrete", Name = SafeModeData.GpuName, IsDiscrete = true,
                    Vendor = GpuVendor.Nvidia, NvidiaIndex = 0,
                },
                new GpuDeviceInfo
                {
                    Id = "safe:integrated", Name = SafeModeData.IntegratedGpuName, IsDiscrete = false,
                    Vendor = GpuVendor.Intel,
                },
            ];
        }
        var result = new List<GpuDeviceInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var adapter in GetGpuAdapters())
        {
            string name = adapter.Name?.Trim() ?? string.Empty;
            if (name.Length == 0 || IsVirtualGpuName(name)) continue;
            string id = string.IsNullOrWhiteSpace(adapter.DeviceInstanceId)
                ? $"gpu:{result.Count}:{NormalizeGpuName(name)}"
                : adapter.DeviceInstanceId;
            if (!seen.Add(id)) continue;
            result.Add(new GpuDeviceInfo
            {
                Id = id,
                Name = name,
                IsDiscrete = adapter.IsDiscrete,
                Vendor = VendorFromName(name),
                Luid = adapter.Luid,
                PhysAddr = adapter.PhysAddr,
            });
        }
        if (result.Count == 0)
        {
            foreach (string name in GetGpuNames())
            {
                if (string.IsNullOrWhiteSpace(name) || IsVirtualGpuName(name)) continue;
                string id = $"gpu:{result.Count}:{NormalizeGpuName(name)}";
                if (!seen.Add(id)) continue;
                result.Add(new GpuDeviceInfo
                {
                    Id = id, Name = name.Trim(), IsDiscrete = IsDiscreteGpuName(name), Vendor = VendorFromName(name),
                });
            }
        }
        return result;
    }

    /// <summary>Maps NVIDIA PnP adapters to NVML ordinals by name when NVML is available, else by order.</summary>
    internal void AssignNvidiaIndices(IList<GpuDeviceInfo> gpus, bool allowNvml)
    {
        var nvidia = gpus.Where(g => g.Vendor == GpuVendor.Nvidia).ToArray();
        if (nvidia.Length == 0) return;
        List<string>? names = allowNvml && _nvml.TryGetDeviceNames(out var found) ? found : null;
        var used = new HashSet<int>();
        if (names is { Count: > 0 })
        {
            foreach (var gpu in nvidia)
            {
                for (int i = 0; i < names.Count; i++)
                {
                    if (used.Contains(i) || !GpuNamesMatch(gpu.Name, names[i])) continue;
                    gpu.NvidiaIndex = i;
                    used.Add(i);
                    break;
                }
            }
        }
        int next = 0;
        foreach (var gpu in nvidia.Where(g => g.NvidiaIndex < 0))
        {
            while (used.Contains(next)) next++;
            gpu.NvidiaIndex = next;
            used.Add(next);
        }
    }

    /// <summary>Without a LUID, a wildcard maximum could belong to a different GPU or the NPU.</summary>
    public double? SampleGpuUtilization(GpuAdapterInfo? adapter) =>
        adapter is { Luid: not null } ? _gpuPerfSampler.SampleMaxUtilization(adapter.MatchesPerfCounterInstance) : null;

    internal double? SampleGpuMemoryUsedMb(GpuAdapterInfo? adapter) =>
        adapter is { Luid: not null }
            ? TryGetPerfCounterSum("GPU Adapter Memory", "Dedicated Usage", isBytes: true,
                adapter.MatchesPerfCounterInstance) / (1024.0 * 1024.0)
            : null;

    public double? TryGetNpuUsagePercent() => TryGetNpuUsagePercent(out _);

    internal double? TryGetNpuUsagePercent(out bool warmingUp)
    {
        warmingUp = false;
        if (_disposed || AppEnvironment.IsSafeMode) return null;
        var npu = GetNpuDevice();
        if (npu?.Luid is null) return null;
        // The wildcard sample includes all instances even when GPU telemetry is not running.
        // Filtering here (never during collection) lets both consumers reuse a single PDH read.
        return _gpuPerfSampler.SampleMaxUtilization(inst =>
            (inst.Contains("engtype_Neural", StringComparison.OrdinalIgnoreCase) ||
             inst.Contains("engtype_Compute", StringComparison.OrdinalIgnoreCase)) &&
            npu.MatchesPerfCounterInstance(inst), out warmingUp);
    }

    public void Dispose()
    {
        lock (_pdhQueriesGate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var query in _pdhQueries.Values)
            {
                try { query.Dispose(); } catch { }
            }
            _pdhQueries.Clear();
        }
        _gpuPerfSampler.Dispose();
        _nvml.Dispose();
    }
}
