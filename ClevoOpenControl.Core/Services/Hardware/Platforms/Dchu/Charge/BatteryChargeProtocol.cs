// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

internal enum ChargeChannel
{
    Unknown,
    Unsupported,
    FlexiCharger,
    Legacy119,
    Legacy17,
    LegacyWmi,
}

public enum ChargeRollback
{
    NotAttempted,
    Failed,
    StateOnly,
    Complete,
}

/// <summary>Current is the last live read, including when only saving the preference failed.</summary>
public readonly record struct ChargeApplyResult(bool Success, ChargeModeInfo? Current,
    ChargeRollback Rollback = ChargeRollback.NotAttempted, bool PreferenceNotSaved = false)
{
    public bool? RollbackVerified => Rollback == ChargeRollback.NotAttempted ? null : Rollback == ChargeRollback.Complete;
}

/// <summary>
/// Channel selection is a read-only startup operation. A transaction never probes for a different
/// reader, even when a write times out. The narrow transport boundary also allows replaying EC replies.
/// </summary>
internal sealed class BatteryChargeProtocol(
    Func<bool> hasPackageChannel,
    Func<byte[]?> read30,
    Func<int?> read119,
    Func<byte[]?> read17,
    Func<byte[], bool> write31,
    Func<int, uint, bool> write118,
    Action waitForUpdate,
    Func<bool>? hasLegacyWmiReader = null,
    Func<uint?>? readLegacyWmi = null,
    Func<uint, uint?>? talkLegacyWmi = null,
    Action? waitLegacyWmiUpdate = null)
{
    private static readonly int[] LegacyStarts = [40, 50, 60, 70, 80, 90, 95];
    private static readonly int[] LegacyStops = [50, 60, 70, 80, 90, 100];

    internal ChargeChannel Probe(out ChargeModeInfo? info)
    {
        info = null;
        if (hasPackageChannel())
        {
            var first = ReadModern(out info);
            if (first == ChargeChannel.FlexiCharger) return first;
            waitForUpdate();
            var second = ReadModern(out info);
            if (second == ChargeChannel.FlexiCharger) return second;
            // An I/O error or malformed response is not evidence that package 30 is unsupported.
            if (first != ChargeChannel.Unsupported || second != ChargeChannel.Unsupported)
                return ChargeChannel.Unknown;
        }

        int? packed = read119();
        info = Decode119(packed);
        if (info is not null) return ChargeChannel.Legacy119;

        var buffer = read17();
        info = Decode17(buffer);
        if (info is not null) return ChargeChannel.Legacy17;
        if (hasLegacyWmiReader is not null)
        {
            if (!hasLegacyWmiReader()) return ChargeChannel.Unsupported;
            uint? raw = readLegacyWmi?.Invoke();
            info = LegacyWmiRules.DecodeChargingStatus(raw);
            if (info is not null) return ChargeChannel.LegacyWmi;
            return raw == 0 ? ChargeChannel.Unsupported : ChargeChannel.Unknown;
        }
        return packed == 0 && buffer is { Length: >= 210 } && buffer[208] == 0 && buffer[209] == 0
            ? ChargeChannel.Unsupported : ChargeChannel.Unknown;
    }

    private ChargeChannel ReadModern(out ChargeModeInfo? info)
    {
        info = null;
        var packet = read30();
        if (packet is not { Length: >= 48 }) return ChargeChannel.Unknown;
        if (packet.All(b => b == 0)) return ChargeChannel.Unsupported;
        return BatteryRulesNative.TryDecodeChargeMode(packet, out info)
            ? ChargeChannel.FlexiCharger : ChargeChannel.Unknown;
    }

    private static ChargeModeInfo? Decode119(int? packed)
    {
        if (packed is not int value || (value & 0xFF000000) != 0 || (value & 0xFF) > 1) return null;
        int start = (value >> 8) & 0xFF;
        int stop = (value >> 16) & 0xFF;
        // This also rejects a zero payload / command echo without a populated result, even when disabled.
        if (start < 1 || start >= stop || stop > 100) return null;
        return new ChargeModeInfo
        {
            IsLegacy = true,
            Enabled = (value & 1) != 0,
            StartPercent = start,
            StopPercent = stop,
            AllowedStarts = LegacyStarts.Append(start).Distinct().Order().ToArray(),
            AllowedStops = LegacyStops.Append(stop).Distinct().Order().ToArray(),
        };
    }

    private static ChargeModeInfo? Decode17(byte[]? buffer)
    {
        if (buffer is not { Length: >= 210 }) return null;
        int start = buffer[209], stop = buffer[208];
        if (start >= stop || !LegacyStarts.Contains(start) || !LegacyStops.Contains(stop)) return null;
        // No enabled bit: even 95/100 is just a threshold pair, not proof of a disabled limiter.
        return new ChargeModeInfo { IsLegacy = true, IsReadOnly = true, StartPercent = start, StopPercent = stop };
    }

    internal ChargeModeInfo? Read(ChargeChannel channel)
    {
        switch (channel)
        {
            case ChargeChannel.FlexiCharger:
                ReadModern(out var info);
                return info;
            case ChargeChannel.Legacy119: return Decode119(read119());
            case ChargeChannel.Legacy17: return Decode17(read17());
            case ChargeChannel.LegacyWmi:
                return LegacyWmiRules.DecodeChargingStatus(readLegacyWmi?.Invoke());
            default: return null;
        }
    }

    private static ChargePolicyResult? Select(ChargeModeInfo live, ChargeModeInfo? displayed,
        BatteryChargeMode mode, int start, int stop)
    {
        // The UI supplies an optimistic concurrency check, never the rollback source or write authority.
        if (live.IsReadOnly || (displayed is not null &&
            (displayed.IsReadOnly || displayed.IsLegacy != live.IsLegacy || displayed.Enabled != live.Enabled ||
             displayed.StartPercent != live.StartPercent || displayed.StopPercent != live.StopPercent ||
             !live.AllowedStarts.SequenceEqual(displayed.AllowedStarts) ||
             !live.AllowedStops.SequenceEqual(displayed.AllowedStops)))) return null;
        var policy = BatteryRulesNative.SelectChargePolicy(mode, start, stop, live.AllowedStarts, live.AllowedStops);
        return policy.Status == BatteryRulesNative.PolicyOk ? policy : null;
    }

    internal ChargeApplyResult Apply(ChargeChannel channel, BatteryChargeMode mode, int start, int stop,
        ChargeModeInfo? displayed, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested ||
            channel is not (ChargeChannel.FlexiCharger or ChargeChannel.Legacy119 or ChargeChannel.LegacyWmi))
            return new(false, null);
        if (channel == ChargeChannel.Legacy119 && hasPackageChannel() && ReadModern(out _) != ChargeChannel.Unsupported)
            return new(false, null);

        var before = Read(channel);
        if (before is null) return new(false, null);
        var target = Select(before, displayed, mode, start, stop);
        if (target is null) return new(false, before);

        // A disabled FlexiCharger may omit its thresholds. Use the validated Maximum payload to
        // restore that mode; 0/0 must never reach package 31.
        if (!BatteryRulesNative.TryGetRestorePolicy(before, out byte oldFlag, out byte oldStart, out byte oldStop))
        {
            if (channel != ChargeChannel.FlexiCharger || before.Enabled || before.StartPercent != 0 || before.StopPercent != 0)
                return new(false, before);
            var maximum = Select(before, null, BatteryChargeMode.Maximum, 0, 0);
            if (maximum is null) return new(false, before);
            oldFlag = 0;
            oldStart = (byte)maximum.Start;
            oldStop = (byte)maximum.Stop;
        }

        // Once the first command is issued, finish verification/rollback even if the page unloads.
        if (cancellationToken.IsCancellationRequested) return new(false, before);
        if (Write(channel, target.Enabled != 0, target.Start, target.Stop, restoring: false) &&
            Verify(channel, target.Enabled != 0, target.Start, target.Stop, restoring: false, out var accepted))
            return new(true, accepted);

        // A failed command may already have changed the EC, including 118/6 succeeding before 118/5 fails.
        bool sent = Write(channel, oldFlag != 0, oldStart, oldStop, restoring: true);
        // The safe Maximum payload for a missing pair is not the original snapshot. Give firmware
        // the full retry window to publish the original pair before reporting only the switch.
        bool restored = Verify(channel, before.Enabled, before.StartPercent, before.StopPercent, restoring: true, out var current);
        var rollback = !sent ? ChargeRollback.Failed
            : restored ? ChargeRollback.Complete
            : channel == ChargeChannel.FlexiCharger && !before.Enabled && current is { Enabled: false }
                ? ChargeRollback.StateOnly : ChargeRollback.Failed;
        return new(false, current, rollback);
    }

    private bool Write(ChargeChannel channel, bool enabled, int start, int stop, bool restoring)
    {
        if (channel == ChargeChannel.FlexiCharger)
            return write31([31, enabled ? (byte)1 : (byte)0, (byte)start, (byte)stop]);
        if (channel == ChargeChannel.LegacyWmi)
        {
            if (talkLegacyWmi is null) return false;
            // TalkECTime 0x05 alone disables protection; rollback also restores overwritten thresholds.
            bool legacyThresholds = (!enabled && !restoring) ||
                talkLegacyWmi(LegacyWmiRules.ChargeThresholdPacket(start, stop)) == LegacyWmiRules.ChargeReplyOk;
            if (enabled && !legacyThresholds) return false;
            return talkLegacyWmi(LegacyWmiRules.ChargeEnablePacket(enabled)) == LegacyWmiRules.ChargeReplyOk && legacyThresholds;
        }
        if (channel != ChargeChannel.Legacy119) return false;
        // 118/5 alone disables protection. Rollback must also put back any overwritten thresholds.
        bool thresholds = (!enabled && !restoring) || write118(6, (uint)(start | (stop << 8)));
        if (enabled && !thresholds) return false;
        return write118(5, enabled ? 1u : 0u) && thresholds;
    }

    private bool Verify(ChargeChannel channel, bool enabled, int start, int stop, bool restoring,
        out ChargeModeInfo? current)
    {
        current = null;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (attempt != 0)
            {
                if (channel == ChargeChannel.LegacyWmi) (waitLegacyWmiUpdate ?? waitForUpdate)();
                else waitForUpdate();
            }
            current = Read(channel);
            if (current is null || current.Enabled != enabled) continue;
            // 118/5 and TalkECTime 0x05 do not set thresholds; require a real disabled flag.
            if (!enabled && channel is ChargeChannel.Legacy119 or ChargeChannel.LegacyWmi && !restoring) return true;
            if (!restoring && !enabled && channel == ChargeChannel.FlexiCharger && current.StartPercent == 0 && current.StopPercent == 0)
                return true;
            if (BatteryRulesNative.VerifyPolicy(enabled, start, stop, current.Enabled, current.StartPercent, current.StopPercent))
                return true;
        }
        return false;
    }

    internal static ChargeModeInfo MockSnapshot(ChargeModeInfo mock) => new()
    {
        Enabled = mock.Enabled,
        StartPercent = mock.StartPercent,
        StopPercent = mock.StopPercent,
        AllowedStarts = mock.AllowedStarts.ToArray(),
        AllowedStops = mock.AllowedStops.ToArray(),
    };

    internal static ChargeApplyResult ApplyMock(ChargeModeInfo mock, BatteryChargeMode mode, int start, int stop,
        ChargeModeInfo? displayed)
    {
        var target = Select(mock, displayed, mode, start, stop);
        if (target is null) return new(false, MockSnapshot(mock));
        mock.Enabled = target.Enabled != 0;
        mock.StartPercent = target.Start;
        mock.StopPercent = target.Stop;
        return new(true, MockSnapshot(mock));
    }
}
