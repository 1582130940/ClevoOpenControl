// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class BatteryTests
{
    internal static void Run()
    {
        int writes = 0, legacyReads = 0;
        int? packed = null;
        var buffer = new byte[256];
        buffer[3] = 1;
        byte[]? modern = null;
        bool packages = false;
        var protocol = new BatteryChargeProtocol(() => packages, () => modern, () => { legacyReads++; return packed; },
            () => buffer, request =>
            {
                writes++;
                if (request[0] != 31 || modern is null) return false;
                Array.Copy(request, 1, modern, 0, 3);
                return true;
            }, (_, _) => { writes++; return true; }, () => { });
        if (protocol.Probe(out _) != ChargeChannel.Unknown) throw new Exception("Unrelated fields exposed a legacy limit");
        buffer[209] = 90;
        buffer[208] = 50;
        if (protocol.Probe(out _) != ChargeChannel.Unknown) throw new Exception("Inverted thresholds were accepted");
        buffer[209] = 70;
        buffer[208] = 80;
        if (protocol.Probe(out var hint) != ChargeChannel.Legacy17 || hint?.IsReadOnly != true ||
            protocol.Apply(ChargeChannel.Legacy17, BatteryChargeMode.Maximum, 0, 0, hint, default).Success || writes != 0)
            throw new Exception("Buffer 17 cannot authorize a write");
        packed = 1 | 70 << 8 | 80 << 16;
        packages = true;
        legacyReads = 0;
        if (protocol.Probe(out _) != ChargeChannel.Unknown || legacyReads != 0)
            throw new Exception("Transport failure caused unsafe protocol fallback");
        modern = new byte[256];
        if (protocol.Probe(out var before) != ChargeChannel.Legacy119) throw new Exception("Confirmed 119 blocked");
        var failed = protocol.Apply(ChargeChannel.Legacy119, BatteryChargeMode.Maximum, 0, 0, before, default);
        if (failed.Success || failed.RollbackVerified != true || writes != 3 || failed.Current?.Enabled != true)
            throw new Exception("The legacy disable flag was not verified");
        modern[0] = 1;
        modern[1] = 70;
        modern[2] = 80;
        modern[16] = 60;
        modern[17] = 70;
        modern[32] = 80;
        modern[33] = 90;
        if (protocol.Probe(out before) != ChargeChannel.FlexiCharger) throw new Exception("Valid modern channel rejected");
        legacyReads = writes = 0;
        var ok = protocol.Apply(ChargeChannel.FlexiCharger, BatteryChargeMode.Custom, 60, 90, before, default);
        if (!ok.Success || ok.Current is not { StartPercent: 60, StopPercent: 90 } || writes != 1 || legacyReads != 0)
            throw new Exception("Modern readback did not match the requested policy");
        if (protocol.Apply(ChargeChannel.FlexiCharger, BatteryChargeMode.Maximum, 0, 0, before, default).Success || writes != 1)
            throw new Exception("Stale UI policy was written");
        var unavailable = new BatteryChargeProtocol(() => true, () => writes == 1 ? modern : null,
            () => throw new Exception(), () => throw new Exception(), _ => { writes++; return false; },
            (_, _) => throw new Exception(), () => { });
        if (unavailable.Apply(ChargeChannel.FlexiCharger, BatteryChargeMode.Recommended, 70, 80, ok.Current, default)
            is not { Success: false, RollbackVerified: false } || writes != 3)
            throw new Exception("Failed rollback was treated as confirmed");
        var mock = new ChargeModeInfo { AllowedStarts = [60, 70], AllowedStops = [80, 90] };
        if (!BatteryChargeProtocol.ApplyMock(mock, BatteryChargeMode.Recommended, 0, 0, null).Success ||
            BatteryChargeProtocol.MockSnapshot(mock) is not { Enabled: true, StartPercent: 70, StopPercent: 80 })
            throw new Exception("The preview did not retain the verified policy");

        CheckLegacyWmiCharge();
        CheckDisabledRollback(modern);
        CheckPreferences(ok, failed);
        CheckPageRequests();
    }

    private static void CheckLegacyWmiCharge()
    {
        uint status = 1u | 70u << 8 | 80u << 16;
        var calls = new List<uint>();
        uint? Talk(uint packet)
        {
            calls.Add(packet);
            switch (packet >> 24)
            {
                case 0x06:
                    status = (status & 0xFFFF0001u) | ((packet & 0xFF) << 8) | (((packet >> 8) & 0xFF) << 16);
                    return 118;
                case 0x05:
                    status = (status & ~1u) | (packet & 1u);
                    return 118;
                default:
                    return null;
            }
        }
        var legacy = new BatteryChargeProtocol(() => false, () => null, () => null, () => null,
            _ => false, (_, _) => false, () => { }, hasLegacyWmiReader: () => true,
            readLegacyWmi: () => status, talkLegacyWmi: Talk, waitLegacyWmiUpdate: () => { });
        if (legacy.Probe(out var info) != ChargeChannel.LegacyWmi ||
            info is not { IsLegacy: true, Enabled: true, StartPercent: 70, StopPercent: 80 })
            throw new Exception("Legacy CLEVO_GET charge probe failed");
        calls.Clear();
        var applied = legacy.Apply(ChargeChannel.LegacyWmi, BatteryChargeMode.Custom, 60, 90, info, default);
        if (!applied.Success || applied.Current is not { Enabled: true, StartPercent: 60, StopPercent: 90 } ||
            !calls.SequenceEqual(new uint[] { 0x06005A3C, 0x05000001 }))
            throw new Exception("Legacy CLEVO_GET charge write sequence failed");
        calls.Clear();
        var disabled = legacy.Apply(ChargeChannel.LegacyWmi, BatteryChargeMode.Maximum, 0, 0, applied.Current, default);
        if (!disabled.Success || disabled.Current is not { Enabled: false } ||
            !calls.SequenceEqual(new uint[] { 0x05000000 }))
            throw new Exception("Legacy CLEVO_GET charge disable sent thresholds or failed");
        var rejected = new BatteryChargeProtocol(() => false, () => null, () => null, () => null,
            _ => false, (_, _) => false, () => { }, hasLegacyWmiReader: () => true,
            readLegacyWmi: () => 1u | 70u << 8 | 80u << 16,
            talkLegacyWmi: packet => (packet >> 24) == 0x06 ? 118 : null, waitLegacyWmiUpdate: () => { });
        var failed = rejected.Apply(ChargeChannel.LegacyWmi, BatteryChargeMode.Custom, 60, 90, info, default);
        if (failed.Success || failed.Rollback == ChargeRollback.NotAttempted)
            throw new Exception("Rejected legacy CLEVO_GET enable was reported as applied");
        if (LegacyWmiRules.DecodeChargingStatus(2u | 70u << 8 | 80u << 16) is not null)
            throw new Exception("Legacy CLEVO_GET charging status accepted an invalid enabled byte");
        if (new BatteryChargeProtocol(() => false, () => null, () => null, () => null,
                _ => false, (_, _) => false, () => { }, hasLegacyWmiReader: () => false,
                readLegacyWmi: () => throw new Exception(), talkLegacyWmi: _ => throw new Exception(),
                waitLegacyWmiUpdate: () => { }).Probe(out _) != ChargeChannel.Unsupported)
            throw new Exception("Missing CLEVO_GET charge methods were not treated as unsupported");
    }

    private static void CheckDisabledRollback(byte[] template)
    {
        ChargeApplyResult Replay(bool missing, byte start, byte stop, bool delayed = false, bool sent = true)
        {
            var packet = template.ToArray();
            packet[0] = 0;
            packet[1] = missing ? (byte)0 : (byte)60;
            packet[2] = missing ? (byte)0 : (byte)90;
            int writes = 0, reads = 0;
            var protocol = new BatteryChargeProtocol(() => true, () =>
            {
                if (writes == 2)
                {
                    bool pending = delayed && reads++ == 0;
                    packet[1] = pending ? (byte)0 : start;
                    packet[2] = pending ? (byte)0 : stop;
                }
                return packet;
            }, () => throw new Exception(), () => throw new Exception(), request =>
            {
                // The first write changes the EC but reports a transport failure.
                writes++;
                if (writes == 1 && request is not [31, 1, 70, 80]) throw new Exception("Unexpected target");
                if (writes == 2 && (missing ? request is not [31, 0, 70, 100] : request is not [31, 0, 60, 90]))
                    throw new Exception("Unsafe disabled restore payload");
                Array.Copy(request, 1, packet, 0, 3);
                return writes == 2 && sent;
            }, (_, _) => throw new Exception(), () => { });
            var result = protocol.Apply(ChargeChannel.FlexiCharger, BatteryChargeMode.Recommended, 0, 0, null, default);
            if (result.Success || writes != 2) throw new Exception("Failed write did not trigger one rollback");
            return result;
        }

        if (Replay(false, 0, 0) is not
            {
                Rollback: ChargeRollback.StateOnly, RollbackVerified: false,
                Current: { Enabled: false, StartPercent: 0, StopPercent: 0 }
            })
            throw new Exception("A cleared 60/90 pair was reported as restored");
        if (Replay(false, 60, 90, delayed: true).Rollback != ChargeRollback.Complete)
            throw new Exception("An intermediate 0/0 hid the eventual full restore");
        if (Replay(true, 0, 0).Rollback != ChargeRollback.Complete ||
            Replay(true, 70, 100).Rollback != ChargeRollback.StateOnly)
            throw new Exception("The synthetic Maximum payload was mistaken for the original 0/0 snapshot");
        if (Replay(false, 60, 90, sent: false).Rollback != ChargeRollback.Failed)
            throw new Exception("An unacknowledged restore command was trusted");

        var disabled = template.ToArray();
        var maximum = new BatteryChargeProtocol(() => true, () => disabled, () => null, () => null,
            _ => { Array.Clear(disabled, 0, 3); return true; }, (_, _) => false, () => { });
        if (!maximum.Apply(ChargeChannel.FlexiCharger, BatteryChargeMode.Maximum, 0, 0, null, default).Success)
            throw new Exception("A normal disable must still accept omitted thresholds");
    }

    private static void CheckPreferences(ChargeApplyResult applied, ChargeApplyResult failed)
    {
        var settings = new AppSettings();
        bool Reject(Action<AppSettings> mutate) { mutate(settings); return false; }
        var unsaved = HardwareService.SaveChargePreference(applied, BatteryChargeMode.Custom, Reject);
        if (unsaved is not { Success: false, PreferenceNotSaved: true, RollbackVerified: null } ||
            unsaved.Current != applied.Current || settings.BatteryChargeMode != BatteryChargeMode.Custom ||
            settings.BatteryCustomStart != 60 || settings.BatteryCustomStop != 90)
            throw new Exception("Charge save failure lost the applied policy or reported success");
        if (HardwareService.SaveChargePreference(failed, BatteryChargeMode.Maximum, _ => throw new Exception()) != failed)
            throw new Exception("Hardware failure was masked by preference persistence");
    }

    private static void CheckPageRequests()
    {
        var page = new BatteryPageRequests();
        var old = page.RequestRefresh() ?? throw new Exception("Initial read blocked");
        page.Unload();
        if (!old.IsCancellationRequested || page.RequestRefresh() != null || page.RequestRefresh() != null ||
            page.CanPublish(old) || page.TryBeginWrite() != null)
            throw new Exception("A cancelled read could update the reloaded page or overlap another operation");
        var fresh = page.Finish(old) ?? throw new Exception("Busy reload lost its refresh");
        if (page.Finish(old) != null || page.CanPublish(old) || !page.CanPublish(fresh) ||
            page.Finish(fresh) != null || page.IsBusy || page.CanPublish(fresh))
            throw new Exception("Stale completion released a newer request or reloads were not coalesced");

        var write = page.TryBeginWrite() ?? throw new Exception("Write blocked after refresh");
        if (page.RequestRefresh() != null || !page.CanPublish(write))
            throw new Exception("Same-page refresh interrupted a write");
        page.Unload();
        if (page.RequestRefresh() != null || page.CanPublish(write) || !write.IsCancellationRequested)
            throw new Exception("Unloaded write could publish to a new page");
        var afterWrite = page.Finish(write) ?? throw new Exception("No read after cancelled write");
        if (!page.CanPublish(afterWrite) || page.RequestRefresh() != null || page.CanPublish(afterWrite))
            throw new Exception("A superseded read was allowed to publish");
        page.Unload();
        if (page.Finish(afterWrite) != null || page.IsBusy)
            throw new Exception("An unloaded page restarted a queued read");
    }
}
