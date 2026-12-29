// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;
using ClevoOpenControl.Services.Hardware;
using Microsoft.Win32;

namespace ClevoOpenControl.Services;

/// <summary>
/// Verifies that the components required for hardware control are present. Uninstalling the
/// original Control Center can remove the AcpiBridge driver package, CCDCHUService or PawnIO;
/// the app surfaces any missing component and the setup helper restores it from drivers\.
/// </summary>
public static class ComponentHealth
{
    public static List<string> GetMissing(HardwareCapabilities caps, AppSettings settings)
    {
        if (AppEnvironment.IsSafeMode) return [];
        return Evaluate(caps, CpuIdentity.NeedsPawnIo || caps.HasLegacyClevoEc, settings);
    }

    internal static List<string> Evaluate(HardwareCapabilities caps, bool needsPawnIo, AppSettings? settings = null)
    {
        var missing = new List<string>();
        bool legacy = caps.HasLegacyClevoWmi || caps.HasLegacyClevoEc;
        int bridges = ClevoHardware.CoreMaskFromIds(caps.AcpiDevices.Select(d => d.DeviceId));
        bool bad = !legacy && caps.AcpiDevices.Any(d => ClevoHardware.CoreAcpiIds.Contains(d.DeviceId, StringComparer.OrdinalIgnoreCase) &&
            (!Version.TryParse(d.DriverVersion, out _) || !string.Equals(d.Status, "OK", StringComparison.OrdinalIgnoreCase)));
        bool requiresService = !legacy && (bridges & 2) != 0;
        bool missingBridge = !legacy && (settings is null ? bridges == 0 || caps.AcpiQueryFailed :
            !HardwareEnvironment.Evaluate(caps, settings.LastHardwareModel, settings.LastHardwareBoard,
                settings.LastHardwareAcpi).AcpiComplete);
        int mask = HardwareRulesNative.MissingComponents(missingBridge, bad,
            !requiresService || caps.HasCcdchuService, needsPawnIo, caps.HasPawnIo,
            caps.HasDchu || caps.HasLegacyDchuIntegerFan || legacy);
        if ((mask & 1) != 0) missing.Add("Component.AcpiBridge");
        if ((mask & 2) != 0) missing.Add("Component.DchuService");
        if ((mask & 4) != 0) missing.Add("Component.PawnIo");
        if ((mask & 8) != 0) missing.Add("Component.Dchu");
        return missing;
    }

    public static string FormatMissing(IEnumerable<string> keys, LocalizationService loc) =>
        string.Join(", ", keys.Select(k => loc[k]));

    public static bool HasCcdchuService()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\CCDCHUService");
            return key is not null;
        }
        catch { return false; }
    }
}
