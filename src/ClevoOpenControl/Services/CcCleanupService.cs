// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace ClevoOpenControl.Services;

/// <summary>
/// Control Center shielding/cleanup. Shield stops CC processes and removes its auto-start hooks;
/// deep clean also uninstalls CC AppX packages and removes the installation folder.
/// Actuator service CCDCHUService belongs to the AcpiBridge driver package and is intentionally
/// left running so InsydeDCHU communication keeps working.
/// </summary>
public sealed class CcCleanupService
{
    private static readonly string[] CcProcessNames =
    [
        "CC40", "ControlCenter30", "FanSpeedSetting", "LedKeyboardSetting", "KB_Perkey",
        "BatteryPackUtility", "EnergySave", "FnKey", "LaunchFnkey", "COUWP", "Flexikey",
        "CPUOC_BG", "GPUOverclocking", "perkeyhook", "CClnk", "ControlCenter",
    ];

    private static readonly string[] UnsafeProfileFiles =
    [
        "profile_Flexikey.xml", "profile_CPUOC.xml", "profile_GPUOC.xml", "profile_CPU_OC.xml", "profile_GPU_OC.xml",
    ];

    public sealed class CleanupResult
    {
        public List<string> Actions { get; } = [];
        public List<string> Errors { get; } = [];
        public bool RestartRecommended { get; set; }
    }

    /// <summary>Stops Control Center user processes only (used by the startup shield guard).</summary>
    public int StopProcessesOnly()
    {
        if (AppEnvironment.IsSafeMode) return 0;
        int stopped = 0;
        foreach (var name in CcProcessNames)
        {
            try
            {
                foreach (var proc in Process.GetProcessesByName(name))
                {
                    try
                    {
                        proc.Kill(entireProcessTree: true);
                        proc.WaitForExit(1500);
                        stopped++;
                    }
                    catch { }
                }
            }
            catch { }
        }
        return stopped;
    }

    public CleanupResult ApplyShield()
    {
        var result = new CleanupResult();
        if (AppEnvironment.IsSafeMode)
        {
            result.Actions.Add("Safe mode: shield skipped");
            return result;
        }
        StopCcProcesses(result);
        RemoveAutoStartEntries(result);
        DisableScheduledTasks(result);
        result.Actions.Add("CC shield applied (processes stopped, startup hooks disabled)");
        return result;
    }

    public CleanupResult DeepClean(bool removeUserConfigs)
    {
        var result = new CleanupResult();
        if (AppEnvironment.IsSafeMode)
        {
            result.Actions.Add("Safe mode: deep clean skipped");
            return result;
        }
        StopCcProcesses(result);

        // Uninstall CC AppX packages (user + provisioned for current user).
        RunPowerShell(
            "Get-AppxPackage -Name 'CLEVOCO.*' | ForEach-Object { try { Remove-AppxPackage -Package $_.PackageFullName -ErrorAction Stop; \"Removed $($_.Name)\" } catch { \"Failed $($_.Name): $($_.Exception.Message)\" } }",
            result, 120);

        // Remove scheduled tasks and Run entries.
        DisableScheduledTasks(result);
        RemoveAutoStartEntries(result);

        // Remove installation folder.
        string installDir = @"C:\Program Files (x86)\ControlCenter";
        try
        {
            if (Directory.Exists(installDir))
            {
                Directory.Delete(installDir, recursive: true);
                result.Actions.Add($"Removed {installDir}");
            }
        }
        catch (Exception ex) { result.Errors.Add($"Remove ControlCenter folder: {ex.Message}"); }

        // Remove unsupported configs (Flexikey / CPU OC / GPU OC) and optionally all CC registry data.
        CleanupUnsupportedConfigs(result);
        if (removeUserConfigs)
        {
            foreach (var sub in new[] { @"Software\ControlCenter2.0", @"Software\ControlCenter3.0", @"Software\ComboKey", @"Software\hotkey" })
            {
                try
                {
                    Registry.CurrentUser.DeleteSubKeyTree(sub, throwOnMissingSubKey: false);
                    result.Actions.Add("Removed HKCU\\" + sub);
                }
                catch (Exception ex) { result.Errors.Add($"Registry {sub}: {ex.Message}"); }
            }
            try { Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\WOW6432Node\Clevo", throwOnMissingSubKey: false); } catch { }
            result.RestartRecommended = true;
        }
        else
        {
            result.RestartRecommended = true;
        }
        return result;
    }

    /// <summary>Removes Flexikey/CPU OC/GPU OC configuration that this project intentionally does not support.</summary>
    public CleanupResult CleanupUnsupportedConfigs()
    {
        var result = new CleanupResult();
        if (AppEnvironment.IsSafeMode) return result;
        CleanupUnsupportedConfigs(result);
        return result;
    }

    private void CleanupUnsupportedConfigs(CleanupResult result)
    {
        foreach (var file in UnsafeProfileFiles)
        {
            var path = Path.Combine(AppEnvironment.ComboKeyDir, file);
            try
            {
                if (File.Exists(path)) { File.Delete(path); result.Actions.Add($"Removed {path}"); }
            }
            catch (Exception ex) { result.Errors.Add($"Delete {path}: {ex.Message}"); }
        }
        foreach (var sub in new[] { @"Software\ControlCenter2.0\FlexiKey", @"Software\ControlCenter2.0\GPU", @"Software\ControlCenter2.0\CPUOC", @"Software\ControlCenter2.0\FA" })
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(sub, writable: true);
                if (key is not null)
                {
                    Registry.CurrentUser.DeleteSubKeyTree(sub, throwOnMissingSubKey: false);
                    result.Actions.Add("Removed HKCU\\" + sub);
                }
            }
            catch (Exception ex) { result.Errors.Add($"Registry {sub}: {ex.Message}"); }
        }
    }

    private static void StopCcProcesses(CleanupResult result)
    {
        foreach (var name in CcProcessNames)
        {
            try
            {
                foreach (var proc in Process.GetProcessesByName(name))
                {
                    try
                    {
                        proc.Kill(entireProcessTree: true);
                        proc.WaitForExit(2000);
                        result.Actions.Add("Stopped " + name);
                    }
                    catch (Exception ex) { result.Errors.Add($"Stop {name}: {ex.Message}"); }
                }
            }
            catch { }
        }
    }

    private static void RemoveAutoStartEntries(CleanupResult result)
    {
        string[] needles = ["ControlCenter", "Clevo", "CC30", "CC40", "FnKey", "LaunchFnkey", "FanSpeedSetting", "LedKeyboardSetting", "EnergySave", "BatteryPackUtility", "Flexikey"];
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            foreach (var path in new[] { @"Software\Microsoft\Windows\CurrentVersion\Run", @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run" })
            {
                try
                {
                    using var key = root.OpenSubKey(path, writable: true);
                    if (key is null) continue;
                    foreach (var valueName in key.GetValueNames())
                    {
                        var value = key.GetValue(valueName)?.ToString() ?? string.Empty;
                        if (valueName.Equals("ClevoOpenControl", StringComparison.OrdinalIgnoreCase) ||
                            value.Contains("ClevoOpenControl", StringComparison.OrdinalIgnoreCase)) continue;
                        if (needles.Any(n => valueName.Contains(n, StringComparison.OrdinalIgnoreCase) || value.Contains(n, StringComparison.OrdinalIgnoreCase)))
                        {
                            key.DeleteValue(valueName, false);
                            result.Actions.Add($"Removed Run value {valueName}");
                        }
                    }
                }
                catch { }
            }
        }
    }

    private static void DisableScheduledTasks(CleanupResult result)
    {
        try
        {
            using var ts = new Microsoft.Win32.TaskScheduler.TaskService();
            var candidates = ts.RootFolder.AllTasks.Where(t =>
                t.Name.Contains("Clevo", StringComparison.OrdinalIgnoreCase) ||
                t.Name.Contains("ControlCenter", StringComparison.OrdinalIgnoreCase) ||
                t.Name.Contains("FnKey", StringComparison.OrdinalIgnoreCase) ||
                t.Name.Contains("CC30", StringComparison.OrdinalIgnoreCase) ||
                t.Name.Contains("CC40", StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var task in candidates)
            {
                if (task.Name.Equals("ClevoOpenControl", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    task.Enabled = false;
                    result.Actions.Add("Disabled task " + task.Name);
                }
                catch (Exception ex) { result.Errors.Add($"Task {task.Name}: {ex.Message}"); }
            }
        }
        catch (Exception ex) { result.Errors.Add("Scheduled tasks: " + ex.Message); }
    }

    private static void RunPowerShell(string script, CleanupResult result, int timeoutSeconds)
    {
        try
        {
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var psi = new ProcessStartInfo("powershell.exe",
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            if (proc is null) return;
            var output = proc.StandardOutput.ReadToEnd();
            var error = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(timeoutSeconds * 1000)) { try { proc.Kill(true); } catch { } }
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                result.Actions.Add(line);
            if (!string.IsNullOrWhiteSpace(error)) result.Errors.Add(error.Trim());
        }
        catch (Exception ex) { result.Errors.Add("PowerShell: " + ex.Message); }
    }
}
