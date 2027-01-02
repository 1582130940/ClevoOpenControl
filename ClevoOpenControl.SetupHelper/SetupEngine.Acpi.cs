// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Management;
using ClevoOpenControl.Services;
using Microsoft.Win32;

namespace ClevoOpenControl.SetupHelper;

public static partial class SetupEngine
{
    private static int HandleAcpiBridge(string baseDir, SetupOptions options, Action<string, bool?> setStatus,
        Action<string> log, HashSet<string> pending, IReadOnlyList<string> presentIds)
    {
        setStatus(SetupText.T("AcpiChecking"), null);
        bool dryRun = options.DryRun;
        int failures = 0;
        foreach (string id in presentIds)
        {
            bool serviceBridge = id == ClevoHardware.AcpiBridge1Id;
            string folder = serviceBridge ? "AcpiBridge1" : "AcpiBridge";
            string path = Path.Combine(baseDir, "drivers", folder, folder + ".Inf");
            bool? Service() => serviceBridge ? ServicePresent("CCDCHUService") : true;
            void Fail(string reason)
            {
                failures++;
                log(SetupText.T("LogWarn", id, reason));
            }

            try
            {
                if (!File.Exists(path)) { Fail(SetupText.T("AcpiNoPayload")); continue; }
                var text = File.ReadAllText(path);
                if (!DriverPolicy.DeclaresDevice(text, id)) { Fail(SetupText.T("AcpiMismatch")); continue; }
                var expected = DriverPolicy.InfVersion(text);
                if (expected is null) { Fail(SetupText.T("AcpiNoVersion")); continue; }

                var before = ReadBinding(id);
                var action = DriverPolicy.Bridge(expected, before, Service(),
                    repairService: serviceBridge && options.Interactive && !options.Silent);
                if (action == DriverAction.Skip)
                {
                    log(SetupText.T("LogCurrent", id, before.Version!));
                    continue;
                }
                log(SetupText.T("LogVersions", id, expected, before.Version?.ToString() ?? "—"));
                if (action == DriverAction.Review) { Fail(SetupText.T("AcpiUnverified")); continue; }
                if (dryRun) { log(SetupText.T("DryRunSkipped")); continue; }

                setStatus(SetupText.T("AcpiUpdating", before.Version?.ToString() ?? SetupText.T("NotInstalled"), expected), null);
                string args = $"/add-driver \"{path}\" /install";
                log(SetupText.T("LogInstall", "pnputil.exe", args));
                int code = RunProcess("pnputil.exe", args, out var output);
                log(SetupText.T("LogExit", "pnputil add-driver", code) +
                    (string.IsNullOrWhiteSpace(output) ? "" : " — " + Truncate(output, 300)));
                if (code is not (0 or 3010)) { Fail(SetupText.T("AcpiFailed", code)); continue; }
                if (code == 3010 || DetectRebootRequired(output))
                {
                    pending.Add(id);
                    log($"{id}: {SetupText.T("FinishedReboot")}");
                    continue;
                }

                // A successful add-driver may only stage the package. Never infer binding
                // from its exit code. Cleanup runs only after the final health check.
                if (action == DriverAction.Install && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                    RunProcess("pnputil.exe", "/scan-devices", out _);
                if (!DriverPolicy.VerifyBridge(expected, () => ReadBinding(id), Service, () => Thread.Sleep(400)))
                {
                    Fail(SetupText.T("AcpiUnverified"));
                    continue;
                }
                log($"{id}: {SetupText.T("AcpiVerified")}");
            }
            catch (Exception ex) { Fail(ex.Message); }
        }

        if (failures != 0) setStatus(SetupText.T("AcpiUnverified"), false);
        else if (ClevoHardware.CoreAcpiIds.Any(pending.Contains)) setStatus(SetupText.T("FinishedReboot"), null);
        else if (dryRun) setStatus(SetupText.T("DryRunSkipped"), null);
        else setStatus(SetupText.T("AcpiVerified"), true);
        return !dryRun && failures != 0 ? 1 : 0;
    }

    // A disconnected instance can still have an Enum key. Resolve the live instance
    // first, then read both properties from that same binding, including on fallback.
    private static BridgeBinding ReadBinding(string id)
    {
        var instances = id == DriverFamily.Pawn.HardwareId ? PawnInstances() : BridgeInventory.Detect()?.Instances(id);
        if (instances is null) return default;
        if (instances.Count == 0) return new(false, true, null, null);
        if (instances.Count != 1) return new(true, false, null, null);
        string instance = instances[0];
        try
        {
            using var device = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{instance}");
            if (device is not null)
            {
                object? binding = device.GetValue("Driver");
                if (binding is null) return new(true, true, null, null);
                if (binding is string key && !string.IsNullOrWhiteSpace(key))
                {
                    using var driver = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Class\{key}");
                    if (driver?.GetValue("InfPath") is string inf && !string.IsNullOrWhiteSpace(inf) &&
                        Version.TryParse(driver.GetValue("DriverVersion") as string, out var version))
                        return new(true, true, version, Path.GetFileName(inf), instance);
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
        try
        {
            string escaped = instance.Replace("\\", "\\\\").Replace("'", "\\'");
            using var searcher = new ManagementObjectSearcher(
                $"SELECT DriverVersion, InfName FROM Win32_PnPSignedDriver WHERE DeviceID = '{escaped}'");
            foreach (var row in WmiQuery.Objects(searcher))
                if (Version.TryParse(row["DriverVersion"]?.ToString(), out var version) &&
                    row["InfName"] is string inf && !string.IsNullOrWhiteSpace(inf))
                    return new(true, true, version, Path.GetFileName(inf), instance);
        }
        catch (Exception) { /* Unknown is not evidence that the driver is missing. */ }
        return new(true, false, null, null);
    }
}
