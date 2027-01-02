// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Decodes raw JEDEC JEP106 manufacturer hex codes reported by SMBIOS
/// (<c>Win32_PhysicalMemory.Manufacturer</c>) into human-readable vendor names.
/// </summary>
public static class JedecVendorRegistry
{
    private static readonly Dictionary<string, string> ByHexId = new(StringComparer.OrdinalIgnoreCase)
    {
        ["0198"] = "Kingston",
        ["8098"] = "Kingston",
        ["029E"] = "Corsair",
        ["829E"] = "Corsair",
        ["02FE"] = "Elpida",
        ["03DA"] = "Winbond",
        ["0420"] = "G.Skill",
        ["04CD"] = "G.Skill",
        ["84CD"] = "G.Skill",
        ["0443"] = "Ramaxel",
        ["04B3"] = "Lexar",
        ["04CB"] = "ADATA",
        ["84CB"] = "ADATA",
        ["04EF"] = "Team Group",
        ["0502"] = "Patriot",
        ["8502"] = "Patriot",
        ["059B"] = "Crucial",
        ["859B"] = "Crucial",
        ["06C1"] = "ASint",
        ["06F1"] = "Innodisk",
        ["86F1"] = "Innodisk",
        ["0757"] = "Biwin",
        ["09FE"] = "Gloway",
        ["0B9B"] = "Netac",
        ["014F"] = "Transcend",
        ["017A"] = "Apacer",
        ["802C"] = "Micron",
        ["002C"] = "Micron",
        ["80AD"] = "SK Hynix",
        ["00AD"] = "SK Hynix",
        ["857F"] = "SK Hynix",
        ["80CE"] = "Samsung",
        ["00CE"] = "Samsung",
        ["830B"] = "Nanya",
        ["030B"] = "Nanya",
        ["8A91"] = "Kingbank",
        ["0A91"] = "Kingbank",
        ["0723"] = "Asgard",
        ["08F1"] = "Klevv",
        ["0551"] = "Qimonda",
        ["061A"] = "Mushkin",
    };

    /// <summary>
    /// Normalizes an SMBIOS memory manufacturer string. Known JEDEC hex IDs are decoded;
    /// placeholder values like "Unknown" or "0000" return empty string.
    /// </summary>
    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string trimmed = raw.Trim();
        if (trimmed.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Undefined", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Not Specified", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("None", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("0000", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("FFFF", StringComparison.OrdinalIgnoreCase))
            return string.Empty;

        string hex = trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? trimmed[2..] : trimmed;
        if (hex.Length == 4 && IsHex(hex))
        {
            if (ByHexId.TryGetValue(hex, out var mapped)) return mapped;
            // Some SMBIOS tables store the 2 bytes byte-swapped (e.g. AD80 instead of 80AD).
            string swapped = string.Concat(hex.AsSpan(2, 2), hex.AsSpan(0, 2));
            if (ByHexId.TryGetValue(swapped, out var mappedSwap)) return mappedSwap;
        }
        return trimmed;
    }

    private static bool IsHex(string text)
    {
        foreach (char c in text)
        {
            bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!ok) return false;
        }
        return true;
    }
}
