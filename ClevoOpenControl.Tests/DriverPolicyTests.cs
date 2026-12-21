// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using ClevoOpenControl.SetupHelper;

namespace ClevoOpenControl.Tests;

internal static class DriverPolicyTests
{
    internal static void Run()
    {
        var pawn = new Version(2, 2, 0, 0);
        var missing = new PawnState(null, false, false, true);
        Check(DriverPolicy.Pawn(false, pawn, missing) == DriverAction.Skip, "No matching CPU module");
        Check(DriverPolicy.Pawn(true, pawn, missing) == DriverAction.Install, "Missing PawnIO not installed");
        foreach (string value in new[] { "2.2", "2.2.0", "2.2.0.0", "2.3.0" })
            Check(DriverPolicy.Pawn(true, pawn, new(Version.Parse(value), true, true, true)) == DriverAction.Skip,
                $"Reinstall or downgrade of shared PawnIO {value}");
        Check(DriverPolicy.Pawn(true, pawn, new(new Version(2, 1), true, true, true)) == DriverAction.Update,
            "Confirmed older driver not updated");
        Check(DriverPolicy.Pawn(true, pawn, new(null, true, false, true)) == DriverAction.Skip &&
            DriverPolicy.Pawn(true, pawn, new(null, true, null, false)) == DriverAction.Skip,
            "Working endpoint requires no uninstall entry");
        foreach (var state in new[] { missing with { DeviceOpen = null }, missing with { ServicePresent = true },
            missing with { RecordsKnown = false }, missing with { ServicePresent = null }, missing with { Version = pawn } })
            Check(DriverPolicy.Pawn(true, pawn, state) == DriverAction.Review, "Unknown or broken driver reported missing or ready");

        var shared = new PawnState(null, true, true, false);
        Check(DriverPolicy.Pawn(true, pawn, shared with { Version = new Version(2, 1) }) == DriverAction.Skip,
            "Conflicting version information must not force a shared driver upgrade");
        int attempts = 0;
        Check(DriverPolicy.VerifyPawn(pawn, () => ++attempts == 2 ? shared : missing, () => { }) == shared && attempts == 2,
            "A delayed device was not rechecked");
        Check(DriverPolicy.VerifyPawn(pawn, () => missing with { Version = pawn }, () => { }) is null,
            "Installer exit or an uninstall record alone cannot prove device access");

        var first = CheckInf("AcpiBridge", @"ACPI\CLV0001", "1.0.0.9");
        var second = CheckInf("AcpiBridge1", @"ACPI\CLV0002", "7.0.67.0");
        Check(!DriverPolicy.DeclaresDevice("; ignored, ACPI\\CLV0002\nDevice=Name,ACPI\\CLV00021", @"ACPI\CLV0002") &&
            DriverPolicy.InfVersion("; DriverVer=01/01/2026,1.0.0.0") is null, "Comment or partial hardware ID accepted");
        var current = new BridgeBinding(true, true, first, "oem17.inf");
        var unbound = new BridgeBinding(true, true, null, null);
        var modern = new BridgeBinding(true, true, second, "oem23.inf");
        Check(DriverPolicy.Bridge(first, current, true) == DriverAction.Skip &&
            DriverPolicy.Bridge(second, unbound, false) == DriverAction.Install, "Missing CLV0002 must not reinstall CLV0001");
        Check(DriverPolicy.Bridge(second, modern with { Version = new Version(7, 0, 67) }, true) == DriverAction.Skip &&
            DriverPolicy.Bridge(second, modern with { Version = new Version(7, 0, 66) }, true) == DriverAction.Update &&
            DriverPolicy.Bridge(second, modern, false) == DriverAction.Review &&
            DriverPolicy.Bridge(second, modern, false, repairService: true) == DriverAction.Repair &&
            DriverPolicy.Bridge(second, modern with { Version = new Version(8, 0) }, false, repairService: true) == DriverAction.Review,
            "Incorrect same-version service repair or downgrade");
        foreach (var state in new[] { default, unbound with { Known = false }, current with { Present = false },
            current with { Version = null }, current with { InfName = null } })
            Check(DriverPolicy.Bridge(first, state, true) == DriverAction.Review, "Ambiguous binding authorized installation");
        int waits = 0;
        Check(!DriverPolicy.VerifyBridge(second, () => current, () => true, () => waits++) && waits == 4,
            "A successful process exit cannot establish a new binding");
        Check(!DriverPolicy.VerifyBridge(second, () => modern, () => false, () => { }), "Missing service reported installed");
        int reads = 0;
        Check(DriverPolicy.VerifyBridge(second, () => ++reads == 3 ? modern : unbound, () => true, () => { }) && reads == 3,
            "Delayed PnP binding not recognized");
    }

    private static Version CheckInf(string name, string id, string version)
    {
        using var reader = new StreamReader(typeof(DriverPolicyTests).Assembly.GetManifestResourceStream(name + ".inf")!);
        var text = reader.ReadToEnd();
        var expected = Version.Parse(version);
        Check(DriverPolicy.DeclaresDevice(text, id) && DriverPolicy.InfVersion(text) == expected,
            $"Unable to read original {name} metadata");
        return expected;
    }

    private static void Check(bool value, string reason)
    {
        if (!value) throw new Exception(reason);
    }
}
