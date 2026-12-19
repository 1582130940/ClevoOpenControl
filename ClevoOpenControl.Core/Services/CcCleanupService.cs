// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ClevoOpenControl.Services;

/// <summary>
/// Control Center / Fn hotkeys and OSD shielding/cleanup. Shield stops CC processes and removes its auto-start hooks;
/// deep clean uninstalls CC UWP/AppX packages and its classic installer package first, then
/// cleans remaining services, files and old configs. The CCDCHUService driver package lives in
/// the Windows driver store; the app carries its own DCHU\InsydeDCHU.dll, so no file inside the
/// Control Center folder is needed after cleanup.
/// </summary>
public sealed class CcCleanupService
{
    private const string DefaultInstallDir = @"C:\Program Files (x86)\ControlCenter";

    private static readonly string[] CcProcessNames =
    [
        "CC40", "CC30", "ControlCenter30", "ControlCenter", "FanSpeedSetting", "LedKeyboardSetting",
        "KB_Perkey", "BatteryPackUtility", "BatteryUtility", "EnergySave", "FnKey", "LaunchFnkey",
        "COUWP", "Flexikey", "CPUOC_BG", "CPU_OC", "GPUOverclocking", "GPUOC", "perkeyhook", "CClnk",
        "WakePanelUp_Hook", "HkeyTray",
    ];

    private static readonly HashSet<string> CcProcessNameSet = new(CcProcessNames, StringComparer.OrdinalIgnoreCase);

    // Processes that are intentionally kept alive during shielding: CCDCHUService/DCHUService
    // provide the InsydeDCHU channel and HKClipSvc is a Windows service (stopped and removed
    // through sc.exe during deep clean instead of being killed as a user process).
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
    public int StopProcessesOnly(bool includePathScan = true)
    {
        if (AppEnvironment.IsSafeMode) return 0;
        var result = new CleanupResult();
        StopCcProcesses(result, fast: true, includePathScan);
        return result.Actions.Count(a => a.StartsWith("Stopped ", StringComparison.Ordinal));
    }

    /// <summary>
    /// Returns the names of Control Center user processes that are currently running.
    /// Only user processes are inspected; the DCHU driver service is never treated as CC.
    /// </summary>
    public IReadOnlyList<string> GetRunningCcProcessNames()
    {
        if (AppEnvironment.IsSafeMode) return Array.Empty<string>();
        var targets = FindCcProcesses(includePathScan: false);
        var names = new List<string>();
        foreach (var (_, name) in targets)
        {
            if (!names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
        }
        return names;
    }

    /// <summary>
    /// Single-pass process scan. Enumerating Process.GetProcesses() once is faster than 20+
    /// GetProcessesByName calls; path inspection is optional and uses a limited-information
    /// handle instead of module enumeration so only renamed launchers pay the extra lookup.
    /// </summary>
    private static List<(int Pid, string Name)> FindCcProcesses(bool includePathScan)
    {
        int selfPid = Environment.ProcessId;
        var seen = new HashSet<int>();
        var targets = new List<(int Pid, string Name)>();
        Process[] processes;
        try { processes = Process.GetProcesses(); }
        catch { return targets; }
        foreach (var proc in processes)
        {
            try
            {
                int pid = proc.Id;
                if (pid == selfPid || seen.Contains(pid)) continue;
                string name = proc.ProcessName;
                if (CcProcessNameSet.Contains(name))
                {
                    if (seen.Add(pid)) targets.Add((pid, name));
                    continue;
                }
                if (!includePathScan || KeepProcessNames.Contains(name)) continue;
                if (!TryGetProcessPath(pid, out var path) || string.IsNullOrWhiteSpace(path)) continue;
                bool inCcTree =
                    path.Contains(@"\ControlCenter\", StringComparison.OrdinalIgnoreCase) ||
                    path.Contains(@"\WindowsApps\CLEVOCO.", StringComparison.OrdinalIgnoreCase) ||
                    path.Contains(@"\CLEVOCO.", StringComparison.OrdinalIgnoreCase);
                if (!inCcTree) continue;
                // Never terminate driver services or our own binaries.
                if (KeepProcessNames.Contains(Path.GetFileNameWithoutExtension(path))) continue;
                if (path.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase)) continue;
                if (seen.Add(pid)) targets.Add((pid, name));
            }
            catch { }
            finally { proc.Dispose(); }
        }
        return targets;
    }

    /// <summary>Disables Control Center startup hooks and scheduled tasks without touching processes.</summary>
    public CleanupResult ApplyShieldHooks()
    {
        var result = new CleanupResult();
        if (AppEnvironment.IsSafeMode)
        {
            result.Actions.Add("Safe mode: shield skipped");
            return result;
        }
        RemoveAutoStartEntries(result);
        DisableScheduledTasks(result);
        return result;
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
        var installDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { DefaultInstallDir };
        bool restartRecommended = false;
        StopCcProcesses(result);

        // Control Center ships as UWP/AppX packages plus a classic installer package. Remove
        // those through their own uninstall paths first so files and services are released cleanly.
        bool appxClean = UninstallAppxPackages(result);
        if (appxClean) RemoveAppxLeftoverData(result);
        var failedMsiProducts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        UninstallClassicPackages(result, installDirs, ref restartRecommended, failedMsiProducts);
        CleanupOrphanedMsiRegistrations(result, failedMsiProducts);

        // Remove scheduled tasks and Run entries.
        DisableScheduledTasks(result);
        RemoveAutoStartEntries(result);
        RemoveCcShortcuts(result);
        RemoveCcLeftoverFiles(result);

        // Stop/delete services still pointing inside the Control Center folder (e.g. HKClipSvc)
        // so the folder is no longer locked. CCDCHUService lives in the driver store and is kept.
        RemoveCcServices(result);
        StopCcProcesses(result);
        foreach (var dir in installDirs.OrderByDescending(d => d.Length))
            RemoveInstallFolder(dir, result);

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
        }
        result.RestartRecommended = true;
        return result;
    }

    // ------------------------------------------------------------------
    // UWP / AppX uninstall
    // ------------------------------------------------------------------
    private static bool UninstallAppxPackages(CleanupResult result)
    {
        const string script =
            "$ErrorActionPreference='SilentlyContinue';" +
            "$qOk=$true; try { $pkgs=@(Get-AppxPackage -AllUsers -ErrorAction Stop | Where-Object { $_.Name -like 'CLEVOCO.*' -or $_.Name -like 'Clevo.ControlCenter*' -or $_.Name -eq 'ControlCenter' }) } catch { $qOk=$false; Write-Output 'APPX_QUERY_FAIL|' };" +
            "if($qOk){ foreach($p in $pkgs){ $ok=$false; try { Remove-AppxPackage -Package $p.PackageFullName -AllUsers -ErrorAction Stop; $ok=$true } catch { try { Remove-AppxPackage -Package $p.PackageFullName -ErrorAction Stop; $ok=$true } catch {} }; if($ok){ Write-Output ('APPX_OK|' + $p.Name) } else { Write-Output ('APPX_FAIL|' + $p.Name) } } };" +
            "$pOk=$true; try { $prov=@(Get-AppxProvisionedPackage -Online -ErrorAction Stop | Where-Object { $_.DisplayName -like 'CLEVOCO.*' -or $_.DisplayName -like 'Clevo.ControlCenter*' -or $_.DisplayName -eq 'ControlCenter' }) } catch { $pOk=$false; Write-Output 'PROV_QUERY_FAIL|' };" +
            "if($pOk){ foreach($p in $prov){ try { Remove-AppxProvisionedPackage -Online -PackageName $p.PackageName -ErrorAction Stop | Out-Null; Write-Output ('PROV_OK|' + $p.DisplayName) } catch { Write-Output ('PROV_FAIL|' + $p.DisplayName) } } }";
        var lines = RunPowerShell(script, 180, out var error);
        bool clean = true;
        foreach (var line in lines)
        {
            int sep = line.IndexOf('|');
            if (sep <= 0) continue;
            string marker = line[..sep];
            string name = line[(sep + 1)..].Trim();
            switch (marker)
            {
                case "APPX_OK": result.Actions.Add("Removed UWP package " + name); break;
                case "APPX_FAIL": result.Errors.Add("UWP package " + name + " could not be removed"); clean = false; break;
                case "PROV_OK": result.Actions.Add("Removed provisioned package " + name); break;
                case "PROV_FAIL": result.Errors.Add("Provisioned package " + name + " could not be removed"); clean = false; break;
                case "APPX_QUERY_FAIL":
                case "PROV_QUERY_FAIL":
                    AppEnvironment.Log("CC AppX package query unavailable; leftover cleanup skipped");
                    clean = false;
                    break;
            }
        }
        if (!string.IsNullOrWhiteSpace(error)) AppEnvironment.Log("CC AppX uninstall: " + error);
        return clean;
    }

    /// <summary>
    /// Removes this user's leftover CLEVOCO package data under AppData\Local\Packages after the
    /// UWP packages are gone. Shared data under ProgramData\Packages and other users' profiles
    /// are protected by ACLs and intentionally left untouched so cleanup never fails on access
    /// denied; only the current user's own package folder is removed.
    /// </summary>
    private static void RemoveAppxLeftoverData(CleanupResult result)
    {
        try
        {
            string packages = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
            if (!Directory.Exists(packages)) return;
            foreach (var dir in Directory.EnumerateDirectories(packages, "CLEVOCO.*").ToList())
            {
                try
                {
                    Directory.Delete(dir, recursive: true);
                    result.Actions.Add("Removed UWP leftover data " + dir);
                }
                catch (Exception ex)
                {
                    // Locked or ACL-protected leftovers are Windows-managed; skip silently.
                    AppEnvironment.Log("CC AppX leftover skipped: " + dir + " | " + ex.Message);
                }
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("CC AppX leftover cleanup skipped", ex);
        }
    }

    // ------------------------------------------------------------------
    // Classic installer / MSI uninstall
    // ------------------------------------------------------------------
    private sealed record UninstallEntry(
        string DisplayName,
        string Publisher,
        string? UninstallString,
        string? QuietUninstallString,
        string? InstallLocation,
        string? ProductCode,
        bool IsMsi);

    private static List<UninstallEntry> EnumerateCcUninstallEntries()
    {
        var entries = new List<UninstallEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using var uninstall = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                    if (uninstall is null) continue;
                    foreach (var subName in uninstall.GetSubKeyNames())
                    {
                        try
                        {
                            using var key = uninstall.OpenSubKey(subName);
                            if (key is null) continue;
                            string display = key.GetValue("DisplayName")?.ToString()?.Trim() ?? string.Empty;
                            string publisher = key.GetValue("Publisher")?.ToString()?.Trim() ?? string.Empty;
                            if (display.Length == 0 || !IsControlCenterEntry(display, publisher)) continue;
                            string? productCode = subName.StartsWith('{') && subName.EndsWith('}') ? subName : null;
                            int windowsInstaller = 0;
                            try { windowsInstaller = Convert.ToInt32(key.GetValue("WindowsInstaller") ?? 0); } catch { }
                            bool isMsi = windowsInstaller == 1 || productCode is not null;
                            string dedupe = (productCode ?? display) + "|" + publisher;
                            if (!seen.Add(dedupe)) continue;
                            entries.Add(new UninstallEntry(
                                display, publisher,
                                key.GetValue("UninstallString")?.ToString(),
                                key.GetValue("QuietUninstallString")?.ToString(),
                                key.GetValue("InstallLocation")?.ToString(),
                                productCode, isMsi));
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }
        return entries;
    }

    private static bool IsControlCenterEntry(string display, string publisher)
    {
        if (display.Contains("Clevo Open Control", StringComparison.OrdinalIgnoreCase)) return false;
        if (display.Contains("Killer", StringComparison.OrdinalIgnoreCase) || publisher.Contains("Rivet", StringComparison.OrdinalIgnoreCase)) return false;
        if (display.Contains("Fn hotkeys", StringComparison.OrdinalIgnoreCase) ||
            display.Contains("FnKeyPack", StringComparison.OrdinalIgnoreCase)) return true;
        if (display.Contains("ControlCenter", StringComparison.OrdinalIgnoreCase)) return true;
        return display.Contains("Control Center", StringComparison.OrdinalIgnoreCase) &&
               (publisher.Contains("Control Center", StringComparison.OrdinalIgnoreCase) || publisher.Contains("Clevo", StringComparison.OrdinalIgnoreCase));
    }

    private static bool LooksLikeCcInstallDir(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            string full = Path.GetFullPath(path.Trim().Trim('"')).TrimEnd('\\');
            if (full.Length < 4) return false;
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            bool underProgramFiles = full.StartsWith(programFiles + "\\", StringComparison.OrdinalIgnoreCase) ||
                                     full.StartsWith(programFilesX86 + "\\", StringComparison.OrdinalIgnoreCase);
            return underProgramFiles && Path.GetFileName(full).Contains("ControlCenter", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static void UninstallClassicPackages(CleanupResult result, HashSet<string> installDirs, ref bool restartRecommended, HashSet<string> failedMsiProducts)
    {
        foreach (var entry in EnumerateCcUninstallEntries())
        {
            if (LooksLikeCcInstallDir(entry.InstallLocation))
                installDirs.Add(Path.GetFullPath(entry.InstallLocation!.Trim().Trim('"')).TrimEnd('\\'));

            var (exe, args) = BuildUninstallCommand(entry);
            if (string.IsNullOrEmpty(exe))
            {
                // The cached MSI/uninstaller is gone (for example after Control Center's own
                // uninstaller or a manual folder removal); drop the stale registration below.
                if (entry.IsMsi && !string.IsNullOrEmpty(entry.ProductCode)) failedMsiProducts.Add(entry.ProductCode!);
                result.Actions.Add("Removed stale installer entry: " + entry.DisplayName);
                continue;
            }
            bool isMsiExec = Path.GetFileNameWithoutExtension(exe).Equals("msiexec", StringComparison.OrdinalIgnoreCase);
            if (!isMsiExec && !File.Exists(exe))
            {
                if (entry.IsMsi && !string.IsNullOrEmpty(entry.ProductCode)) failedMsiProducts.Add(entry.ProductCode!);
                result.Actions.Add("Uninstaller not found for " + entry.DisplayName);
                continue;
            }
            int code = RunProcess(exe, args, 180_000, out _);
            if (code is 0 or 3010 or 1641)
            {
                result.Actions.Add("Uninstalled " + entry.DisplayName);
                if (code != 0) restartRecommended = true;
            }
            else if (code is 1605 or 1612)
            {
                // 1605: unknown product, 1612: cached installer package is missing. The product
                // registration is orphaned and can be removed directly from the registry.
                if (!string.IsNullOrEmpty(entry.ProductCode)) failedMsiProducts.Add(entry.ProductCode!);
                result.Actions.Add("Removed stale installer entry: " + entry.DisplayName);
            }
            else
            {
                result.Errors.Add($"Uninstall {entry.DisplayName} failed (exit code {code})");
            }
        }
    }

    private static bool IsControlCenterProductName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (name.Contains("Clevo Open Control", StringComparison.OrdinalIgnoreCase)) return false;
        if (name.Contains("Killer", StringComparison.OrdinalIgnoreCase)) return false;
        return name.Contains("ControlCenter", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Control Center", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Fn hotkeys", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("FnKeyPack", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Removes orphaned Windows Installer registrations left behind when Control Center's cached
    /// MSI package is already gone (msiexec returns 1605/1612). Cleans Uninstall keys plus the
    /// Installer\Products / Features / UserData product keys that match Control Center.
    /// </summary>
    private static void CleanupOrphanedMsiRegistrations(CleanupResult result, HashSet<string> failedMsiProducts)
    {
        bool changed = false;
        try
        {
            // 1. Delete the failing product's Uninstall registration keys.
            foreach (var code in failedMsiProducts)
            {
                foreach (var (hive, view, subPath) in new[]
                         {
                             (RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
                             (RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
                             (RegistryHive.CurrentUser, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
                         })
                {
                    try
                    {
                        using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                        using var uninstall = baseKey.OpenSubKey(subPath, writable: true);
                        if (uninstall is null) continue;
                        using var key = uninstall.OpenSubKey(code);
                        string display = key?.GetValue("DisplayName")?.ToString() ?? string.Empty;
                        if (key is not null && IsControlCenterProductName(display))
                        {
                            uninstall.DeleteSubKeyTree(code, throwOnMissingSubKey: false);
                            result.Actions.Add("Removed stale uninstall key " + display);
                            changed = true;
                        }
                    }
                    catch { }
                }
            }

            // 2. Collect remaining Control Center Uninstall entries (by display name) such as
            //    the target of an Add/Remove Programs alias; used to decide which Installer
            //    Products records are still referenced.
            var remainingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in EnumerateCcUninstallEntries())
            {
                if (string.IsNullOrEmpty(entry.ProductCode) || !failedMsiProducts.Contains(entry.ProductCode!))
                    remainingNames.Add(entry.DisplayName);
            }

            // 3. Delete Installer Products / Features / UserData registrations that no longer
            //    have a matching Uninstall entry.
            using (var classesRoot = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Classes\Installer\Products", writable: true))
            {
                if (classesRoot is not null)
                {
                    foreach (var id in classesRoot.GetSubKeyNames())
                    {
                        string? productName = null;
                        try
                        {
                            using var productKey = classesRoot.OpenSubKey(id);
                            productName = productKey?.GetValue("ProductName")?.ToString();
                        }
                        catch { continue; }
                        if (!IsControlCenterProductName(productName)) continue;
                        if (remainingNames.Contains(productName!)) continue;
                        try
                        {
                            classesRoot.DeleteSubKeyTree(id, throwOnMissingSubKey: false);
                            changed = true;
                        }
                        catch (Exception ex) { result.Errors.Add($"Installer product registry {id}: {ex.Message}"); }
                        TryDeleteInstallerRegistration(id, productName!);
                    }
                }
            }

            // 4. Sweep UserData Products keys whose InstallProperties display name is Control Center
            //    but which have no Uninstall entry left.
            foreach (var sid in new[] { "S-1-5-18", "S-1-5-19", "S-1-5-20" })
            {
                string userDataPath = $@"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\UserData\{sid}\Products";
                try
                {
                    using var products = Registry.LocalMachine.OpenSubKey(userDataPath, writable: true);
                    if (products is null) continue;
                    foreach (var id in products.GetSubKeyNames())
                    {
                        string? display = null;
                        try
                        {
                            using var installProps = products.OpenSubKey(id + @"\InstallProperties");
                            display = installProps?.GetValue("DisplayName")?.ToString();
                        }
                        catch { continue; }
                        if (!IsControlCenterProductName(display)) continue;
                        if (remainingNames.Contains(display!)) continue;
                        try
                        {
                            products.DeleteSubKeyTree(id, throwOnMissingSubKey: false);
                            changed = true;
                        }
                        catch (Exception ex) { result.Errors.Add($"Installer user data {id}: {ex.Message}"); }
                        TryDeleteInstallerRegistration(id, display!);
                    }
                }
                catch { }
            }
        }
        catch (Exception ex) { AppEnvironment.Log("Orphaned MSI cleanup failed", ex); }
        if (changed)
            result.Actions.Add("Removed orphaned Control Center installer registrations");
    }

    private static void TryDeleteInstallerRegistration(string id, string productName)
    {
        foreach (var (subPath, writable) in new[]
                 {
                     (@"SOFTWARE\Classes\Installer\Features", true),
                     (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\UserData\S-1-5-18\Products", true),
                 })
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(subPath, writable);
                key?.DeleteSubKeyTree(id, throwOnMissingSubKey: false);
            }
            catch { }
        }
    }

    /// <summary>Removes Start Menu / desktop shortcuts that launch Control Center.</summary>
    private static void RemoveCcShortcuts(CleanupResult result)
    {
        string[] needles = ["ControlCenter", "Control Center", "Clevo Control Center", "CC30", "CC40", "Flexikey", "FanSpeedSetting", "LedKeyboardSetting", "BatteryPackUtility", "EnergySaveUtility", "Fn hotkeys", "FnKeyPack"];
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        };
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories).ToList())
                {
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (name.Contains("Clevo Open Control", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!needles.Any(n => name.Contains(n, StringComparison.OrdinalIgnoreCase))) continue;
                    try
                    {
                        File.Delete(file);
                        result.Actions.Add("Removed shortcut " + name);
                    }
                    catch (Exception ex) { result.Errors.Add($"Shortcut {name}: {ex.Message}"); }
                }
            }
            catch { }
        }
    }

    /// <summary>Removes files the Control Center classic package installs outside its main folder.</summary>
    private static void RemoveCcLeftoverFiles(CleanupResult result)
    {
        var targets = new List<string>();
        string hotkeyDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Hotkey");
        if (Directory.Exists(hotkeyDir)) targets.Add(hotkeyDir);
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (var dll in new[]
                 {
                     Path.Combine(windows, "System32", "clevomof.dll"),
                     Path.Combine(windows, "SysWOW64", "clevomof.dll"),
                 })
        {
            if (File.Exists(dll)) targets.Add(dll);
        }
        foreach (var target in targets)
        {
            try
            {
                if (Directory.Exists(target))
                {
                    ClearReadOnly(new DirectoryInfo(target));
                    Directory.Delete(target, recursive: true);
                }
                else
                {
                    File.SetAttributes(target, FileAttributes.Normal);
                    File.Delete(target);
                }
                result.Actions.Add("Removed " + target);
            }
            catch (Exception ex)
            {
                AppEnvironment.Log("Remove CC leftover failed: " + target, ex);
                result.Errors.Add("Leftover file still in use: " + Path.GetFileName(target));
            }
        }
    }

    private static (string Exe, string Args) BuildUninstallCommand(UninstallEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.QuietUninstallString))
        {
            var (exe, args) = SplitCommandLine(entry.QuietUninstallString.Trim());
            if (!string.IsNullOrEmpty(exe)) return (exe, NormalizeMsiArgs(exe, args, entry.ProductCode));
        }
        if (!string.IsNullOrWhiteSpace(entry.UninstallString))
        {
            var (exe, args) = SplitCommandLine(entry.UninstallString.Trim());
            if (!string.IsNullOrEmpty(exe))
            {
                string name = Path.GetFileNameWithoutExtension(exe);
                if (name.Equals("msiexec", StringComparison.OrdinalIgnoreCase))
                    return (exe, NormalizeMsiArgs(exe, args, entry.ProductCode));
                if (name.StartsWith("unins", StringComparison.OrdinalIgnoreCase))
                    return (exe, (args + " /VERYSILENT /NORESTART /SUPPRESSMSGBOXES").Trim());
                if (name.Contains("uninst", StringComparison.OrdinalIgnoreCase))
                    return (exe, (args + " /S").Trim());
                if (!entry.IsMsi)
                    return (exe, args);
            }
        }
        if (entry.IsMsi && !string.IsNullOrEmpty(entry.ProductCode))
            return ("msiexec.exe", $"/x {entry.ProductCode} /qn /norestart");
        return (string.Empty, string.Empty);
    }

    private static string NormalizeMsiArgs(string exe, string args, string? productCode)
    {
        if (!Path.GetFileNameWithoutExtension(exe).Equals("msiexec", StringComparison.OrdinalIgnoreCase)) return args;
        string a = args;
        if (string.IsNullOrWhiteSpace(a) && !string.IsNullOrEmpty(productCode))
            a = $"/x {productCode}";
        a = Regex.Replace(a, @"(^|\s)/I(?=\s|$|\{)", "$1/X", RegexOptions.IgnoreCase);
        if (!Regex.IsMatch(a, @"/q(n|b|r|f)?\b", RegexOptions.IgnoreCase))
            a += " /qn";
        if (!a.Contains("/norestart", StringComparison.OrdinalIgnoreCase)) a += " /norestart";
        return a.Trim();
    }

    private static (string Exe, string Args) SplitCommandLine(string commandLine)
    {
        string line = commandLine.Trim();
        if (line.Length == 0) return (string.Empty, string.Empty);
        if (line[0] == '"')
        {
            int endQuote = line.IndexOf('"', 1);
            if (endQuote < 0) return (line.Trim('"'), string.Empty);
            return (line[1..endQuote], line[(endQuote + 1)..].Trim());
        }
        int space = line.IndexOf(' ');
        return space < 0 ? (line, string.Empty) : (line[..space], line[(space + 1)..].Trim());
    }

    // ------------------------------------------------------------------
    // Leftover service and folder cleanup
    // ------------------------------------------------------------------
    private static void RemoveCcServices(CleanupResult result)
    {
        try
        {
            using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
            if (services is null) return;
            foreach (var name in services.GetSubKeyNames())
            {
                if (name.Contains("DCHU", StringComparison.OrdinalIgnoreCase)) continue;
                string image;
                try
                {
                    using var key = services.OpenSubKey(name);
                    image = key?.GetValue("ImagePath")?.ToString() ?? string.Empty;
                }
                catch { continue; }
                if (image.Length == 0) continue;
                bool inCcFolder =
                    image.Contains(@"\ControlCenter\", StringComparison.OrdinalIgnoreCase) ||
                    image.Contains(@"\CLEVOCO.", StringComparison.OrdinalIgnoreCase);
                if (!inCcFolder) continue;
                int deleteCode = ServiceControl.StopAndDelete(name);
                if (deleteCode is 0 or 1060)
                    result.Actions.Add("Removed service " + name);
                else
                    AppEnvironment.Log($"CC service cleanup: delete {name} returned {deleteCode}");
            }
        }
        catch (Exception ex) { AppEnvironment.Log("CC service cleanup failed", ex); }
    }

    private static void RemoveInstallFolder(string dir, CleanupResult result)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    ClearReadOnly(new DirectoryInfo(dir));
                    Directory.Delete(dir, recursive: true);
                    result.Actions.Add("Removed " + dir);
                    return;
                }
                catch (Exception ex)
                {
                    if (attempt == 3)
                    {
                        AppEnvironment.Log("Remove CC folder failed: " + dir, ex);
                        result.Errors.Add("Install folder still in use: " + dir);
                        return;
                    }
                    Thread.Sleep(500);
                }
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Remove CC folder failed: " + dir, ex);
            result.Errors.Add("Install folder could not be removed: " + dir);
        }
    }

    private static void ClearReadOnly(DirectoryInfo directory)
    {
        try
        {
            if (directory.Attributes.HasFlag(FileAttributes.ReadOnly))
                directory.Attributes &= ~FileAttributes.ReadOnly;
        }
        catch { }
        foreach (var child in directory.EnumerateFileSystemInfos())
        {
            try
            {
                if (child is DirectoryInfo sub)
                    ClearReadOnly(sub);
                else if (child.Attributes.HasFlag(FileAttributes.ReadOnly))
                    child.Attributes &= ~FileAttributes.ReadOnly;
            }
            catch { }
        }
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

    private static void StopCcProcesses(CleanupResult result, bool fast = false, bool includePathScan = true)
    {
        // Catch renamed helpers or launchers that live inside the Control Center/AppX
        // directories even when their process name is not in the legacy list.
        var targets = FindCcProcesses(includePathScan);

        foreach (var (pid, name) in targets)
        {
            try
            {
                using var proc = Process.GetProcessById(pid);
                if (proc.HasExited) continue;
                proc.Kill(entireProcessTree: true);
                // A process that exits between enumeration and Kill is normal at logon; never
                // report that race as a cleanup error. Wait briefly so the next step sees the exit.
                if (!fast) proc.WaitForExit(500);
                result.Actions.Add("Stopped " + name);
            }
            catch (ArgumentException)
            {
                // Process already exited.
            }
            catch (InvalidOperationException)
            {
                // Process exited while being stopped.
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode is 3 or 87)
            {
                // ERROR_PATH_NOT_FOUND / ERROR_INVALID_PARAMETER: process is already gone.
            }
            catch (Exception ex)
            {
                if (!fast) result.Errors.Add($"Stop {name}: {ex.Message}");
            }
        }
    }

    private static bool TryGetProcessPath(int pid, out string? path)
    {
        path = null;
        IntPtr process = IntPtr.Zero;
        try
        {
            process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (process == IntPtr.Zero) return false;
            var query = new StringBuilder(1024);
            int size = query.Capacity;
            if (!QueryFullProcessImageNameW(process, 0, query, ref size) || size <= 0) return false;
            path = query.ToString(0, size);
            return true;
        }
        catch { return false; }
        finally
        {
            if (process != IntPtr.Zero) CloseHandle(process);
        }
    }

    private const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref int lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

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

    private static List<string> RunPowerShell(string script, int timeoutSeconds, out string error)
    {
        var lines = new List<string>();
        error = string.Empty;
        try
        {
            // Avoid -EncodedCommand (commonly flagged by endpoint security); pass the script as a plain argument.
            string? shell = AppEnvironment.FindPowerShell();
            if (shell is null) { error = "PowerShell 5.1/7 not found"; return lines; }
            // The script uses only commands available in both Windows PowerShell 5.1 and PowerShell 7.
            var psi = new ProcessStartInfo(shell,
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -Command \"{script.Replace("\"", "\\\"")}\"")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            if (proc is null) { error = "Failed to start PowerShell"; return lines; }
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            bool exited = proc.WaitForExit(timeoutSeconds * 1000);
            if (!exited)
            {
                try { proc.Kill(true); } catch { }
                try { Task.WaitAll(new Task[] { stdoutTask, stderrTask }, 500); } catch { }
                error = "PowerShell timed out";
                return lines;
            }
            var stdout = stdoutTask.Wait(1000) ? stdoutTask.Result : string.Empty;
            var stderr = stderrTask.Wait(1000) ? stderrTask.Result : string.Empty;
            foreach (var line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                lines.Add(line);
            if (!string.IsNullOrWhiteSpace(stderr)) error = stderr.Trim();
        }
        catch (Exception ex) { error = ex.Message; }
        return lines;
    }

    private static int RunProcess(string fileName, string arguments, int timeoutMs, out string output)
    {
        output = string.Empty;
        try
        {
            var psi = new ProcessStartInfo(AppEnvironment.SystemTool(fileName), arguments)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            if (proc is null) { output = "Failed to start process"; return -1; }
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(true); } catch { }
                try { Task.WaitAll(new Task[] { stdoutTask, stderrTask }, 500); } catch { }
                output = "Timeout";
                return -2;
            }
            string stdout = stdoutTask.Wait(1000) ? stdoutTask.Result : string.Empty;
            string stderr = stderrTask.Wait(1000) ? stderrTask.Result : string.Empty;
            output = (stdout + " " + stderr).Trim();
            return proc.ExitCode;
        }
        catch (Exception ex) { output = ex.Message; return -1; }
    }
}
