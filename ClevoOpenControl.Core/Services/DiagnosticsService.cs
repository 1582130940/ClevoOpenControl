// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Services;

/// <summary>Builds localized diagnostics reports and exports a support package with logs.</summary>
public static class DiagnosticsService
{
    private static readonly JsonSerializerOptions JsonOptions = AppJson.Options;

    public static List<string> GetSensorUnavailableReasons(HardwareCapabilities caps, TelemetrySnapshot? telemetry)
    {
        var loc = LocalizationService.Instance;
        var reasons = new List<string>();
        bool intel = caps.CpuVendor == CpuVendor.Intel;
        bool amd = caps.CpuVendor == CpuVendor.Amd;
        bool hasCpuTemp = telemetry is not null &&
            (telemetry.CpuTemperatureC.HasValue ||
             telemetry.CpuCoreTemperaturesC.Any(t => t.HasValue && double.IsFinite(t.Value)));
        if (!caps.HasCpuTemperature || (telemetry is not null && !hasCpuTemp))
            reasons.Add(intel ? loc["Sensor.Reason.CpuTemp.Intel"]
                : amd ? loc["Sensor.Reason.CpuTemp.Amd"]
                : loc["Sensor.Reason.CpuTemp.Other"]);
        if (!caps.HasCpuPower)
            reasons.Add(intel ? loc["Sensor.Reason.CpuPower.Intel"]
                : amd ? loc["Sensor.Reason.CpuPower.Amd"]
                : loc["Sensor.Reason.CpuPower.Other"]);
        if (!caps.HasPchTemperature) reasons.Add(loc["Sensor.Reason.Pch"]);
        if (!caps.HasMemoryTemperature) reasons.Add(loc["Sensor.Reason.Memory"]);
        if (!caps.HasDiskTemperature) reasons.Add(loc["Sensor.Reason.Disk"]);
        if (!caps.HasGpuTemperature) reasons.Add(loc["Sensor.Reason.Gpu"]);
        if (!caps.HasNpuUsage) reasons.Add(loc["Sensor.Reason.Npu"]);
        if (!caps.HasBattery) reasons.Add(loc["Sensor.Reason.Battery"]);
        if (!caps.HasFanControl) reasons.Add(loc["Sensor.Reason.Fan"]);
        return reasons;
    }

    public static string BuildReport(HardwareService hardware, TelemetrySnapshot? telemetry, SettingsService settings)
    {
        var loc = LocalizationService.Instance;
        var caps = hardware.Capabilities;
        var sb = new StringBuilder();
        sb.AppendLine($"{AppEnvironment.AppName} {AppEnvironment.VersionDisplay}");
        sb.AppendLine($"Generated: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"Safe mode: {AppEnvironment.IsSafeMode}");
        sb.AppendLine($"Data directory: {(AppEnvironment.IsSafeMode ? "(safe mode)" : AppEnvironment.AppDataDir)}");
        sb.AppendLine($"Log directory: {(AppEnvironment.IsSafeMode ? "(safe mode)" : AppEnvironment.LogDir)}");
        sb.AppendLine();

        sb.AppendLine("[System]");
        try
        {
            var info = hardware.Os.GetSystemInfo();
            foreach (var prop in typeof(SystemInfoSnapshot).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (prop.Name is nameof(SystemInfoSnapshot.OsProduct) or nameof(SystemInfoSnapshot.OsDisplayVersion) or nameof(SystemInfoSnapshot.OsBuild))
                    continue;
                string? value = prop.GetValue(info)?.ToString();
                if (!string.IsNullOrWhiteSpace(value)) sb.AppendLine($"{prop.Name}: {value.Trim()}");
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine($"System info unavailable: {ex.Message}");
        }
        sb.AppendLine();

        sb.AppendLine("[Capabilities]");
        foreach (var prop in typeof(HardwareCapabilities).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.PropertyType == typeof(bool))
                sb.AppendLine($"{prop.Name}: {prop.GetValue(caps)}");
        }
        sb.AppendLine($"Model: {caps.Model}");
        sb.AppendLine($"Board: {caps.BoardVendor} {caps.BoardName}");
        sb.AppendLine($"CPU: {caps.CpuName} ({caps.CpuVendor})");
        sb.AppendLine($"GPU: {caps.GpuName}");
        sb.AppendLine($"NPU: {caps.NpuName ?? "none"}");
        var missing = ComponentHealth.GetMissing(caps, settings.Current);
        sb.AppendLine($"Missing components: {(missing.Count == 0 ? "none" : ComponentHealth.FormatMissing(missing, loc))}");
        foreach (var device in caps.AcpiDevices)
            sb.AppendLine($"ACPI device: {device.DeviceId} | {device.Name} | {device.Status} | v{device.DriverVersion}");
        sb.AppendLine();

        var reasons = GetSensorUnavailableReasons(caps, telemetry);
        sb.AppendLine("[Sensor availability]");
        if (reasons.Count == 0) sb.AppendLine("All supported sensor interfaces are available.");
        else foreach (var reason in reasons) sb.AppendLine($"- {reason}");
        sb.AppendLine();

        if (telemetry is not null)
        {
            sb.AppendLine("[Telemetry]");
            sb.AppendLine($"Timestamp: {telemetry.Timestamp:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"CPU: {telemetry.CpuTemperatureC:0.#} °C | {telemetry.CpuUsagePercent:0.#}% | {telemetry.CpuPowerW:0.#} W | {telemetry.CpuVoltageV:0.000} V | fan {telemetry.CpuFanRpm} RPM");
            sb.AppendLine($"GPU: {telemetry.GpuTemperatureC:0.#} °C | {telemetry.GpuUsagePercent:0.#}% | {telemetry.GpuPowerW:0.#} W | VRAM {telemetry.GpuMemoryUsedMb:0}/{telemetry.GpuMemoryTotalMb:0} MB | VRAM clock {telemetry.GpuMemoryClockMhz:0}/{telemetry.GpuMemoryClockEffectiveMhz:0} MHz | state {telemetry.GpuPowerState}");
            sb.AppendLine($"PCH: {telemetry.PchTemperatureC:0.#} °C ({telemetry.PchTemperatureSource ?? "n/a"}) | NPU: {telemetry.NpuUsagePercent:0.#}%");
            sb.AppendLine($"Battery: {telemetry.BatteryPercent}% {telemetry.BatteryStatus} | Memory: {telemetry.MemoryUsedGb:0.0}/{telemetry.MemoryTotalGb:0.0} GB");
            sb.AppendLine($"Memory modules: {string.Join("; ", telemetry.MemoryModules.Select((m, i) => $"{(string.IsNullOrWhiteSpace(m.Locator) ? $"DIMM {i + 1}" : m.Locator)} {(m.TemperatureC.HasValue ? $"{m.TemperatureC:0.#} C" : "N/A")}"))}");
            sb.AppendLine($"Disks: {string.Join("; ", telemetry.Disks.Select(d => $"{d.Model} {(d.TemperatureC.HasValue ? $"{d.TemperatureC:0.#} C" : "N/A")}"))}");
            sb.AppendLine();
        }

        sb.AppendLine("[Settings]");
        var s = settings.Current;
        sb.AppendLine($"Language: {s.Language}");
        sb.AppendLine($"Theme: {s.Theme}");
        sb.AppendLine($"Telemetry interval: {s.TelemetryIntervalMs} ms");
        sb.AppendLine($"Log retention: {s.LogRetentionDays} days");
        sb.AppendLine($"Start minimized: {s.StartMinimized}");
        sb.AppendLine($"Auto start: {s.AutoStart}");
        sb.AppendLine($"Close to tray: {s.CloseToTray}");
        sb.AppendLine($"OSD: enabled={s.OsdEnabled} opacity={s.OsdOpacity} duration={s.OsdDurationMs} ms");
        sb.AppendLine($"Trends: range={s.TrendRangeMinutes} min power={s.ShowPowerTrend} temperature={s.ShowTemperatureTrend} battery={s.ShowBatteryTrend}");
        sb.AppendLine($"CC shield: {s.CcShieldEnabled}");
        sb.AppendLine($"Last power mode: {s.LastPowerMode}");
        sb.AppendLine($"Battery charge mode: {s.BatteryChargeMode}");
        sb.AppendLine($"Update checks: enabled={s.AutoUpdateCheck} interval={s.UpdateCheckIntervalHours} h");
        return sb.ToString();
    }

    public static string BuildCapabilitiesJson(HardwareService hardware, TelemetrySnapshot? telemetry)
    {
        var payload = new
        {
            version = AppEnvironment.VersionDisplay,
            generated = DateTimeOffset.Now,
            safeMode = AppEnvironment.IsSafeMode,
            capabilities = hardware.Capabilities,
            telemetry,
        };
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public static string ExportDiagnosticPackage(string zipPath, HardwareService hardware, TelemetrySnapshot? telemetry, SettingsService settings)
    {
        AppFile.WriteZipAtomic(zipPath, archive =>
        {
            AddText(archive, "report.txt", BuildReport(hardware, telemetry, settings));
            AddText(archive, "capabilities.json", BuildCapabilitiesJson(hardware, telemetry));
            AddText(archive, "telemetry.json", JsonSerializer.Serialize(telemetry, JsonOptions));
            if (!AppEnvironment.IsSafeMode)
                AddText(archive, "settings.json", settings.Read(s => JsonSerializer.Serialize(s, JsonOptions)));
            if (!AppEnvironment.IsSafeMode && Directory.Exists(AppEnvironment.LogDir))
            {
                foreach (string file in Directory.EnumerateFiles(AppEnvironment.LogDir, "*.log*").OrderBy(f => f))
                {
                    try
                    {
                        if (AppEnvironment.IsReparsePoint(file)) continue;
                        var sourceInfo = new FileInfo(file);
                        if (!sourceInfo.Exists || sourceInfo.Length > AppFile.MaxConfigBytes) continue;
                        string entryName = "logs/" + Path.GetFileName(file);
                        using var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal).Open();
                        using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        source.CopyTo(entry);
                    }
                    catch { }
                }
            }
        });
        return zipPath;
    }

    private static void AddText(ZipArchive archive, string entryName, string text)
    {
        using var writer = new StreamWriter(archive.CreateEntry(entryName, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
        writer.Write(text);
    }
}
