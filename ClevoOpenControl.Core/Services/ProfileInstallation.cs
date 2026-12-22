// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Text;
using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services;

// An install is not a request to reset user settings. This identifier lets each user
// reconcile explicitly saved Windows policies once, including a same-version repair.
internal static class ProfileInstallation
{
    internal const string SetupSwitch = "--setup-profile";
    private static string Marker => Path.Combine(AppEnvironment.InstallDirectory, ".coc-install-id");

    internal static bool Record(string[] args)
    {
        if (AppEnvironment.IsSafeMode || args.Length != 1 || !string.Equals(args[0], SetupSwitch, StringComparison.OrdinalIgnoreCase))
            return false;
        try
        {
            if (AppEnvironment.IsReparsePointOrParent(Marker)) return false;
            AppEnvironment.WriteAllTextAtomic(Marker, Guid.NewGuid().ToString("N"));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    internal static Guid Current()
    {
        if (AppEnvironment.IsSafeMode || !AppEnvironment.IsInstalledCopy) return Guid.Empty;
        try
        {
            if (AppEnvironment.IsReparsePointOrParent(Marker) || !File.Exists(Marker)) return Guid.Empty;
            using var file = File.OpenRead(Marker);
            return ReadId(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AppEnvironment.Log("Could not read installation ID", ex);
            return Guid.Empty;
        }
    }

    internal static Guid ReadId(Stream file)
    {
        if (file.Length != 32) return Guid.Empty;
        Span<byte> bytes = stackalloc byte[32];
        file.ReadExactly(bytes);
        return Guid.TryParseExact(Encoding.ASCII.GetString(bytes), "N", out var id) ? id : Guid.Empty;
    }

    internal static bool NeedsInitialAuto(bool firstRun, bool hadProfile, bool importComplete,
        AppSettings settings, HardwareCapabilities caps) =>
        firstRun && !hadProfile && settings.FirstRunCompleted && importComplete && !caps.IsSafeMode &&
        caps.IsClevoPlatform && caps.HasDchu && !caps.AcpiQueryFailed && caps.CanMigrateHardwareSettings &&
        caps.HasFanControl && new FanLayout(caps) is { ManualMask: > 0, IsIncomplete: false } &&
        Enum.GetValues<PowerMode>().All(power => settings.FanModeByPowerMode.Get(power) == FanMode.Auto);
}
