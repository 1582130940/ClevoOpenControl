// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

// Permission for the independent C1 channel only. Never persisted, and never a substitute
// for the live Custom bitmap required by the firmware table writer.
internal sealed record SoftwareFanSession(PowerMode Power, FanLayout Layout, int Generation)
{
    internal static bool IsZeroReport(byte[]? info, int mask) => info is { Length: >= 51 } &&
        info[14] == 0 && mask != 0 && CapabilityRules.PhysicalSlots(true, info[12], info[50]) == mask;

    internal static SoftwareFanSession? Start(FanMode requested, FanModeResult result, int zeroReports,
        PowerMode power, FanLayout layout, int generation) =>
        requested == FanMode.Custom && result == FanModeResult.Unconfirmed && layout.CanSchedule &&
        zeroReports == FanModeConfirmation.PollCount ? new(power, layout, generation) : null;

    internal bool Matches(PowerMode power, FanLayout layout, int generation, byte[]? info, byte? selection, byte? slot) =>
        power == Power && layout == Layout && generation == Generation && IsZeroReport(info, Layout.ManualMask) &&
        selection == (byte)FanMode.Custom && slot == FanRulesNative.ModeSlotValue((int)FanMode.Custom);
}

internal enum DutyReport { Unavailable, Mismatch, Matched }

internal static class FanDutyFeedback
{
    internal static bool AtFullDuty(int mask, FanStatus sample) => mask is > 0 and <= 15 &&
        (sample.ReportedMask & mask) == mask && FanLayout.Slots(mask).All(i => sample.GetDuty(i) == 100);

    internal static bool Matches(int mask, IReadOnlyList<int> duties, FanStatus? status)
    {
        if (status is null || mask is <= 0 or > 15 || (status.ReportedMask & mask) != mask) return false;
        int i = 0;
        foreach (int slot in FanLayout.Slots(mask))
        {
            if (i >= duties.Count || duties[i] is < FanCurve.MinDutyPercent or > 100) return false;
            int target = duties[i++];
            if (Math.Abs(status.GetDuty(slot) - target) > (target == 100 ? 0 : 1)) return false;
        }
        return i == duties.Count;
    }

    // Allow an EC update cycle. A mode command can land after the first full-speed packet.
    // Only Max may repeat a write, once, with fresh evidence and the same owner.
    internal static DutyReport Verify(int mask, int[] duties, Func<FanStatus?> read, Action<int> wait,
        Func<bool>? repeatMax, out FanStatus? last)
    {
        last = null;
        for (int i = 0; i < 5; i++)
        {
            wait(i < 2 ? 120 : 200);
            var sample = read();
            if (sample is null || mask is <= 0 or > 15 || (sample.ReportedMask & mask) != mask) continue;
            last = sample;
            if (Matches(mask, duties, sample)) return DutyReport.Matched;
            if (i == 2 && repeatMax is not null && duties.All(d => d == 100) && !repeatMax())
                return DutyReport.Mismatch;
        }
        return last is null ? DutyReport.Unavailable : DutyReport.Mismatch;
    }
}
