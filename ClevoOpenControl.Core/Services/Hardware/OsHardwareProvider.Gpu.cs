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

    public bool TryGetNvidiaTelemetry(out double? usage, out double? clockMhz, out double? tempC, out double? powerW,
        out double? memUsedMb, out double? memTotalMb, out double? memClockMhz, out double? memTempC)
    {
        usage = clockMhz = tempC = powerW = memUsedMb = memTotalMb = memClockMhz = memTempC = null;
        try
        {
            var nvidiaSmi = ResolveNvidiaSmi();
            if (nvidiaSmi is null) return false;

            if (TryRunNvidiaTelemetry(nvidiaSmi,
                    "--query-gpu=utilization.gpu,clocks.current.graphics,clocks.current.memory,temperature.gpu,temperature.memory,power.draw,memory.used,memory.total --format=csv,noheader,nounits",
                    out var parts) && parts.Length >= 8)
            {
                usage = ParseDoubleOrNull(parts[0]);
                clockMhz = ParseDoubleOrNull(parts[1]);
                memClockMhz = ParseDoubleOrNull(parts[2]);
                tempC = ParseDoubleOrNull(parts[3]);
                memTempC = ParseDoubleOrNull(parts[4]);
                powerW = ParseDoubleOrNull(parts[5]);
                memUsedMb = ParseDoubleOrNull(parts[6]);
                memTotalMb = ParseDoubleOrNull(parts[7]);
                return true;
            }
            // Older drivers without memory clock/temperature fields: fall back to the 6-field query.
            if (TryRunNvidiaTelemetry(nvidiaSmi,
                    "--query-gpu=utilization.gpu,clocks.current.graphics,temperature.gpu,power.draw,memory.used,memory.total --format=csv,noheader,nounits",
                    out parts) && parts.Length >= 6)
            {
                usage = ParseDoubleOrNull(parts[0]);
                clockMhz = ParseDoubleOrNull(parts[1]);
                tempC = ParseDoubleOrNull(parts[2]);
                powerW = ParseDoubleOrNull(parts[3]);
                memUsedMb = ParseDoubleOrNull(parts[4]);
                memTotalMb = ParseDoubleOrNull(parts[5]);
                return true;
            }
            return false;
        }
        catch { return false; }
    }

    private static bool TryRunNvidiaTelemetry(string nvidiaSmi, string arguments, out string[] parts)
    {
        parts = [];
        var psi = new ProcessStartInfo(nvidiaSmi, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var proc = Process.Start(psi);
        if (proc is null) return false;
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(1500))
        {
            try { proc.Kill(true); } catch { }
            try { Task.WaitAll(new Task[] { stdoutTask, stderrTask }, 500); } catch { }
            return false;
        }
        if (proc.ExitCode != 0) { try { stderrTask.Wait(500); } catch { } return false; }
        string text;
        try { text = stdoutTask.Wait(1000) ? stdoutTask.Result : string.Empty; }
        catch { return false; }
        try { stderrTask.Wait(500); } catch { }
        var line = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(line)) return false;
        parts = line.Split(',', StringSplitOptions.TrimEntries);
        return parts.Length > 0;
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
                TryParseNvidiaPowerCsv(output, modern: true, out info))
                return true;

            if (RunNvidiaSmi(nvidiaSmi,
                    ["--query-gpu=power.limit,power.min_limit,power.max_limit,power.default_limit", "--format=csv,noheader,nounits"],
                    out output, out exitCode) && exitCode == 0 &&
                TryParseNvidiaPowerCsv(output, modern: false, out info))
                return true;

            if (RunNvidiaSmi(nvidiaSmi, ["-q", "-d", "POWER"], out var details, out exitCode) && exitCode == 0 &&
                TryParseNvidiaPowerDetails(details, out info))
                return true;

            return false;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("NVIDIA power limit query failed", ex);
            return false;
        }
    }

    private static bool TryParseNvidiaPowerCsv(string output, bool modern, out GpuPowerLimitInfo info)
    {
        info = new GpuPowerLimitInfo();
        var line = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(line)) return false;
        var parts = line.Split(',', StringSplitOptions.TrimEntries);
        double? requested, enforced, def, min, max;
        if (modern)
        {
            if (parts.Length < 5) return false;
            requested = ParseDoubleOrNull(parts[0]);
            enforced = ParseDoubleOrNull(parts[1]);
            def = ParseDoubleOrNull(parts[2]);
            min = ParseDoubleOrNull(parts[3]);
            max = ParseDoubleOrNull(parts[4]);
        }
        else
        {
            if (parts.Length < 3) return false;
            requested = ParseDoubleOrNull(parts[0]);
            enforced = null;
            min = ParseDoubleOrNull(parts[1]);
            max = ParseDoubleOrNull(parts[2]);
            def = parts.Length > 3 ? ParseDoubleOrNull(parts[3]) : null;
        }
        return BuildGpuPowerLimitInfo(enforced ?? requested ?? def, min, max, def, requested, enforced, out info);
    }

    private static bool TryParseNvidiaPowerDetails(string output, out GpuPowerLimitInfo info)
    {
        info = new GpuPowerLimitInfo();
        double? current = null, requested = null, def = null, min = null, max = null;
        bool inGpuBlock = false;
        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("GPU Power Readings", StringComparison.OrdinalIgnoreCase))
            {
                inGpuBlock = true;
                continue;
            }
            if (!inGpuBlock) continue;
            if (line.StartsWith("Power Samples", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("GPU Memory Power Readings", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Module Power Readings", StringComparison.OrdinalIgnoreCase))
                break;
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var label = line[..colon].Trim();
            if (label.Equals("Current Power Limit", StringComparison.OrdinalIgnoreCase)) current = ParseNvidiaWatts(line[(colon + 1)..]);
            else if (label.Equals("Requested Power Limit", StringComparison.OrdinalIgnoreCase)) requested = ParseNvidiaWatts(line[(colon + 1)..]);
            else if (label.Equals("Default Power Limit", StringComparison.OrdinalIgnoreCase)) def = ParseNvidiaWatts(line[(colon + 1)..]);
            else if (label.Equals("Min Power Limit", StringComparison.OrdinalIgnoreCase)) min = ParseNvidiaWatts(line[(colon + 1)..]);
            else if (label.Equals("Max Power Limit", StringComparison.OrdinalIgnoreCase)) max = ParseNvidiaWatts(line[(colon + 1)..]);
        }
        return BuildGpuPowerLimitInfo(current ?? requested ?? def, min, max, def, requested, current, out info);
    }

    private static double? ParseNvidiaWatts(string text)
    {
        var cleaned = text.Trim();
        if (cleaned.Length == 0 || cleaned.StartsWith("N/A", StringComparison.OrdinalIgnoreCase)) return null;
        if (cleaned.EndsWith("W", StringComparison.OrdinalIgnoreCase)) cleaned = cleaned[..^1].Trim();
        return ParseDoubleOrNull(cleaned);
    }

    private static bool BuildGpuPowerLimitInfo(double? current, double? min, double? max, double? def,
        double? requested, double? enforced, out GpuPowerLimitInfo info)
    {
        info = new GpuPowerLimitInfo();
        if (current is null || min is null || max is null) return false;
        if (max <= 0 || min < 0 || min > max) return false;
        if (current < min - 0.5 || current > max + 0.5) return false;
        double defaultW = def is { } d && d >= min && d <= max ? d : current.Value;
        info = new GpuPowerLimitInfo
        {
            CurrentW = current.Value,
            MinW = min.Value,
            MaxW = max.Value,
            DefaultW = defaultW,
            RequestedW = requested is { } r && r >= min && r <= max ? r : null,
            EnforcedW = enforced is { } e && e >= min && e <= max ? e : null,
        };
        return true;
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
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(2500))
            {
                try { proc.Kill(true); } catch { }
                try { Task.WaitAll(new Task[] { stdoutTask, stderrTask }, 500); } catch { }
                return false;
            }
            output = stdoutTask.Wait(1000) ? stdoutTask.Result : string.Empty;
            var error = stderrTask.Wait(1000) ? stderrTask.Result : string.Empty;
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

    public double? TryGetPerfCounterMax(string categoryName, string counterName, Func<string, bool>? instanceFilter = null)
    {
        try
        {
            var category = new PerformanceCounterCategory(categoryName);
            var instances = category.GetInstanceNames();
            if (instances.Length == 0) return null;
            double max = 0;
            bool any = false;
            foreach (var instance in instances)
            {
                if (instanceFilter is not null && !instanceFilter(instance)) continue;
                try
                {
                    using var counter = new PerformanceCounter(categoryName, counterName, instance, readOnly: true);
                    var v = counter.NextValue();
                    if (v >= 0 && v < 1000) { max = Math.Max(max, v); any = true; }
                }
                catch { }
            }
            return any ? max : null;
        }
        catch { return null; }
    }

    public double? TryGetPerfCounterSum(string categoryName, string counterName, bool isBytes = false,
        Func<string, bool>? instanceFilter = null)
    {
        try
        {
            var category = new PerformanceCounterCategory(categoryName);
            var instances = category.GetInstanceNames();
            if (instances.Length == 0) return null;
            double sum = 0;
            bool any = false;
            foreach (var instance in instances)
            {
                if (instanceFilter is not null && !instanceFilter(instance)) continue;
                try
                {
                    using var counter = new PerformanceCounter(categoryName, counterName, instance, readOnly: true);
                    var v = counter.NextValue();
                    if (v >= 0 && (!isBytes || v < 1e13)) { sum += v; any = true; }
                }
                catch { }
            }
            return any ? sum : null;
        }
        catch { return null; }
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
    }
}
