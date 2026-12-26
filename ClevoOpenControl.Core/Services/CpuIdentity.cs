// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Management;
using System.Text.RegularExpressions;
using ClevoOpenControl.Models;
using Microsoft.Win32;

namespace ClevoOpenControl.Services;

/// <summary>
/// Detects CPU vendor and family/model, used to gate Intel-only sensors and to select the
/// matching PawnIO module (IntelMSR on Intel, AMDFamily17 on AMD family 17h-1Ah).
/// </summary>
public static partial class CpuIdentity
{
    [GeneratedRegex(@"Family\s+(\d+)\s+Model\s+(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FamilyModelRegex();

    private static readonly Lazy<CpuVendor> VendorLazy = new(DetectVendor, LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<string> NameLazy = new(DetectName, LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<(int Family, int Model)> FamilyModelLazy = new(DetectFamilyModel, LazyThreadSafetyMode.ExecutionAndPublication);

    public static CpuVendor Vendor => VendorLazy.Value;
    public static bool IsIntel => Vendor == CpuVendor.Intel;
    public static bool IsAmd => Vendor == CpuVendor.Amd;
    public static string Name => NameLazy.Value;
    public static int Family => FamilyModelLazy.Value.Family;
    public static int Model => FamilyModelLazy.Value.Model;

    /// <summary>True on AMD Zen-family CPUs supported by the signed AMDFamily17 PawnIO module.</summary>
    public static bool SupportsAmdFamily17Module => IsAmd && Family >= 0x17 && Family <= 0x1A;

    /// <summary>True when a bundled PawnIO telemetry module applies to this CPU.</summary>
    public static bool NeedsPawnIo => IsIntel || SupportsAmdFamily17Module;

    private static (int Family, int Model) DetectFamilyModel()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Description FROM Win32_Processor");
            foreach (ManagementObject obj in WmiQuery.Objects(searcher))
            {
                string description = obj["Description"]?.ToString() ?? string.Empty;
                var match = FamilyModelRegex().Match(description);
                if (match.Success &&
                    int.TryParse(match.Groups[1].Value, out int family) &&
                    int.TryParse(match.Groups[2].Value, out int model))
                    return (family, model);
            }
        }
        catch { }
        return (0, 0);
    }

    private static CpuVendor DetectVendor()
    {
        try
        {
            using var cpu = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            string vendorId = cpu?.GetValue("VendorIdentifier")?.ToString() ?? string.Empty;
            string name = cpu?.GetValue("ProcessorNameString")?.ToString() ?? string.Empty;
            var fromRegistry = FromText(vendorId, name);
            if (fromRegistry != CpuVendor.Unknown) return fromRegistry;
        }
        catch { }

        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Manufacturer, Name FROM Win32_Processor");
            foreach (ManagementObject obj in WmiQuery.Objects(searcher))
            {
                string manufacturer = obj["Manufacturer"]?.ToString() ?? string.Empty;
                string name = obj["Name"]?.ToString() ?? string.Empty;
                var fromWmi = FromText(manufacturer, name);
                if (fromWmi != CpuVendor.Unknown) return fromWmi;
            }
        }
        catch { }
        return CpuVendor.Unknown;
    }

    private static string DetectName()
    {
        try
        {
            using var cpu = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            string name = cpu?.GetValue("ProcessorNameString")?.ToString()?.Trim() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(name)) return name;
        }
        catch { }
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_Processor");
            foreach (ManagementObject obj in WmiQuery.Objects(searcher))
            {
                string name = obj["Name"]?.ToString()?.Trim() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(name)) return name;
            }
        }
        catch { }
        return string.Empty;
    }

    private static CpuVendor FromText(string vendorId, string name)
    {
        string text = $"{vendorId} {name}";
        if (text.Contains("GenuineIntel", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Intel", StringComparison.OrdinalIgnoreCase))
            return CpuVendor.Intel;
        if (text.Contains("AuthenticAMD", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("AMD", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Ryzen", StringComparison.OrdinalIgnoreCase))
            return CpuVendor.Amd;
        if (!string.IsNullOrWhiteSpace(text)) return CpuVendor.Other;
        return CpuVendor.Unknown;
    }
}
