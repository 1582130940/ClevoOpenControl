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
    private static readonly TimeSpan NvidiaTelemetryCacheLifetime = TimeSpan.FromSeconds(3);
    private readonly object _nvidiaTelemetryGate = new();
    private bool _nvidiaTelemetryValid;
    private DateTime _nvidiaTelemetryAtUtc;
    private NvidiaTelemetrySample _nvidiaTelemetryCache = new();

    private sealed class NvidiaTelemetrySample
    {
        public bool Ok;
        public double? Usage;
        public double? ClockMhz;
        public double? TempC;
        public double? PowerW;
        public double? MemUsedMb;
        public double? MemTotalMb;
        public double? MemClockMhz;
        public double? MemTempC;
        public uint? MaxMemClockMhz;
        public uint? MemBusWidthBits;
    }

    public bool TryGetNvidiaTelemetry(out double? usage, out double? clockMhz, out double? tempC, out double? powerW,
        out double? memUsedMb, out double? memTotalMb, out double? memClockMhz, out double? memTempC)
    {
        lock (_nvidiaTelemetryGate)
        {
            if (_nvidiaTelemetryValid && DateTime.UtcNow - _nvidiaTelemetryAtUtc < NvidiaTelemetryCacheLifetime)
            {
                var cached = _nvidiaTelemetryCache;
                usage = cached.Usage;
                clockMhz = cached.ClockMhz;
                tempC = cached.TempC;
                powerW = cached.PowerW;
                memUsedMb = cached.MemUsedMb;
                memTotalMb = cached.MemTotalMb;
                memClockMhz = cached.MemClockMhz;
                memTempC = cached.MemTempC;
                return cached.Ok;
            }

            var sample = ReadNvidiaTelemetry();
            sample.Ok = sample.Usage.HasValue || sample.ClockMhz.HasValue || sample.TempC.HasValue ||
                        sample.PowerW.HasValue || sample.MemUsedMb.HasValue || sample.MemTotalMb.HasValue ||
                        sample.MemClockMhz.HasValue || sample.MemTempC.HasValue;
            _nvidiaTelemetryCache = sample;
            _nvidiaTelemetryAtUtc = DateTime.UtcNow;
            _nvidiaTelemetryValid = true;
            usage = sample.Usage;
            clockMhz = sample.ClockMhz;
            tempC = sample.TempC;
            powerW = sample.PowerW;
            memUsedMb = sample.MemUsedMb;
            memTotalMb = sample.MemTotalMb;
            memClockMhz = sample.MemClockMhz;
            memTempC = sample.MemTempC;
            return sample.Ok;
        }
    }

    private NvidiaTelemetrySample ReadNvidiaTelemetry()
    {
        var sample = new NvidiaTelemetrySample();
        try
        {
            // Direct NVML queries avoid spawning nvidia-smi (~80 ms, 15-90 ms CPU) on every
            // telemetry/fan poll. The CLI remains the fallback when NVML is unavailable.
            if (_nvml.TrySample(out var nvml))
            {
                sample.Usage = nvml.Usage;
                sample.ClockMhz = nvml.ClockMhz;
                sample.MemClockMhz = nvml.MemClockMhz;
                sample.TempC = nvml.TempC;
                sample.MemTempC = nvml.MemTempC;
                sample.PowerW = nvml.PowerW;
                sample.MemUsedMb = nvml.MemUsedMb;
                sample.MemTotalMb = nvml.MemTotalMb;
                sample.MaxMemClockMhz = nvml.MaxMemClockMhz;
                sample.MemBusWidthBits = nvml.MemBusWidthBits;
                return sample;
            }
            var nvidiaSmi = ResolveNvidiaSmi();
            if (nvidiaSmi is null) return sample;

            if (TryRunNvidiaTelemetry(nvidiaSmi,
                    "--query-gpu=utilization.gpu,clocks.current.graphics,clocks.current.memory,temperature.gpu,temperature.memory,power.draw,memory.used,memory.total --format=csv,noheader,nounits",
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
                sample.MaxMemClockMhz = TryReadNvidiaMaxMemoryClock(nvidiaSmi);
                return sample;
            }
            // Older drivers without memory clock/temperature fields: fall back to the 6-field query.
            if (TryRunNvidiaTelemetry(nvidiaSmi,
                    "--query-gpu=utilization.gpu,clocks.current.graphics,temperature.gpu,power.draw,memory.used,memory.total --format=csv,noheader,nounits",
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

    private static uint? TryReadNvidiaMaxMemoryClock(string nvidiaSmi)
    {
        if (!TryRunNvidiaTelemetry(nvidiaSmi, "--query-gpu=clocks.max.memory --format=csv,noheader,nounits", out var line))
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
            maxMemClockMhz = _nvidiaTelemetryValid ? _nvidiaTelemetryCache.MaxMemClockMhz : null;
            busWidthBits = _nvidiaTelemetryValid ? _nvidiaTelemetryCache.MemBusWidthBits : null;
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

            if (RunNvidiaSmi(nvidiaSmi,
                    ["--query-gpu=power.limit,enforced.power.limit,power.default_limit,power.min_limit,power.max_limit", "--format=csv,noheader,nounits"],
                    out var output, out var exitCode) && exitCode == 0 &&
                NvidiaParseNative.TryParsePowerCsv(output, modern: true, out info))
                return true;

            if (RunNvidiaSmi(nvidiaSmi,
                    ["--query-gpu=power.limit,power.min_limit,power.max_limit,power.default_limit", "--format=csv,noheader,nounits"],
                    out output, out exitCode) && exitCode == 0 &&
                NvidiaParseNative.TryParsePowerCsv(output, modern: false, out info))
                return true;

            if (RunNvidiaSmi(nvidiaSmi, ["-q", "-d", "POWER"], out var details, out exitCode) && exitCode == 0 &&
                NvidiaParseNative.TryParsePowerDetails(details, out info))
                return true;

            return false;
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
            var nvidiaSmi = ResolveNvidiaSmi();
            if (nvidiaSmi is null) return false;
            if (!TryGetNvidiaPowerLimits(out var before)) return false;
            if (before.MaxW - before.MinW < 0.5) return false;
            if (watts < before.MinW - 0.5 || watts > before.MaxW + 0.5) return false;
            if (!RunNvidiaSmi(nvidiaSmi, ["-pl", watts.ToString("0.##", CultureInfo.InvariantCulture)], out var output, out var exitCode) || exitCode != 0)
            {
                if (!string.IsNullOrWhiteSpace(output))
                    AppEnvironment.Log("nvidia-smi -pl output: " + output.Trim());
                return false;
            }
            if (!TryGetNvidiaPowerLimits(out var after)) return false;
            double? requested = after.RequestedW;
            double? enforced = after.EnforcedW ?? after.CurrentW;
            bool verified = (requested.HasValue && Math.Abs(requested.Value - watts) <= 2.0) ||
                            (enforced.HasValue && Math.Abs(enforced.Value - watts) <= 2.0);
            if (!verified)
                AppEnvironment.Log($"NVIDIA power limit read-back mismatch: requested {watts:0.##} W, " +
                                   $"software {(requested.HasValue ? $"{requested.Value:0.##} W" : "n/a")}, " +
                                   $"enforced {(enforced.HasValue ? $"{enforced.Value:0.##} W" : "n/a")}");
            return verified;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("NVIDIA power limit update failed", ex);
            return false;
        }
    }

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
            output = stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : string.Empty;
            var error = stderrTask.IsCompletedSuccessfully ? stderrTask.Result : string.Empty;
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
    private DateTime _gpuAdaptersCheckedUtc = DateTime.MinValue;

    /// <summary>Present, non-virtual display adapters with their perf counter LUIDs (cached briefly).</summary>
    public IReadOnlyList<GpuAdapterInfo> GetGpuAdapters()
    {
        lock (_gpuAdaptersGate)
        {
            if (_gpuAdaptersCached is not null &&
                DateTime.UtcNow - _gpuAdaptersCheckedUtc < TimeSpan.FromSeconds(10))
                return _gpuAdaptersCached;
            _gpuAdaptersCached = GpuAdapterEnumerator.EnumerateDisplayAdapters();
            _gpuAdaptersCheckedUtc = DateTime.UtcNow;
            return _gpuAdaptersCached;
        }
    }

    public GpuAdapterInfo? FindGpuAdapter(string? gpuName)
    {
        var adapters = GetGpuAdapters();
        if (adapters.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(gpuName))
        {
            var match = adapters.FirstOrDefault(a => GpuNamesMatch(a.Name, gpuName));
            if (match is not null) return match;
        }
        return adapters.FirstOrDefault(a => a.IsDiscrete) ?? adapters[0];
    }

    /// <summary>Samples per-adapter GPU utilization when its LUID is known; otherwise all engines.</summary>
    public double? SampleGpuUtilization(GpuAdapterInfo? adapter)
    {
        if (adapter is { Luid: not null })
            return _gpuPerfSampler.SampleMaxUtilization(inst => adapter.MatchesPerfCounterInstance(inst));
        return _gpuPerfSampler.SampleMaxUtilization(_ => true);
    }

    public double? TryGetNpuUsagePercent()
    {
        var npu = GetNpuDevice();
        if (npu is null || npu.Luid is null) return null;
        // Windows exposes NPU utilization through the same GPU Engine perf counters used for
        // GPUs (engine type Neural) keyed by the ComputeAccelerator adapter LUID. Keep its counter
        // cache separate from the GPU sampler so each filter does not prune the other's instances.
        return _npuPerfSampler.SampleMaxUtilization(inst =>
            npu.MatchesPerfCounterInstance(inst) &&
            (inst.Contains("engtype_Neural", StringComparison.OrdinalIgnoreCase) ||
             inst.Contains("engtype_Compute", StringComparison.OrdinalIgnoreCase)));
    }

    public void Dispose()
    {
        _gpuPerfSampler.Dispose();
        _npuPerfSampler.Dispose();
        _nvml.Dispose();
        lock (_pdhQueriesGate)
        {
            foreach (var query in _pdhQueries.Values)
            {
                try { query.Dispose(); } catch { }
            }
            _pdhQueries.Clear();
        }
    }
}
