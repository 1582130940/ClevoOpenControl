// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ClevoOpenControl.SetupHelper;

/// <summary>
/// Reads the hardware IDs declared by the bundled AcpiBridge INF files and verifies that every
/// required ACPI device exists in the PnP registry. Runs before any driver installation.
/// </summary>
internal static class HardwareGate
{
    private static readonly string[] CoreIds = [@"ACPI\CLV0001", @"ACPI\CLV0002"];

    private static readonly string[] InfPaths =
    [
        @"drivers\AcpiBridge\AcpiBridge.Inf",
        @"drivers\AcpiBridge1\AcpiBridge1.Inf",
    ];

    public static IReadOnlyList<string> GetRequiredIds(string baseDir)
    {
        var ids = new List<string>();
        foreach (var relative in InfPaths)
        {
            try
            {
                string path = Path.Combine(baseDir, relative);
                if (!File.Exists(path)) continue;
                foreach (Match match in Regex.Matches(File.ReadAllText(path), @"ACPI\\[A-Za-z0-9_]+", RegexOptions.IgnoreCase))
                {
                    string id = match.Value.ToUpperInvariant();
                    if (!ids.Contains(id, StringComparer.OrdinalIgnoreCase)) ids.Add(id);
                }
            }
            catch { }
        }
        foreach (var id in CoreIds)
        {
            if (!ids.Contains(id, StringComparer.OrdinalIgnoreCase)) ids.Add(id);
        }
        return ids;
    }

    public static bool DeviceExists(string deviceId)
    {
        try
        {
            var parts = deviceId.Split('\\');
            if (parts.Length < 2) return false;
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{parts[0]}\{parts[1]}");
            return key is not null;
        }
        catch { return false; }
    }

    public static List<string> GetMissing(string baseDir) =>
        GetRequiredIds(baseDir).Where(id => !DeviceExists(id)).ToList();
}
