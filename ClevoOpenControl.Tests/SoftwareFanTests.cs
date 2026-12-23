// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class SoftwareFanTests
{
    internal static void Run()
    {
        Check(AppEnvironment.IsSafeMode, "Only run against simulated packets");
        const PowerMode power = PowerMode.Performance;
        var layout = new FanLayout(new() { HasFanControl = true, FanChannelMask = 3, FanCurveChannelMask = 3, FanCurvePointCount = 10 });
        var packet = new byte[256];
        Check(!SoftwareFanSession.IsZeroReport(null, 3) && !SoftwareFanSession.IsZeroReport(packet, 3),
            "An empty or unreadable packet cannot identify controllable fans");
        packet[12] = 2;
        packet[50] = 3;
        int zeros = 0;
        var result = FanModeConfirmation.Request(FanMode.Custom, () => true, () =>
        {
            if (SoftwareFanSession.IsZeroReport(packet, 3)) zeros++;
            return null;
        }, () => { }, _ => { }, out _);
        var session = SoftwareFanSession.Start(FanMode.Custom, result, zeros, power, layout, 7)
            ?? throw new Exception("All valid zero reports after an explicit request should offer software control");
        Check(session.Matches(power, layout, 7, packet, 6, 6) && !session.Matches(power, layout, 7, null, 6, 6) &&
            !session.Matches(PowerMode.Quiet, layout, 7, packet, 6, 6) && !session.Matches(power, layout, 8, packet, 6, 6) &&
            !session.Matches(power, layout, 7, packet, 6, 0) && !session.Matches(power, layout, 7, packet, 0, 6) &&
            !session.Matches(power, default, 7, packet, 6, 6), "An obsolete session survived a profile, mode, channel or ownership change");
        foreach (byte bits in new byte[] { 1, 2, 4, 6, 8, 16, 255 })
        {
            packet[14] = bits;
            Check(!session.Matches(power, layout, 7, packet, 6, 6), "Nonzero mode bits became permission for the fallback");
        }
        packet[14] = 0;
        packet[50] = 5;
        Check(!session.Matches(power, layout, 7, packet, 6, 6), "A changed physical slot was ignored");
        Check(SoftwareFanSession.Start(FanMode.Custom, result, zeros - 1, power, layout, 7) is null &&
            SoftwareFanSession.Start(FanMode.Custom, FanModeResult.Rejected, zeros, power, layout, 7) is null &&
            SoftwareFanSession.Start(FanMode.Max, result, zeros, power, layout, 7) is null &&
            SoftwareFanSession.Start(FanMode.Custom, result, zeros, power, default, 7) is null,
            "Incomplete data or another mode enabled the compatibility path");

        var oneFan = new FanStatus { ReportedMask = 3, Fan1Duty = 100, Fan2Duty = 40, Fan2Rpm = 5800 };
        var both = new FanStatus { ReportedMask = 3, Fan1Duty = 100, Fan2Duty = 100 };
        using var hardware = new HardwareService(new SettingsService());
        Check(hardware.IsCurrentFanSample(both) && !hardware.IsCurrentFanSample(new() { Generation = -1 }) &&
            !hardware.IsCurrentFanSample(null), "Stale fan samples survived a control change");
        Check(FanDutyFeedback.AtFullDuty(3, both) && !FanDutyFeedback.AtFullDuty(3, oneFan) &&
            !FanDutyFeedback.AtFullDuty(7, both) && !FanDutyFeedback.AtFullDuty(0, both), "Invalid late full-duty feedback");
        int reads = 0, repeats = 0;
        Check(FanDutyFeedback.Verify(3, [100, 100], () => ++reads < 4 ? oneFan : both, _ => { },
            () => ++repeats == 1, out _) == DutyReport.Matched && repeats == 1 && reads == 4, "A late full-duty report was ignored");
        reads = repeats = 0;
        Check(FanDutyFeedback.Verify(3, [100, 100], () => { reads++; return oneFan; }, _ => { },
            () => ++repeats == 1, out _) == DutyReport.Mismatch && repeats == 1 && reads == 5, "Partial feedback, high RPM or a write alone proved full duty");
        static bool NoWrite() => throw new Exception("Feedback must not trigger a blind write");
        Check(FanDutyFeedback.Verify(3, [100, 100], () => null, _ => { }, NoWrite, out _) == DutyReport.Unavailable &&
            FanDutyFeedback.Verify(3, [30, 60], () => oneFan, _ => { }, NoWrite, out _) == DutyReport.Mismatch,
            "Unverified duty accepted");
        reads = 0;
        Check(FanDutyFeedback.Verify(3, [100, 100], () => ++reads == 1 ? oneFan : null, _ => { }, NoWrite, out _) == DutyReport.Mismatch,
            "Missing later samples must not erase a known mismatch");
        var sparse = new FanStatus { ReportedMask = 9, Fan1Duty = 30, Fan2Duty = 70, Fan4Duty = 69 };
        Check(FanDutyFeedback.Matches(9, [30, 70], sparse) && !FanDutyFeedback.Matches(3, [30, 70], sparse) &&
            !FanDutyFeedback.Matches(9, [30], sparse) && !FanDutyFeedback.Matches(9, [30, 70, 80], sparse),
            "The physical mask and duty array must agree exactly");
        Check(FanModeRules.SelectionPending(power, FanMode.Max, true, false, false, null) &&
            !FanModeRules.SelectionPending(power, FanMode.Max, false, false, false, null) &&
            FanModeRules.SelectionPending(power, FanMode.Custom, true, true, false, null) &&
            FanModeRules.SelectionPending(power, FanMode.Auto, true, false, false, null) &&
            !FanModeRules.SelectionPending(power, FanMode.Auto, true, true, false, null),
            "A cached choice was not selectable again, or a successful handback required another click");
        static bool NeverActivate(bool _) => throw new Exception("Stale or disabled control started a schedule");
        int checks = 0;
        Check(FanModeRules.ApplyCustomOutput(true, true, true, () => true, NoWrite, fallback => fallback) == FanModeResult.SoftwareControl &&
            FanModeRules.ApplyCustomOutput(true, true, false, () => true, NoWrite, NeverActivate) == FanModeResult.Unconfirmed &&
            FanModeRules.ApplyCustomOutput(true, true, true, () => true, NoWrite, _ => false) == FanModeResult.ActivationFailed &&
            FanModeRules.ApplyCustomOutput(true, true, true, () => ++checks == 1, NoWrite, NeverActivate) == FanModeResult.ProfileChanged,
            "The zero-report path wrote a table, ignored a profile change or lost the first duty result");
        checks = 0;
        Check(FanModeRules.ApplyCustomOutput(false, true, true, () => true, () => false, NeverActivate) == FanModeResult.CurveFailed &&
            FanModeRules.ApplyCustomOutput(false, true, true, () => ++checks == 1, () => true, NeverActivate) == FanModeResult.ProfileChanged &&
            FanModeRules.ApplyCustomOutput(false, true, true, () => true, () => true, fallback => !fallback) == FanModeResult.Applied &&
            FanModeRules.ApplyCustomOutput(false, false, true, () => true, NoWrite, fallback => !fallback) == FanModeResult.Applied,
            "A confirmed EC mode bypassed curve verification or lost software-only support");
        Check(DchuProtocol.LoadedPath is null, "Fan tests opened a hardware transport");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
