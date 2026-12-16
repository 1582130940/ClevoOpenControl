// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace ClevoOpenControl.Services;

/// <summary>
/// Control Center shielding/cleanup. Shield stops CC processes and removes its auto-start hooks;
/// deep clean also uninstalls CC AppX packages, removes the installation folder and old configs.
/// The CCDCHUService driver package lives in the Windows driver store; the app carries its own
/// DCHU\InsydeDCHU.dll, so no file inside the Control Center folder is needed after cleanup.
/// </summary>
public sealed class CcCleanupService
{
    private static readonly string[] CcProcessNames =
    [
        "CC40", "CC30", "ControlCenter30", "ControlCenter", "FanSpeedSetting", "LedKeyboardSetting",
        "KB_Perkey", "BatteryPackUtility", "BatteryUtility", "EnergySave", "FnKey", "LaunchFnkey",
        "COUWP", "Flexikey", "CPUOC_BG", "CPU_OC", "GPUOverclocking", "GPUOC", "perkeyhook", "CClnk",
        "WakePanelUp_Hook",
    ];

    // Processes that are intentionally kept alive: CCDCHUService/DCHUService provide the
    // InsydeDCHU channel and HKClipSvc is a Clevo driver service, not a Control Center app.
    private static readonly HashSet<string> KeepProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "ClevoOpenControl", "ClevoOpenControl.SetupHelper", "DCHUService", "CCDCHUService", "HKClipSvc",
        "explorer", "dwm", "csrss", "winlogon",
    };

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
        var result = new CleanupResult();
        StopCcProcesses(result, fast: true);
        return result.Actions.Count(a => a.StartsWith("Stopped ", StringComparison.Ordinal));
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

    private static void StopCcProcesses(CleanupResult result, bool fast = false)
    {
        int selfPid = Environment.ProcessId;
        var seen = new HashSet<int>();
        var targets = new List<(int Pid, string Name)>();

        foreach (var name in CcProcessNames)
        {
            try
            {
                foreach (var proc in Process.GetProcessesByName(name))
                {
                    if (proc.Id != selfPid && seen.Add(proc.Id)) targets.Add((proc.Id, name));
                }
            }
            catch { }
        }

        // Catch renamed helpers or launchers that live inside the Control Center/AppX
        // directories even when their process name is not in the legacy list.
        try
        {
            foreach (var proc in Process.GetProcesses())
            {
                if (proc.Id == selfPid || seen.Contains(proc.Id)) continue;
                if (KeepProcessNames.Contains(proc.ProcessName)) continue;
                if (!TryGetProcessPath(proc, out var path) || string.IsNullOrWhiteSpace(path)) continue;
                bool inCcTree =
                    path.Contains("\\ControlCenter\\", StringComparison.OrdinalIgnoreCase) ||
                    path.Contains("\\WindowsApps\\CLEVOCO.", StringComparison.OrdinalIgnoreCase) ||
                    path.Contains("\\CLEVOCO.", StringComparison.OrdinalIgnoreCase);
                if (!inCcTree) continue;
                // Never terminate driver services or our own binaries.
                if (KeepProcessNames.Contains(Path.GetFileNameWithoutExtension(path))) continue;
                if (path.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase)) continue;
                seen.Add(proc.Id);
                targets.Add((proc.Id, proc.ProcessName));
            }
        }
        catch { }

        foreach (var (pid, name) in targets)
        {
            try
            {
                using var proc = Process.GetProcessById(pid);
                proc.Kill(entireProcessTree: true);
                if (!fast) proc.WaitForExit(2000);
                result.Actions.Add("Stopped " + name);
            }
            catch (Exception ex)
            {
                if (!fast) result.Errors.Add($"Stop {name}: {ex.Message}");
            }
        }
    }

    private static bool TryGetProcessPath(Process process, out string? path)
    {
        path = null;
        try
        {
            var fileName = process.MainModule?.FileName;
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                path = fileName;
                return true;
            }
        }
        catch { }
        try
        {
            var query = new StringBuilder(1024);
            int size = query.Capacity;
            if (QueryFullProcessImageName(process.Handle, 0, query, ref size) && size > 0)
            {
                path = query.ToString(0, size);
                return true;
            }
        }
        catch { }
        return false;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref int lpdwSize);

    private static void RemoveAutoStartEntries(CleanupResult result)
    {
        string[] needles = ["ControlCenter", "Clevo", "CC30", "CC40", "FnKey", "LaunchFnkey", "FanSpeedSetting", "LedKeyboardSetting", "EnergySave", "BatteryPackUtility", "Flexikey"];
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            foreach (var path in new[]
                     {
                         @"Software\Microsoft\Windows\CurrentVersion\Run",
                         @"Software\Microsoft\Windows\CurrentVersion\RunOnce",
                         @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
                         @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce",
                     })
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

        RemoveClevoStartupShortcuts(result, needles);
    }

    private static void RemoveClevoStartupShortcuts(CleanupResult result, string[] needles)
    {
        var startupDirs = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
        };
        foreach (var dir in startupDirs)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir))
                {
                    var ext = Path.GetExtension(file);
                    if (!ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) &&
                        !ext.Equals(".url", StringComparison.OrdinalIgnoreCase) &&
                        !ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase) &&
                        !ext.Equals(".bat", StringComparison.OrdinalIgnoreCase)) continue;
                    bool matches = false;
                    try
                    {
                        // Resolve shortcuts through WScript.Shell when available, otherwise scan the raw file.
                        var shellType = Type.GetTypeFromProgID("WScript.Shell");
                        if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) && shellType is not null)
                        {
                            dynamic shell = Activator.CreateInstance(shellType)!;
                            dynamic shortcut = shell.CreateShortcut(file);
                            string target = (string)shortcut.TargetPath;
                            string args = (string)shortcut.Arguments;
                            matches = needles.Any(n => target.Contains(n, StringComparison.OrdinalIgnoreCase) || args.Contains(n, StringComparison.OrdinalIgnoreCase));
                        }
                        else
                        {
                            var content = File.ReadAllText(file);
                            matches = needles.Any(n => content.Contains(n, StringComparison.OrdinalIgnoreCase));
                        }
                    }
                    catch
                    {
                        try
                        {
                            var bytes = File.ReadAllBytes(file);
                            var ascii = Encoding.ASCII.GetString(bytes);
                            var unicode = Encoding.Unicode.GetString(bytes);
                            matches = needles.Any(n => ascii.Contains(n, StringComparison.OrdinalIgnoreCase) || unicode.Contains(n, StringComparison.OrdinalIgnoreCase));
                        }
                        catch { }
                    }
                    if (!matches) continue;
                    try
                    {
                        File.Delete(file);
                        result.Actions.Add("Removed startup shortcut " + Path.GetFileName(file));
                    }
                    catch (Exception ex) { result.Errors.Add($"Startup shortcut {Path.GetFileName(file)}: {ex.Message}"); }
                }
            }
            catch { }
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
                t.Name.Contains("CC40", StringComparison.OrdinalIgnoreCase) ||
                (t.Definition?.Actions?.OfType<Microsoft.Win32.TaskScheduler.ExecAction>()
                    .Select(a => $"{a.Path} {a.Arguments}").Any(text =>
                    text.Contains("\\ControlCenter\\", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("\\CLEVOCO.", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("FnKey.exe", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("LaunchFnkey", StringComparison.OrdinalIgnoreCase)) ?? false)).ToList();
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
            // Avoid -EncodedCommand (commonly flagged by endpoint security); pass the script as a plain argument.
            var psi = new ProcessStartInfo("powershell.exe",
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -Command \"{script.Replace("\"", "\\\"")}\"")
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
