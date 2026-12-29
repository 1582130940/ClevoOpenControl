// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Security.Principal;
using ClevoOpenControl.Services.Hardware;
using Microsoft.Win32.TaskScheduler;

namespace ClevoOpenControl.Services;

/// <summary>Serialize takeover, replacement of the recovery task and recovery across sessions.</summary>
public static class FanHandoffService
{
    private const string TaskName = "ClevoOpenControl.FanHandoff";
    private const string Check = "--fan-handoff-check";
    private const string GateName = @"Global\ClevoOpenControl.FanHandoff.Gate";
    private const string Confirmed = @"Global\ClevoOpenControl.FanHandoff.Confirmed";
    private static string Executable => Path.Combine(AppEnvironment.BaseDirectory, "ClevoOpenControl.exe");
    private static readonly Protocol Handoff = new(() => new RecoveryTasks(), Confirm, Withdraw, IsSignaled);
    private static EventWaitHandle? _owner;

    private static bool Exclusive(Func<bool> operation)
    {
        try
        {
            using var gate = new Mutex(false, GateName);
            try { if (!gate.WaitOne(TimeSpan.FromSeconds(6))) return false; }
            catch (AbandonedMutexException) { }
            try { return operation(); }
            finally { gate.ReleaseMutex(); }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Fan handoff coordination failed", ex);
            return false;
        }
    }

    // A bare argument is only valid for a matching one-shot task left by an older installer.
    internal static bool TryTicket(string? arguments, out Guid ticket)
    {
        ticket = default;
        return arguments == Check || (arguments?.Length == Check.Length + 1 + 32 &&
            arguments.StartsWith(Check + " ", StringComparison.Ordinal) &&
            Guid.TryParseExact(arguments[(Check.Length + 1)..], "N", out ticket) && ticket != Guid.Empty);
    }

    internal static bool MayRetain(bool requested, bool ownsManual, bool pending, Func<bool> schedule) =>
        requested && ownsManual && !pending && schedule();

    internal static bool ScheduleRestore() => !AppEnvironment.IsSafeMode && Exclusive(Handoff.ScheduleRestore);

    internal static bool Complete(Func<bool> takeOver) =>
        !AppEnvironment.IsSafeMode && Exclusive(() => Handoff.Complete(takeOver));

    internal static async System.Threading.Tasks.Task<bool> RecoverAsync(string[] args)
    {
        if (AppEnvironment.IsSafeMode || !TryTicket(string.Join(" ", args), out var ticket)) return false;
        return await System.Threading.Tasks.Task.Run(() => Exclusive(() =>
            Handoff.Recover(ticket, RestoreDetectedSlots))).ConfigureAwait(false);
    }

    // Every operation runs under GateName. Opening the scheduler is reserved for the
    // two ends of an update; even an ordinary manual takeover must publish proof.
    internal sealed class Protocol(Func<IRecoveryTasks> openTasks, Func<string, bool> confirm,
        Func<string, bool> withdraw, Func<string, bool> signaled)
    {
        internal bool Complete(Func<bool> takeOver) => takeOver() && confirm(Confirmed);

        internal bool HasPendingTransfer()
        {
            if (signaled(Confirmed)) return false;
            using var tasks = openTasks();
            return tasks.Current(requireEnabled: true) is Guid ticket && ticket != Guid.Empty &&
                !signaled($@"{Confirmed}.{ticket:N}");
        }

        internal bool ScheduleRestore()
        {
            using var tasks = openTasks();
            _ = tasks.Current(); // Never replace an unrecognized task.
            var ticket = Guid.NewGuid();
            return tasks.Register(ticket) && tasks.Current(requireEnabled: true) == ticket && withdraw(Confirmed);
        }

        internal bool Recover(Guid expected, Func<bool> restore)
        {
            using var tasks = openTasks();
            if (tasks.Current() != expected) return true;
            // Only the current registration may consult the live confirmation. Older
            // owners instead published a per-ticket event, including the bare ticket.
            if (!signaled(Confirmed) && !signaled($@"{Confirmed}.{expected:N}") && !restore()) return false;
            if (tasks.Current() != expected) return true;
            tasks.Delete();
            return tasks.Current() is null;
        }
    }

    private static bool Confirm(string name) =>
        (_owner ??= new EventWaitHandle(false, EventResetMode.ManualReset, name)).Set();

    private static bool Withdraw(string name)
    {
        // Reset the shared event even if another session still holds it open. Closing
        // just our handle would let the previous takeover cover the new ticket.
        using var signal = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        if (!signal.Reset()) return false;
        _owner?.Dispose();
        _owner = null;
        return true;
    }

    private static bool IsSignaled(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(name, out var ready)) return false;
        using (ready) return ready.WaitOne(0);
    }

    internal interface IRecoveryTasks : IDisposable
    {
        Guid? Current(bool requireEnabled = false);
        bool Register(Guid ticket);
        void Delete();
    }

    private sealed class RecoveryTasks : IRecoveryTasks
    {
        private readonly TaskService _service = new();
        public void Dispose() => _service.Dispose();
        public void Delete() => _service.RootFolder.DeleteTask(TaskName, true);

        public Guid? Current(bool requireEnabled)
        {
            using var task = _service.GetTask(TaskName);
            if (task is null) return null;
            var definition = task.Definition;
            if (definition.RegistrationInfo.Source != AppEnvironment.AppName ||
                definition.Actions.Count != 1 || definition.Actions[0] is not ExecAction action ||
                !string.Equals(action.Path, Executable, StringComparison.OrdinalIgnoreCase) ||
                !TryTicket(action.Arguments, out var ticket) || definition.Triggers.Count != 1 ||
                definition.Triggers[0] is not TimeTrigger timer ||
                (requireEnabled && (!task.Enabled || !timer.Enabled || timer.StartBoundary <= DateTime.Now ||
                    definition.Principal.RunLevel != TaskRunLevel.Highest)))
                throw new InvalidOperationException("Unrecognized or inactive fan recovery task");
            if (requireEnabled)
            {
                using var identity = WindowsIdentity.GetCurrent();
                if (definition.Principal.LogonType != TaskLogonType.InteractiveToken ||
                    !AutoStartService.SameAccount(definition.Principal.UserId, identity.Name) ||
                    timer.StartBoundary > DateTime.Now.AddSeconds(91)) return null;
            }
            return ticket;
        }

        public bool Register(Guid ticket)
        {
            using var task = _service.NewTask();
            task.RegistrationInfo.Author = task.RegistrationInfo.Source = AppEnvironment.AppName;
            task.RegistrationInfo.Description = "Restore firmware fan control if the update did not take over.";
            task.Principal.RunLevel = TaskRunLevel.Highest;
            using var identity = WindowsIdentity.GetCurrent();
            string user = identity.Name;
            task.Principal.UserId = user;
            task.Principal.LogonType = TaskLogonType.InteractiveToken;
            task.Settings.Enabled = true;
            task.Settings.DisallowStartIfOnBatteries = false;
            task.Settings.StopIfGoingOnBatteries = false;
            task.Settings.StartWhenAvailable = true;
            task.Settings.MultipleInstances = TaskInstancesPolicy.IgnoreNew;
            task.Settings.ExecutionTimeLimit = TimeSpan.FromMinutes(1);
            task.Settings.RestartCount = 2;
            task.Settings.RestartInterval = TimeSpan.FromMinutes(1);
            var start = DateTime.Now.AddSeconds(90);
            task.Triggers.Add(new TimeTrigger { StartBoundary = start, EndBoundary = start.AddMinutes(10), Enabled = true });
            task.Settings.DeleteExpiredTaskAfter = TimeSpan.FromMinutes(10);
            task.Actions.Add(new ExecAction(Executable, $"{Check} {ticket:N}", AppEnvironment.BaseDirectory));
            using var registered = _service.RootFolder.RegisterTaskDefinition(TaskName, task, TaskCreation.CreateOrUpdate,
                user, null, TaskLogonType.InteractiveToken);
            return registered is not null;
        }
    }

    private static bool RestoreDetectedSlots()
    {
        // Only the DCHU bridge and the physical mask are needed. Do not initialize GPU,
        // battery or lighting services for a recovery attempt.
        if (!ClevoHardware.DeviceExists(ClevoHardware.AcpiBridgeId) &&
            !ClevoHardware.DeviceExists(ClevoHardware.AcpiBridge1Id)) return false;
        DchuProtocol.TryPrimeRead();
        if (DchuProtocol.TryGetBuffer(13, out var info))
        {
            int mask = CapabilityRules.PhysicalSlots(true, info[12], info[50]);
            if (mask == 0) return false;
            using var hardware = new HardwareService(new SettingsService());
            return hardware.ReleaseFanMask(mask, payload => DchuProtocol.TrySetData(0x69, payload), Thread.Sleep);
        }
        // Legacy DCHU integer-fan models expose no buffer 13 and release with 0x69 / 0x0F.
        if (!DchuIntegerFanCodec.TryReadTelemetry(out _, out _)) return false;
        byte[] payload = [0x0F, 0, 0, 0];
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (attempt != 0) Thread.Sleep(25 * attempt);
            if (!DchuProtocol.TrySetData(DchuConstants.Commands.ManualFanDuty, payload)) continue;
            if (DchuIntegerFanCodec.TryReadTelemetry(out _, out _)) return true;
        }
        return false;
    }
}
