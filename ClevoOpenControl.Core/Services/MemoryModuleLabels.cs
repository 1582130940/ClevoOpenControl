// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.RegularExpressions;

namespace ClevoOpenControl.Services;

/// <summary>Turns SMBIOS locators like Controller0-ChannelA-DIMM1 into unique DIMM A1 labels.</summary>
public static partial class MemoryModuleLabels
{
    [GeneratedRegex(@"^(?:Controller\s*\d+\s*[-_ ]\s*)?Channel\s*([A-Za-z0-9]+)\s*[-_ ]\s*DIMM\s*(\d+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SmbiosLocator();

    public static string Friendly(string? locator)
    {
        string value = (locator ?? string.Empty).Trim();
        if (value.Length == 0) return string.Empty;
        var match = SmbiosLocator().Match(value);
        if (!match.Success) return value;
        return $"DIMM {match.Groups[1].Value.ToUpperInvariant()}{match.Groups[2].Value}";
    }
}
