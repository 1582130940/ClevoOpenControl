// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Tests;

/// <summary>
/// Exercises the real Rust COC Core Service over its named pipe. The service is started in
/// an isolated temporary profile with no hardware commands issued; DCHU/PawnIO transports
/// are only checked for rejection behaviour and never touch a driver or device.
/// </summary>
internal static class CoreServiceTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }


    private static bool UnauthenticatedRequestRejected(string pipeName)
    {
        try
        {
            if (!SendRaw(pipeName, "ping\n", "err\tauth")) return false;
            string hello = "hello\t3\t" +
                           Convert.ToBase64String(Encoding.UTF8.GetBytes(AppEnvironment.VersionOnly)) + "\t" +
                           Convert.ToBase64String(Encoding.UTF8.GetBytes("ui")) + "\twrong-token\n";
            return SendRaw(pipeName, hello, "err\tauth");
        }
        catch
        {
            return false;
        }
    }

    private static bool SendRaw(string pipeName, string line, string expectedPrefix)
    {
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.None);
        pipe.Connect(2000);
        using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
        writer.Write(line);
        string? response = reader.ReadLine();
        return response is not null && response.StartsWith(expectedPrefix, StringComparison.Ordinal);
    }

    private static string? SendAuthenticated(string pipeName, string token, params string[] requests)
    {
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.None);
        pipe.Connect(2000);
        using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
        string hello = "hello\t3\t" +
                       Convert.ToBase64String(Encoding.UTF8.GetBytes(AppEnvironment.VersionOnly)) + "\t" +
                       Convert.ToBase64String(Encoding.UTF8.GetBytes("ui")) + "\t" + token + "\n";
        writer.Write(hello);
        string? response = reader.ReadLine();
        if (response is null || !response.StartsWith("ok", StringComparison.Ordinal))
            throw new InvalidOperationException("Core service rejected hello: " + (response ?? "<null>"));
        foreach (string request in requests)
        {
            writer.Write(request + "\n");
            response = reader.ReadLine();
            if (response is null) return null;
        }
        return response;
    }

    private static bool EventSubscriptionAccepted(string pipeName, string token)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.None);
            pipe.Connect(2000);
            using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
            string hello = "hello\t3\t" +
                           Convert.ToBase64String(Encoding.UTF8.GetBytes(AppEnvironment.VersionOnly)) + "\t" +
                           Convert.ToBase64String(Encoding.UTF8.GetBytes("ui")) + "\t" + token + "\n";
            writer.Write(hello);
            string? response = reader.ReadLine();
            if (response is null || !response.StartsWith("ok", StringComparison.Ordinal)) return false;
            writer.Write("events.subscribe\n");
            response = reader.ReadLine();
            return response is not null && response.StartsWith("ok", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static bool OldProtocolRejected(string pipeName, string token)
    {
        string hello = "hello\t2\t" +
                       Convert.ToBase64String(Encoding.UTF8.GetBytes(AppEnvironment.VersionOnly)) + "\t" +
                       Convert.ToBase64String(Encoding.UTF8.GetBytes("ui")) + "\t" + token + "\n";
        return SendRaw(pipeName, hello, "err\tprotocol");
    }

    internal static void Run()
    {
        string serviceExe = Path.Combine(AppContext.BaseDirectory, "coc-core-service.exe");
        Check(File.Exists(serviceExe), "The core service must be copied to coc-core-service.exe beside the core assembly");
        Check(!File.Exists(Path.Combine(AppContext.BaseDirectory, "core", "ClevoOpenControl.exe")),
            "The renamed core executable must not be shipped in a core subfolder");
        Check(!File.Exists(Path.Combine(AppContext.BaseDirectory, "coc_core_service.dll")),
            "The core service must ship as an executable, not a library");
        string temp = Path.Combine(Path.GetTempPath(), "coc-core-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        string settings = Path.Combine(temp, "settings.json");
        string tokenFile = Path.Combine(temp, "core-service.token");
        string pipe = "ClevoOpenControl.CoreService.Test." + Environment.ProcessId + "." + Guid.NewGuid().ToString("N")[..8];
        string initialSettings = "{\"SettingsSchema\":16,\"Language\":\"en\"}";
        File.WriteAllText(settings, initialSettings, new UTF8Encoding(false));
        try
        {
            Check(CoreServiceClient.EnsureStartedForTests(settings, temp, pipe, tokenFile),
                "The IPC client must launch and connect to the core service: " + CoreServiceClient.LastError);
            Check(File.Exists(tokenFile) && new FileInfo(tokenFile).Length is >= 16 and <= 1024,
                "Starting the core service must create a user-scoped authentication token.");
            string token = File.ReadAllText(tokenFile);

            Check(UnauthenticatedRequestRejected(pipe),
                "A pipe client without the user token must be rejected without stopping the service.");
            Check(OldProtocolRejected(pipe, token),
                "A client using protocol version 2 must be rejected after the v3 handshake upgrade.");
            Check(EventSubscriptionAccepted(pipe, token),
                "An authenticated event-stream connection must subscribe to hotkey and system events.");
            Check(CoreServiceClient.EnsureEventStream(),
                "The client must keep the shared event stream subscribed for system notifications.");
            Check(CoreServiceClient.TryLoadSettings(out var status, out string loaded) &&
                  status == FileReadStatus.Ok && loaded == initialSettings,
                "The core service must own settings reads and return the existing document.");
            const string updated = "{\"SettingsSchema\":16,\"Language\":\"zh-Hans\"}";
            Check(CoreServiceClient.TrySaveSettings(updated) && File.ReadAllText(settings, Encoding.UTF8) == updated,
                "The core service must atomically persist settings writes to its configured file.");
            Check(CoreServiceClient.TryLoadSettings(out status, out loaded, out long generation) &&
                  status == FileReadStatus.Ok && loaded == updated && generation > 0,
                "A recreated UI must read the latest settings generation from the core service.");
            Check(!CoreServiceClient.TrySaveSettings(initialSettings, generation - 1, out _, out bool conflict) &&
                  conflict && File.ReadAllText(settings, Encoding.UTF8) == updated,
                "A stale settings generation must be rejected without overwriting newer settings.");
            Check(CoreServiceClient.TrySaveSettings(updated, generation, out long nextGeneration, out bool noConflict) &&
                  !noConflict && nextGeneration == generation + 1 && File.ReadAllText(settings, Encoding.UTF8) == updated,
                "A current settings generation must be accepted and advance the generation.");
            CoreServiceClient.DetachForTests();
            Check(!CoreServiceClient.IsActive, "Detaching the UI must close its pipe.");
            Check(CoreServiceClient.EnsureStartedForTests(settings, temp, pipe, tokenFile) &&
                  CoreServiceClient.TryLoadSettings(out status, out loaded) &&
                  status == FileReadStatus.Ok && loaded == updated &&
                  File.ReadAllText(tokenFile) == token,
                "A recreated UI must reconnect to the running core service with the same token and retain its state.");

            var hidden = new RuntimePolicyInput(
                WindowVisible: false, EfficiencyEnabled: true, FanWorkActive: false, TelemetryIdle: true,
                AppForeground: false, SafeMode: false, StartupComplete: true,
                IdleTime: TimeSpan.FromMinutes(2), SinceLastTrim: RuntimePolicy.IdleTrimInterval);
            Check(CoreServiceClient.TryEvaluateRuntime(hidden, out var plan) &&
                  plan.BackgroundThrottle && plan.PauseTelemetry && plan.TrimAfterBackground && plan.TrimIdle,
                "The core service must evaluate the shared runtime policy for hidden idle UI activity.");
            var fanActive = hidden with { FanWorkActive = true };
            Check(CoreServiceClient.TryEvaluateRuntime(fanActive, out var fanPlan) &&
                  !fanPlan.BackgroundThrottle && fanPlan.PauseTelemetry && fanPlan.TrimAfterBackground && fanPlan.TrimIdle,
                "Active cooling must keep normal scheduling while a hidden window still trims its working set.");
            var visible = hidden with { WindowVisible = true, AppForeground = true };
            Check(CoreServiceClient.TryEvaluateRuntime(visible, out var visiblePlan) &&
                  !visiblePlan.BackgroundThrottle && !visiblePlan.PauseTelemetry,
                "A visible foreground window must keep normal scheduling and telemetry.");
            string? statusLine = SendAuthenticated(pipe, token, "status");
            string[] statusFields = statusLine?.Split('\t') ?? [];
            Check(statusFields.Length >= 5 && statusFields[0] == "ok" && statusFields[4] == "0",
                "Runtime policy evaluation must be pure and must not throttle the core service process.");

            Check(CoreServiceClient.TryGetDchuInfo(out bool loadedDchu, out bool package, out _) &&
                  !loadedDchu && !package,
                "Without a DCHU DLL the core service must fail closed for DCHU transport.");
            byte[] malformedPackage = new byte[256];
            malformedPackage[0] = 22;
            malformedPackage[1] = 9;
            string? packageDenied = SendAuthenticated(pipe, token,
                $"dchu.set_data_ex\t4\t{Convert.ToBase64String(malformedPackage)}\t256");
            Check(packageDenied is not null && packageDenied.StartsWith("err\tdenied", StringComparison.Ordinal),
                "Package commands must reject malformed payloads at the core service boundary.");
            Check(CoreServiceClient.TryGetHotkeyStatus(out bool hotkeyRunning, out string hotkeyStatus) &&
                  !hotkeyRunning && hotkeyStatus.Length > 0,
                "The core service must report hosted hotkey listener status (disabled in no-hardware tests).");
            Check(!CoreServiceClient.TryGetFanSample(false, out _),
                "The core service fan sampler must fail closed when hardware access is disabled.");
            Check(!CoreServiceClient.TryGetCpuTemperature(1, "Test CPU", out _),
                "The core service CPU thermal sampler must fail closed when hardware access is disabled.");
            Check(CoreServiceClient.TryGetFanScheduleStatus(out var schedule) &&
                  !schedule.Active && schedule.CurrentDuty == -1 && schedule.Error.Length == 0 &&
                  schedule.PowerMode == -1 && !schedule.Software && schedule.ManualMask == 0,
                "The core service must report an idle fan schedule before any client starts one.");
            const string curve = "0:35/20,40/22,45/26,50/32,55/40,60/50,65/62,70/75,80/92,90/100";
            Check(!CoreServiceClient.TryStartFanSchedule(0, 1, 1, false, 0, 1, "Test CPU", curve, out string scheduleError) &&
                  scheduleError.Length > 0,
                "The core service must reject fan schedule starts while hardware access is disabled.");
            Check(!CoreServiceClient.TryStartFanSchedule(0, 1, 1, false, 0, 1, "Test CPU", "0:35/10", out _),
                "The core service must reject malformed or unsafe fan curves.");
            Check(CoreServiceClient.TryStopFanSchedule(true, out bool released, out _) && released,
                "Stopping an idle fan schedule must succeed without a firmware release.");
            Check(CoreServiceClient.TryGetTrayStatus(1, "Test CPU", 0, out var tray) &&
                  tray.PowerMode == -1 && tray.FanMode == -1 && tray.CpuTemperatureC is null &&
                  tray.GpuState == 0 && tray.Fan1Rpm == -1,
                "The core service background tray snapshot must fail closed with sentinels when hardware is disabled.");
            string encodedCpu = Convert.ToBase64String(Encoding.UTF8.GetBytes("Test CPU"));
            string? statusExtra = SendAuthenticated(pipe, token, "fan.schedule.status\textra");
            Check(statusExtra is not null && statusExtra.StartsWith("err\tbad_request", StringComparison.Ordinal),
                "The core service must reject unexpected arguments on fan.schedule.status.");
            string? trayBad = SendAuthenticated(pipe, token, "tray.status\t1");
            Check(trayBad is not null && trayBad.StartsWith("err\tbad_request", StringComparison.Ordinal),
                "The core service must reject incomplete tray.status requests.");
            string? scheduleBad = SendAuthenticated(pipe, token, "fan.schedule.start\t0\t1");
            Check(scheduleBad is not null && scheduleBad.StartsWith("err\tbad_request", StringComparison.Ordinal),
                "The core service must reject incomplete fan.schedule.start requests.");
            string? trayDisabled = SendAuthenticated(pipe, token, $"tray.status\t1\t{encodedCpu}\t0");
            Check(trayDisabled is not null && trayDisabled.StartsWith("ok\t-1\t-1\t-1\t-1\t0\t-1\t-1\t-1\t-1\t-1\t-1", StringComparison.Ordinal),
                "The core tray snapshot must fail closed with sentinels when hardware access is disabled.");
            string? trayDirect = SendAuthenticated(pipe, token, $"tray.status\t1\t{encodedCpu}\t4");
            Check(trayDirect is not null && trayDirect.StartsWith("ok\t-1\t-1", StringComparison.Ordinal),
                "The core tray snapshot must accept the CPU direct-telemetry support flag.");
            string? cpuIncomplete = SendAuthenticated(pipe, token, $"cpu.temp\t1\t{encodedCpu}");
            Check(cpuIncomplete is not null && cpuIncomplete.StartsWith("err\tbad_request", StringComparison.Ordinal),
                "The core CPU thermal command must require the direct-telemetry support flag.");
            string encodedCurve = Convert.ToBase64String(Encoding.UTF8.GetBytes(curve));
            string? scheduleDisabled = SendAuthenticated(pipe, token,
                $"fan.schedule.start\t0\t1\t1\t0\t0\t1\t{encodedCpu}\t{encodedCurve}");
            Check(scheduleDisabled is not null && scheduleDisabled.StartsWith("err\tdisabled", StringComparison.Ordinal),
                "The core fan scheduler must fail closed when hardware access is disabled.");
            string? pingExtra = SendAuthenticated(pipe, token, "ping\textra");
            Check(pingExtra is not null && pingExtra.StartsWith("err\tbad_request", StringComparison.Ordinal),
                "The core service must reject unexpected arguments on argument-free commands.");
            string? hotkeyDisabled = SendAuthenticated(pipe, token, "hotkeys.start");
            Check(hotkeyDisabled is not null && hotkeyDisabled.StartsWith("err\tdisabled", StringComparison.Ordinal),
                "The core hotkey listener must fail closed when hardware access is disabled.");
            string? shutdownBad = SendAuthenticated(pipe, token, "shutdown\t1\textra");
            Check(shutdownBad is not null && shutdownBad.StartsWith("err\tbad_request", StringComparison.Ordinal),
                "The core service must reject malformed shutdown arguments without exiting.");
            Check(CoreServiceClient.RestartHotkeys(),
                "The core service must accept a hotkey listener restart request.");
            Check(!CoreServiceClient.TryPawnIoLoad("IntelMSR.bin", out _, out string error),
                "Missing PawnIO module must not load: " + error);
            Check(!CoreServiceClient.TryPawnIoLoad("..\\IntelMSR.bin", out _, out string traversalError),
                "PawnIO module paths outside the app payload must be rejected: " + traversalError);

            CoreServiceClient.ShutdownForTests();
            Check(!CoreServiceClient.IsActive, "Shutdown must clear the IPC connection state.");
        }
        finally
        {
            try { CoreServiceClient.ShutdownForTests(); } catch { }
            try { CoreServiceClient.ResetForTests(); } catch { }
            try { Directory.Delete(temp, recursive: true); } catch { }
        }
    }
}
