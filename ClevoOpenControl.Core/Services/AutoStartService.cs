// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Security.Principal;
using Microsoft.Win32.TaskScheduler;

namespace ClevoOpenControl.Services;

/// <summary>
/// Registers the application to start elevated at logon using Task Scheduler (Highest run level only).
/// The task is registered for the built-in Users group so it starts at logon of any user while
/// still running in that user's interactive session; if group registration is rejected it falls
/// back to the current user.
/// </summary>
public static class AutoStartService
{
    private const string TaskName = "ClevoOpenControl";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "ClevoOpenControl";

    private static string Executable => Path.Combine(AppEnvironment.InstallDirectory, "ClevoOpenControl.exe");

    internal static bool IsOwnAction(string? path, string? arguments, string exe) =>
        string.Equals(path, exe, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(arguments, "--autostart", StringComparison.OrdinalIgnoreCase);

    private static bool IsOwned(TaskDefinition definition) =>
        definition.Actions.Count == 1 && definition.Actions[0] is ExecAction action &&
        IsOwnAction(action.Path, action.Arguments, Executable) &&
        definition.Triggers.Count == 1 && definition.Triggers[0] is LogonTrigger trigger &&
        MatchesScope(definition.Principal, trigger);

    private static bool MatchesScope(TaskPrincipal principal, LogonTrigger trigger)
    {
        if (principal.LogonType == TaskLogonType.Group)
            return string.IsNullOrEmpty(trigger.UserId) && IsUsersGroup(principal.GroupId,
                new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null).Value);
        if (principal.LogonType != TaskLogonType.InteractiveToken) return false;
        using var identity = WindowsIdentity.GetCurrent();
        return SameAccount(principal.UserId, identity.Name) && SameAccount(trigger.UserId, identity.Name);
    }

    public static bool TryReadEnabled(out bool enabled) => TryReadEnabled(out enabled, out _);

    private static bool TryReadEnabled(out bool enabled, out bool repair)
    {
        repair = false;
        enabled = false;
        if (AppEnvironment.IsSafeMode) return false;
        try
        {
            using var ts = new TaskService();
            using var registered = ts.GetTask(TaskName);
            if (registered is not null && !IsOwned(registered.Definition)) return false;
            enabled = registered?.Enabled == true && registered.Definition.Triggers[0].Enabled &&
                registered.Definition.Principal.RunLevel == TaskRunLevel.Highest;
            using var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath);
            repair = (registered is not null && !enabled) || OwnRunEntry(run);
            return true;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Could not read logon task", ex);
            return false;
        }
    }

    internal static bool ApplyChoice(bool previous, bool requested, Func<bool, bool> apply,
        Func<bool, bool> persist, bool repair = false)
    {
        if ((repair || previous != requested) && !apply(requested)) return false;
        try { if (persist(requested)) return true; }
        catch (Exception ex) { AppEnvironment.Log("Could not save startup preference", ex); }
        if (previous != requested && !apply(previous)) AppEnvironment.Log("Could not restore logon task");
        return false;
    }

    // FluentSetup only offers a positive ifOption. Stage the checkbox choice without
    // touching the logon task. Each setup run starts a new choice before its optional step.
    internal static bool InstallerChoice(string step, Action<bool> stage, Func<bool?> consume, Func<bool, bool> apply)
    {
        switch (step)
        {
            case "begin": stage(false); return true;
            case "select": stage(true); return true;
            case "apply": return consume() is bool enabled && apply(enabled);
            default: return false;
        }
    }

    internal static bool ApplyInstallerChoice(string step, SettingsService settings)
    {
        if (AppEnvironment.IsSafeMode) return false;
        string path = Path.Combine(AppEnvironment.InstallDirectory, ".coc-logon-choice");
        try
        {
            if (AppEnvironment.IsReparsePointOrParent(path)) return false;
            bool? Consume()
            {
                if (!File.Exists(path) || new FileInfo(path).Length != 1) return null;
                string value = File.ReadAllText(path);
                File.Delete(path);
                return value switch { "1" => true, "0" => false, _ => null };
            }
            return InstallerChoice(step, value => AppEnvironment.WriteAllTextAtomic(path, value ? "1" : "0"),
                Consume, enabled => SaveChoice(settings, enabled));
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Installer startup preference failed", ex);
            return false;
        }
    }

    public static bool SaveChoice(SettingsService settings, bool enabled)
    {
        if (AppEnvironment.IsSafeMode) return settings.Update(s => s.AutoStart = enabled);
        if (!TryReadEnabled(out bool previous, out bool repair)) return false;
        return ApplyChoice(previous, enabled, SetEnabled,
            value => settings.Current.AutoStart == value || settings.Update(s => s.AutoStart = value), repair);
    }

    private static bool OwnRunEntry(Microsoft.Win32.RegistryKey? run) =>
        run?.GetValue(RunValueName) is string command &&
        string.Equals(CcCleanupService.CommandExecutable(command), Executable, StringComparison.OrdinalIgnoreCase);

    private static bool FinishChange(bool verified)
    {
        if (!verified) return false;
        // Never remove a legacy startup path ahead of a replacement that may fail.
        using var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath);
        if (!OwnRunEntry(run)) return true;
        using var writable = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
        if (writable is null) return false;
        if (OwnRunEntry(writable)) writable.DeleteValue(RunValueName);
        return !OwnRunEntry(writable);
    }

    public static bool SetEnabled(bool enabled)
    {
        if (AppEnvironment.IsSafeMode) return true;
        try
        {
            using var ts = new TaskService();
            using var existing = ts.GetTask(TaskName);
            if (existing is not null && !IsOwned(existing.Definition)) return false;
            string exe = Executable;
            if (!enabled)
            {
                if (existing is null) return FinishChange(true);
                ts.RootFolder.DeleteTask(TaskName, true);
                using var remaining = ts.GetTask(TaskName);
                return FinishChange(remaining is null);
            }

            string author = LocalizationService.Instance["Autostart.Author"];
            string description = LocalizationService.Instance["Autostart.Description"];
            string usersSid = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null).Value;
            if (existing?.Enabled == true && IsCurrent(existing.Definition)) return FinishChange(true);

            try
            {
                var task = BuildTask(ts, exe, author, description, usersSid, anyUser: true);
                using var registered = ts.RootFolder.RegisterTaskDefinition(TaskName, task, TaskCreation.CreateOrUpdate,
                    null, null, TaskLogonType.Group);
                return FinishChange(registered?.Enabled == true && IsCurrent(registered.Definition));
            }
            catch (Exception ex)
            {
                // Some policy configurations reject group principals; keep autostart working for
                // the current user instead of dropping it entirely.
                AppEnvironment.Log("Autostart for all users failed; registering for current user", ex);
            }

            var currentUser = WindowsIdentity.GetCurrent().Name;
            var currentTask = BuildTask(ts, exe, author, description, usersSid, anyUser: false, currentUser);
            currentTask.Principal.UserId = currentUser;
            currentTask.Principal.LogonType = TaskLogonType.InteractiveToken;
            var trigger = currentTask.Triggers.OfType<LogonTrigger>().First();
            trigger.UserId = currentUser;
            using var saved = ts.RootFolder.RegisterTaskDefinition(TaskName, currentTask, TaskCreation.CreateOrUpdate,
                currentUser, null, TaskLogonType.InteractiveToken);
            return FinishChange(saved?.Enabled == true && IsCurrent(saved.Definition));
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Elevated Task Scheduler autostart failed; no non-elevated fallback is used", ex);
            return false;
        }
    }

    private static TaskDefinition BuildTask(TaskService ts, string exe, string author, string description,
        string usersSid, bool anyUser, string? currentUser = null)
    {
        var task = ts.NewTask();
        task.RegistrationInfo.Author = author;
        task.RegistrationInfo.Description = description;
        task.RegistrationInfo.Documentation = AppEnvironment.ReleaseUrl;
        task.RegistrationInfo.Source = "Clevo Open Control";
        try { task.RegistrationInfo.Version = Version.Parse(AppEnvironment.VersionOnly); } catch { }
        task.Principal.RunLevel = TaskRunLevel.Highest;
        if (anyUser)
        {
            // The logon trigger has no UserId ("any user"). Using the built-in Users group as the
            // principal (GroupId + Group logon type) runs the task in the session of whichever
            // member of the group logs on, without storing a password.
            task.Principal.GroupId = usersSid;
        }
        else
        {
            task.Principal.UserId = currentUser ?? WindowsIdentity.GetCurrent().Name;
            task.Principal.LogonType = TaskLogonType.InteractiveToken;
        }
        task.Settings.Enabled = true;
        task.Settings.DisallowStartIfOnBatteries = false;
        task.Settings.StopIfGoingOnBatteries = false;
        task.Settings.StartWhenAvailable = true;
        task.Settings.ExecutionTimeLimit = TimeSpan.Zero;
        task.Settings.MultipleInstances = TaskInstancesPolicy.IgnoreNew;
        task.Settings.AllowDemandStart = true;
        // No startup delay: fan/thermal protection must engage as early as possible at logon.
        task.Triggers.Add(new LogonTrigger { UserId = anyUser ? null : currentUser ?? WindowsIdentity.GetCurrent().Name });
        task.Actions.Add(new ExecAction(exe, "--autostart", Path.GetDirectoryName(exe)));
        return task;
    }

    private static bool IsCurrent(TaskDefinition definition) => IsOwned(definition) &&
        definition.Principal.RunLevel == TaskRunLevel.Highest && definition.Triggers[0] is LogonTrigger trigger &&
        trigger.Enabled && trigger.Delay == TimeSpan.Zero;

    internal static bool SameAccount(string? value, string account)
    {
        if (string.IsNullOrEmpty(value)) return false;
        if (value.Equals(account, StringComparison.OrdinalIgnoreCase)) return true;
        var left = ToSid(value);
        var right = ToSid(account);
        return left is not null && right is not null && left.Equals(right);
    }

    private static SecurityIdentifier? ToSid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            if (value.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase))
                return new SecurityIdentifier(value);
            return new NTAccount(value).Translate(typeof(SecurityIdentifier)) as SecurityIdentifier;
        }
        catch { return null; }
    }

    private static bool IsUsersGroup(string? value, string usersSid)
    {
        if (string.IsNullOrEmpty(value)) return false;
        var target = ToSid(usersSid) ?? new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        var sid = ToSid(value);
        return sid is not null && sid.Equals(target);
    }
}
