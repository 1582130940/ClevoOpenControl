// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Microsoft.Win32;
using TaskService = Microsoft.Win32.TaskScheduler.TaskService;
using ScheduledTask = Microsoft.Win32.TaskScheduler.Task;

namespace ClevoOpenControl.Services;

public sealed partial class CcCleanupService
{
    private enum HookMode { Shield, Restore, Clean, Verify, Retire, Review }
    private const string JournalRoot = @"Software\ClevoOpenControl\CcShield\v1\";
    private const RegistryValueOptions Raw = RegistryValueOptions.DoNotExpandEnvironmentNames;
    private const string TaskJournal = JournalRoot + "Tasks";
    private const int MaxShortcutBytes = 1024 * 1024;

    private static bool IsProtectedName(string name) =>
        name.StartsWith(AppEnvironment.AppId, StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith(AppEnvironment.AppName, StringComparison.OrdinalIgnoreCase) ||
        name.Contains("DCHU", StringComparison.OrdinalIgnoreCase);

    // Task journals store the full scheduler path; task.Name is just the leaf. A
    // DCHU folder is not the protected DCHU service. Apply this rule on both sides.
    internal static bool IsAllowedTaskPath(string path, string? taskName = null)
    {
        if (path.Length < 2 || path[0] != Path.DirectorySeparatorChar) return false;
        string[] parts = path[1..].Split(Path.DirectorySeparatorChar);
        if (taskName is not null && !parts[^1].Equals(taskName, StringComparison.OrdinalIgnoreCase)) return false;
        if (parts[0].Equals("Microsoft", StringComparison.OrdinalIgnoreCase)) return false;
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];
            if (string.IsNullOrWhiteSpace(part) || part.EndsWith('.') || part != part.Trim() ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            if (i < parts.Length - 1 && part.Equals("DCHU", StringComparison.OrdinalIgnoreCase)) continue;
            if (IsProtectedName(part)) return false;
        }
        return true;
    }

    // Fixed paths and separate hives: a user-writable journal can never nominate an HKLM
    // key, common startup folder or scheduled task. Preserve the original unexpanded data.
    private static void VisitHooks(CleanupResult result, HookMode mode)
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            foreach (bool wow in new[] { false, true })
                foreach (string leaf in new[] { "Run", "RunOnce" })
                {
                    if (mode == HookMode.Retire && result.Errors.Count != 0) return;
                    string path = (wow ? @"Software\WOW6432Node\" : @"Software\") + @"Microsoft\Windows\CurrentVersion\" + leaf;
                    string journal = JournalRoot + (wow ? "Wow32" : "Native") + leaf;
                    Attempt(result, $"{mode} {hive.Name}\\{path}", () => VisitRunKey(result, mode, hive, path, journal));
                }
        }
        foreach (bool common in new[] { false, true })
        {
            if (mode == HookMode.Retire && result.Errors.Count != 0) return;
            Attempt(result, $"{mode} {(common ? "common" : "user")} startup", () => VisitStartup(result, mode, common));
        }
        if (mode == HookMode.Retire && result.Errors.Count != 0) return;
        Attempt(result, $"{mode} scheduled tasks", () => VisitTasks(result, mode));
    }

    private static bool SameValue(RegistryKey key, string name, string value, RegistryValueKind kind) =>
        key.GetValue(name, null, Raw) is string current && current == value && key.GetValueKind(name) == kind;

    private static void SaveBeforeChange(RegistryKey hive, string journal, string name, string value,
        RegistryValueKind kind = RegistryValueKind.String)
    {
        using var backup = hive.CreateSubKey(journal, writable: true);
        if (backup.GetValue(name, null, Raw) is not null)
        {
            if (!SameValue(backup, name, value, kind)) throw new IOException("different shield backup already exists; original kept");
            return;
        }
        backup.SetValue(name, value, kind);
        backup.Flush();
        if (!SameValue(backup, name, value, kind)) throw new IOException("could not verify shield backup");
    }

    // Only forget a record after a verified restore (or explicit deep-clean retirement).
    // Interrupted operations are idempotent; conflicts stay in the journal for retry.
    private static void VisitBackups(CleanupResult result, RegistryKey hive, string journal,
        Action<string, string, RegistryValueKind> visit, bool reviewOnly = false)
    {
        using var backup = hive.OpenSubKey(journal, writable: !reviewOnly);
        if (backup is null) return;
        foreach (string name in backup.GetValueNames())
        {
            if (result.UninstallConfirmed && result.Errors.Count != 0) return;
            Attempt(result, $"Shield record {hive.Name}\\{journal}\\{name}", () =>
            {
                if (backup.GetValue(name, null, Raw) is not string data ||
                    (journal == TaskJournal ? !IsAllowedTaskPath(name) : IsProtectedName(name)))
                    throw new IOException("invalid or protected shield record");
                var kind = backup.GetValueKind(name);
                visit(name, data, kind);
                if (!SameValue(backup, name, data, kind)) throw new IOException("shield record changed");
                if (reviewOnly) return;
                backup.DeleteValue(name);
                if (backup.GetValue(name, null, Raw) is not null) throw new IOException("shield record still present");
            });
        }
    }

    private static string? RunTarget(CleanupResult result, string command, RegistryValueKind kind)
    {
        if (kind is not (RegistryValueKind.String or RegistryValueKind.ExpandString)) return null;
        string exe = CommandExecutable(command);
        if (kind == RegistryValueKind.ExpandString) exe = ExpandKnownRoot(exe);
        return IsCcExecutable(result, exe) ? exe : null;
    }

    private static void VisitRunKey(CleanupResult result, HookMode mode, RegistryKey hive, string path, string journal)
    {
        string label = hive.Name + @"\" + path + @"\";
        if (mode is HookMode.Restore or HookMode.Retire)
        {
            VisitBackups(result, hive, journal, (name, value, kind) =>
            {
                string exe = RunTarget(result, value, kind) ?? throw new IOException("no longer a verified CC launch command");
                if (mode == HookMode.Retire) return;
                using var key = hive.OpenSubKey(path, writable: true) ?? throw new IOException("original Run key missing");
                if (key.GetValue(name, null, Raw) is not null)
                {
                    if (!SameValue(key, name, value, kind)) throw new IOException("Run value replaced; not overwriting");
                    return;
                }
                if (!File.Exists(exe)) throw new IOException("CC executable missing; not restoring Run value");
                key.SetValue(name, value, kind);
                key.Flush();
                if (!SameValue(key, name, value, kind)) throw new IOException("restored Run value failed verification");
                result.Actions.Add("Restored " + label + name);
            });
            return;
        }
        using var source = hive.OpenSubKey(path);
        if (source is null) return;
        foreach (string name in source.GetValueNames())
        {
            if (IsProtectedName(name)) continue;
            Attempt(result, label + name, () =>
            {
                if (source.GetValue(name, null, Raw) is not string data) return;
                var kind = source.GetValueKind(name);
                if (RunTarget(result, data, kind) is null) return;
                if (mode == HookMode.Verify) throw new IOException("CC startup value still present");
                using var writable = hive.OpenSubKey(path, writable: true) ?? throw new IOException("Run key disappeared");
                if (mode == HookMode.Shield) SaveBeforeChange(hive, journal, name, data, kind);
                if (!SameValue(writable, name, data, kind)) throw new IOException("Run value changed; not removing");
                writable.DeleteValue(name);
                if (writable.GetValue(name, null, Raw) is not null) throw new IOException("startup value still present");
                result.Actions.Add((mode == HookMode.Shield ? "Parked " : "Removed ") + label + name);
            });
        }
    }

    private static string Fingerprint(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    // Compare the entire task except its top-level Enabled bit. Do not register a modified
    // definition (which would change principals/triggers) or enable a replacement task.
    internal static string? TaskIdentity(string xml, Func<string, bool> isTarget)
    {
        var root = XElement.Parse(xml);
        XNamespace ns = root.Name.Namespace;
        if (root.Name.LocalName != "Task") return null;
        var actions = root.Element(ns + "Actions")?.Elements().ToArray();
        if (actions is not [{ } action] || action.Name != ns + "Exec") return null;
        string? command = action.Element(ns + "Command")?.Value.Trim();
        if (string.IsNullOrEmpty(command)) return null;
        if (command.Length > 1 && command[0] == '"' && command[^1] == '"') command = command[1..^1];
        if (!isTarget(command)) return null;
        root.Element(ns + "Settings")?.Element(ns + "Enabled")?.Remove();
        return Fingerprint(root.ToString(SaveOptions.DisableFormatting));
    }

    private static string? CcTaskIdentity(CleanupResult result, ScheduledTask task, bool mustExist = false)
    {
        if (!IsAllowedTaskPath(task.Path, task.Name)) return null;
        return TaskIdentity(task.Xml, command =>
        {
            string exe = ExpandKnownRoot(command);
            return IsCcExecutable(result, exe) && (!mustExist || File.Exists(exe));
        });
    }

    private static void VisitTasks(CleanupResult result, HookMode mode)
    {
        if (mode is HookMode.Restore or HookMode.Retire or HookMode.Review)
        {
            using var backups = Registry.LocalMachine.OpenSubKey(TaskJournal);
            if (backups is null || backups.ValueCount == 0) return;
            using var service = new TaskService();
            VisitBackups(result, Registry.LocalMachine, TaskJournal, (path, identity, kind) =>
            {
                if (kind != RegistryValueKind.String || !IsAllowedTaskPath(path))
                    throw new IOException("invalid task record");
                using var task = service.GetTask(path);
                // An uninstaller may remove the task. Missing alone never proves that a
                // stale journal entry belonged to one of this transaction's products.
                if (task is null && mode == HookMode.Retire &&
                    result.ReviewedTasks.TryGetValue(path, out string? reviewed) && reviewed == identity) return;
                if (task is null || !path.Equals(task.Path, StringComparison.OrdinalIgnoreCase) ||
                    CcTaskIdentity(result, task, mustExist: mode == HookMode.Restore) != identity)
                    throw new IOException("task missing, replaced or no longer points to CC; not enabling");
                if (mode == HookMode.Review)
                {
                    result.ReviewedTasks[path] = identity;
                    return;
                }
                if (mode == HookMode.Retire || task.Enabled) return;
                task.Enabled = true;
                if (!task.Enabled) throw new IOException("task still disabled");
                result.Actions.Add("Re-enabled task " + path);
            }, reviewOnly: mode == HookMode.Review);
            return;
        }
        using var ts = new TaskService();
        foreach (var task in ts.RootFolder.AllTasks)
        {
            using (task)
            {
                string path = task.Path;
                Attempt(result, "Scheduled task " + path, () =>
                {
                    if (!task.Enabled) return; // Never record or re-enable a previously disabled task.
                    string? identity = CcTaskIdentity(result, task);
                    if (identity is null) return;
                    if (mode == HookMode.Verify) throw new IOException("CC task still enabled");
                    if (mode == HookMode.Shield) SaveBeforeChange(Registry.LocalMachine, TaskJournal, path, identity);
                    if (CcTaskIdentity(result, task) != identity) throw new IOException("task changed; not disabling");
                    task.Enabled = false;
                    if (task.Enabled) throw new IOException("task still enabled");
                    result.Actions.Add("Disabled task " + path);
                });
            }
        }
    }

    private static string SpecialFolder(Environment.SpecialFolder folder)
    {
        string path = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrWhiteSpace(path)) throw new DirectoryNotFoundException("Missing known folder: " + folder);
        RequireLocalPath(path);
        return path;
    }

    private static void VisitStartup(CleanupResult result, HookMode mode, bool common)
    {
        var hive = common ? Registry.LocalMachine : Registry.CurrentUser;
        const string journal = JournalRoot + "StartupLinks";
        if (mode is HookMode.Restore or HookMode.Retire)
        {
            using var backups = hive.OpenSubKey(journal);
            if (backups is null || backups.ValueCount == 0) return;
        }
        string startup = SpecialFolder(common ? Environment.SpecialFolder.CommonStartup : Environment.SpecialFolder.Startup);
        string parked = Path.Combine(SpecialFolder(common ? Environment.SpecialFolder.CommonApplicationData : Environment.SpecialFolder.ApplicationData),
            AppEnvironment.AppId, "CcShieldLinks");
        if (AppEnvironment.IsSameOrUnder(parked, startup) || AppEnvironment.IsSameOrUnder(startup, parked) ||
            !string.Equals(Path.GetPathRoot(parked), Path.GetPathRoot(startup), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Cannot safely move startup links outside their launch folder");

        if (mode is HookMode.Restore or HookMode.Retire)
        {
            VisitBackups(result, hive, journal, (name, hash, kind) =>
            {
                if (kind != RegistryValueKind.String || !IsShortcutName(name)) throw new IOException("invalid shortcut record");
                string original = Path.Combine(startup, name);
                string saved = Path.Combine(parked, name);
                RequireLocalPath(original);
                RequireLocalPath(saved);
                if (File.Exists(original))
                {
                    if (mode == HookMode.Restore && !File.Exists(saved) && ShortcutHash(original) == hash) return;
                    throw new IOException("startup shortcut replaced; not overwriting");
                }
                if (!File.Exists(saved)) throw new IOException("parked shortcut missing; ownership cannot be verified");
                if (ShortcutHash(saved) != hash || CcShortcutTarget(result, saved) is not string exe)
                    throw new IOException("parked shortcut changed; left intact");
                if (mode == HookMode.Retire) { DeleteFile(result, saved); return; }
                if (!File.Exists(exe)) throw new IOException("CC executable missing; not restoring shortcut");
                File.Move(saved, original, overwrite: false);
                if (ShortcutHash(original) != hash) throw new IOException("restored shortcut failed verification");
                result.Actions.Add("Restored startup shortcut " + name);
            });
            return;
        }
        if (!Directory.Exists(startup)) return;
        foreach (string file in Directory.EnumerateFiles(startup, "*.lnk"))
        {
            string name = Path.GetFileName(file);
            if (!IsShortcutName(name)) continue;
            Attempt(result, "Startup shortcut " + file, () =>
            {
                string hash = ShortcutHash(file);
                if (CcShortcutTarget(result, file) is null) return;
                if (mode == HookMode.Verify) throw new IOException("CC shortcut still present");
                if (mode == HookMode.Clean)
                {
                    if (ShortcutHash(file) != hash) throw new IOException("shortcut changed; not removing");
                    DeleteFile(result, file);
                    return;
                }
                string saved = Path.Combine(parked, name);
                RequireLocalPath(saved);
                Directory.CreateDirectory(parked);
                RequireLocalPath(saved);
                if (File.Exists(saved)) throw new IOException("parked shortcut already exists; original kept");
                SaveBeforeChange(hive, journal, name, hash);
                if (ShortcutHash(file) != hash) throw new IOException("shortcut changed; not moving");
                File.Move(file, saved, overwrite: false);
                if (ShortcutHash(saved) != hash || File.Exists(file)) throw new IOException("shortcut parking failed verification");
                result.Actions.Add("Parked startup shortcut " + name);
            });
        }
    }

    internal static bool IsShortcutName(string name) => name.Length > 4 && name == Path.GetFileName(name) &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) &&
        !IsProtectedName(name);

    private static string ShortcutHash(string file)
    {
        RequireLocalPath(file);
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaxShortcutBytes) throw new IOException("shortcut exceeds size limit");
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string? CcShortcutTarget(CleanupResult result, string file) =>
        ShortcutTarget(file) is { } target && IsCcExecutable(result, target) ? target : null;

    private static string? ShortcutTarget(string file)
    {
        RequireLocalPath(file);
        if (new FileInfo(file).Length > MaxShortcutBytes) throw new IOException("shortcut exceeds size limit");
        // Never search the filename, arguments or raw bytes. In particular a .cmd/.url
        // containing a reference to CC is not a CC shortcut.
        Type shellType = Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!;
        object shell = Activator.CreateInstance(shellType)!;
        object? shortcut = null;
        try
        {
            shortcut = ((dynamic)shell).CreateShortcut(file);
            string? target = ((dynamic)shortcut).TargetPath;
            return string.IsNullOrWhiteSpace(target) ? null : target;
        }
        finally
        {
            if (shortcut is not null) Marshal.FinalReleaseComObject(shortcut);
            Marshal.FinalReleaseComObject(shell);
        }
    }

    // Only publisher-qualified package identities can establish ownership without a live
    // registration. A missing ControlCenter folder or a familiar shortcut name cannot.
    internal static bool IsOrphanPackageLink(string target, string pf, Func<string, bool> staged, Func<string, bool> missing)
    {
        if (!CleanupRulesNative.IsCcTreePath(target) || string.IsNullOrEmpty(pf)) return false;
        string root = Path.Combine(pf, "WindowsApps") + Path.DirectorySeparatorChar;
        if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return false;
        int boundary = target.IndexOf(Path.DirectorySeparatorChar, root.Length);
        if (boundary <= root.Length) return false;
        string directory = target[..boundary];
        return !staged(directory) && missing(target);
    }

    private static bool TargetMissing(string path)
    {
        RequireLocalPath(path);
        try { _ = File.GetAttributes(path); return false; }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
    }

    private static void RemoveCcShortcuts(CleanupResult result, bool orphanedOnly = false)
    {
        foreach (var folder in new[] { Environment.SpecialFolder.CommonStartMenu, Environment.SpecialFolder.StartMenu,
                     Environment.SpecialFolder.CommonDesktopDirectory, Environment.SpecialFolder.DesktopDirectory })
        {
            Attempt(result, "CC shortcut scan " + folder, () =>
            {
                string root = SpecialFolder(folder);
                if (!Directory.Exists(root)) return;
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = folder is Environment.SpecialFolder.CommonStartMenu or Environment.SpecialFolder.StartMenu,
                    IgnoreInaccessible = false,
                    AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
                    MatchCasing = MatchCasing.CaseInsensitive,
                };
                foreach (string file in Directory.EnumerateFiles(root, "*.lnk", options))
                {
                    if (!IsShortcutName(Path.GetFileName(file))) continue;
                    Attempt(result, "CC shortcut " + file, () =>
                    {
                        string hash = ShortcutHash(file);
                        if (orphanedOnly)
                        {
                            if (ShortcutTarget(file) is not { } target ||
                                !IsOrphanPackageLink(target, ProgramFiles, IsStagedPackage, TargetMissing)) return;
                        }
                        else if (CcShortcutTarget(result, file) is null) return;
                        if (ShortcutHash(file) != hash) throw new IOException("shortcut changed; not removing");
                        DeleteFile(result, file);
                        if (orphanedOnly) result.RemovedOrphanLinks++;
                    });
                }
            });
        }
    }
}
