// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.RegularExpressions;

namespace ClevoOpenControl.SetupHelper;

// Keep the decisions independent of Windows and of localized process output.
internal enum DriverAction { Skip, Install, Update, Repair, Review }

internal readonly record struct PawnState(Version? Version, bool? DeviceOpen, bool? ServicePresent, bool RecordsKnown);
internal readonly record struct BridgeBinding(bool Present, bool Known, Version? Version, string? InfName, string? Instance = null)
{
    internal bool Bound => Present && Known && Version is not null && !string.IsNullOrWhiteSpace(InfName);
}

internal static partial class DriverPolicy
{
    [GeneratedRegex(@"(?im)^[ \t]*DriverVer\s*=\s*\d{1,2}/\d{1,2}/\d{4}\s*,\s*([0-9.]+)[ \t]*(?:;|\r?$)")]
    private static partial Regex InfVersionRegex();

    internal static bool DeclaresDevice(string text, string id) => text.Split('\n').Any(line =>
        line.Split(';', 2)[0].Split(',').Skip(1).Any(field => field.Trim().Equals(id, StringComparison.OrdinalIgnoreCase)));

    internal static Version? InfVersion(string text)
    {
        var match = InfVersionRegex().Match(text);
        return match.Success && Version.TryParse(match.Groups[1].Value, out var version) ? version : null;
    }

    // DisplayVersion often omits the trailing zero, unlike the four-part file version.
    internal static Version Normalize(Version version) => new(version.Major, version.Minor,
        Math.Max(0, version.Build), Math.Max(0, version.Revision));

    // The version bound to the actual ROOT hardware ID takes precedence over
    // an obsolete uninstall entry. An unreadable devnode is not a missing driver.
    internal static PawnState ResolvePawn(BridgeBinding bound, PawnState registration)
    {
        if (bound.Bound) return registration with { Version = bound.Version, RecordsKnown = true };
        if (!bound.Known) return registration with { Version = null, RecordsKnown = false };
        if (registration is { DeviceOpen: false, ServicePresent: false, RecordsKnown: true } &&
            bound.Version is null && string.IsNullOrEmpty(bound.InfName))
            return registration with { Version = null };
        // No bound version: never upgrade a usable device based on a stale uninstall key.
        return registration with { Version = null, RecordsKnown = false };
    }

    internal static DriverAction Pawn(bool required, Version expected, PawnState state)
    {
        if (!required) return DriverAction.Skip;
        if (state.DeviceOpen == true && (!state.RecordsKnown || state.Version is null))
            return DriverAction.Skip;
        if (!state.RecordsKnown || state.DeviceOpen is null) return DriverAction.Review;
        if (state.Version is null)
            return state.ServicePresent == false ? DriverAction.Install : DriverAction.Review;
        if (Normalize(state.Version) < Normalize(expected))
            return state.ServicePresent is null ? DriverAction.Review : DriverAction.Update;
        return state.DeviceOpen == true ? DriverAction.Skip : DriverAction.Review;
    }

    internal static PawnState? VerifyPawn(Version expected, Func<PawnState> read, Action wait)
    {
        for (int i = 0; i < 5; ++i)
        {
            if (i != 0) wait();
            var state = read();
            if (Pawn(true, expected, state) == DriverAction.Skip) return state;
        }
        return null;
    }

    internal static DriverAction Bridge(Version expected, BridgeBinding state, bool? servicePresent, bool repairService = false)
    {
        if (!state.Known || !state.Present) return DriverAction.Review;
        if (!state.Bound)
            return state.Version is null && string.IsNullOrWhiteSpace(state.InfName)
                ? DriverAction.Install : DriverAction.Review;
        int comparison = Normalize(state.Version!).CompareTo(Normalize(expected));
        if (comparison < 0) return DriverAction.Update;
        if (servicePresent == true) return DriverAction.Skip;
        // Only the explicit repair path can resubmit a same-version CLV0002 INF.
        return repairService && comparison == 0 && servicePresent == false ? DriverAction.Repair : DriverAction.Review;
    }

    internal static bool VerifyBridge(Version expected, Func<BridgeBinding> read, Func<bool?> servicePresent,
        Action wait)
    {
        for (int i = 0; i < 5; ++i)
        {
            if (i != 0) wait();
            if (Bridge(expected, read(), servicePresent()) == DriverAction.Skip) return true;
        }
        return false;
    }
}
