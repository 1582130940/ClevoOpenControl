// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Text;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class ProfileInstallationTests
{
    internal static void Run()
    {
        static Guid Read(string text) => ProfileInstallation.ReadId(new MemoryStream(Encoding.ASCII.GetBytes(text)));
        var id = Guid.NewGuid();
        Check(Read(id.ToString("N")) == id && Read(id.ToString()) == Guid.Empty &&
            Read(new string('x', 32)) == Guid.Empty && Read(id.ToString("N") + "\n") == Guid.Empty,
            "Malformed installation ID accepted");
        var caps = new HardwareCapabilities
        {
            IsClevoPlatform = true,
            HasDchu = true,
            CanMigrateHardwareSettings = true,
            HasFanControl = true,
            FanChannelMask = 3,
            FanCurveChannelMask = 3,
            FanCurvePointCount = FanCurve.PointCount,
        };
        var settings = new AppSettings();
        bool Initial(bool first = true, bool existing = false, bool ready = true) =>
            ProfileInstallation.NeedsInitialAuto(first, existing, ready, settings, caps);
        Check(!Initial(), "Auto before first-run consent");
        settings.FirstRunCompleted = true;
        Check(Initial() && !Initial(first: false) && !Initial(existing: true) && !Initial(ready: false),
            "A repair, update or failed import was mistaken for a fresh profile");
        foreach (var change in new Action<HardwareCapabilities>[]
        {
            c => c.IsSafeMode = true, c => c.IsClevoPlatform = false, c => c.HasDchu = false,
            c => c.AcpiQueryFailed = true, c => c.CanMigrateHardwareSettings = false,
            c => c.HasFanControl = false, c => c.FanChannelMask = 0, c => c.FanTableReadIncomplete = true,
        })
        {
            var probe = caps.CloneForUpdate();
            change(probe);
            Check(!ProfileInstallation.NeedsInitialAuto(true, false, true, settings, probe), "Unverified device initialized fans");
        }

        const PowerMode power = PowerMode.Performance;
        settings.FanModeByPowerMode.Set(power, FanMode.Custom);
        settings.ActiveFanControl = true;
        settings.FanOffsetEnabled = true;
        settings.FanOffsetPercent = 7;
        settings.GetFanCurve(power, 0).Points[3].Duty = 45;
        Check(!Initial(), "An imported Custom profile was reset to Auto");
        var service = new SettingsService();
        string json = "";
        Check(service.Replace(settings, text => json = text), "Could not serialize the existing fan profile");
        for (int install = 0; install < 2; install++)
        {
            settings = SettingsService.ParseProfile(json);
            Check(!Initial(first: false, existing: true) && settings.FanModeByPowerMode.Get(power) == FanMode.Custom &&
                settings.GetFanCurve(power, 0).Points[3].Duty == 45 && settings.ActiveFanControl &&
                settings.FanOffsetEnabled && settings.FanOffsetPercent == 7, "Update lost the chosen fan mode or curve");
            Check(service.Replace(settings, text => json = text), "Could not preserve the profile");
        }
        settings.CoreParking = new("old", true, false, id);
        var moved = new HardwareEnvironmentReport(true, [], ClevoHardware.CoreAcpiIds, ClevoHardware.CoreAcpiIds,
            true, true, false, true);
        Check(HardwareConfigMigrator.PrepareSnapshot(settings, caps, moved) is not null && settings.CoreParking is null,
            "A board change carried old parking preferences to the next launch");
        Check(AppEnvironment.IsSafeMode && DchuProtocol.LoadedPath is null, "Installation tests opened a transport");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
