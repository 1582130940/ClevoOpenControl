// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.RegularExpressions;

using ClevoOpenControl.Services;
namespace ClevoOpenControl.SetupHelper;

internal sealed record DriverFamily(string HardwareId, string InfName, string Provider, Guid ClassId, string Service)
{
    private static readonly Guid SystemClass = new("4d36e97d-e325-11ce-bfc1-08002be10318");
    internal static readonly DriverFamily Bridge = new(ClevoHardware.AcpiBridgeId, "AcpiBridge.inf", "Insyde", SystemClass, "AcpiBridge");
    internal static readonly DriverFamily Bridge1 = new(ClevoHardware.AcpiBridge1Id, "AcpiBridge1.inf", "CLEVO", SystemClass, "CCDCHUService");
    internal static readonly DriverFamily Pawn = new(@"ROOT\PawnIO", "PawnIO.inf", "namazso",
        new Guid("62f9c741-b25a-46ce-b54c-9bccce08b6f2"), "PawnIO");
}

internal sealed record PublishedDriver(DriverFamily Family, string PublishedName, Version Version,
    string StorePath, string Signer);

// No localized pnputil text, friendly names or file-name prefixes authorize removal.
internal static partial class DriverRetention
{
    [GeneratedRegex(@"\Aoem[0-9]{1,10}\.inf\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex PublishedNameRegex();

    internal static bool PublishedName(string? name) => name is not null && PublishedNameRegex().IsMatch(name);

    // Only the known, single-device OEM packages. Unknown, multi-device or ambiguous
    // variants can still be used by Windows, but are not automatic cleanup candidates.
    internal static Version? MatchInf(DriverFamily family, string originalName, string text)
    {
        if (!originalName.Equals(family.InfName, StringComparison.OrdinalIgnoreCase)) return null;
        var version = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var strings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var hardware = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var services = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string section = "";
        foreach (var raw in text.Split('\n'))
        {
            string line = raw.Split(';', 2)[0].Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1].Trim().ToLowerInvariant();
                continue;
            }
            var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (pair.Length != 2) continue;
            var (key, value) = (pair[0], pair[1].Trim('"'));
            if (section == "version" && !version.TryAdd(key, value)) return null;
            if (section == "strings" && !strings.TryAdd(key, value)) return null;
            if (key.Equals("AddService", StringComparison.OrdinalIgnoreCase))
            {
                string service = value.Split(',')[0].Trim(' ', '"');
                if (service.Length != 0) services.Add(service);
            }
            if (section.Contains(".nt", StringComparison.Ordinal) && !section.Contains(".services"))
            {
                var fields = value.Split(',', StringSplitOptions.TrimEntries);
                foreach (string field in fields.Skip(1))
                    if (field.Contains('\\')) hardware.Add(field.Trim('"'));
            }
        }
        if (!hardware.SetEquals(new[] { family.HardwareId }) || !services.SetEquals(new[] { family.Service }) ||
            !Guid.TryParse(version.GetValueOrDefault("ClassGuid"), out var classId) || classId != family.ClassId ||
            !version.TryGetValue("Provider", out var provider) || !version.TryGetValue("DriverVer", out var driverVer)) return null;
        if (provider.StartsWith('%') && provider.EndsWith('%')) provider = strings.GetValueOrDefault(provider.Trim('%')) ?? "";
        if (!provider.Equals(family.Provider, StringComparison.OrdinalIgnoreCase)) return null;
        return DriverPolicy.InfVersion("DriverVer=" + driverVer);
    }

    internal static bool Eligible(PublishedDriver active, PublishedDriver candidate) =>
        active.Family == candidate.Family && PublishedName(active.PublishedName) && PublishedName(candidate.PublishedName) &&
        !candidate.PublishedName.Equals(active.PublishedName, StringComparison.OrdinalIgnoreCase) &&
        !candidate.StorePath.Equals(active.StorePath, StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(active.Signer) && active.Signer.Equals(candidate.Signer, StringComparison.OrdinalIgnoreCase) &&
        DriverPolicy.Normalize(candidate.Version) < DriverPolicy.Normalize(active.Version);

    internal static bool Prune(PublishedDriver active, IEnumerable<PublishedDriver> packages,
        Func<PublishedDriver?> readActive, Func<PublishedDriver, PublishedDriver?> reread,
        Func<PublishedDriver, bool> inUse, Func<PublishedDriver, bool> remove)
    {
        bool complete = true;
        foreach (var candidate in packages.Where(p => Eligible(active, p)).DistinctBy(p => p.PublishedName, StringComparer.OrdinalIgnoreCase))
        {
            if (readActive() != active) return false;
            if (inUse(candidate) || reread(candidate) != candidate) { complete = false; continue; }
            if (!remove(candidate)) complete = false;
        }
        return complete;
    }
}
