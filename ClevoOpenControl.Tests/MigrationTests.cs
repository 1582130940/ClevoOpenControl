// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Text.Json;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Tests;

internal static class MigrationTests
{
    private static readonly HardwareEnvironmentReport Report = new(true, [], ClevoHardware.CoreAcpiIds,
        ClevoHardware.CoreAcpiIds, true, true, false, false);

    private static HardwareCapabilities Profile(bool legacy) => new()
    {
        IsClevoPlatform = true,
        HasDchu = true,
        CanMigrateHardwareSettings = true,
        HasPowerModes = true,
        PowerModeMask = 15,
        Model = "Test",
        BoardName = "Board",
        HasFanControl = true,
        FanCount = 2,
        FanChannelMask = 5,
        FanCurveChannelMask = 5,
        HasLegacyFanTable = legacy,
        FanCurvePointCount = legacy ? 4 : 10,
    };

    internal static void Run()
    {
        InterruptedTablesAndFlags();
        var service = new SettingsService();
        var old = service.Current;
        old.SettingsSchema = 13;
        old.LastHardwareModel = "Test";
        old.LastPowerMode = PowerMode.Performance;
        old.GetFanCurve(PowerMode.Performance, 0).Points[3].Duty = 57;
        old.GetFanCurve(PowerMode.Entertainment, 0).Points[3].Duty = 46;
        old.GetFanCurve(PowerMode.Quiet, 2).Points[2].Duty = 35;
        old.BatteryChargeMode = BatteryChargeMode.Custom;
        old.BatteryCustomStart = 63;
        old.LastLitKeyboard = new() { Brightness = 5, Effect = KeyboardEffect.Blink };
        old.LastLitLightBar = new() { Brightness = 7 };
        string original = JsonSerializer.Serialize(old.CustomFanCurvesByMode);
        var classic = Profile(true);
        var modern = Profile(false);
        if (!HardwareConfigMigrator.ShouldMigrate(old, classic) || HardwareConfigMigrator.HasCapabilityChanged(old, classic))
            throw new Exception("First compatibility pass incorrectly reported a hardware change");
        bool Prepare(AppSettings candidate) => HardwareConfigMigrator.PrepareSnapshot(candidate, classic, Report) is not null;
        if (service.TryCommit(Prepare, _ => throw new IOException("Simulated failure")) ||
            service.Current != old || old.LastHardwareCapabilitySignature.Length != 0 || old.FanCurveArchive is not null ||
            !HardwareConfigMigrator.ShouldMigrate(old, classic)) throw new Exception("Failed migration advanced the snapshot");
        if (!service.TryCommit(Prepare, _ => { })) throw new Exception("Retry failed");
        var current = service.Current;
        if (current.FanCurveArchive is null || !current.LastLegacyFanTable || current.BatteryCustomStart != 63 ||
            current.LastLitKeyboard?.Brightness != 5 || HardwareConfigMigrator.ShouldMigrate(current, classic))
            throw new Exception("Missing archive, lost unconfirmed preferences or non-idempotent signature");
        var interrupted = Profile(false);
        interrupted.CanMigrateHardwareSettings = false;
        if (HardwareConfigMigrator.PrepareSnapshot(current, interrupted, Report) is not null ||
            HardwareConfigMigrator.PrepareSnapshot(current, modern, Report with { AcpiComplete = false }) is not null ||
            !current.LastLegacyFanTable) throw new Exception("Unconfirmed hardware advanced the snapshot");
        interrupted.CanMigrateHardwareSettings = true;
        interrupted.FanCurvePointCount = interrupted.FanCurveChannelMask = 0;
        if (HardwareConfigMigrator.HasCapabilityChanged(current, interrupted)) throw new Exception("Missing table treated as a move");
        var edited = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(current))!;
        edited.GetLegacyFanCurves()[0].Points[1].Duty = 73;
        HardwareConfigMigrator.PrepareSnapshot(edited, modern, Report);
        if (edited.GetFanCurve(PowerMode.Entertainment, 0).Points[3].Duty != 46 ||
            edited.GetFanCurve(PowerMode.Performance, 0).Points[3].Duty == 57)
            throw new Exception("An edit to the global table must change only the projected mode");
        modern.CanMigrateKeyboardSettings = modern.CanMigrateLightBarSettings = true;
        modern.HasKeyboardLed = modern.HasLightBar = true;
        modern.KeyboardBackend = KeyboardBackend.WhiteOnly;
        modern.KeyboardBrightnessMax = 2;
        modern.HasBatteryChargeMode = modern.CanMigrateChargeSettings = true;
        modern.ChargeStartCandidates = [70, 60, 70];
        modern.ChargeStopCandidates = [80];
        HardwareConfigMigrator.PrepareSnapshot(current, modern, Report);
        if (current.FanCurveArchive is not null || original != JsonSerializer.Serialize(current.CustomFanCurvesByMode) ||
            current.LastLitKeyboard is not { Brightness: 2, Effect: KeyboardEffect.Custom } ||
            current.LastLitLightBar?.Brightness != 4 || current.BatteryCustomStart != 60)
            throw new Exception("Round-trip lost original curves or failed to adapt confirmed limits");
        modern.ChargeStartCandidates = [60, 70];
        if (HardwareConfigMigrator.ShouldMigrate(current, modern) ||
            HardwareConfigMigrator.PrepareSnapshot(current, modern, Report) is not { Changed: false })
            throw new Exception("Stable hardware triggered another migration");
        current.LastHardwareCapabilitySignature = current.LastHardwareCapabilitySignature.Split(";package=")[0][4..];
        if (HardwareConfigMigrator.HasCapabilityChanged(current, modern) || !HardwareConfigMigrator.ShouldMigrate(current, modern))
            throw new Exception("Unversioned signature upgrade confused with new hardware");
        // Adding a newly tracked field (e.g. kbBoot) to v=2 must upgrade silently on the same machine.
        HardwareConfigMigrator.PrepareSnapshot(current, modern, Report);
        current.LastHardwareCapabilitySignature = string.Join(";",
            current.LastHardwareCapabilitySignature.Split(';').Where(f => !f.StartsWith("kbBoot=", StringComparison.Ordinal)));
        if (HardwareConfigMigrator.HasCapabilityChanged(current, modern) || !HardwareConfigMigrator.ShouldMigrate(current, modern))
            throw new Exception("Adding a capability field to v=2 falsely reported a hardware change");
    }
    private static void InterruptedTablesAndFlags()
    {
        var modern = Profile(false);
        modern.HasPl1Pl2 = modern.HasFanOffsetControl = modern.HasFanTurbo = true;
        var old = Profile(true);
        var s = new AppSettings { Pl1Watts = 55, Pl2Watts = 90, FanOffsetEnabled = true, FanOffsetPercent = 18 };
        s.LastPowerMode = PowerMode.Performance;
        s.GetFanCurve(PowerMode.Performance, 2).Points[3].Duty = 51;
        HardwareConfigMigrator.PrepareSnapshot(s, modern, Report);
        HardwareConfigMigrator.PrepareSnapshot(s, old, Report);
        var points = s.GetLegacyFanCurves()[2].Points;
        points[1].Duty = 76;
        points[2].Duty = 85;
        var partial = Profile(false);
        partial.FanCurveChannelMask = 1;
        string signature = s.LastHardwareCapabilitySignature;
        if (!new FanLayout(partial).IsIncomplete || HardwareConfigMigrator.HasCapabilityChanged(s, partial))
            throw new Exception("An incomplete reply changed the hardware identity");
        HardwareConfigMigrator.PrepareSnapshot(s, partial, Report);
        if (signature != s.LastHardwareCapabilitySignature || !s.LastLegacyFanTable || s.GetLegacyFanCurves()[2].Points[1].Duty != 76)
            throw new Exception("A missing second table destroyed pending edits");
        HardwareConfigMigrator.PrepareSnapshot(s, modern, Report);
        var restored = s.GetFanCurve(PowerMode.Performance, 2).Points;
        if (restored[5].Duty != 76 || restored[8].Duty != 85 || s.Pl1Watts != 55 || s.Pl2Watts != 90 || s.FanOffsetPercent != 18)
            throw new Exception("Transient capability loss discarded a profile");
        var absent = Profile(false);
        absent.PowerLimitSupportKnown = absent.FanOffsetSupportKnown = true;
        HardwareConfigMigrator.PrepareSnapshot(s, absent, Report);
        if (s.Pl1Watts != 0 || s.Pl2Watts != 0 || s.FanOffsetEnabled) throw new Exception("Confirmed loss not migrated");
    }

}
