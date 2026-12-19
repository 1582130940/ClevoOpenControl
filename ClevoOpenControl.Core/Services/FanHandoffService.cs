// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Security.Principal;
using ClevoOpenControl.Services.Hardware;
using Microsoft.Win32.TaskScheduler;

namespace ClevoOpenControl.Services;

/// <summary>
/// Handles fan control continuity across a software update or overwrite install. The old
/// instance can exit without releasing the manual EC duty, the new instance re-adopts it on
/// startup, and a one-shot scheduled task restores firmware auto control if no new instance
/// appears within the handoff window.
/// </summary>
public static class FanHandoffService
{
    private const string TaskName = "ClevoOpenControl.FanHandoff";
    private const string MutexName = "Local\\ClevoOpenControl.SingleInstance";
    private const int RestoreDelaySeconds = 90;

    public static void ScheduleRestore()
    {
        if (AppEnvironment.IsSafeMode) return;
        try
        {
            using var ts = new TaskService();
            try { ts.RootFolder.DeleteTask(TaskName, false); } catch { }
            string exe = Environment.ProcessPath ?? Path.Combine(AppEnvironment.BaseDirectory, "ClevoOpenControl.exe");
            var task = ts.NewTask();
            task.RegistrationInfo.Author = AppEnvironment.AppName;
            task.RegistrationInfo.Description = "Restores firmware fan control if Clevo Open Control did not restart after an update.";
            task.RegistrationInfo.Source = "Clevo Open Control";
            try { task.RegistrationInfo.Version = Version.Parse(AppEnvironment.VersionOnly); } catch { }
            task.Principal.RunLevel = TaskRunLevel.Highest;
            string user = WindowsIdentity.GetCurrent().Name;
            task.Principal.UserId = user;
            task.Principal.LogonType = TaskLogonType.InteractiveToken;
            task.Settings.Enabled = true;
            task.Settings.DisallowStartIfOnBatteries = false;
            task.Settings.StopIfGoingOnBatteries = false;
            task.Settings.StartWhenAvailable = true;
            task.Settings.AllowDemandStart = true;
            task.Settings.MultipleInstances = TaskInstancesPolicy.IgnoreNew;
            task.Settings.ExecutionTimeLimit = TimeSpan.FromMinutes(1);
            task.Settings.DeleteExpiredTaskAfter = TimeSpan.FromMinutes(10);
            var trigger = new TimeTrigger { StartBoundary = DateTime.Now.AddSeconds(RestoreDelaySeconds), Enabled = true };
            task.Triggers.Add(trigger);
            task.Actions.Add(new ExecAction(exe, "--fan-handoff-check", Path.GetDirectoryName(exe)));
            ts.RootFolder.RegisterTaskDefinition(TaskName, task, TaskCreation.CreateOrUpdate,
                user, null, TaskLogonType.InteractiveToken);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Fan handoff restore task registration failed", ex);
        }
    }

    public static void CancelRestore()
    {
        if (AppEnvironment.IsSafeMode) return;
        try
        {
            using var ts = new TaskService();
            try { ts.RootFolder.DeleteTask(TaskName, false); } catch { }
        }
        catch { }
    }

    /// <summary>Runs from the scheduled task; restores auto control only when no app instance is alive.</summary>
    public static async System.Threading.Tasks.Task RestoreIfNotRunningAsync()
    {
        try
        {
            bool running;
            try
            {
                using var mutex = Mutex.OpenExisting(MutexName);
                running = true;
            }
            catch { running = false; }

            if (!running && !AppEnvironment.IsSafeMode)
            {
                using var hardware = new HardwareService(new SettingsService());
                await hardware.InitializeAsync().ConfigureAwait(false);
                if (hardware.Capabilities.HasFanControl)
                    hardware.RestoreFirmwareFanAuto();
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Fan handoff restore failed", ex);
        }
        finally
        {
            CancelRestore();
        }
    }
}
