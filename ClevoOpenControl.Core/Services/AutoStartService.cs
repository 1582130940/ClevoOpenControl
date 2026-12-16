// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using Microsoft.Win32.TaskScheduler;

namespace ClevoOpenControl.Services;

/// <summary>Registers the application to start elevated at logon using Task Scheduler (Highest run level only).</summary>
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
            var task = ts.NewTask();
            task.RegistrationInfo.Description = "Clevo Open Control hardware control panel (elevated)";
            task.Principal.RunLevel = TaskRunLevel.Highest;
            task.Settings.DisallowStartIfOnBatteries = false;
            task.Settings.StopIfGoingOnBatteries = false;
            task.Settings.StartWhenAvailable = true;
            task.Settings.ExecutionTimeLimit = TimeSpan.Zero;
            task.Triggers.Add(new LogonTrigger
            {
                UserId = System.Security.Principal.WindowsIdentity.GetCurrent().Name,
                Delay = TimeSpan.FromSeconds(5),
            });
            task.Actions.Add(new ExecAction(exe, "--autostart", Path.GetDirectoryName(exe)));
            ts.RootFolder.RegisterTaskDefinition(TaskName, task, TaskCreation.CreateOrUpdate,
                System.Security.Principal.WindowsIdentity.GetCurrent().Name, null, TaskLogonType.InteractiveToken);
            return true;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Elevated Task Scheduler autostart failed; no non-elevated fallback is used", ex);
            return false;
        }
    }
}
