// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using ClevoOpenControl.Models;
using Microsoft.Win32;

namespace ClevoOpenControl.Services;

/// <summary>
/// Reads and writes the Windows power mode overlay per AC and battery, matching Settings
/// (Best power efficiency / Balanced / Best performance) when powrprof exports the overlay
/// scheme API. Uses the same registry values and PowerSetActiveOverlayScheme API as Lenovo
/// Legion Toolkit and hides the card on Windows builds without that export.
/// </summary>
public static class WindowsPowerModeService
{
    private const string PowerSchemesSubKey = @"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes";
    private const string AcValueName = "ActiveOverlayAcPowerScheme";
    private const string DcValueName = "ActiveOverlayDcPowerScheme";

    private static readonly Guid BalancedPlan = Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid BestPowerEfficiency = Guid.Parse("961cc777-2547-4f9d-8174-7d86181b8a7a");
    private static readonly Guid BestPerformance = Guid.Parse("ded574b5-45a0-4f42-8737-46345c09c238");

    [DllImport("powrprof.dll", EntryPoint = "PowerSetActiveOverlayScheme")]
    private static extern uint PowerSetActiveOverlayScheme(Guid powerMode);

    [DllImport("powrprof.dll", EntryPoint = "PowerGetUserConfiguredACPowerMode")]
    private static extern uint PowerGetUserConfiguredACPowerMode(out Guid powerMode);

    [DllImport("powrprof.dll", EntryPoint = "PowerGetUserConfiguredDCPowerMode")]
    private static extern uint PowerGetUserConfiguredDCPowerMode(out Guid powerMode);

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    /// <summary>
    /// True when powrprof exports the overlay scheme API used by Windows Settings. Older Windows
    /// builds without the export hide the card instead of failing on every change.
    /// </summary>
    public static bool IsSupported { get; } = AppEnvironment.IsSafeMode || HasOverlayApi();

    private static bool HasOverlayApi()
    {
        try
        {
            if (!NativeLibrary.TryLoad("powrprof.dll", out var module)) return false;
            try { return NativeLibrary.TryGetExport(module, "PowerSetActiveOverlayScheme", out _); }
            finally { NativeLibrary.Free(module); }
        }
        catch { return false; }
    }

    public static WindowsPowerMode ReadAc() => ReadMode(forAc: true);
    public static WindowsPowerMode ReadDc() => ReadMode(forAc: false);

    /// <summary>Applies separate Windows power modes for AC and battery. Returns true when applied.</summary>
    public static bool Set(WindowsPowerMode ac, WindowsPowerMode? dc)
    {
        if (AppEnvironment.IsSafeMode) return true;
        if (!IsSupported) return false;
        try
        {
            var acGuid = ToGuid(ac);
            Guid? dcGuid = dc is WindowsPowerMode battery ? ToGuid(battery) : null;
            bool onAc = IsOnAcPower();
            var activeGuid = onAc ? acGuid : dcGuid;

            bool apiOk = false;
            try { apiOk = activeGuid.HasValue && PowerSetActiveOverlayScheme(activeGuid.Value) == 0; }
            catch (Exception ex) { AppEnvironment.Log("PowerSetActiveOverlayScheme failed", ex); }

            bool registryOk = false;
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(PowerSchemesSubKey, writable: true);
                if (key is not null)
                {
                    key.SetValue(AcValueName, acGuid.ToString(), RegistryValueKind.String);
                    if (dcGuid.HasValue) key.SetValue(DcValueName, dcGuid.Value.ToString(), RegistryValueKind.String);
                    registryOk = true;
                }
            }
            catch (Exception ex) { AppEnvironment.Log("Windows power mode registry update failed", ex); }

            if (!(apiOk || registryOk))
                AppEnvironment.Log($"Windows power mode set failed: AC={acGuid}, DC={dcGuid}, active={(onAc ? "AC" : "DC")}, api={apiOk}, registry={registryOk}");
            return apiOk || registryOk;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("WindowsPowerModeService.Set failed", ex);
            return false;
        }
    }

    private static WindowsPowerMode ReadMode(bool forAc)
    {
        if (AppEnvironment.IsSafeMode) return WindowsPowerMode.Balanced;
        if (!IsSupported) return WindowsPowerMode.Balanced;
        // Prefer the user-configured values used by Windows Settings when the API is available.
        try
        {
            Guid guid;
            uint result = forAc
                ? PowerGetUserConfiguredACPowerMode(out guid)
                : PowerGetUserConfiguredDCPowerMode(out guid);
            if (result == 0 && TryMap(guid, out var fromApi)) return fromApi;
        }
        catch { }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(PowerSchemesSubKey);
            var text = key?.GetValue(forAc ? AcValueName : DcValueName)?.ToString();
            if (Guid.TryParse(text, out var guid) && TryMap(guid, out var fromReg)) return fromReg;
        }
        catch { }
        return WindowsPowerMode.Balanced;
    }

    private static bool TryMap(Guid guid, out WindowsPowerMode mode)
    {
        if (guid == Guid.Empty || guid == BalancedPlan) { mode = WindowsPowerMode.Balanced; return true; }
        if (guid == BestPowerEfficiency) { mode = WindowsPowerMode.BestPowerEfficiency; return true; }
        if (guid == BestPerformance) { mode = WindowsPowerMode.BestPerformance; return true; }
        mode = WindowsPowerMode.Balanced;
        return false;
    }

    private static Guid ToGuid(WindowsPowerMode mode) => mode switch
    {
        WindowsPowerMode.BestPowerEfficiency => BestPowerEfficiency,
        WindowsPowerMode.BestPerformance => BestPerformance,
        _ => Guid.Empty,
    };

    private static bool IsOnAcPower()
    {
        try
        {
            if (GetSystemPowerStatus(out var status) && status.ACLineStatus != 255)
                return status.ACLineStatus == 1;
        }
        catch { }
        return true;
    }
}
