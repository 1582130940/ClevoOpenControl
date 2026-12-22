// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace ClevoOpenControl.Services;

/// <summary>
/// Shielding stops verified CC user processes and temporarily parks their launch hooks.
/// Only an explicit deep clean may uninstall packages or remove CC data. Never touch the
/// driver store, CCDCHUService, or the application's own binaries and scheduled tasks.
/// </summary>
public sealed partial class CcCleanupService
{
    public sealed class CleanupResult
    {
        public List<string> Actions { get; } = [];
        public List<string> Errors { get; } = [];
        public bool RestartRecommended { get; set; }
        public int StoppedProcesses { get; internal set; }
        public int SuspiciousProducts { get; internal set; }
        public int ConfirmedUninstalls { get; internal set; }
        public int RemovedOrphanLinks { get; internal set; }
        internal bool AppxInventoryEmpty { get; set; }
        public bool UninstallConfirmed { get; internal set; }
        internal HashSet<string>? LiveClassicDirectories { get; set; }
        internal Dictionary<string, string> ReviewedTasks { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal HashSet<string> RemovedDirectories { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal HashSet<string> RemovedAppxFamilies { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    // The task and HKLM journals are shared across instances and interactive sessions.
    // A timer tick skips a busy operation; a restore must wait for any in-flight shield.
    private static CleanupResult RunExclusive(string operation, Action<CleanupResult> action,
        Func<bool>? stillWanted = null)
    {
        var result = new CleanupResult();
        if (AppEnvironment.IsSafeMode)
        {
            result.Actions.Add($"Safe mode: {operation} skipped");
            return result;
        }
        try
        {
            using var gate = new Mutex(false, @"Global\ClevoOpenControl.CcCleanup.v1");
            try
            {
                if (!gate.WaitOne(stillWanted is null ? TimeSpan.FromMinutes(1) : TimeSpan.Zero))
                {
                    if (stillWanted is null) AddFailure(result, $"{operation}: another CC operation is still in progress");
                    return result;
                }
            }
            catch (AbandonedMutexException)
            {
                // WaitOne transferred ownership. The write-ahead journals are safe to retry.
                AddFailure(result, "A previous CC operation was interrupted; check the results before retrying");
            }
            try
            {
                if (!AppEnvironment.IsSafeMode && (stillWanted is null || stillWanted())) action(result);
            }
            finally { gate.ReleaseMutex(); }
        }
        catch (Exception ex) { AddFailure(result, $"{operation}: {ex.Message}"); }
        return result;
    }

    private static void AddFailure(CleanupResult result, string message)
    {
        if (!result.Errors.Contains(message, StringComparer.OrdinalIgnoreCase)) result.Errors.Add(message);
    }

    private static void Attempt(CleanupResult result, string context, Action action)
    {
        try { action(); }
        catch (Exception ex) { AddFailure(result, $"{context}: {ex.Message}"); }
    }

    public IReadOnlyList<string> GetRunningCcProcessNames(out CleanupResult result)
    {
        result = new CleanupResult();
        return AppEnvironment.IsSafeMode ? [] : ScanProcesses(result, stop: false);
    }

    public CleanupResult ApplyShieldHooks() => RunExclusive("CC shield hooks", r => Shield(r, stop: false));

    public CleanupResult ApplyShield() => RunExclusive("CC shield", r => Shield(r, stop: true));

    /// <summary>Call after stopping the guard. Only restore hooks parked by this application.</summary>
    public CleanupResult RestoreShieldHooks() => RunExclusive("CC shield restore", r => VisitHooks(r, HookMode.Restore));

    internal CleanupResult GuardPass(bool hooks, Func<bool> stillWanted) => RunExclusive("CC guard", r =>
    {
        if (hooks) Shield(r, stop: false);
        if (stillWanted()) ScanProcesses(r, stop: true, wait: false);
    }, stillWanted);

    private static void Shield(CleanupResult result, bool stop)
    {
        if (stop) ScanProcesses(result, stop: true);
        VisitHooks(result, HookMode.Shield);
        VisitHooks(result, HookMode.Verify);
        if (stop) VerifyProcesses(result);
        if (result.Errors.Count == 0) result.Actions.Add("CC launch hooks shielded");
    }

    public CleanupResult DeepClean(bool removeUserConfigs) => RunExclusive("CC deep clean", result =>
    {
        var products = ReadClassicProducts(result, forShield: false);
        result.LiveClassicDirectories = ClassicDirectories(products);
        if (result.Errors.Count == 0) ScanProcesses(result, stop: true);
        if (result.Errors.Count == 0) Attempt(result, "CC task backup review", () => VisitTasks(result, HookMode.Review));
        if (result.Errors.Count == 0) UninstallAppxPackages(result);
        if (result.Errors.Count == 0) UninstallClassicPackages(result, products);

        if (CanCheckOrphanLinks(result, products.Count))
        {
            // An empty inventory does not authorize removing program files, settings or backups.
            RemoveCcShortcuts(result, orphanedOnly: true);
            return;
        }
        FinishDeepClean(result, cleanup: () =>
        {
            // From this point on, live registration is gone. Only use roots verified for
            // packages actually removed in this transaction, never all plausible roots.
            var classicRoots = ClassicDirectories(products);
            classicRoots.IntersectWith(result.RemovedDirectories);
            if (classicRoots.Count != 0) RemoveCcService(result, classicRoots);
            ScanProcesses(result, stop: true);
            VisitHooks(result, HookMode.Clean);
            RemoveCcShortcuts(result);
            VisitHooks(result, HookMode.Verify);
            VerifyProcesses(result);
            if (result.Errors.Count > 0) return;
            foreach (string dir in classicRoots)
                Attempt(result, "CC install folder " + dir, () => RemoveOwnedFolder(result, dir));
        }, retire: () => VisitHooks(result, HookMode.Retire), configs: () =>
        {
            RemoveAppxData(result);
            if (result.Errors.Count > 0) return;
            CleanupUnsupportedConfigs(result);
            if (!removeUserConfigs || result.Errors.Count > 0) return;
            RemoveUserKey(result, @"Software\ControlCenter2.0");
            RemoveUserKey(result, @"Software\ControlCenter3.0");
        });
    });

    internal static bool CanCheckOrphanLinks(CleanupResult result, int classicProducts) =>
        classicProducts == 0 && result.AppxInventoryEmpty && result.ConfirmedUninstalls == 0 &&
        result.SuspiciousProducts == 0 && result.Errors.Count == 0;

    // Successful queries (including two empty inventories) are not evidence of removal.
    internal static void FinishDeepClean(CleanupResult result, Action cleanup, Action retire, Action configs)
    {
        if (result.SuspiciousProducts != 0 || result.Errors.Count != 0 || result.ConfirmedUninstalls == 0)
        {
            AddFailure(result, result.ConfirmedUninstalls == 0 && result.SuspiciousProducts == 0 && result.Errors.Count == 0
                ? "No verified CC installation found; startup backups and settings retained"
                : "Uninstall not confirmed; kept startup backups, services, files and settings for inspection");
            return;
        }
        result.UninstallConfirmed = true;
        Attempt(result, "CC residual cleanup", cleanup);
        if (result.Errors.Count != 0) return;
        Attempt(result, "CC backup retirement", retire);
        if (result.Errors.Count != 0) return;
        Attempt(result, "CC configuration cleanup", configs);
    }

    private static void CleanupUnsupportedConfigs(CleanupResult result)
    {
        foreach (string file in new[] { "profile_Flexikey.xml", "profile_CPUOC.xml", "profile_GPUOC.xml", "profile_CPU_OC.xml", "profile_GPU_OC.xml" })
        {
            string path = Path.Combine(AppEnvironment.ComboKeyDir, file);
            Attempt(result, "CC profile " + path, () =>
            {
                RequireLocalPath(path);
                if (File.Exists(path)) DeleteFile(result, path);
            });
        }
        foreach (string item in new[] { "FlexiKey", "GPU", "CPUOC", "FA" })
            RemoveUserKey(result, @"Software\ControlCenter2.0\" + item);
    }

    private static void RemoveUserKey(CleanupResult result, string sub)
    {
        Attempt(result, @"Registry HKCU\" + sub, () =>
        {
            using (var key = Registry.CurrentUser.OpenSubKey(sub))
                if (key is null) return;
            Registry.CurrentUser.DeleteSubKeyTree(sub);
            using var remaining = Registry.CurrentUser.OpenSubKey(sub);
            if (remaining is not null) throw new IOException("registry key still present");
            result.Actions.Add(@"Removed HKCU\" + sub);
        });
    }

    private static void VerifyProcesses(CleanupResult result)
    {
        foreach (string name in ScanProcesses(result, stop: false))
            AddFailure(result, "Control Center process still running: " + name);
    }

    // Do not re-open a PID after deciding it is safe: the process may have exited and its
    // PID been reused. SafeHandle pins this Process to the inspected instance through Kill.
    private static List<string> ScanProcesses(CleanupResult result, bool stop, bool wait = true)
    {
        var names = new List<string>();
        Process[] processes;
        try { processes = Process.GetProcesses(); }
        catch (Exception ex)
        {
            AddFailure(result, "CC process enumeration: " + ex.Message);
            return names;
        }
        foreach (var process in processes)
        {
            string name = "unknown";
            try
            {
                if (process.Id == Environment.ProcessId) continue;
                name = process.ProcessName;
                if (!CleanupRulesNative.IsCcProcessName(name) || CleanupRulesNative.IsKeepProcessName(name)) continue;
                var buffer = new StringBuilder(1024);
                int size = buffer.Capacity;
                if (!QueryFullProcessImageNameW(process.SafeHandle, 0, buffer, ref size))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                string path = buffer.ToString(0, size);
                if (!name.Equals(Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase) ||
                    !IsCcExecutable(result, path)) continue;
                if (!stop)
                {
                    if (!names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
                    continue;
                }
                process.Kill(entireProcessTree: false);
                if (wait && !process.WaitForExit(500)) AddFailure(result, "Timed out stopping " + name);
                else
                {
                    result.StoppedProcesses++;
                    result.Actions.Add("Stopped " + name);
                }
            }
            catch (InvalidOperationException) when (HasExited(process)) { }
            catch (Win32Exception ex) when (ex.NativeErrorCode is 3 or 87 || HasExited(process)) { }
            catch (Exception ex) { AddFailure(result, $"CC process {name} ({process.Id}): {ex.Message}"); }
            finally { process.Dispose(); }
        }
        return names;
    }

    private static bool HasExited(Process process)
    {
        try { return process.HasExited; }
        catch (InvalidOperationException) { return true; }
        catch (Win32Exception) { return false; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle hProcess, uint flags, StringBuilder name, ref int size);

    private static string ProgramFiles => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    private static string ProgramFilesX86 => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

    // Interpret only the executable token, never a value/task name, argument, or arbitrary
    // environment variable. A quoted target must end at a command-line token boundary.
    internal static string CommandExecutable(string command)
    {
        string text = command.Trim();
        if (text.Length == 0 || text.IndexOfAny(['\r', '\n', '\0']) >= 0) return string.Empty;
        if (text[0] == '"')
        {
            int end = text.IndexOf('"', 1);
            if (end < 2 || (end + 1 < text.Length && !char.IsWhiteSpace(text[end + 1]))) return string.Empty;
            return text[1..end];
        }
        int space = text.IndexOfAny([' ', '\t']);
        return space < 0 ? text : text[..space];
    }

    private static string ExpandKnownRoot(string path)
    {
        const string pf = @"%ProgramFiles%\";
        const string x86 = @"%ProgramFiles(x86)%\";
        if (path.StartsWith(pf, StringComparison.OrdinalIgnoreCase)) return ProgramFiles + path[(pf.Length - 1)..];
        if (path.StartsWith(x86, StringComparison.OrdinalIgnoreCase)) return ProgramFilesX86 + path[(x86.Length - 1)..];
        return path;
    }

    // The native rule is a candidate filter only. Exact root equality also prevents a
    // sibling or a similarly named package from inheriting another product's evidence.
    internal static bool IsOwnedExecutable(string path, string pf, string x86,
        Func<string, bool> liveOwner, IReadOnlySet<string>? removedRoots)
    {
        if (!CleanupRulesNative.IsCcTreePath(path)) return false;
        string[] parts = path.Split(Path.DirectorySeparatorChar);
        string root = parts[0] + @"\" + parts[1];
        if (!root.Equals(pf, StringComparison.OrdinalIgnoreCase) && !root.Equals(x86, StringComparison.OrdinalIgnoreCase))
            return false;
        string directory = root + @"\" + parts[2];
        if (parts[2].Equals("WindowsApps", StringComparison.OrdinalIgnoreCase)) directory += @"\" + parts[3];
        return removedRoots?.Contains(directory) ?? liveOwner(directory);
    }

    private static bool IsCcExecutable(CleanupResult result, string path)
    {
        if (!IsOwnedExecutable(path, ProgramFiles, ProgramFilesX86, directory =>
            {
                if (Path.GetFileName(Path.GetDirectoryName(directory))?.Equals("WindowsApps", StringComparison.OrdinalIgnoreCase) == true)
                    return IsStagedPackage(directory);
                result.LiveClassicDirectories ??= ClassicDirectories(ReadClassicProducts(result, forShield: true));
                return result.LiveClassicDirectories.Contains(directory);
            }, result.UninstallConfirmed ? result.RemovedDirectories : null)) return false;
        if (AppEnvironment.IsSameOrUnder(path, AppEnvironment.InstallDirectory)) return false;
        RequireLocalPath(path);
        return true;
    }

    private static void RequireLocalPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Length < 3 || !char.IsAsciiLetter(path[0]) ||
            path[1] != ':' || path[2] != '\\' || path.AsSpan(2).Contains(':') ||
            !path.Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Refusing a non-local or non-canonical path: " + path);
        for (string? current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            if (AppEnvironment.IsReparsePoint(current))
                throw new IOException("Refusing a reparse point or inaccessible path: " + current);
    }

    private static void DeleteFile(CleanupResult result, string path)
    {
        RequireLocalPath(path);
        File.Delete(path);
        if (File.Exists(path)) throw new IOException("file still present: " + path);
        result.Actions.Add("Removed " + path);
    }

    private static void RemoveOwnedFolder(CleanupResult result, string dir)
    {
        RequireLocalPath(dir);
        if (!Directory.Exists(dir)) return;
        if (AppEnvironment.IsSameOrUnder(AppEnvironment.InstallDirectory, dir))
            throw new IOException("Refusing to remove the application directory");
        // Do not clear attributes of hard-linked files or walk through junctions.
        var pending = new Stack<string>();
        pending.Push(dir);
        while (pending.TryPop(out var current))
        {
            foreach (var item in new DirectoryInfo(current).EnumerateFileSystemInfos())
            {
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    item.Name.Contains("DCHUService", StringComparison.OrdinalIgnoreCase) ||
                    item.Name.StartsWith(AppEnvironment.AppId, StringComparison.OrdinalIgnoreCase) ||
                    item.Name.StartsWith(AppEnvironment.AppName, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Protected entry inside CC folder: " + item.FullName);
                if (item is DirectoryInfo) pending.Push(item.FullName);
            }
        }
        Directory.Delete(dir, recursive: true);
        if (Directory.Exists(dir)) throw new IOException("folder still present");
        result.Actions.Add("Removed " + dir);
    }

    private static void RemoveCcService(CleanupResult result, HashSet<string> installDirs)
    {
        const string service = "HKClipSvc";
        const string path = @"SYSTEM\CurrentControlSet\Services\" + service;
        Attempt(result, "CC service " + service, () =>
        {
            using (var key = Registry.LocalMachine.OpenSubKey(path))
            {
                if (key is null) return;
                string image = CommandExecutable(key.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "");
                image = ExpandKnownRoot(image);
                if (!Path.GetFileName(image).Equals(service + ".exe", StringComparison.OrdinalIgnoreCase) ||
                    key.GetValue("Type") is not int type || (type & 0x30) == 0 ||
                    !installDirs.Any(dir => AppEnvironment.IsSameOrUnder(image, dir)))
                    throw new IOException("left intact: could not verify a CC-owned Win32 service");
                RequireLocalPath(image);
            }
            int code = ServiceControl.StopAndDelete(service);
            if (code is not (0 or 1060)) throw new Win32Exception(code);
            result.RestartRecommended = true;
            using var remaining = Registry.LocalMachine.OpenSubKey(path);
            if (remaining is not null) throw new IOException("service still present or pending deletion; restart required");
            result.Actions.Add("Removed service " + service);
        });
    }
}
