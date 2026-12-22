// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Probe;

/// <summary>
/// Read-only hardware capability and telemetry probe (similar to LLT.Probe). Useful for bug
/// reports and for checking which features the current firmware exposes. No hardware settings
/// are written; PawnIO modules are loaded read-only for sensor sampling.
/// </summary>
internal static class Program
{
    private static readonly JsonSerializerOptions ReportJsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private static async Task<int> Main(string[] args)
    {
        // Hardware probing needs the signed PawnIO modules and DCHU/WMI access. Without an
        // elevated token the output is incomplete and misleading (for example no turbo ratio
        // limits, no CPU power, no PCH temperature), so refuse to run instead of reporting it.
        if (!AppEnvironment.IsAdministrator())
        {
            Console.Error.WriteLine("ClevoOpenControl.Probe requires administrator privileges. Run it from an elevated prompt.");
            return 2;
        }
        AppEnvironment.ParseArgs(args);
        bool json = args.Any(a => a.Equals("--json", StringComparison.OrdinalIgnoreCase));
        bool skipTelemetry = args.Any(a => a.Equals("--no-telemetry", StringComparison.OrdinalIgnoreCase));

        var settings = new SettingsService();
        using var hardware = new HardwareService(settings);
        await hardware.InitializeAsync();
        var caps = hardware.Capabilities;

        TelemetrySnapshot? telemetry = null;
        if (!skipTelemetry)
        {
            using var service = new TelemetryService(hardware, periodic: false);
            await service.PollOnceAsync();
            if (TelemetryService.NeedsCounterWarmup(caps, service.Current))
            {
                await Task.Delay(350);
                await service.PollOnceAsync();
            }
            telemetry = service.Current;
        }

        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { capabilities = caps, telemetry }, ReportJsonOptions));
            return 0;
        }

        Console.WriteLine($"{AppEnvironment.AppName} {AppEnvironment.VersionDisplay}");
        Console.WriteLine($"Model: {caps.Model} ({caps.BoardVendor} {caps.BoardName})");
        Console.WriteLine($"CPU: {caps.CpuName}");
        Console.WriteLine($"GPU: {caps.GpuName}");
        Console.WriteLine($"DCHU: {caps.HasDchu} | CCDCHUService: {caps.HasCcdchuService} | PawnIO: {caps.HasPawnIo}");
        if (!string.IsNullOrWhiteSpace(DchuProtocol.LoadedPath))
            Console.WriteLine($"  DCHU DLL              {DchuProtocol.LoadedPath}");
        string acpiText = caps.AcpiDevices.Count == 0
            ? "none"
            : string.Join(", ", caps.AcpiDevices.Select(d => $"{d.DeviceId} v{d.DriverVersion} {d.Status}"));
        Console.WriteLine($"ACPI bridges: {acpiText}");

        var featureFlags = new (string Name, bool Value)[]
        {
            ("power modes", caps.HasPowerModes),
            ("fan control", caps.HasFanControl),
            ("fan turbo/maxq", caps.HasFanTurbo),
            ("fan turbo switch", caps.HasTurboFanSwitch),
            ("fan offset", caps.HasFanOffsetControl),
            ("noiseless mode", caps.HasNoiselessMode),
            ("PL1/PL2", caps.HasPl1Pl2),
            ("GPU switch", caps.HasGpuSwitch),
            ("touchpad", caps.HasTouchpadControl),
            ("camera", caps.HasCameraControl),
            ("airplane mode", caps.HasAirplaneControl),
            ("keyboard locks", caps.HasKeyboardSettings),
            ("microphone", caps.HasMicrophone),
            ("keyboard LED", caps.HasKeyboardLed),
            ("per-key colors", caps.HasPerKeyCustomColors),
            ("light bar", caps.HasLightBar),
            ("battery", caps.HasBattery),
            ("charge mode", caps.HasBatteryChargeMode),
            ("CPU temperature", caps.HasCpuTemperature),
            ("CPU power", caps.HasCpuPower),
            ("PCH temperature", caps.HasPchTemperature),
            ("disk temperature", caps.HasDiskTemperature),
            ("NPU usage", caps.HasNpuUsage),
            ("P-state control", caps.HasPStateControl),
            ("EPP control", caps.HasEppControl),
            ("max frequency", caps.HasMaxFrequencyControl),
            ("core unpark", caps.HasCoreUnparkControl),
            ("HAGS", WindowsGraphicsSettingsService.IsSupported),
            ("Windows power mode", WindowsPowerModeService.IsSupported),
        };
        foreach (var (name, value) in featureFlags)
            Console.WriteLine($"  {name,-22} {(value ? "yes" : "no")}");
        if (caps.HasKeyboardLed)
            Console.WriteLine($"  keyboard               {caps.KeyboardBackend}, brightness 0-{caps.KeyboardBrightnessMax}{(caps.HasKeyboardSleepTimer ? "" : ", sleep timer unsupported")}");
        if (caps.HasFanControl)
        {
            Console.WriteLine($"  manual fan slots       0x{caps.FanChannelMask:X}");
            Console.WriteLine(caps.FanCurvePointCount == 0 ? "  fan curves             software only" :
                $"  firmware fan curves    {caps.FanCurvePointCount} points, mask 0x{caps.FanCurveChannelMask:X}");
        }
        if (caps.HasReadOnlyChargeThresholds)
            Console.WriteLine("  charge thresholds      read-only (buffer 17)");
        if (caps.BatteryChargeModeIsLegacy)
            Console.WriteLine("  charge mode            legacy DCHU 118");
        if (caps.UsesCachedCapabilityPage)
            Console.WriteLine("  capability source      cached AppSettings page 7");
        if (caps.HasEppControl)
            Console.WriteLine($"  EPP range              {caps.EppMin}-{caps.EppMax} step {caps.EppIncrement}");
        static string Frequency(int mhz) => mhz > 0 ? $"{mhz} MHz" : "unknown";
        foreach (var cpuClass in caps.ProcessorClasses)
        {
            string role = cpuClass.IsPerformanceClass ? "P-core" : cpuClass.IsEfficiencyClass ? "E-core" : "CPU";
            Console.WriteLine($"  CPU class {cpuClass.EfficiencyClass} ({role})   {cpuClass.CoreCount} cores, nominal {Frequency(cpuClass.NominalMhz)}, max {Frequency(cpuClass.MaxMhz)}");
        }
        Console.WriteLine($"  power mode mask       0x{caps.PowerModeMask:X} ({string.Join(", ", hardware.GetAvailablePowerModes())})");
        if (caps.HasPowerModes)
            Console.WriteLine($"  power mode             {(hardware.TryGetPowerMode(out var powerMode) ? powerMode.ToString() : "unknown")}");
        if (caps.HasFanControl)
        {
            string fanStatus = !hardware.TryGetFanMode(out var fanMode, out bool savedOnly) ? "unknown"
                : savedOnly ? $"{fanMode} (saved only; firmware unconfirmed)" : fanMode.ToString();
            Console.WriteLine($"  fan mode               {fanStatus}");
        }
        Console.WriteLine($"  CPU vendor            {caps.CpuVendor} (family 0x{CpuIdentity.Family:X}, model 0x{CpuIdentity.Model:X}, PawnIO needed={CpuIdentity.NeedsPawnIo})");
        Console.WriteLine($"  GPU vendors           nvidia={caps.HasNvidiaGpu} amd={caps.HasAmdGpu} intel={caps.HasIntelGpu} discrete={caps.HasDiscreteGpu} integrated={caps.HasIntegratedGpu}");
        Console.WriteLine($"  NPU device            {caps.NpuName ?? "none"}");
        var gpuSwitch = hardware.GetGpuSwitchInfo();
        if (gpuSwitch is not null)
            Console.WriteLine($"  GPU mode              {gpuSwitch.CurrentMode} (iGPU={gpuSwitch.SupportsIntegrated}, hybrid={gpuSwitch.SupportsHybrid}, dynamic={gpuSwitch.SupportsDynamic}, dGPU={gpuSwitch.SupportsDiscrete})");
        if (caps.HasDiscreteGpu || caps.HasIntegratedGpu)
        {
            bool restartOs = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);
            Console.WriteLine($"  GPU activity          supported={hardware.DiscreteGpu.IsSupported}, modeEligible={hardware.DiscreteGpu.IsModeEligible}, restartOs={restartOs}");
            foreach (var activity in await hardware.DiscreteGpu.GetAdapterActivitiesAsync())
            {
                string display = activity.DisplayStateKnown
                    ? (activity.DisplayConnected ? "attached" : "none")
                    : "unknown";
                Console.WriteLine($"    {activity.Name} ({(activity.IsDiscrete ? "discrete" : "integrated")}): power={activity.PowerState}, display={display}, apps={activity.Processes.Count}, restartBlock={hardware.DiscreteGpu.GetRestartBlockReason(activity)}");
            }
        }

        var internalDisplay = DisplayModeService.GetSnapshot();
        string panel = string.IsNullOrWhiteSpace(internalDisplay.DisplayName) ? "unknown" : internalDisplay.DisplayName;
        if (internalDisplay.CanApply)
            Console.WriteLine($"  internal display      {internalDisplay.Width}x{internalDisplay.Height}@{internalDisplay.RefreshRate} Hz, {internalDisplay.Modes.Count} modes ({panel})");
        else
        {
            bool current = internalDisplay.HasResolution || internalDisplay.HasRefreshRate;
            var mode = current ? new DisplayModeOption(internalDisplay.Width, internalDisplay.Height, internalDisplay.RefreshRate)
                : internalDisplay.PreferredMode;
            string size = mode is { Width: > 0, Height: > 0 } ? $"{mode.Width}x{mode.Height}" : "unknown";
            string rate = mode is { RefreshRate: > 1 and <= 1000 } ? $"{mode.RefreshRate} Hz" : "unknown";
            string source = current ? "read-only" : mode is not null ? "preferred" : "off or unavailable";
            Console.WriteLine($"  internal display      {source}: {size}, {rate} ({panel})");
        }

        if (telemetry is not null)
        {
            Console.WriteLine("Telemetry:");
            Console.WriteLine($"  CPU: {telemetry.CpuTemperatureC:0.#} °C, {telemetry.CpuFrequencyMhz:0.#} MHz (PDH), {telemetry.CpuUsagePercent:0.#}%, {telemetry.CpuPowerW:0.#} W, {telemetry.CpuVoltageV:0.000} V, fan {telemetry.CpuFanRpm} RPM");
            Console.WriteLine($"  CPU cores: {string.Join(", ", telemetry.CpuCoreTemperaturesC.Select(t => t.HasValue ? $"{t:0.#}" : "N/A"))}");
            Console.WriteLine($"  GPU: {telemetry.GpuTemperatureC:0.#} °C, {telemetry.GpuUsagePercent:0.#}%, {telemetry.GpuPowerW:0.#} W, VRAM {telemetry.GpuMemoryUsedMb:0}/{telemetry.GpuMemoryTotalMb:0} MB, clock {telemetry.GpuClockMhz:0} MHz, VRAM clock {telemetry.GpuMemoryClockMhz:0} MHz (effective {telemetry.GpuMemoryClockEffectiveMhz:0} MHz), VRAM temp {telemetry.GpuMemoryTemperatureC:0.#}, state {telemetry.GpuPowerState}");
            Console.WriteLine($"  PCH: {telemetry.PchTemperatureC:0.#} °C ({telemetry.PchTemperatureSource ?? "n/a"}), NPU: {telemetry.NpuUsagePercent:0.#}%");
            Console.WriteLine($"  Battery: {telemetry.BatteryPercent}% {telemetry.BatteryStatus} | Memory: {telemetry.MemoryUsedGb:0.0}/{telemetry.MemoryTotalGb:0.0} GB");
            Console.WriteLine($"  DIMMs: {string.Join("; ", telemetry.MemoryModules.Select(m => $"{m.Locator}: {(m.TemperatureC.HasValue ? $"{m.TemperatureC:0.#} C" : "N/A")}"))}");
            Console.WriteLine($"  Disks: {string.Join("; ", telemetry.Disks.Select(d => $"{d.Model}: {(d.TemperatureC.HasValue ? $"{d.TemperatureC:0.#} C" : "N/A")}"))}");
        }
        return 0;
    }
}
