// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Xml.Linq;
using System.Text.Json.Nodes;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class FanProfileTests
{
    private const PowerMode Mode = PowerMode.Performance;
    private static HardwareCapabilities Profile(bool legacy = false, bool software = false) => new()
    {
        IsClevoPlatform = true,
        HasDchu = true,
        HasFanControl = true,
        CanMigrateHardwareSettings = true,
        HasLegacyFanTable = legacy,
        FanChannelMask = 5,
        FanCurveChannelMask = software ? 0 : 5,
        FanCurvePointCount = software ? 0 : legacy ? 4 : 10,
    };

    internal static void Run()
    {
        ImportedProfiles();
        var layout = new FanLayout(Profile());
        var initial = new AppSettings();
        Check(initial.SnapshotFanCurves(Mode, layout).Count == 2, "Fresh installation lost its template");
        foreach (string json in new[] { "null", "{}", "{\"CustomFanCurvesByMode\":null}",
            "{\"CustomFanCurvesByMode\":{\"Performance\":null}}" })
            Check(SettingsService.ParseProfile(json).MissingFanCurves(Mode, layout) == 5, "Absent profile became defaults");

        var settings = new SettingsService();
        string jsonText = "";
        Check(settings.TryCommit(s =>
        {
            s.GetFanCurve(Mode, 0).Points[3].Duty = 42;
            s.GetFanCurve(PowerMode.Quiet, 2).Points[3].Duty = 49;
            return true;
        }, text => jsonText = text), "Fixture did not serialize");
        var entry = JsonNode.Parse(jsonText)!;
        var slots = entry["CustomFanCurvesByMode"]!["Performance"]!.AsObject();
        foreach (var corrupt in new Action<JsonObject>[]
        {
            s => s.Remove("2"), s => s["2"] = null, s => s["2"] = new JsonObject(),
            s => s["2"] = "invalid", s => s["2"]!["Points"]![3]!["Duty"] = "invalid",
            s => s["2"]!["Points"] = null, s => s["2"]!["Points"]!.AsArray().RemoveAt(2),
            s => s["2"]!["Points"]![2] = null, s => s["2"]!["Points"]![1]!.AsObject().Remove("Duty"),
            s => s["2"]!["Points"]![2]!["Temperature"] = 0, s => s["2"]!["Points"]![2]!["Duty"] = 101,
        })
        {
            var profile = entry.DeepClone();
            corrupt(profile["CustomFanCurvesByMode"]!["Performance"]!.AsObject());
            var damaged = SettingsService.ParseProfile(profile.ToJsonString());
            Check(damaged.MissingFanCurves(Mode, layout) == 4 && damaged.SnapshotFanCurves(Mode, layout).Count == 0,
                "A damaged GPU2 profile reached automatic replay");
            Check(damaged.SnapshotFanCurves(PowerMode.Quiet, layout)[2].Points[3].Duty == 49,
                "A bad profile blocked another power mode");
        }

        slots.Remove("2");
        var sparse = SettingsService.ParseProfile(entry.ToJsonString());
        Check(settings.Replace(sparse, _ => { }), "Failed to load sparse profile");
        Check(settings.TryCommit(s => { s.CloseToTray = false; return true; }, data => jsonText = data), "Unrelated save");
        var reloaded = SettingsService.ParseProfile(jsonText);
        HardwareConfigMigrator.Migrate(reloaded, Profile(), false, true);
        Check(!reloaded.GetFanCurves(Mode).ContainsKey(2) && reloaded.MissingFanCurves(Mode, layout) == 4 &&
            FanSchedulerRules.Create(layout, reloaded.SnapshotFanCurves(Mode, layout), null) is null,
            "Save, migration or activation silently filled a missing channel");
        var firmware = new Dictionary<int, FanCurve> { [0] = new() };
        Check(!reloaded.RepairFanCurves(Mode, layout, 4, firmware), "Partial read accepted");
        firmware[2] = new FanCurve();
        firmware[2].Points[3].Duty = 47;
        Check(!reloaded.RepairFanCurves(Mode, layout, 5, firmware), "A stale recovery changed unrelated slots");
        Check(!settings.TryCommit(s => s.RepairFanCurves(Mode, layout, 4, firmware),
            _ => throw new IOException("Disk full")) && settings.Current.MissingFanCurves(Mode, layout) == 4,
            "Failed recovery persisted a new curve");
        Check(reloaded.RepairFanCurves(Mode, layout, 4, firmware) && reloaded.GetFanCurve(Mode, 0).Points[3].Duty == 42 &&
            reloaded.GetFanCurve(PowerMode.Quiet, 2).Points[3].Duty == 49 && reloaded.MissingFanCurves(Mode, layout) == 0,
            "Recovery modified a healthy slot or another mode");
        Check(FanSchedulerRules.Create(layout, reloaded.SnapshotFanCurves(Mode, layout), null) is not null,
            "A repaired profile could not be activated");

        var newSlot = new AppSettings { LastHardwareCapabilitySignature = "v=2;fanMask=1" };
        newSlot.GetFanCurve(PowerMode.Quiet, 2).Points[3].Duty = 48;
        HardwareConfigMigrator.Migrate(newSlot, Profile(), false, true);
        Check(newSlot.MissingFanCurves(Mode, layout) == 4 && newSlot.MissingFanCurves(PowerMode.Quiet, layout) == 0,
            "A new physical fan inherited a never-used placeholder or lost an actual edit");
        var archived = new AppSettings { LastHardwareCapabilitySignature = "v=2;fanMask=5" };
        archived.GetFanCurve(Mode, 2).Points[3].Duty = 51;
        var smaller = Profile();
        smaller.FanChannelMask = smaller.FanCurveChannelMask = 1;
        HardwareConfigMigrator.Migrate(archived, smaller, false, true);
        archived.LastHardwareCapabilitySignature = "v=2;fanMask=1";
        HardwareConfigMigrator.Migrate(archived, Profile(software: true), false, true);
        Check(archived.GetFanCurve(Mode, 2).Points[3].Duty == 51, "A new slot lost its archived curve");
        var defaults = new AppSettings { LastPowerMode = Mode };
        defaults.GetFanCurves(Mode).Remove(2);
        HardwareConfigMigrator.Migrate(defaults, Profile(legacy: true), false, true);
        Check(!defaults.LegacyFanCurves.ContainsKey(2), "An unedited sibling concealed a missing source channel");
        var moved = SettingsService.ParseProfile(jsonText);
        moved.LastPowerMode = Mode;
        HardwareConfigMigrator.Migrate(moved, Profile(legacy: true), false, true);
        Check(!moved.LegacyFanCurves.ContainsKey(2), "A missing source was projected as a default global curve");
        HardwareConfigMigrator.Migrate(moved, Profile(), true, true);
        Check(moved.MissingFanCurves(Mode, layout) == 4 && moved.GetFanCurve(Mode, 0).Points[3].Duty == 42 &&
            moved.GetFanCurve(PowerMode.Quiet, 2).Points[3].Duty == 49,
            "Cross-protocol migration replaced a missing slot or lost healthy archived channels");
        var incomplete = Profile();
        incomplete.FanTableReadIncomplete = true;
        Check(!moved.RepairFanCurves(Mode, new FanLayout(incomplete), 4, firmware),
            "An interrupted capability read authorized recovery");
        var software = new FanLayout(Profile(software: true));
        Check(sparse.MissingFanCurves(Mode, software) == 4 && sparse.RepairFanCurves(Mode, software, 4, null) &&
            sparse.GetFanCurve(Mode, 2).IsBuiltInTemplate(), "Explicit software-only repair");
        var classic = new FanLayout(Profile(legacy: true));
        var legacy = new AppSettings();
        legacy.LegacyFanCurves.Remove(2);
        Check(legacy.SnapshotFanCurves(Mode, classic).Count == 0 && !legacy.RepairFanCurves(Mode, classic, 4, null),
            "Missing classic slot was replaced without live firmware");
        var live = new FanCurve(FanCurve.CreateLegacyDefaultPoints());
        live.Points[1].Duty = 0;
        Check(legacy.RepairFanCurves(Mode, classic, 4, new Dictionary<int, FanCurve> { [2] = live }) &&
            legacy.SnapshotFanCurves(Mode, classic)[2].Points[1].Duty == 0, "Classic zero duty was treated as missing");
    }

    private static void ImportedProfiles()
    {
        static XDocument Sample() => new(new XElement("root", new XElement("Profile", new XAttribute("PowerModeID", 1),
            Enumerable.Range(0, 10).Select(i => new XElement("CustomFan", new XAttribute("FanModule", 2),
                new XAttribute("index", i), new XAttribute("temp", 30 + 6 * i), new XAttribute("duty", 20 + 6 * i))))));
        var snapshot = new CcCompatibilityService.Snapshot();
        CcCompatibilityService.ParseFanXml(Sample(), snapshot);
        Check(snapshot.FanProfiles.Single().Curves[2].Points[0].Temperature == 30, "Complete CC curve lost");
        foreach (var edit in new Action<XElement>[] { point => point.Remove(), point => point.Attribute("duty")!.Remove(),
            point => point.SetAttributeValue("index", 1), point => point.Attribute("FanModule")!.Remove() })
        {
            var sample = Sample();
            edit(sample.Descendants("CustomFan").First());
            try
            {
                CcCompatibilityService.ParseFanXml(sample, new CcCompatibilityService.Snapshot());
                throw new Exception("A partial CC profile was imported as a zero-filled curve");
            }
            catch (InvalidDataException) { }
        }
    }

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }
}
