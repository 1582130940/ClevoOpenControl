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
    public static List<string> GetMissing(HardwareCapabilities caps)
    {
        var missing = new List<string>();
        if (AppEnvironment.IsSafeMode) return missing;

        var presentAcpiIds = caps.AcpiDevices.Select(d => d.DeviceId);
        bool acpiDeviceMissing = ClevoHardware.GetMissingCoreAcpiIds(presentAcpiIds).Count > 0;
        bool acpiDeviceBad = caps.AcpiDevices.Any(d =>
            d.DriverVersion.Equals("unknown", StringComparison.OrdinalIgnoreCase) ||
            !d.Status.Equals("OK", StringComparison.OrdinalIgnoreCase));
        // PawnIO carries the Intel telemetry modules and the read-only AMDFamily17 module for
        // AMD family 17h-1Ah. Other CPU platforms do not need it.
        int mask = HardwareRulesNative.MissingComponents(acpiDeviceMissing, acpiDeviceBad,
            caps.HasCcdchuService, CpuIdentity.NeedsPawnIo, caps.HasPawnIo, caps.HasDchu);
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
