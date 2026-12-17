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

    public static bool IsEnabled()
    {
        try
        {
            using var ts = new TaskService();
            return ts.RootFolder.AllTasks.Any(t => t.Name.Equals(TaskName, StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }
    }

    public static bool SetEnabled(bool enabled)
    {
        if (AppEnvironment.IsSafeMode) return true;
        try
        {
            using var ts = new TaskService();
            // Remove any legacy non-elevated Run-key registration; auto-start must always be elevated.
            try
            {
                using var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
                run?.DeleteValue(RunValueName, false);
            }
            catch { }

            if (!enabled)
            {
                try { ts.RootFolder.DeleteTask(TaskName, false); } catch { }
                return true;
            }

            string exe = Environment.ProcessPath ?? Path.Combine(AppEnvironment.BaseDirectory, "ClevoOpenControl.exe");
            string author = LocalizationService.Instance["Autostart.Author"];
            string description = LocalizationService.Instance["Autostart.Description"];
            string usersSid = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null).Value;
            var existing = ts.RootFolder.AllTasks.FirstOrDefault(t => t.Name.Equals(TaskName, StringComparison.OrdinalIgnoreCase));
            if (existing is not null && IsCurrent(existing.Definition, exe, author, description, usersSid))
                return true;

            try
            {
                var task = BuildTask(ts, exe, author, description, usersSid, anyUser: true);
                ts.RootFolder.RegisterTaskDefinition(TaskName, task, TaskCreation.CreateOrUpdate,
                    null, null, TaskLogonType.Group);
                AppEnvironment.Log("Autostart task registered for all users (highest privileges)");
                return true;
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
            ts.RootFolder.RegisterTaskDefinition(TaskName, currentTask, TaskCreation.CreateOrUpdate,
                currentUser, null, TaskLogonType.InteractiveToken);
            AppEnvironment.Log("Autostart task registered for current user (highest privileges)");
            return true;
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

    private static bool IsCurrent(TaskDefinition definition, string exe, string author, string description, string usersSid)
    {
        try
        {
            var info = definition.RegistrationInfo;
            var principal = definition.Principal;
            var action = definition.Actions.OfType<ExecAction>().FirstOrDefault();
            var trigger = definition.Triggers.OfType<LogonTrigger>().FirstOrDefault();
            if (action is null || trigger is null) return false;
            if (!string.Equals(action.Path, exe, StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.Equals(action.Arguments, "--autostart", StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.Equals(info.Author, author, StringComparison.Ordinal) ||
                !string.Equals(info.Description, description, StringComparison.Ordinal)) return false;
            if (principal.RunLevel != TaskRunLevel.Highest) return false;
            if (trigger.Delay != TimeSpan.Zero) return false;
            // Any-user group form.
            if (principal.LogonType == TaskLogonType.Group &&
                IsUsersGroup(principal.GroupId, usersSid) && string.IsNullOrEmpty(trigger.UserId))
                return true;
            // Current-user fallback form (used when a policy rejects group principals).
            string currentUser = WindowsIdentity.GetCurrent().Name;
            return principal.LogonType == TaskLogonType.InteractiveToken &&
                   SameAccount(principal.UserId, currentUser) &&
                   SameAccount(trigger.UserId, currentUser);
        }
        catch { return false; }
    }

    private static bool SameAccount(string? value, string account)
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
