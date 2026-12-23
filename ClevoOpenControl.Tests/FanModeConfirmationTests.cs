// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class FanModeConfirmationTests
{
    internal static void Run()
    {
        // The command returns before some ECs publish the new D7 bitmap. No transport is opened here.
        foreach (var previous in new[] { FanMode.Auto, FanMode.Max })
        {
            var sequence = new Queue<FanMode?>([previous, null, null, FanMode.Custom]);
            int sends = 0;
            var result = FanModeConfirmation.Request(FanMode.Custom, () => ++sends == 1,
                sequence.Dequeue, () => { }, _ => { }, out var last);
            Check(result == FanModeResult.Applied && last == FanMode.Custom && sends == 1, "A delayed mode caused a duplicate write");
        }

        int commands = 0, probes = 0, reads = 0, elapsed = 0;
        var delayed = FanModeConfirmation.Request(FanMode.Custom, () => ++commands == 1,
            () => ++reads == 3 ? FanMode.Custom : null, () => probes++, ms => elapsed += ms, out _);
        Check(delayed == FanModeResult.Applied && commands == 1 && probes == 1 && elapsed == 100, "Unknown first sample skipped verification");
        commands = probes = reads = elapsed = 0;
        var unknown = FanModeConfirmation.Request(FanMode.Custom, () => ++commands > 0,
            () => { reads++; return null; }, () => probes++, ms => elapsed += ms, out var live);
        Check(unknown == FanModeResult.Unconfirmed && live is null && commands == 1 && reads == 9 && elapsed == 400 && probes == 1,
            "An unavailable bitmap must neither confirm Custom nor keep sending requests");
        commands = reads = 0;
        var retry = FanModeConfirmation.Request(FanMode.Custom, () => ++commands <= 2,
            () => ++reads == 14 ? FanMode.Custom : FanMode.Auto, () => { }, _ => { }, out _);
        Check(retry == FanModeResult.Applied && commands == 2, "A delayed second response was ignored");
        commands = 0;
        var mismatch = FanModeConfirmation.Request(FanMode.Custom, () => ++commands > 0,
            () => FanMode.Max, () => { }, _ => { }, out live);
        Check(mismatch == FanModeResult.Rejected && commands == 2 && live == FanMode.Max, "A contradictory mode was accepted");
        Check(FanModeConfirmation.Request(FanMode.Auto, () => true, () => FanMode.Silent, () => { }, _ => { }, out _) == FanModeResult.Applied,
            "The Auto/Silent compatibility route was lost");
        Check(FanModeConfirmation.Request(FanMode.Max, () => true, () => null, () => { }, _ => { }, out _) == FanModeResult.Unconfirmed,
            "Unverified Max must remain eligible for the full-speed fallback");
        Check(FanModeConfirmation.Request(FanMode.Custom, () => false, () => throw new Exception("Read without a command"),
            () => { }, _ => { }, out _) == FanModeResult.Rejected, "Rejected command reported as accepted");
        int stores = 0;
        reads = 0;
        Check(FanModeConfirmation.Store(6, () => ++stores == 1, () => ++reads == 3 ? (byte)6 : null, _ => { }) && stores == 1 &&
            !FanModeConfirmation.Store(6, () => true, () => 1, _ => { }) &&
            !FanModeConfirmation.Store(6, () => false, () => null, _ => { }), "Mode preference readback was not verified");
        Check(FanRulesNative.ModeSlotValue((int)FanMode.Max) == 0 && FanRulesNative.ModeSlotValue((int)FanMode.Custom) == 6,
            "A saved Max/Custom slot was encoded incorrectly");
        const PowerMode profile = PowerMode.Performance;
        static FanHandback? Receipt(FanMode mode = FanMode.Auto, FanModeResult result = FanModeResult.Unconfirmed,
            int zeros = 1, int mask = 3, bool manual = false, bool pending = false) =>
            FanHandback.AfterSave(profile, mode, result, zeros, mask, 7, manual, pending);
        Check(Receipt(zeros: 0) is null && Receipt(mask: 0) is null && Receipt(manual: true) is null &&
            Receipt(pending: true) is null && Receipt(FanMode.Custom) is null && Receipt(result: FanModeResult.Rejected) is null &&
            Receipt(result: FanModeResult.SlotNotSaved) is null, "An unverified release became an Auto receipt");
        var receipt = Receipt()!;
        Check(receipt.Matches(profile, 3, 7, true, FanMode.Auto, 0) &&
            !receipt.Matches(PowerMode.Quiet, 3, 7, true, FanMode.Auto, 0) &&
            !receipt.Matches(profile, 1, 7, true, FanMode.Auto, 0) &&
            !receipt.Matches(profile, 3, 8, true, FanMode.Auto, 0) &&
            !receipt.Matches(profile, 3, 7, false, FanMode.Auto, 0) &&
            !receipt.Matches(profile, 3, 7, true, FanMode.Max, 0) &&
            !receipt.Matches(profile, 3, 7, true, FanMode.Auto, 6), "Stale Auto evidence survived a mode or owner change");
        static FanModeResult NeverRestore() => throw new InvalidOperationException("Unexpected fan rollback");
        foreach (var previous in new[] { FanMode.Auto, FanMode.Max })
        {
            Check(FanModeRules.CompleteCustomChange(FanModeResult.Unconfirmed, previous, false, NeverRestore) == FanModeResult.Unconfirmed &&
                FanModeRules.CompleteCustomChange(FanModeResult.CurveFailed, previous, true, NeverRestore) == FanModeResult.CurveFailed &&
                FanModeRules.CompleteCustomChange(FanModeResult.ActivationFailed, FanMode.Custom, false, NeverRestore) == FanModeResult.ActivationFailed,
                "An unverified or already-custom selection initiated rollback");
            int restores = 0;
            FanModeResult Restore() { restores++; return FanModeResult.Applied; }
            Check(FanModeRules.CompleteCustomChange(FanModeResult.CurveFailed, previous, false, Restore) == FanModeResult.CurveFailedRestored &&
                FanModeRules.CompleteCustomChange(FanModeResult.ActivationFailed, previous, false, Restore) == FanModeResult.ActivationFailedRestored &&
                restores == 2, "A confirmed rollback lost the original failure stage or was repeated");
            foreach (var outcome in new[] { FanModeResult.ProfileChanged, FanModeResult.RestorePending, FanModeResult.Unconfirmed })
            {
                var expected = outcome == FanModeResult.Unconfirmed ? FanModeResult.RollbackFailed : outcome;
                Check(FanModeRules.CompleteCustomChange(FanModeResult.CurveFailed, previous, false, () => outcome) == expected,
                    "Rollback was presented as successful without a confirmed restore");
            }
        }
        Check(AppEnvironment.IsSafeMode && DchuProtocol.LoadedPath is null, "Confirmation tests must stay offline");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
