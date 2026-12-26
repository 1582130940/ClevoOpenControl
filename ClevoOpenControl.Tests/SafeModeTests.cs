// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.IO.Compression;
using System.Text.Json;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class SafeModeTests
{
    private const string PrivateBoard = "PRIVATE-BOARD-DO-NOT-EXPORT";

    internal static async Task Run()
    {
        Check(AppEnvironment.IsSafeMode, "Offline tests must use safe mode");
        Check(!DchuProtocol.TryGetBuffer(12, out _) && !DchuProtocol.TryPrimeRead() &&
              !DchuProtocol.TryEnableKeyEvents() && DchuProtocol.LoadedPath is null,
            "Safe mode must not load a DCHU transport");

        var settings = new SettingsService();
        settings.Current.LastHardwareBoard = PrivateBoard;
        using var hardware = new HardwareService(settings);
        await hardware.InitializeAsync();
        Check(hardware.Capabilities is
        {
            IsSafeMode: true, CpuVendor: CpuVendor.Intel, HasDiscreteGpu: true,
            HasIntegratedGpu: true, HasNvidiaGpu: true, HasPackageChannel: true, BoardName: SafeModeData.BoardName
        },
            "Expected the synthetic Intel hybrid profile, not the saved machine identity");

        // No background polling. Reuse the service to catch stale names, sensors and fan slots.
        using var telemetry = new TelemetryService(hardware, periodic: false);
        await telemetry.PollOnceAsync();
        var intel = telemetry.Current;
        Check(intel is
        {
            CpuName: SafeModeData.CpuName, CpuTemperatureC: > 0, CpuCoreTemperaturesC.Count: > 0,
            CpuPowerW: > 0, PchTemperatureC: > 0, MemoryTemperatureC: > 0, DiskTemperatureC: > 0,
            GpuName: SafeModeData.GpuName, GpuPowerState: GpuPowerState.Active, GpuPowerW: > 0,
            GpuMemoryTotalMb: > 0, GpuMemoryClockEffectiveMhz: > 0, NpuUsagePercent: > 0,
            CpuFanRpm: > 0, GpuFanRpm: > 0, SystemFanRpm: null, BatteryStatus: "OnAc", BatteryDischargeW: 0
        } &&
              intel.MemoryModules.Sum(m => m.CapacityGb) == intel.MemoryTotalGb &&
              !TelemetryService.NeedsCounterWarmup(hardware.Capabilities, intel),
            "The full safe profile must have consistent synthetic sensors without warming OS counters");
        Check(hardware.Capabilities.Gpus.Count == 2 && intel.GpuReadings.Count == 2 &&
              intel.GpuReadings.Any(g => g.IsDiscrete) && intel.GpuReadings.Any(g => !g.IsDiscrete),
            "Safe mode must preview the integrated/discrete GPU selector");
        DiagnosticPackage(hardware, intel, settings);
        await SparseAndClassicFans(hardware, telemetry);
        await IntegratedAndMissingDevices(hardware, telemetry);
        telemetry.Paused = true;
        telemetry.BackgroundPolling = true;
        int backgroundUpdates = 0;
        void OnBackground(object? _, TelemetrySnapshot __) => backgroundUpdates++;
        telemetry.Updated += OnBackground;
        await telemetry.PollBackgroundOnceAsync();
        telemetry.Updated -= OnBackground;
        Check(backgroundUpdates == 0 && !telemetry.Current.IsBackground,
            "Safe mode must not emit background tray snapshots or replace the full snapshot");
        Check(DchuProtocol.LoadedPath is null && !DchuProtocol.HasPackageChannel,
            "A simulated DCHU capability must never open a real channel");
    }

    private static void DiagnosticPackage(HardwareService hardware, TelemetrySnapshot sample, SettingsService settings)
    {
        string path = Path.Combine(Path.GetTempPath(), $"coc-safe-{Guid.NewGuid():N}.zip");
        try
        {
            DiagnosticsService.ExportDiagnosticPackage(path, hardware, sample, settings);
            using var archive = ZipFile.OpenRead(path);
            Check(archive.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal)
                    .SequenceEqual(["capabilities.json", "report.txt", "telemetry.json"]),
                "Safe diagnostics must contain exactly three entries, never settings, logs or binaries");

            string Read(string name)
            {
                using var reader = new StreamReader(archive.GetEntry(name)!.Open());
                string text = reader.ReadToEnd();
                Check(!text.Contains(PrivateBoard, StringComparison.OrdinalIgnoreCase) &&
                      !text.Contains("DCHU.dll", StringComparison.OrdinalIgnoreCase) &&
                      !text.Contains("settings.json", StringComparison.OrdinalIgnoreCase) &&
                      !text.Contains("app.log", StringComparison.OrdinalIgnoreCase),
                    $"Private settings, logs or a DCHU path leaked into {name}");
                return text;
            }

            string report = Read("report.txt");
            Check(report.Contains("Safe mode: True") && report.Contains("Data directory: (safe mode)") &&
                  report.Contains("Log directory: (safe mode)") && report.Contains($"BoardProduct: {SafeModeData.BoardName}") &&
                  report.Contains("BoardSerial: SAFE-MODE") && report.Contains("DchuDll: Safe mode") &&
                  report.Contains("[Telemetry]"), "The diagnostic report must use synthetic identity and paths");
            using var payload = JsonDocument.Parse(Read("capabilities.json"));
            using var telemetry = JsonDocument.Parse(Read("telemetry.json"));
            var root = payload.RootElement;
            var caps = root.GetProperty("capabilities");
            Check(root.GetProperty("safeMode").GetBoolean() && caps.GetProperty("IsSafeMode").GetBoolean() &&
                  caps.GetProperty("BoardName").GetString() == SafeModeData.BoardName &&
                  caps.GetProperty("Model").GetString() == SafeModeData.Model &&
                  telemetry.RootElement.GetProperty("CpuName").GetString() == SafeModeData.CpuName &&
                  telemetry.RootElement.GetProperty("GpuName").GetString() == SafeModeData.GpuName &&
                  JsonElement.DeepEquals(root.GetProperty("telemetry"), telemetry.RootElement) &&
                  DchuProtocol.LoadedPath is null, "Diagnostics did not package the same safe snapshot");
        }
        finally { File.Delete(path); }
    }

    private static async Task SparseAndClassicFans(HardwareService hardware, TelemetryService telemetry)
    {
        var caps = hardware.Capabilities;
        caps.FanChannelMask = caps.FanCurveChannelMask = 0b1001;
        caps.HasSystemFan = true;
        // The old GPU flag alone must not resurrect the now absent second slot.
        await telemetry.PollOnceAsync();
        Check(telemetry.Current is { CpuFanRpm: > 0, GpuFanRpm: null, SystemFanRpm: 0 } &&
              hardware.ReadFanCurves() is { Count: 2 } modern && modern.Keys.Order().SequenceEqual([0, 3]) &&
              modern.Values.All(curve => curve.Points.Count == FanCurve.PointCount),
            "Sparse CPU/SYS slots must distinguish a stopped fan from an absent fan");
        caps.FanCurveChannelMask = 1;
        Check(hardware.FanLayout.IsIncomplete && hardware.ReadFanCurves() is null,
            "A partial table must not invent editable channels");

        caps.HasPackageChannel = false;
        caps.UsesCachedCapabilityPage = true;
        caps.HasLegacyFanTable = true;
        caps.FanCurvePointCount = FanCurve.LegacyPointCount;
        caps.FanChannelMask = caps.FanCurveChannelMask = 0b0101;
        caps.HasSystemFan = false;
        caps.HasPawnIo = caps.HasCpuPower = caps.HasPchTemperature = caps.HasMemoryTemperature = false;
        caps.HasGpuPower = caps.HasGpuTemperature = false;
        await telemetry.PollOnceAsync();
        Check(telemetry.Current is
        {
            CpuTemperatureC: > 0, CpuCoreTemperaturesC.Count: 0, CpuPowerW: null,
            CpuVoltageV: null, MemoryTemperatureC: null, PchTemperatureC: null, GpuUsagePercent: > 0,
            GpuMemoryTotalMb: > 0, GpuTemperatureC: null, GpuMemoryTemperatureC: null, GpuPowerW: null
        },
            "EC temperature and GPU counters must not imply MSR, DIMM or dedicated GPU sensor support");
        Check(hardware.FanLayout is { IsLegacy: true, CurveMask: 5 } &&
              hardware.ReadFanCurves() is { Count: 2 } classic && classic.Keys.Order().SequenceEqual([0, 2]) &&
              classic.Values.All(curve => curve.Points.Count == FanCurve.LegacyPointCount) &&
              telemetry.Current is { CpuFanRpm: > 0, GpuFanRpm: 0, SystemFanRpm: null },
            "CC3 must use four-point curves and physical GPU2, not the absent GPU1");
    }

    private static async Task IntegratedAndMissingDevices(HardwareService hardware, TelemetryService telemetry)
    {
        var caps = hardware.Capabilities;
        caps.CpuVendor = CpuVendor.Amd;
        caps.HasPawnIo = caps.HasCpuPower = true;
        caps.ProcessorClasses = [new() { EfficiencyClass = 0, CoreCount = 8 }];
        caps.HasMaxFrequencyControl = caps.HasPl1Pl2 = false;
        caps.HasAmdGpu = true;
        caps.HasIntelGpu = caps.HasNvidiaGpu = caps.HasDiscreteGpu = false;
        caps.HasGpuPowerLimit = caps.HasGpuSwitch = caps.HasGpuPower = caps.HasGpuTemperature = false;
        caps.HasNpuUsage = false;
        caps.HasDchu = caps.HasCcdchuService = caps.UsesCachedCapabilityPage = false;
        caps.HasFanControl = caps.HasLegacyFanTable = caps.HasCpuFan = caps.HasGpuFan = false;
        caps.FanCount = caps.FanChannelMask = caps.FanCurveChannelMask = caps.FanCurvePointCount = 0;
        caps.HasKeyboardLed = caps.HasPerKeyCustomColors = caps.HasKeyboardSleepTimer = caps.HasLightBar = false;
        caps.KeyboardBackend = KeyboardBackend.None;
        await telemetry.PollOnceAsync();
        var amd = telemetry.Current;
        Check(amd is
        {
            CpuTemperatureC: > 0, CpuPowerW: > 0, CpuCoreTemperaturesC.Count: 0,
            PchTemperatureC: null, PchTemperatureSource: null, MemoryTemperatureC: null,
            NpuName: SafeModeData.NpuName, NpuUsagePercent: null, GpuUsagePercent: > 0,
            GpuPowerState: GpuPowerState.Unknown, GpuPowerW: null, GpuTemperatureC: null,
            GpuMemoryUsedMb: null, GpuMemoryTotalMb: null, GpuMemoryTemperatureC: null,
            GpuMemoryClockMhz: null, GpuMemoryClockEffectiveMhz: null,
            CpuFanRpm: null, GpuFanRpm: null, SystemFanRpm: null
        } &&
              amd.MemoryModules.All(m => m.TemperatureC is null),
            "AMD integrated graphics must not inherit Intel-only sensors, dedicated VRAM, fan or NPU readings");
        Check(hardware.ReadProcessorPolicies() is [{ Kind: ProcessorPolicyKind.Epp, EfficiencyClass: 0, Editable: true }] &&
              hardware.ReadFanCurves() is null && !hardware.TryAdjustKeyboardBrightness(1, out _) &&
              !hardware.ApplyKeyboardAndSave(new KeyboardState()) && !hardware.ApplyLightBarAndSave(new LightBarSnapshot()),
            "Without DCHU, retain OS policy previews but reject absent fan and lighting controls");

        caps.HasIntegratedGpu = caps.HasAmdGpu = caps.HasNpu = false;
        caps.HasBattery = caps.HasBatteryChargeMode = false;
        caps.HasPawnIo = caps.HasCpuTemperature = caps.HasCpuPower = false;
        caps.HasPchTemperature = caps.HasMemoryTemperature = caps.HasDiskTemperature = false;
        await telemetry.PollOnceAsync();
        var sparse = telemetry.Current;
        Check(sparse is
        {
            CpuUsagePercent: > 0, CpuTemperatureC: null, CpuPowerW: null, CpuVoltageV: null,
            CpuCoreTemperaturesC.Count: 0, GpuName: "—", GpuUsagePercent: null, GpuClockMhz: null,
            NpuName: null, NpuUsagePercent: null, BatteryStatus: "—", BatteryPercent: null,
            BatteryChargeW: null, BatteryDischargeW: null, BatteryVoltageV: null,
            DiskTemperatureC: null, DiskTotalGb: > 0, Disks.Count: > 0
        } &&
              sparse.Disks.All(d => d.TemperatureC is null),
            "Missing sensors must stay unknown without hiding independent capacity or CPU usage");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
