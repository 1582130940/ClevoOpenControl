// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Shared polling, scheduling and cache lifetimes for telemetry channels and background
/// services. Fast channels are cached only long enough to deduplicate same-tick readers
/// (telemetry, fan scheduler, tray); slow channels keep a bounded refresh interval so
/// expensive WMI/PDH/SMBus interfaces are not queried on every UI tick. Reference values
/// (fan tachometer/duty/temperature layout and battery thresholds) stay in the shared
/// native rules and are not re-derived per caller.
/// </summary>
public static class TelemetryCadence
{
    // Fast channels shared by telemetry, fan control and the tray.
    public const int FanSampleMs = 400;          // EC package 12 / CLEVO_GET / legacy EC
    public const int FanFailureMs = 250;         // short retry; control verification reads fresh
    public const int CpuFastMs = 250;            // MSR temperature, cores, voltage and RAPL domains
    public const int CpuOsMs = 220;              // PDH minimum collection interval
    public const int PchMs = 1_000;              // PawnIO PCH temperature
    public const int NvmlMs = 900;               // direct NVML; telemetry minimum is 1 s
    public const int NvidiaSmiMs = 3_000;        // process-spawning fallback
    public const int GpuCounterMs = 800;         // shared GPU Engine / Adapter Memory PDH sample
    public const int GpuCounterFailureMs = 500;
    public const int GpuAdapterListMs = 10_000;  // PnP adapter / LUID enumeration

    // Slow channels refreshed by the foreground telemetry poll.
    public const int BatteryMs = 10_000;
    public const int NpuUsageMs = 10_000;
    public const int MemorySpdMs = 10_000;
    public const int DiskTemperatureMs = 15_000;
    public const int DiskTemperatureRetryMs = 60_000;
    public const int ThermalZoneMs = 5_000;
    public const int ThermalZoneRetryMs = 30_000;
    public const int LhmSampleMs = 5_000;
    public const int LhmRetryBaseMs = 15_000;
    public const int LhmFailureCooldownMs = 120_000;
    public const int LhmStaleGraceMs = 20_000;
    public const int LhmWatchdogMs = 15_000;

    // Hidden-window tray polling published through the same telemetry event stream.
    public const int TrayInitialDelayMs = 1_500;
    public const int TrayIntervalMs = 5_000;
    public const int TrayModeRefreshMs = 3_000;

    // Page-side slow reads.
    public const int SystemStatePollMs = 5_000;   // brightness/volume fallback poll
    public const int PowerRegisterPollMs = 5_000; // read-only MSR PL1/PL2/PL4 limits
    public const int LimitReasonsPollMs = 1_000;  // read-only Intel MSR + NVML throttle flags

    // Background services (core timers and one-shot settle delays).
    public const int TelemetryInitialDelayMs = 300;
    public const int LhmInitialDelayMs = 5_000;
    public const int NpuInitialDelayMs = 8_000;
    public const int DisposeGateWaitMs = 5_000;
    public const int FanSchedulerIntervalMs = 1_000;
    public const int CcShieldInitialDelayMs = 1_500;
    public const int CcShieldIntervalMs = 2_000;
    public const int UpdateCheckInitialDelayMs = 15_000;
    public const int UpdateCheckPollMs = 15 * 60_000;
    public const int UpdateCheckFailureMs = 60 * 60_000;
    public const int UpdateCheckWakeDelayMs = 3_000;
    public const int DiscreteGpuSettleMs = 500;
    public const int AntiDustDurationMs = 60_000;

    // UI timers, debounces and one-shot resets (all dispatched through UiPeriodicTimer,
    // UiDebounce and UiOneShot so pages never create raw DispatcherTimer instances).
    public const int CcWatchMs = 5_000;
    public const int EfficiencyTickMs = 30_000;
    public const int StartupTrimDelayMs = 8_000;
    public const int WorkingSetTrimDelayMs = 600;
    public const int HotkeyAirplaneSettleMs = 250;
    public const int LockKeyPollMs = 250;
    public const int DeviceDebounceMs = 220;
    public const int GpuActivityPollMs = 15_000;
    public const int KeyboardApplyDebounceMs = 160;
    public const int LightBarApplyDebounceMs = 120;
    public const int CopyResetMs = 1_500;
    public const int DiscreteGpuRefreshMs = 8_000;
    public const int OsdFadeFrameMs = 15;
    public const int PreviewFrameMs = 33;
    public const int PreviewIdlePollMs = 500;
    public const int DisplayReconcileDelayMs = 150;
}
