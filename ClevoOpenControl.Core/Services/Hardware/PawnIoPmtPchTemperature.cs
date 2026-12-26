// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Read-only PCH temperature fallback for Intel platforms whose PCH sits on a non-zero PCI bus
/// (for example Arrow Lake-HX at 80:1f.0), where IntelPCHThermal's bus-0 scan cannot find it.
/// Uses the signed IntelOOBMSM PawnIO module to map the PMT telemetry BAR and reads the PchTemp
/// sample from the platform's PMT aggregator (Arrow Lake layout plus discovery from installed
/// Intel PMT provider XML definitions).
/// </summary>
public sealed partial class PawnIoPmtPchTemperature : IDisposable
{
    [GeneratedRegex(@"<TELEM:uniqueid>\s*(0x[0-9A-Fa-f]+)\s*</TELEM:uniqueid>")]
    private static partial Regex UniqueIdRegex();

    [GeneratedRegex(@"<TELEM:SampleGroup\b.*?</TELEM:SampleGroup>", RegexOptions.Singleline)]
    private static partial Regex SampleGroupRegex();

    [GeneratedRegex(@"<TELC:description>\s*Groupname\s+(0x[0-9A-Fa-f]+)\s*</TELC:description>")]
    private static partial Regex GroupDescriptionRegex();

    [GeneratedRegex(@"<TELC:sample\b([^>]*)>(.*?)</TELC:sample>", RegexOptions.Singleline)]
    private static partial Regex SampleRegex();

    [GeneratedRegex(@"name=""([^""]*)""")]
    private static partial Regex NameAttributeRegex();

    [GeneratedRegex(@"datatypeIDREF=""([^""]*)""")]
    private static partial Regex DataTypeAttributeRegex();

    [GeneratedRegex(@"<TELC:size>\s*(\d+)\s*</TELC:size>")]
    private static partial Regex SizeRegex();

    [GeneratedRegex(@"<TELC:lsb>\s*(\d+)\s*</TELC:lsb>")]
    private static partial Regex LsbRegex();

    [GeneratedRegex(@"<TELC:msb>\s*(\d+)\s*</TELC:msb>")]
    private static partial Regex MsbRegex();

    private const int KnownArrowLakeHeaderOffset = 0x6340;
    private const int KnownArrowLakePchOffset = 0x6380;
    private static readonly HashSet<uint> KnownArrowLakeAggregatorIds =
    [
        0x1306A000u, 0x1306A0B2u, 0x1306A0B3u, 0x1306A0B4u,
    ];

    private readonly object _gate = new();
    private PawnIoDevice? _device;
    private bool _initAttempted;
    private int _pchByteOffset = -1;
    private ulong _barSize;

    /// <summary>Loads the signed OOBMSM module and locates the PMT PchTemp sample once.</summary>
    public bool TryInitialize()
    {
        lock (_gate)
        {
            if (_initAttempted) return _device is not null;
            _initAttempted = true;
            if (AppEnvironment.IsSafeMode) return false;
            if (!CpuIdentity.IsIntel) return false;

            var device = PawnIoDevice.TryLoadModule("IntelOOBMSM.bin", out var error);
            if (device is null)
            {
                AppEnvironment.Log("PCH temperature PMT: " + error);
                return false;
            }

            if (!TryReadIdentity(device, out var barSize) || barSize < 0x100)
            {
                AppEnvironment.Log("PCH temperature PMT: OOBMSM identity failed");
                device.Dispose();
                return false;
            }

            int pchOffset = -1;
            if (TryReadDword(device, KnownArrowLakeHeaderOffset, out var header) &&
                KnownArrowLakeAggregatorIds.Contains(header))
            {
                pchOffset = KnownArrowLakePchOffset;
            }
            if (pchOffset < 0)
                pchOffset = DiscoverPchOffsetFromInstalledDefinitions(device, barSize);

            if (pchOffset < 0 || (ulong)pchOffset + 1 > barSize)
            {
                AppEnvironment.Log("PCH temperature PMT: no matching PCH temperature descriptor");
                device.Dispose();
                return false;
            }

            _device = device;
            _pchByteOffset = pchOffset;
            _barSize = barSize;
            return true;
        }
    }

    public bool TryRead(out double temperatureC, out string source)
    {
        temperatureC = 0;
        source = string.Empty;
        if (AppEnvironment.IsSafeMode) return false;
        lock (_gate)
        {
            if (_device is null && !TryInitialize()) return false;
            if (_device is null || _pchByteOffset < 0) return false;
            try
            {
                int aligned = _pchByteOffset & ~3;
                if (!TryReadDword(_device, aligned, out var dword)) return false;
                int shift = (_pchByteOffset & 3) * 8;
                int raw = (int)((dword >> shift) & 0xFF);
                if (raw is < 5 or > 115) return false;
                temperatureC = raw;
                source = "PawnIO PMT (PCH TSS)";
                return true;
            }
            catch (Exception ex)
            {
                AppEnvironment.Log("PCH temperature PMT read failed", ex);
                return false;
            }
        }
    }

    private static bool TryReadIdentity(PawnIoDevice device, out ulong barSize)
    {
        barSize = 0;
        if (!device.TryExecute("ioctl_identity", null, 4, out var id)) return false;
        barSize = id[3];
        return true;
    }

    private static bool TryReadDword(PawnIoDevice device, int offset, out uint value)
    {
        value = 0;
        if (offset < 0 || !device.TryExecute("ioctl_read_dword", [(ulong)offset], 1, out var result)) return false;
        value = (uint)result[0];
        return true;
    }

    private sealed class PmtDescriptor
    {
        public uint AggregatorId { get; init; }
        public int HeaderOffset { get; init; }
        public int PchOffset { get; init; }
    }

    private static int DiscoverPchOffsetFromInstalledDefinitions(PawnIoDevice device, ulong barSize)
    {
        foreach (var descriptor in LoadInstalledDescriptors())
        {
            if (descriptor.HeaderOffset < 0 || (ulong)descriptor.HeaderOffset + 4 > barSize ||
                descriptor.PchOffset < 0 || (ulong)descriptor.PchOffset + 1 > barSize)
                continue;
            if (TryReadDword(device, descriptor.HeaderOffset, out var header) &&
                header == descriptor.AggregatorId)
                return descriptor.PchOffset;
        }
        return -1;
    }

    private static List<PmtDescriptor> LoadInstalledDescriptors()
    {
        var result = new List<PmtDescriptor>();
        try
        {
            string repository = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "System32", "DriverStore", "FileRepository");
            if (!Directory.Exists(repository)) return result;

            foreach (var package in Directory.EnumerateDirectories(repository, "pmtprovider_sw.inf_amd64_*"))
            {
                string deps = Path.Combine(package, "Dependencies");
                if (!Directory.Exists(deps)) continue;
                foreach (var file in Directory.EnumerateFiles(deps, "*_aggr.xml"))
                {
                    try
                    {
                        var info = new FileInfo(file);
                        if (!info.Exists || info.Length > 4 * 1024 * 1024) continue;
                        string text = File.ReadAllText(file);
                        if (text.IndexOf("PchTemp", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        result.AddRange(ParseDescriptors(text));
                    }
                    catch { /* ignore unreadable or unexpected definition files */ }
                }
            }
        }
        catch { /* DriverStore access is optional discovery only */ }
        return result;
    }

    private static IEnumerable<PmtDescriptor> ParseDescriptors(string text)
    {
        var result = new List<PmtDescriptor>();
        var idMatch = UniqueIdRegex().Match(text);
        if (!idMatch.Success) return result;
        uint aggregatorId = uint.Parse(idMatch.Groups[1].Value[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);

        int headerOffset = -1;
        int pchOffset = -1;
        foreach (Match groupMatch in SampleGroupRegex().Matches(text))
        {
            string group = groupMatch.Value;
            var descMatch = GroupDescriptionRegex().Match(group);
            if (!descMatch.Success) continue;
            int groupOffset = int.Parse(descMatch.Groups[1].Value[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);

            if (group.Contains("name=\"LocalVersion\"", StringComparison.Ordinal) &&
                group.Contains("name=\"ProductId\"", StringComparison.Ordinal) &&
                group.Contains("name=\"Sourceid\"", StringComparison.Ordinal))
                headerOffset = groupOffset;

            foreach (Match sample in SampleRegex().Matches(group))
            {
                string attrs = sample.Groups[1].Value;
                var nameMatch = NameAttributeRegex().Match(attrs);
                var typeMatch = DataTypeAttributeRegex().Match(attrs);
                if (!nameMatch.Success || !string.Equals(nameMatch.Groups[1].Value, "PchTemp", StringComparison.OrdinalIgnoreCase)) continue;
                if (typeMatch.Success && typeMatch.Groups[1].Value.IndexOf("temperature", StringComparison.OrdinalIgnoreCase) < 0) continue;

                string body = sample.Groups[2].Value;
                var sizeMatch = SizeRegex().Match(body);
                var lsbMatch = LsbRegex().Match(body);
                var msbMatch = MsbRegex().Match(body);
                if (!sizeMatch.Success || !lsbMatch.Success || !msbMatch.Success) continue;
                if (!int.TryParse(sizeMatch.Groups[1].Value, out int size) || size != 8) continue;
                if (!int.TryParse(lsbMatch.Groups[1].Value, out int lsb) || lsb % 8 != 0) continue;
                if (!int.TryParse(msbMatch.Groups[1].Value, out int msb) || msb != lsb + 7) continue;
                pchOffset = groupOffset + lsb / 8;
            }
        }
        if (headerOffset >= 0 && pchOffset >= 0)
            result.Add(new PmtDescriptor { AggregatorId = aggregatorId, HeaderOffset = headerOffset, PchOffset = pchOffset });
        return result;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _device?.Dispose();
            _device = null;
        }
    }
}
