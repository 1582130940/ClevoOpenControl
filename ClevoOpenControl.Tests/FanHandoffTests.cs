// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class FanHandoffTests
{
    private const string Confirmed = @"Global\ClevoOpenControl.FanHandoff.Confirmed";
    private static bool Unexpected() => throw new Exception("Unexpected handoff operation");

    internal static void Run()
    {
        var ticket = Guid.NewGuid();
        if (!FanHandoffService.TryTicket($"--fan-handoff-check {ticket:N}", out var parsed) || parsed != ticket ||
            !FanHandoffService.TryTicket("--fan-handoff-check", out var legacy) || legacy != Guid.Empty ||
            FanHandoffService.TryTicket($"--fan-handoff-check {Guid.Empty:N}", out _) ||
            FanHandoffService.TryTicket($"--fan-handoff-check  {ticket:N}", out _) ||
            FanHandoffService.TryTicket($"--fan-handoff-check {ticket:N} --exit", out _))
            throw new Exception("Recovery generation was not matched exactly");
        if (FanHandoffService.MayRetain(false, true, false, Unexpected) ||
            FanHandoffService.MayRetain(true, false, false, Unexpected) ||
            FanHandoffService.MayRetain(true, true, true, Unexpected) ||
            FanHandoffService.MayRetain(true, true, false, () => false))
            throw new Exception("Retained an override without verified recovery");

        var noTurboCaps = new HardwareCapabilities { HasFanControl = true, HasFanTurbo = false };
        var turboCaps = new HardwareCapabilities { HasFanControl = true, HasFanTurbo = true };
        var fanLayout = new FanLayout(new HardwareCapabilities
        {
            HasFanControl = true, FanChannelMask = 3, FanCurveChannelMask = 3, FanCurvePointCount = 10,
        });
        if (!FanModeService.CanResumeFullDutyOverride(FanMode.Max, noTurboCaps, fanLayout) ||
            FanModeService.CanResumeFullDutyOverride(FanMode.MaxQ, noTurboCaps, fanLayout) ||
            !FanModeService.CanResumeFullDutyOverride(FanMode.MaxQ, turboCaps, fanLayout) ||
            FanModeService.CanResumeFullDutyOverride(FanMode.Auto, turboCaps, fanLayout) ||
            FanModeService.CanResumeFullDutyOverride(FanMode.Silent, turboCaps, fanLayout) ||
            FanModeService.CanResumeFullDutyOverride(FanMode.Max, turboCaps, default))
            throw new Exception("Only a handoff Max/MaxQ C1 fallback on controllable fans may be re-adopted");

        TakeoverAndRecovery();
        TaskFailures();
        LegacyAndSupersededTickets(ticket, legacy);
        if (RuntimePolicy.ShouldThrottle(false, true, true, false) || RuntimePolicy.ShouldThrottle(false, true, false, true) ||
            RuntimePolicy.ShouldThrottle(true, true, false, false) || RuntimePolicy.ShouldThrottle(false, false, false, false) ||
            !RuntimePolicy.ShouldThrottle(false, true, false, false))
            throw new Exception("Active cooling, safe mode or disabled efficiency must not be throttled in the tray");
        var idle = RuntimePolicy.IdleTrimDelay;
        var last = RuntimePolicy.IdleTrimInterval;
        if (RuntimePolicy.ShouldTrimIdle(false, false, true, false, true, true, idle, last) ||
            RuntimePolicy.ShouldTrimIdle(true, false, true, false, false, true, idle, last) ||
            RuntimePolicy.ShouldTrimIdle(true, false, true, false, true, false, idle, last) ||
            RuntimePolicy.ShouldTrimIdle(true, false, true, false, true, true, idle - TimeSpan.FromSeconds(1), last) ||
            RuntimePolicy.ShouldTrimIdle(true, false, true, false, true, true, idle, last - TimeSpan.FromSeconds(1)) ||
            RuntimePolicy.ShouldTrimIdle(true, true, true, false, true, true, idle, last) ||
            RuntimePolicy.ShouldTrimIdle(true, false, false, false, true, true, idle, last) ||
            !RuntimePolicy.ShouldTrimIdle(true, false, true, false, true, true, idle, last) ||
            !RuntimePolicy.ShouldTrimIdle(true, false, true, true, true, true, idle, last))
            throw new Exception("Idle memory trimming must respect efficiency mode, visibility and intervals; active cooling keeps normal scheduling but must not block working-set trimming");
        var activePlan = RuntimePolicy.Evaluate(new RuntimePolicyInput(true, true, false, true, true, false, true, idle, last));
        var backgroundPlan = RuntimePolicy.Evaluate(new RuntimePolicyInput(false, true, false, true, false, false, true, idle, last));
        var fanPlan = RuntimePolicy.Evaluate(new RuntimePolicyInput(false, true, true, true, false, false, true, idle, last));
        if (activePlan.BackgroundThrottle || activePlan.PauseTelemetry || activePlan.TrimAfterBackground || activePlan.TrimIdle ||
            !backgroundPlan.BackgroundThrottle || !backgroundPlan.PauseTelemetry || !backgroundPlan.TrimAfterBackground || !backgroundPlan.TrimIdle ||
            fanPlan.BackgroundThrottle || !fanPlan.PauseTelemetry || !fanPlan.TrimAfterBackground || !fanPlan.TrimIdle)
            throw new Exception("Runtime policy must derive throttling, telemetry pause and trim decisions from one shared state; active cooling blocks only the EcoQoS throttle");
    }

    private static void TakeoverAndRecovery()
    {
        var tasks = new FakeTasks { Offline = true };
        var signals = new HashSet<string>();
        bool canConfirm = true;
        var handoff = new FanHandoffService.Protocol(tasks.Open,
            name => { if (!canConfirm) return false; signals.Add(name); return true; },
            name => { signals.Remove(name); return true; }, signals.Contains);
        using var hardware = new HardwareService(new SettingsService());
        hardware.ConfirmTakeover = handoff.Complete;
        int starts = 0;
        if (!hardware.TakeControl(() => ++starts == 1) ||
            !hardware.TakeControl(() => FanController.EnableAndSave(() => ++starts == 2, () => true, Unexpected)) ||
            tasks.Opens != 0 || !signals.Contains(Confirmed))
            throw new Exception("Ordinary Max and active control must work without opening Task Scheduler");

        tasks.Offline = false;
        if (!FanHandoffService.MayRetain(true, true, false, handoff.ScheduleRestore) ||
            tasks.Ticket is not Guid first || first == Guid.Empty || signals.Count != 0)
            throw new Exception("The outgoing owner must withdraw its confirmation for a verified handoff");

        if (!handoff.HasPendingTransfer()) throw new Exception("Verified update lost its transfer");
        tasks.WrongVerification = true;
        if (handoff.HasPendingTransfer()) throw new Exception("A bare or mismatched ticket permitted a transfer");
        tasks.WrongVerification = false;
        int stops = 0;
        if (hardware.TakeControl(() => FanController.EnableAndSave(() => false, Unexpected, Unexpected)) ||
            hardware.TakeControl(() => FanController.EnableAndSave(() => true, () => false, () => ++stops == 1)) ||
            stops != 1 || signals.Count != 0 || handoff.Recover(first, () => false) || tasks.Ticket != first)
            throw new Exception("Failed activation, save or release must leave recovery pending");

        canConfirm = false;
        if (hardware.TakeControl(() => true) || signals.Count != 0 || tasks.Ticket != first)
            throw new Exception("A takeover without a working confirmation was accepted");
        canConfirm = true;
        tasks.Offline = true;
        if (!hardware.TakeControl(() => true) || !signals.Contains(Confirmed) || tasks.Ticket != first)
            throw new Exception("A later manual takeover did not protect the pending ticket while offline");
        if (handoff.HasPendingTransfer()) throw new Exception("Already confirmed transfer was reused");
        // A separate recovery process shares only the registration and named signals.
        var recovery = new FanHandoffService.Protocol(tasks.Open, _ => Unexpected(), _ => Unexpected(), signals.Contains);
        tasks.Offline = false;
        tasks.KeepOnDelete = true;
        if (recovery.Recover(first, Unexpected) || tasks.Ticket != first)
            throw new Exception("Failed retirement must be retried without releasing a confirmed owner");
        tasks.KeepOnDelete = false;
        if (!recovery.Recover(first, Unexpected) || tasks.Ticket != null)
            throw new Exception("A delayed task released a confirmed owner or failed to retire");

        if (!handoff.ScheduleRestore() || tasks.Ticket is not Guid next || next == first || signals.Count != 0 ||
            !recovery.Recover(first, Unexpected) || tasks.Ticket != next)
            throw new Exception("The prior confirmation or task leaked into the next handoff");
        signals.Add($"{Confirmed}.{first:N}");
        int releases = 0;
        bool Attempt() => recovery.Recover(next, () => ++releases == 3);
        if (Attempt() || Attempt() || tasks.Ticket != next || !Attempt() || tasks.Ticket != null || releases != 3)
            throw new Exception("Only a successful release should retire the unconfirmed next generation");

        tasks.Ticket = Guid.Empty;
        if (!hardware.TakeControl(() => true) || !signals.Remove(Confirmed) ||
            !recovery.Recover(Guid.Empty, () => ++releases == 4) || releases != 4 || tasks.Ticket != null)
            throw new Exception("An exited owner must not block legacy recovery after its signal disappears");
    }

    private static void TaskFailures()
    {
        var ticket = Guid.NewGuid();
        var tasks = new FakeTasks { Ticket = ticket, Offline = true };
        var handoff = new FanHandoffService.Protocol(tasks.Open, _ => Unexpected(), _ => false, _ => Unexpected());
        // The production mutex boundary converts these failures to false, not an absent task.
        static void ExpectDenied(Func<bool> operation)
        {
            try { operation(); }
            catch (UnauthorizedAccessException) { return; }
            throw new Exception("A scheduler failure was ignored");
        }
        ExpectDenied(handoff.ScheduleRestore);
        tasks.Offline = false;
        tasks.DenyRead = true;
        ExpectDenied(handoff.ScheduleRestore);
        ExpectDenied(() => handoff.Recover(ticket, Unexpected));
        tasks.DenyRead = false;
        tasks.RejectRegistration = true;
        if (handoff.ScheduleRestore() || tasks.Ticket != ticket)
            throw new Exception("Failed registration replaced a pending recovery");
        tasks.RejectRegistration = false;
        tasks.WrongVerification = true;
        var verify = new FanHandoffService.Protocol(tasks.Open, _ => Unexpected(), _ => Unexpected(), _ => Unexpected());
        if (verify.ScheduleRestore()) throw new Exception("Accepted a different ticket on enabled-task readback");
        tasks.WrongVerification = false;
        if (FanHandoffService.MayRetain(true, true, false, handoff.ScheduleRestore))
            throw new Exception("Retained control without withdrawing the previous confirmation");
    }

    private static void LegacyAndSupersededTickets(Guid ticket, Guid legacy)
    {
        var tasks = new FakeTasks();
        int reads = 0;
        string previous = $"{Confirmed}.{legacy:N}";
        var handoff = new FanHandoffService.Protocol(tasks.Open, _ => Unexpected(), _ => Unexpected(),
            name => { reads++; return name == previous; });
        if (!handoff.Recover(legacy, Unexpected)) throw new Exception("An absent task acted");
        tasks.Ticket = ticket;
        if (!handoff.Recover(legacy, Unexpected) || reads != 0 || tasks.Ticket != ticket)
            throw new Exception("A stale check consulted confirmation before verifying its own ticket");
        if (!handoff.Recover(ticket, () => { tasks.Ticket = legacy; return true; }) || tasks.Ticket != legacy)
            throw new Exception("A superseded recovery deleted the next generation");
        if (!handoff.Recover(legacy, Unexpected) || tasks.Ticket != null)
            throw new Exception("A matching bare legacy confirmation was lost");
        previous = $"{Confirmed}.{ticket:N}";
        tasks.Ticket = ticket;
        if (!handoff.Recover(ticket, Unexpected) || tasks.Ticket != null)
            throw new Exception("A matching per-ticket confirmation was lost");
    }

    private sealed class FakeTasks : FanHandoffService.IRecoveryTasks
    {
        internal Guid? Ticket;
        internal int Opens;
        internal bool Offline, DenyRead, RejectRegistration, WrongVerification, KeepOnDelete;
        internal FanHandoffService.IRecoveryTasks Open()
        {
            Opens++;
            if (Offline) throw new UnauthorizedAccessException();
            return this;
        }
        public Guid? Current(bool requireEnabled)
        {
            if (DenyRead) throw new UnauthorizedAccessException();
            return requireEnabled && WrongVerification ? Guid.Empty : Ticket;
        }
        public bool Register(Guid ticket)
        {
            if (RejectRegistration) return false;
            Ticket = ticket;
            return true;
        }
        public void Delete() { if (!KeepOnDelete) Ticket = null; }
        public void Dispose() { }
    }
}
