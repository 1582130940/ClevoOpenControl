// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class FeatureTests
{
    internal static async Task Run()
    {
        Check(AppEnvironment.IsSafeMode, "Offline tests must use safe mode");
        var settings = new SettingsService();
        using var hardware = new HardwareService(settings);
        await hardware.InitializeAsync();
        var features = new HardwareFeatures(hardware, settings);

        Check(features.PowerMode.IsSupported &&
              features.PowerMode.GetAllStates().SequenceEqual(hardware.GetAvailablePowerModes()) &&
              features.PowerMode.SetState(PowerMode.Performance).Success &&
              features.PowerMode.TryGetState(out var power) && power == PowerMode.Performance,
            "PowerModeFeature must expose and change the firmware-declared power modes");
        Check(features.PcieAspm.IsSupported &&
              features.PcieAspm.GetAllStates().Count == 4 &&
              features.PcieAspm.SetState(PcieAspmPreference.Off).Success &&
              features.PcieAspm.TryGetState(out var aspm) && aspm == PcieAspmPreference.Off &&
              features.PcieAspm.SetState(PcieAspmPreference.Auto).Success &&
              features.PcieAspm.TryGetState(out aspm) && aspm == PcieAspmPreference.Auto &&
              hardware.TryReadPcieAspm(out var reading) && reading is { Ac: 1, Dc: 1 },
            "PcieAspmFeature must persist and apply the ASPM preference through the feature contract");
        Check(features.AntiDust.IsSupported &&
              features.AntiDust.SetState(true).Success &&
              features.AntiDust.TryGetState(out var dust) && dust &&
              features.AntiDust.SetState(false).Success &&
              features.AntiDust.TryGetState(out dust) && !dust,
            "AntiDustFeature must start and stop the dust routine through the feature contract");
        Check(features.AirplaneMode.IsSupported &&
              features.AirplaneMode.SetState(true).Success &&
              features.AirplaneMode.TryGetState(out var airplane) && airplane &&
              features.AirplaneMode.SetState(false).Success &&
              features.AirplaneMode.TryGetState(out airplane) && !airplane,
            "AirplaneModeFeature must expose and change the radio state");
        Check(features.Camera.IsSupported &&
              features.Camera.SetState(false).Success &&
              features.Camera.TryGetState(out var camera) && !camera &&
              features.Camera.SetState(true).Success &&
              features.Camera.TryGetState(out camera) && camera,
            "CameraFeature must expose and change the camera state through the feature contract");
        Check(features.Touchpad.IsSupported &&
              features.Touchpad.SetState(false).Success &&
              features.Touchpad.TryGetState(out var touchpad) && !touchpad &&
              features.Touchpad.SetState(true).Success &&
              features.Touchpad.TryGetState(out touchpad) && touchpad,
            "TouchpadFeature must expose and change the touchpad state through the feature contract");
        Check(features.FanOffset.IsSupported && features.FanOffset.TryGetState(out _) &&
              features.FanOffset.SetState(10, PowerMode.Entertainment).Success,
            "FanOffsetFeature must apply the per-call expected power mode through the contextual contract");
        Check(features.GpuPowerLimit.IsSupported && features.GpuPowerLimit.TryGetState(out double gpuWatts) &&
              gpuWatts > 0 && hardware.TryGetGpuPowerLimit(out var gpuInfo) &&
              features.GpuPowerLimit.SetState(160, gpuInfo).Success &&
              features.GpuPowerLimit.TryGetState(out gpuWatts) && Math.Abs(gpuWatts - 160) < 0.01,
            "GpuPowerLimitFeature must apply the per-call baseline limit through the contextual contract");

        AutoListenerContract();
        LogCaller();
    }

    private sealed class ProbeListener(bool canStart) : AutoListener<EventArgs>(() => canStart)
    {
        internal int Starts { get; private set; }
        internal int Stops { get; private set; }
        internal bool StartSucceeds { get; set; } = true;

        internal void Subscribe(EventHandler<EventArgs> handler) => AddSubscriber(handler);
        internal void Unsubscribe(EventHandler<EventArgs> handler) => RemoveSubscriber(handler);
        internal void Publish() => RaiseEvent(EventArgs.Empty);

        protected override bool StartCore()
        {
            Starts++;
            return StartSucceeds;
        }

        protected override void StopCore() => Stops++;
    }

    private static void AutoListenerContract()
    {
        using var listener = new ProbeListener(true);
        int events = 0;
        EventHandler<EventArgs> first = (_, _) => events++;
        EventHandler<EventArgs> second = (_, _) => events++;
        listener.Subscribe(first);
        Check(listener.IsStarted && listener.Starts == 1,
            "AutoListener must start when the first subscriber attaches");
        listener.Subscribe(second);
        Check(listener.IsStarted && listener.Starts == 1,
            "A second subscriber must not start a second backend");
        listener.Publish();
        Check(events == 2, "AutoListener must deliver events to every subscriber");
        listener.Unsubscribe(first);
        Check(listener.IsStarted && listener.Stops == 0,
            "Removing one of two subscribers must leave the backend running");
        listener.Restart();
        Check(listener.Starts == 2 && listener.Stops == 1,
            "Restart must replace the running backend once");
        listener.Unsubscribe(second);
        Check(!listener.IsStarted && listener.Stops == 2,
            "AutoListener must stop when the last subscriber leaves");

        using var failed = new ProbeListener(true) { StartSucceeds = false };
        failed.Subscribe(first);
        Check(!failed.IsStarted && failed.Starts == 1,
            "A failed backend start must not mark the listener as running");
        failed.StartSucceeds = true;
        failed.Restart();
        Check(failed.IsStarted && failed.Starts == 2,
            "Restart must retry a listener whose backend failed to start");
        failed.Unsubscribe(first);
        Check(!failed.IsStarted && failed.Stops == 1,
            "A retried listener must stop when its last subscriber leaves");

        using var disabled = new ProbeListener(false);
        disabled.Subscribe(first);
        disabled.Restart();
        Check(!disabled.IsStarted && disabled.Starts == 0,
            "A disabled listener must not start on subscription or restart");
        disabled.Unsubscribe(first);
        Check(disabled.Stops == 0, "A listener that never started must not be stopped");
    }

    private static void WriteLogProbe(string marker) => AppEnvironment.Log(marker);

    private static void LogCaller()
    {
        string marker = "feature-log-" + Guid.NewGuid().ToString("N");
        WriteLogProbe(marker);
        string log = Path.Combine(AppEnvironment.LogDir, "app.log");
        Check(File.Exists(log) && File.ReadAllText(log).Contains($"[WriteLogProbe:", StringComparison.Ordinal) &&
              File.ReadAllText(log).Contains(marker, StringComparison.Ordinal),
            "Diagnostic log lines must include the caller member and line");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
