// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>Primary Clevo hardware transport selected by the read-only startup probe.</summary>
internal enum PlatformTransport
{
    None,
    LegacyEc,
    LegacyWmi,
    Dchu,
}

/// <summary>
/// Detected transport and compatibility path. Selection depends on probed transport
/// responses and declared capabilities, never on a BIOS vendor or Control Center version
/// string that the runtime cannot identify reliably.
/// </summary>
internal sealed record PlatformProfile(
    PlatformTransport Transport,
    bool UsesCachedCapabilities,
    bool HasPackageChannel,
    bool UsesClassicFanTable,
    bool UsesPackageFanTable)
{
    internal bool IsLegacy => Transport is PlatformTransport.LegacyEc or PlatformTransport.LegacyWmi;
    internal bool HasDchu => Transport == PlatformTransport.Dchu;

    internal static PlatformProfile From(HardwareCapabilities caps)
    {
        var transport = caps.HasDchu || caps.HasLegacyDchuIntegerFan ? PlatformTransport.Dchu
            : caps.HasLegacyClevoWmi ? PlatformTransport.LegacyWmi
            : caps.HasLegacyClevoEc ? PlatformTransport.LegacyEc
            : PlatformTransport.None;
        bool classic = caps.HasLegacyFanTable;
        bool package = caps.HasDchu && !classic && caps.FanCurveChannelMask != 0 && caps.HasPackageChannel;
        return new(transport, caps.UsesCachedCapabilityPage, caps.HasPackageChannel, classic, package);
    }
}

internal static class PlatformDetector
{
    /// <summary>
    /// Chooses the highest available Clevo transport. A platform gate on the Clevo ACPI
    /// bridge, model ID or CLEVO_GET instance precedes every transport decision.
    /// </summary>
    internal static PlatformTransport SelectTransport(bool isClevoPlatform, bool hasClevoWmi, bool hasDchu,
        bool acpiQueryFailed, int acpiDeviceCount)
    {
        if (!isClevoPlatform) return PlatformTransport.None;
        if (hasDchu) return PlatformTransport.Dchu;
        if (hasClevoWmi) return PlatformTransport.LegacyWmi;
        if (!acpiQueryFailed && acpiDeviceCount == 0) return PlatformTransport.LegacyEc;
        return PlatformTransport.None;
    }
}
