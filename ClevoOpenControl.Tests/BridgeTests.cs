// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.SetupHelper;

namespace ClevoOpenControl.Tests;

internal static class BridgeTests
{
    internal static void Run()
    {
        const string first = ClevoHardware.AcpiBridgeId, second = ClevoHardware.AcpiBridge1Id;
        Check(BridgeInventory.FromInstances(null) is null, "Failed enumeration became an empty inventory");
        Check(BridgeInventory.FromInstances([@"ACPI\CLV00011\0", @"ACPI\OTHER\0", @"ROOT\CLV0001\0"]) is { Supported: false },
            "An unrelated device passed the setup gate");
        foreach (var ids in new string[][] { [first], [second], [first, second] })
        {
            var inventory = BridgeInventory.FromInstances(ids.SelectMany(id => new[] { id + @"\0", id.ToLowerInvariant() + @"\0" }))!;
            Check(inventory.Supported && inventory.DeviceIds.SequenceEqual(ids) && ids.All(id => inventory.Instances(id).Count == 1),
                "Only the live bridge IDs should reach setup");
            var caps = new HardwareCapabilities
            {
                IsClevoPlatform = true,
                HasDchu = true,
                AcpiDevices = ids.Select(id => new AcpiBridgeDevice { DeviceId = id, DriverVersion = "1.0", Status = "OK" }).ToList(),
            };
            var current = HardwareEnvironment.Evaluate(caps, null, null, null);
            Check(current.AcpiComplete && current.MissingAcpiIds.Count == 0, "A single-bridge model was rejected");
            Check(ComponentHealth.Evaluate(caps, false).Contains("Component.DchuService") == ids.Contains(second),
                "Only the second bridge needs CCDCHUService");
            caps.HasCcdchuService = ids.Contains(second);
            Check(!ComponentHealth.Evaluate(caps, false).Any(), "Healthy installed hardware reported missing");
            var baseline = new AppSettings { LastHardwareAcpi = ClevoHardware.BuildSignature([first, second]) };
            Check(ComponentHealth.Evaluate(caps, false, baseline).Contains("Component.AcpiBridge") == (ids.Length == 1),
                "An interrupted layout must not be reported as a native single-bridge installation");
            caps.AcpiDevices[0].Status = "Unknown";
            Check(ComponentHealth.Evaluate(caps, false).Contains("Component.AcpiBridge"), "An unreadable binding appeared healthy");
            var previous = ClevoHardware.BuildSignature([first, second]);
            var interrupted = HardwareEnvironment.Evaluate(caps, null, null, previous);
            Check(interrupted.AcpiComplete == (ids.Length == 2) && interrupted.MissingAcpiIds.Count == 2 - ids.Length,
                "An interrupted read changed the saved hardware layout");
            caps.BoardName = "New board";
            Check(HardwareEnvironment.Evaluate(caps, null, "Other board", previous).AcpiComplete,
                "A move to a single-bridge machine was blocked");
            caps.AcpiQueryFailed = true;
            Check(!HardwareEnvironment.Evaluate(caps, null, null, null).AcpiComplete, "Unknown hardware authorized migration");
        }
        Check(!HardwareEnvironment.Evaluate(new(), null, null, null).AcpiComplete, "No bridge authorized startup");
        Check(BridgeInventory.FromInstances([first + @"\A", first + @"\B"])!.Instances(first).Count == 2,
            "Ambiguous bindings were collapsed");
        CheckPackages();
    }

    private static void CheckPackages()
    {
        var pawn = DriverFamily.Pawn;
        const string pawnText = """
            [Version]
            DriverVer=01/10/2026,2.1.0.0
            ClassGuid={62f9c741-b25a-46ce-b54c-9bccce08b6f2}
            Provider="namazso"
            [Standard.NTamd64.10.0...17763]
            Device=Section,Root\PawnIO
            [Section.NT.Services]
            AddService=PawnIO,2,Service
            """;
        foreach (var family in new[] { DriverFamily.Bridge, DriverFamily.Bridge1, pawn })
        {
            string text;
            if (family == pawn) text = pawnText;
            else
            {
                using var reader = new StreamReader(typeof(BridgeTests).Assembly.GetManifestResourceStream(
                    Path.GetFileNameWithoutExtension(family.InfName) + ".inf")!);
                text = reader.ReadToEnd();
            }
            var expected = DriverPolicy.InfVersion(text);
            Check(expected is not null && DriverRetention.MatchInf(family, family.InfName, text) == expected,
                "Driver package not recognized: " + family.InfName);
            Check(DriverRetention.MatchInf(family, "unrelated.inf", text) is null &&
                DriverRetention.MatchInf(family, family.InfName, text + "\n[Other.NTamd64]\nAnother=Section,ROOT\\Other") is null,
                "Unrelated or shared driver package classified as removable");
            var active = new PublishedDriver(family, "oem7.inf", new Version(3, 0), "current", "Signer");
            var older = new PublishedDriver(family, "oem8.inf", expected!, "old", "Signer");
            if (family == DriverFamily.Bridge1) active = active with { Version = new Version(8, 0) };
            var unsafePackages = new[] { active, older with { Version = DriverPolicy.Normalize(active.Version) },
                older with { Version = new Version(9, 0) }, older with { Signer = "Other" }, older with { StorePath = "current" },
                older with { PublishedName = "OEM7.INF" }, older with { PublishedName = @"..\oem4.inf" },
                older with { Family = family == pawn ? DriverFamily.Bridge : pawn } };
            Check(!unsafePackages.Any(p => DriverRetention.Eligible(active, p)), "Misidentified active, newer or unrelated package");
            var removed = new List<PublishedDriver>();
            bool Remove(PublishedDriver package) { removed.Add(package); return true; }
            Check(DriverRetention.Prune(active, [.. unsafePackages, older, older], () => active, p => p, _ => false, Remove) &&
                removed.SequenceEqual([older]), "Only strictly older matching packages should be removed");
            removed.Clear();
            Check(!DriverRetention.Prune(active, [older], () => null, p => p, _ => false, Remove) &&
                !DriverRetention.Prune(active, [older], () => active, _ => active, _ => false, Remove) &&
                !DriverRetention.Prune(active, [older], () => active, p => p, _ => true, Remove) && removed.Count == 0,
                "Changed binding, replaced INF or service in use did not veto cleanup");
            Check(!DriverRetention.Prune(active, [older], () => active, p => p, _ => false, _ => false),
                "A driver store refusal was silently ignored");
        }
        Check(DriverRetention.MatchInf(pawn, pawn.InfName, pawnText.Replace("namazso", "another")) is null,
            "Unrelated PawnIO variant accepted");
        var registration = new PawnState(new Version(2, 1), true, true, true);
        var live = new BridgeBinding(true, true, new Version(2, 3), "oem12.inf");
        var bundle = new Version(2, 2);
        var absent = new BridgeBinding(false, true, null, null);
        Check(DriverPolicy.Pawn(true, bundle, DriverPolicy.ResolvePawn(absent, registration)) == DriverAction.Skip &&
            DriverPolicy.Pawn(true, bundle, DriverPolicy.ResolvePawn(absent, new(bundle, false, false, true))) == DriverAction.Install &&
            DriverPolicy.Pawn(true, bundle, DriverPolicy.ResolvePawn(default, new(null, false, false, true))) == DriverAction.Review,
            "Uninstall metadata was treated as proof of a missing or outdated device");
        Check(DriverPolicy.Pawn(true, bundle, DriverPolicy.ResolvePawn(live, registration)) == DriverAction.Skip &&
            DriverPolicy.Pawn(true, bundle, DriverPolicy.ResolvePawn(live with { Version = new Version(2, 1) },
                registration with { Version = new Version(2, 4) })) == DriverAction.Update,
            "Uninstall metadata overrode the bound PawnIO version");
    }

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }
}
