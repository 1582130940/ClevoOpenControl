// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using ClevoOpenControl.Models;
using Microsoft.Win32;

namespace ClevoOpenControl.Services.Hardware;

public sealed record HardwareInfoField(string LabelKey, string Value, string? GroupPrefix = null);

public sealed record HardwareInfoSection(
    string TitleKey,
    string IconKind,
    string Summary,
    IReadOnlyList<HardwareInfoField> Details);

public sealed record HardwareInventorySnapshot(
    DateTime CapturedAt,
    string SystemModel,
    string OsSummary,
    TimeSpan Uptime,
    IReadOnlyList<HardwareInfoSection> Sections);

/// <summary>
/// On-demand read-only hardware inventory collector combining WMI, Registry, DXGI (>4 GB VRAM),
/// JEDEC SMBIOS memory decoding, NVMe/ATA SMART health and EDID display panel decoding.
/// Never runs during startup or background telemetry polling.
/// </summary>
public sealed class HardwareInventoryService
{
    private readonly HardwareService _hardware;

    public HardwareInventoryService(HardwareService hardware) => _hardware = hardware;

    public HardwareInventorySnapshot Capture(LocalizationService loc)
    {
        var driverMap = ReadSignedDriverMap();
        var boardTask = Task.Run(() => BuildSystemAndBoard(loc));
        var cpuTask = Task.Run(() => BuildCpuSection(loc));
        var memTask = Task.Run(() => BuildMemorySection(loc));
        var gpuTask = Task.Run(() => BuildGpuSection(loc));
        var npuTask = Task.Run(() => BuildNpuSection(driverMap));
        var displayTask = Task.Run(() => BuildDisplaySection(loc));
        var storageTask = Task.Run(() => BuildStorageSection(loc));
        var batteryTask = Task.Run(() => BuildBatterySection(loc));
        var audioTask = Task.Run(() => BuildAudioSection(driverMap));
        var netTask = Task.Run(() => BuildNetworkSection(loc, driverMap));
        var btTask = Task.Run(() => BuildBluetoothSection(driverMap));
        var camTask = Task.Run(() => BuildCameraSection(driverMap));
        Task.WaitAll(boardTask, cpuTask, memTask, gpuTask, npuTask, displayTask, storageTask, batteryTask, audioTask, netTask, btTask, camTask);

        var (model, osSummary, boardSection) = boardTask.Result;
        var sections = new List<HardwareInfoSection>(12)
        {
            boardSection,
            cpuTask.Result,
            memTask.Result,
            gpuTask.Result,
        };
        if (npuTask.Result is { } npu) sections.Add(npu);
        sections.Add(displayTask.Result);
        sections.Add(storageTask.Result);
        if (batteryTask.Result is { } battery) sections.Add(battery);
        if (audioTask.Result is { } audio) sections.Add(audio);
        if (netTask.Result is { } network) sections.Add(network);
        if (btTask.Result is { } bt) sections.Add(bt);
        if (camTask.Result is { } cam) sections.Add(cam);

        var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        return new HardwareInventorySnapshot(DateTime.Now, model, osSummary, uptime, sections);
    }

    private sealed record DriverMeta(string Name, string Manufacturer, string Version, string Date, string DeviceClass, string DeviceId);

    private static readonly (string ClassName, string Guid)[] DriverClassGuids =
    [
        ("MEDIA", "{4d36e96c-e325-11ce-bfc1-08002be10318}"),
        ("NET", "{4d36e972-e325-11ce-bfc1-08002be10318}"),
        ("BLUETOOTH", "{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}"),
        ("ComputeAccelerator", "{f01a9d53-3ff6-48d2-9f97-c8a7004be10c}"),
        ("CAMERA", "{ca3e7ab9-b4c3-4ae6-8251-579ef933890f}"),
    ];

    private static string NormalizeDriverDate(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string s = raw.Trim();
        // Registry DriverDate is M-d-yyyy (e.g. "11-3-2026"); normalize to yyyy-MM-dd.
        if (DateTime.TryParseExact(s, ["M-d-yyyy", "MM-dd-yyyy", "yyyy-MM-dd"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (s.Length >= 8 && s[..8].All(char.IsDigit))
            return $"{s[..4]}-{s[4..6]}-{s[6..8]}";
        return s;
    }

    /// <summary>
    /// Reads signed driver metadata directly from HKLM Control\Class subkeys (~3 ms)
    /// instead of Win32_PnPSignedDriver (~2+ seconds).
    /// </summary>
    private static List<DriverMeta> ReadSignedDriverMap()
    {
        var list = new List<DriverMeta>();
        if (AppEnvironment.IsSafeMode) return list;
        foreach (var (cls, guid) in DriverClassGuids)
        {
            try
            {
                using var classKey = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Class\{guid}");
                if (classKey is null) continue;
                foreach (string sub in classKey.GetSubKeyNames())
                {
                    if (sub.Length != 4 || !sub.All(char.IsDigit)) continue;
                    using var entry = classKey.OpenSubKey(sub);
                    if (entry is null) continue;
                    string name = (entry.GetValue("DriverDesc") as string ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    string mfg = (entry.GetValue("ProviderName") as string ?? string.Empty).Trim();
                    string ver = (entry.GetValue("DriverVersion") as string ?? string.Empty).Trim();
                    string date = NormalizeDriverDate(entry.GetValue("DriverDate") as string ?? string.Empty);
                    string id = (entry.GetValue("MatchingDeviceId") as string ?? string.Empty).Trim();
                    list.Add(new DriverMeta(name, mfg, ver, date, cls, id));
                }
            }
            catch { }
        }
        return list;
    }

    private static string LocalizeOsCaption(string caption, LocalizationService loc)
    {
        string text = caption.Replace("Microsoft ", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
        (string Key, string[] Patterns)[] editions =
        [
            ("HwInfo.Os.Enterprise", ["Enterprise", "企业版", "企業版"]),
            ("HwInfo.Os.Pro", ["Pro", "Professional", "专业版", "專業版"]),
            ("HwInfo.Os.Home", ["Home", "家庭版", "家用版"]),
            ("HwInfo.Os.Education", ["Education", "教育版"]),
        ];
        foreach (var (key, patterns) in editions)
        {
            foreach (var p in patterns)
            {
                int idx = text.IndexOf(p, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    text = string.Concat(text.AsSpan(0, idx), loc[key], text.AsSpan(idx + p.Length));
                    return text;
                }
            }
        }
        return text;
    }

    private static string CleanPlaceholder(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string s = new string(raw.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (s.Length == 0) return string.Empty;
        if (s.Equals("Not Applicable", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("Default string", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("To be filled by O.E.M.", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("None", StringComparison.OrdinalIgnoreCase) ||
            s.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ||
            s.All(c => c is '0' or ' ' or '_' or '.' or '-'))
            return string.Empty;
        return s;
    }

    private static string FormatCoreTopology(IReadOnlyList<ProcessorCoreClassInfo> classes)
    {
        var ordered = classes.OrderByDescending(c => c.EfficiencyClass).ToList();
        if (ordered.Count == 2)
            return $"{ordered[0].CoreCount}P + {ordered[1].CoreCount}E";
        if (ordered.Count == 3)
            return $"{ordered[0].CoreCount}P + {ordered[1].CoreCount}E + {ordered[2].CoreCount}LPE";
        return string.Join(" + ", ordered.Select(c =>
            $"{c.CoreCount}{(c.IsPerformanceClass ? "P" : "E")}"));
    }

    private (string Model, string OsSummary, HardwareInfoSection BoardSection) BuildSystemAndBoard(LocalizationService loc)
    {
        var caps = _hardware.Capabilities;
        var sys = _hardware.Os.GetSystemInfo();
        string osProduct = LocalizeOsCaption(sys.OsProduct, loc);
        string arch = RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "ARM64",
            Architecture.X86 => "x86",
            var a => a.ToString(),
        };
        string osHeadline = string.IsNullOrWhiteSpace(osProduct)
            ? sys.OsVersion
            : (osProduct.Contains(arch, StringComparison.OrdinalIgnoreCase) ? osProduct : $"{osProduct} {arch}");
        string osSubline = string.Join(" · ",
            new[] { sys.OsDisplayVersion, sys.OsBuild }.Where(s => !string.IsNullOrWhiteSpace(s)));
        string osSummary = string.IsNullOrWhiteSpace(osSubline) ? osHeadline : $"{osHeadline}\n{osSubline}";
        if (string.IsNullOrWhiteSpace(osSummary)) osSummary = Environment.OSVersion.VersionString;
        string osFlat = osSummary.Replace("\n", " · ");

        string biosVendor = CleanPlaceholder(sys.BiosVendor);
        string biosVersion = CleanPlaceholder(sys.BiosVersion);
        string biosDate = CleanPlaceholder(sys.BiosDate);
        string boardVendor = CleanPlaceholder(sys.BoardManufacturer);
        string boardProduct = !string.IsNullOrWhiteSpace(caps.BoardName)
            ? caps.BoardName
            : CleanPlaceholder(sys.BoardProduct);
        string boardSerial = CleanPlaceholder(sys.BoardSerial);
        string boardVersion = CleanPlaceholder(sys.BoardVersion);

        string rawModel = !string.IsNullOrWhiteSpace(caps.Model) ? caps.Model : boardProduct;
        string modelDisplay = string.IsNullOrWhiteSpace(boardVendor) ||
                              rawModel.StartsWith(boardVendor, StringComparison.OrdinalIgnoreCase)
            ? rawModel
            : $"{boardVendor} {rawModel}";
        string boardDisplay = string.IsNullOrWhiteSpace(boardVendor) ||
                              boardProduct.StartsWith(boardVendor, StringComparison.OrdinalIgnoreCase)
            ? boardProduct
            : $"{boardVendor} {boardProduct}";
        string biosSummary = string.Join(" ", new[] { biosVersion, string.IsNullOrWhiteSpace(biosDate) ? "" : $"({biosDate})" }.Where(s => !string.IsNullOrWhiteSpace(s)));
        string boardLine = string.IsNullOrWhiteSpace(biosSummary) ? boardDisplay : $"{boardDisplay} · BIOS {biosSummary}";

        var details = new List<HardwareInfoField>();
        if (!string.IsNullOrWhiteSpace(boardDisplay)) details.Add(new("HwInfo.Motherboard", boardDisplay));
        if (!string.IsNullOrWhiteSpace(boardVersion)) details.Add(new("HwInfo.Version", boardVersion));
        if (!string.IsNullOrWhiteSpace(boardSerial)) details.Add(new("HwInfo.Serial", boardSerial));
        if (!string.IsNullOrWhiteSpace(biosVersion))
            details.Add(new("HwInfo.Bios", string.Join(" · ", new[] { biosVendor, biosVersion, biosDate }.Where(s => !string.IsNullOrWhiteSpace(s)))));
        details.Add(new("HwInfo.Os", osFlat));

        var section = new HardwareInfoSection("HwInfo.Section.Board", "Board",
            string.IsNullOrWhiteSpace(boardLine) ? loc["Common.NotAvailable"] : boardLine, details);
        return (string.IsNullOrWhiteSpace(modelDisplay) ? loc["Common.NotAvailable"] : modelDisplay, osSummary, section);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLogicalProcessorInformationEx(
        int relationshipType,
        byte[]? buffer,
        ref uint returnLength);

    private static (string L1Data, string L1Inst, string L2, string L3) ReadCpuCacheTopology()
    {
        if (AppEnvironment.IsSafeMode)
            return ("8 × 48 KB + 16 × 32 KB", "8 × 64 KB + 16 × 64 KB", "8 × 3 MB + 4 × 4 MB", "36 MB");
        try
        {
            const int relationCache = 2;
            uint len = 0;
            GetLogicalProcessorInformationEx(relationCache, null, ref len);
            if (len == 0 || len > 1024 * 1024) return (string.Empty, string.Empty, string.Empty, string.Empty);
            var buf = new byte[len];
            if (!GetLogicalProcessorInformationEx(relationCache, buf, ref len))
                return (string.Empty, string.Empty, string.Empty, string.Empty);

            var counts = new Dictionary<(byte Level, int Type, uint Size), int>();
            int pos = 0;
            while (pos + 20 <= len)
            {
                int rel = BitConverter.ToInt32(buf, pos);
                uint size = BitConverter.ToUInt32(buf, pos + 4);
                if (size < 20 || pos + size > len) break;
                if (rel == relationCache)
                {
                    byte level = buf[pos + 8];
                    uint cacheSize = BitConverter.ToUInt32(buf, pos + 12);
                    int cacheType = BitConverter.ToInt32(buf, pos + 16); // 0=Unified, 1=Inst, 2=Data
                    if (level is >= 1 and <= 3 && cacheSize > 0)
                    {
                        var key = (level, cacheType, cacheSize);
                        counts[key] = counts.TryGetValue(key, out int c) ? c + 1 : 1;
                    }
                }
                pos += (int)size;
            }

            static string FormatSize(uint bytes) =>
                bytes >= 1024 * 1024 ? $"{bytes / (1024.0 * 1024.0):0.#} MB" : $"{bytes / 1024.0:0.#} KB";

            string FormatBucket(byte level, int? typeFilter)
            {
                var entries = counts
                    .Where(kv => kv.Key.Level == level && (!typeFilter.HasValue || kv.Key.Type == typeFilter.Value))
                    .OrderByDescending(kv => kv.Key.Size)
                    .Select(kv => kv.Value > 1 ? $"{kv.Value} × {FormatSize(kv.Key.Size)}" : FormatSize(kv.Key.Size))
                    .ToList();
                return string.Join(" + ", entries);
            }

            return (
                FormatBucket(1, 2),
                FormatBucket(1, 1),
                FormatBucket(2, null),
                FormatBucket(3, null));
        }
        catch
        {
            return (string.Empty, string.Empty, string.Empty, string.Empty);
        }
    }

    private HardwareInfoSection BuildCpuSection(LocalizationService loc)
    {
        var caps = _hardware.Capabilities;
        string cpuName = caps.CpuName;
        string socket = string.Empty;
        int cores = 0, threads = Environment.ProcessorCount, baseMhz = 0, l2Kb = 0, l3Kb = 0;
        if (AppEnvironment.IsSafeMode)
        {
            cpuName = SafeModeData.CpuName;
            socket = "BGA";
            cores = 24;
            threads = 32;
            baseMhz = 2700;
            l2Kb = 40960;
            l3Kb = 36864;
        }
        else
        {
            try
            {
                using var s = new ManagementObjectSearcher(
                    "SELECT Name, SocketDesignation, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, L2CacheSize, L3CacheSize FROM Win32_Processor");
                foreach (ManagementObject o in WmiQuery.Objects(s))
                {
                    if (string.IsNullOrWhiteSpace(cpuName)) cpuName = (o["Name"] as string ?? string.Empty).Trim();
                    socket = CleanPlaceholder(o["SocketDesignation"] as string);
                    if (o["NumberOfCores"] is not null) int.TryParse(o["NumberOfCores"]!.ToString(), out cores);
                    if (o["NumberOfLogicalProcessors"] is not null) int.TryParse(o["NumberOfLogicalProcessors"]!.ToString(), out threads);
                    if (o["MaxClockSpeed"] is not null) int.TryParse(o["MaxClockSpeed"]!.ToString(), out baseMhz);
                    if (o["L2CacheSize"] is not null) int.TryParse(o["L2CacheSize"]!.ToString(), out l2Kb);
                    if (o["L3CacheSize"] is not null) int.TryParse(o["L3CacheSize"]!.ToString(), out l3Kb);
                    break;
                }
            }
            catch { }
        }

        var (l1Data, l1Inst, l2Detail, l3Detail) = ReadCpuCacheTopology();

        var sumParts = new List<string> { cpuName };
        if (cores > 0) sumParts.Add($"{cores}C / {threads}T");
        if (l2Kb > 0) sumParts.Add($"L2 {l2Kb / 1024.0:0.#} MB");
        if (l3Kb > 0) sumParts.Add($"L3 {l3Kb / 1024.0:0.#} MB");

        var details = new List<HardwareInfoField> { new("HwInfo.Processor", cpuName) };
        if (cores > 0) details.Add(new("HwInfo.CoresThreads", $"{cores}C / {threads}T"));
        if (caps.ProcessorClasses.Count > 1)
            details.Add(new("HwInfo.Topology", FormatCoreTopology(caps.ProcessorClasses)));
        if (!string.IsNullOrWhiteSpace(socket)) details.Add(new("HwInfo.Socket", socket));
        if (baseMhz > 0) details.Add(new("HwInfo.BaseClock", $"{baseMhz} MHz"));
        if (!string.IsNullOrWhiteSpace(l1Data)) details.Add(new("HwInfo.L1Data", l1Data));
        if (!string.IsNullOrWhiteSpace(l1Inst)) details.Add(new("HwInfo.L1Inst", l1Inst));
        if (!string.IsNullOrWhiteSpace(l2Detail)) details.Add(new("HwInfo.L2Cache", l2Detail));
        else if (l2Kb > 0) details.Add(new("HwInfo.L2Cache", $"{l2Kb / 1024.0:0.#} MB"));
        if (!string.IsNullOrWhiteSpace(l3Detail)) details.Add(new("HwInfo.L3Cache", l3Detail));
        else if (l3Kb > 0) details.Add(new("HwInfo.L3Cache", $"{l3Kb / 1024.0:0.#} MB"));
        return new HardwareInfoSection("HwInfo.Section.Cpu", "Cpu", string.Join(" · ", sumParts), details);
    }

    private HardwareInfoSection? BuildNpuSection(List<DriverMeta> drivers)
    {
        string? npu = _hardware.Capabilities.NpuName;
        var match = drivers.FirstOrDefault(d =>
            d.DeviceClass.Equals("ComputeAccelerator", StringComparison.OrdinalIgnoreCase) ||
            d.Name.Contains("NPU", StringComparison.OrdinalIgnoreCase) ||
            d.Name.Contains("AI Boost", StringComparison.OrdinalIgnoreCase) ||
            d.Name.Contains("Neural", StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrWhiteSpace(npu) && match is null) return null;

        string name = !string.IsNullOrWhiteSpace(npu) ? npu.Trim() : match!.Name;
        var details = new List<HardwareInfoField> { new("HwInfo.Model", name) };
        if (match is not null && !string.IsNullOrWhiteSpace(match.Version))
            details.Add(new("HwInfo.Driver", string.IsNullOrWhiteSpace(match.Date) ? match.Version : $"{match.Version} ({match.Date})"));
        string summary = match is not null && !string.IsNullOrWhiteSpace(match.Version)
            ? $"{name} · {match.Version}" : name;
        return new HardwareInfoSection("HwInfo.Section.Npu", "Cpu", summary, details);
    }

    private HardwareInfoSection BuildGpuSection(LocalizationService loc)
    {
        var caps = _hardware.Capabilities;
        var wmiGpus = new Dictionary<string, (string Version, string Date, string VideoProc, string PnpId, string Mode)>(StringComparer.OrdinalIgnoreCase);
        if (!AppEnvironment.IsSafeMode)
        {
            try
            {
                using var s = new ManagementObjectSearcher(
                    "SELECT Name, DriverVersion, DriverDate, VideoProcessor, PNPDeviceID, CurrentHorizontalResolution, CurrentVerticalResolution, CurrentRefreshRate FROM Win32_VideoController");
                foreach (ManagementObject o in WmiQuery.Objects(s))
                {
                    string name = (o["Name"] as string ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    string ver = (o["DriverVersion"] as string ?? string.Empty).Trim();
                    string rawDate = (o["DriverDate"] as string ?? string.Empty).Trim();
                    string date = rawDate.Length >= 8 ? $"{rawDate[..4]}-{rawDate[4..6]}-{rawDate[6..8]}" : string.Empty;
                    string proc = CleanPlaceholder(o["VideoProcessor"] as string);
                    string pnp = (o["PNPDeviceID"] as string ?? string.Empty).Trim();
                    string mode = string.Empty;
                    if (o["CurrentHorizontalResolution"] is not null && o["CurrentVerticalResolution"] is not null)
                    {
                        string hz = o["CurrentRefreshRate"] is not null ? $" @ {o["CurrentRefreshRate"]} Hz" : string.Empty;
                        mode = $"{o["CurrentHorizontalResolution"]}×{o["CurrentVerticalResolution"]}{hz}";
                    }
                    wmiGpus[name] = (ver, date, proc, pnp, mode);
                }
            }
            catch { }
        }

        var details = new List<HardwareInfoField>();
        var summaryLines = new List<string>();
        bool multiGpu = caps.Gpus.Count > 1;
        for (int i = 0; i < caps.Gpus.Count; i++)
        {
            var gpu = caps.Gpus[i];
            string? prefix = multiGpu ? $"GPU {i + 1}" : null;
            double? vramMb = _hardware.Os.GetGpuMemoryTotalMb(gpu.Name, gpu.NvidiaIndex >= 0 ? gpu.NvidiaIndex : null);
            string vramText = vramMb is > 0 ? $"{vramMb.Value / 1024.0:0.#} GB" : string.Empty;
            string line = string.IsNullOrWhiteSpace(vramText) ? gpu.Name : $"{gpu.Name} ({vramText})";
            summaryLines.Add(line);
            details.Add(new(multiGpu ? $"GPU {i + 1}" : "HwInfo.Adapter", line));
            if (!string.IsNullOrWhiteSpace(vramText)) details.Add(new("HwInfo.Vram", vramText, prefix));
            if (wmiGpus.TryGetValue(gpu.Name, out var info))
            {
                if (!string.IsNullOrWhiteSpace(info.VideoProc) && !info.VideoProc.Equals(gpu.Name, StringComparison.OrdinalIgnoreCase))
                    details.Add(new("HwInfo.VideoProcessor", info.VideoProc, prefix));
                if (!string.IsNullOrWhiteSpace(info.Version))
                    details.Add(new("HwInfo.Driver", string.IsNullOrWhiteSpace(info.Date) ? info.Version : $"{info.Version} ({info.Date})", prefix));
                if (!string.IsNullOrWhiteSpace(info.Mode))
                    details.Add(new("HwInfo.CurrentMode", info.Mode, prefix));
            }
        }
        if (summaryLines.Count == 0 && !string.IsNullOrWhiteSpace(caps.GpuName))
        {
            summaryLines.Add(caps.GpuName);
            details.Add(new("HwInfo.Adapter", caps.GpuName));
        }
        return new HardwareInfoSection("HwInfo.Section.Gpu", "Gpu", string.Join("\n", summaryLines), details);
    }

    private HardwareInfoSection BuildMemorySection(LocalizationService loc)
    {
        var mem = _hardware.Os.GetMemoryHardwareInfo();
        var serialByLocator = new Dictionary<string, (string Serial, int VoltageMv)>(StringComparer.OrdinalIgnoreCase);
        if (!AppEnvironment.IsSafeMode)
        {
            try
            {
                using var s = new ManagementObjectSearcher("SELECT DeviceLocator, SerialNumber, ConfiguredVoltage FROM Win32_PhysicalMemory");
                foreach (ManagementObject o in WmiQuery.Objects(s))
                {
                    string locStr = (o["DeviceLocator"] as string ?? string.Empty).Trim();
                    string serial = CleanPlaceholder(o["SerialNumber"] as string);
                    int mv = o["ConfiguredVoltage"] is not null && int.TryParse(o["ConfiguredVoltage"]!.ToString(), out int v) ? v : 0;
                    if (!string.IsNullOrWhiteSpace(locStr)) serialByLocator[locStr] = (serial, mv);
                }
            }
            catch { }
        }

        var details = new List<HardwareInfoField>();
        string summary = loc["Common.NotAvailable"];
        if (mem is not null)
        {
            var parts = new List<string>();
            if (mem.TotalGb > 0) parts.Add($"{Math.Round(mem.TotalGb):0} GB");
            if (!string.IsNullOrWhiteSpace(mem.Type))
                parts.Add(mem.SpeedMts > 0 ? $"{mem.Type}-{mem.SpeedMts} MT/s" : mem.Type);
            else if (mem.SpeedMts > 0)
                parts.Add($"{mem.SpeedMts} MT/s");
            parts.Add($"{mem.Modules}/{mem.Slots}");
            summary = string.Join(" · ", parts);

            for (int i = 0; i < mem.ModuleDetails.Count; i++)
            {
                var m = mem.ModuleDetails[i];
                string vendor = JedecVendorRegistry.Normalize(m.Manufacturer);
                var headParts = new List<string>();
                if (!string.IsNullOrWhiteSpace(vendor)) headParts.Add(vendor);
                if (!string.IsNullOrWhiteSpace(m.PartNumber)) headParts.Add(m.PartNumber);
                if (m.CapacityGb is > 0) headParts.Add($"({Math.Round(m.CapacityGb.Value):0} GB)");
                string label = !string.IsNullOrWhiteSpace(m.Locator)
                    ? MemoryModuleLabels.Friendly(m.Locator)
                    : $"DIMM {i + 1}";
                details.Add(new(label, string.Join(" ", headParts)));

                var specParts = new List<string>();
                if (m.SpeedMts is > 0) specParts.Add($"{m.SpeedMts} MT/s");
                if (serialByLocator.TryGetValue(m.Locator, out var extra))
                {
                    if (extra.VoltageMv is >= 500 and <= 2000) specParts.Add($"{extra.VoltageMv / 1000.0:0.00} V");
                    if (!string.IsNullOrWhiteSpace(extra.Serial)) specParts.Add($"SN {extra.Serial}");
                }
                if (specParts.Count > 0)
                    details.Add(new("HwInfo.Spec", string.Join(" · ", specParts), label));
            }
        }
        return new HardwareInfoSection("HwInfo.Section.Memory", "Memory", summary, details);
    }

    private static string FormatDataVolume(double tb) =>
        tb >= 1.0 ? $"{tb:0.##} TB" : $"{tb * 1000.0:0.#} GB";

    private HardwareInfoSection BuildStorageSection(LocalizationService loc)
    {
        var details = new List<HardwareInfoField>();
        var summaryLines = new List<string>();
        if (AppEnvironment.IsSafeMode)
        {
            summaryLines.Add("Samsung 990 PRO 1TB (1 TB) · 99% · 34 °C");
            details.Add(new("Disk 0", "Samsung 990 PRO 1TB (1 TB)"));
            details.Add(new("HwInfo.Interface", "SCSI · NVMe 2.0", "Disk 0"));
            details.Add(new("HwInfo.HealthInfo", $"99% · 42 {loc["HwInfo.PowerCyclesUnit"]} · 120 {loc["HwInfo.HoursUnit"]} · 34 °C", "Disk 0"));
            details.Add(new("HwInfo.DataIo", $"{loc["HwInfo.ReadLabel"]} 1.8 TB · {loc["HwInfo.WriteLabel"]} 2.4 TB", "Disk 0"));
        }
        else
        {
            try
            {
                var rawDisks = new List<(int Index, string Model, double SizeGb, string Interface, string Firmware, string Serial)>();
                using var s = new ManagementObjectSearcher(
                    "SELECT Index, Model, Size, InterfaceType, FirmwareRevision, SerialNumber, MediaLoaded FROM Win32_DiskDrive");
                foreach (ManagementObject o in WmiQuery.Objects(s))
                {
                    // Skip empty card readers / passthrough shells with no media loaded or 0 capacity.
                    if (o["MediaLoaded"] is bool loaded && !loaded) continue;
                    double sizeGb = o["Size"] is not null && double.TryParse(o["Size"]!.ToString(), out double bytes)
                        ? bytes / 1_000_000_000.0 : 0;
                    if (sizeGb <= 0.1) continue;
                    int index = o["Index"] is not null && int.TryParse(o["Index"]!.ToString(), out int idx) ? idx : int.MaxValue;
                    string model = (o["Model"] as string ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(model)) continue;
                    string iface = CleanPlaceholder(o["InterfaceType"] as string);
                    string fw = CleanPlaceholder(o["FirmwareRevision"] as string);
                    string serial = CleanPlaceholder(o["SerialNumber"] as string);
                    rawDisks.Add((index, model, sizeGb, iface, fw, serial));
                }
                foreach (var disk in rawDisks.OrderBy(d => d.Index))
                {
                    int index = disk.Index == int.MaxValue ? -1 : disk.Index;
                    string sizeText = disk.SizeGb >= 1000 ? $"{disk.SizeGb / 1000.0:0.##} TB" : $"{disk.SizeGb:0} GB";
                    var smart = DiskSmartReader.TryRead(index);
                    string ifaceDesc = DiskSmartReader.DescribeInterface(index, disk.Interface, disk.Model);

                    var sumParts = new List<string> { $"{disk.Model} ({sizeText})" };
                    if (smart?.RemainingLifePercent is int lifeSum) sumParts.Add($"{loc["HwInfo.Health"]} {lifeSum}%");
                    if (smart?.TemperatureC is double tempSum) sumParts.Add($"{tempSum:0} °C");
                    summaryLines.Add(string.Join(" · ", sumParts));

                    // Structured individual rows per drive (omit unavailable fields)
                    string diskTag = $"Disk {Math.Max(0, index)}";
                    details.Add(new(diskTag, $"{disk.Model} ({sizeText})"));
                    if (!string.IsNullOrWhiteSpace(ifaceDesc))
                        details.Add(new("HwInfo.Interface", ifaceDesc, diskTag));
                    var fwSn = new List<string>(2);
                    if (!string.IsNullOrWhiteSpace(disk.Firmware)) fwSn.Add($"FW {disk.Firmware}");
                    if (!string.IsNullOrWhiteSpace(disk.Serial)) fwSn.Add($"SN {disk.Serial}");
                    if (fwSn.Count > 0)
                        details.Add(new("HwInfo.FirmwareSerial", string.Join(" · ", fwSn), diskTag));
                    if (smart is not null)
                    {
                        var healthParts = new List<string>(4);
                        if (smart.RemainingLifePercent is int life) healthParts.Add($"{life}%");
                        if (smart.PowerCycles is ulong cycles) healthParts.Add($"{cycles} {loc["HwInfo.PowerCyclesUnit"]}");
                        if (smart.PowerOnHours is ulong hrs) healthParts.Add($"{hrs} {loc["HwInfo.HoursUnit"]}");
                        if (smart.TemperatureC is double temp) healthParts.Add($"{temp:0} °C");
                        if (healthParts.Count > 0)
                            details.Add(new("HwInfo.HealthInfo", string.Join(" · ", healthParts), diskTag));

                        var ioParts = new List<string>(2);
                        if (smart.TotalReadTb is double rTb) ioParts.Add($"{loc["HwInfo.ReadLabel"]} {FormatDataVolume(rTb)}");
                        if (smart.TotalWrittenTb is double wTb) ioParts.Add($"{loc["HwInfo.WriteLabel"]} {FormatDataVolume(wTb)}");
                        if (ioParts.Count > 0)
                            details.Add(new("HwInfo.DataIo", string.Join(" · ", ioParts), diskTag));
                    }
                }
            }
            catch { }
        }
        return new HardwareInfoSection("HwInfo.Section.Storage", "Disk",
            summaryLines.Count > 0 ? string.Join("\n", summaryLines) : loc["Common.NotAvailable"], details);
    }

    private HardwareInfoSection BuildDisplaySection(LocalizationService loc)
    {
        var displays = DisplayInfoService.GetAllActiveDisplays();
        var details = new List<HardwareInfoField>();
        var summaryLines = new List<string>();
        for (int i = 0; i < displays.Count; i++)
        {
            var d = displays[i];
            string shortTitle = !string.IsNullOrWhiteSpace(d.DisplayName) ? d.DisplayName : d.DisplayId;
            var specParts = new List<string>();
            if (d.DiagonalInch is double sd) specParts.Add($"{sd:0.#}\"");
            if (d.PreferredWidth > 0 && d.PreferredHeight > 0) specParts.Add($"{d.PreferredWidth}×{d.PreferredHeight}");
            if (d.PreferredRefreshRate > 0) specParts.Add($"{d.PreferredRefreshRate} Hz");
            summaryLines.Add(specParts.Count > 0 ? $"{shortTitle} [{string.Join(" ", specParts)}]" : shortTitle);

            // Multi-row structured details per display
            string dispTag = $"Display {i + 1}";
            string? dispPrefix = displays.Count > 1 ? dispTag : null;
            var idParts = new List<string> { shortTitle };
            if (!string.IsNullOrWhiteSpace(d.DisplayId) && !shortTitle.Contains(d.DisplayId, StringComparison.OrdinalIgnoreCase))
                idParts.Add(d.DisplayId);
            details.Add(new(dispTag, string.Join(" · ", idParts)));

            if (d.PreferredWidth > 0 && d.PreferredHeight > 0)
            {
                var modeParts = new List<string>
                {
                    d.PreferredRefreshRate > 0
                        ? $"{d.PreferredWidth} × {d.PreferredHeight} @ {d.PreferredRefreshRate} Hz"
                        : $"{d.PreferredWidth} × {d.PreferredHeight}",
                };
                if (!string.IsNullOrWhiteSpace(d.AspectRatio)) modeParts.Add(d.AspectRatio);
                details.Add(new("HwInfo.Resolution", string.Join(" · ", modeParts), dispPrefix));
            }

            var sizeParts = new List<string>();
            if (d.DiagonalInch is double diag) sizeParts.Add($"{diag:0.#}\"");
            if (d.WidthMm > 0 && d.HeightMm > 0) sizeParts.Add($"{d.WidthMm} × {d.HeightMm} mm");
            if (d.PixelDensity is double ppi) sizeParts.Add($"{ppi:0} PPI");
            if (sizeParts.Count > 0) details.Add(new("HwInfo.PanelSize", string.Join(" · ", sizeParts), dispPrefix));

            if (d.BitsPerChannel is int bpc)
                details.Add(new("HwInfo.ColorDepth", $"{bpc}-bit", dispPrefix));
            if (!string.IsNullOrWhiteSpace(d.InputInterface))
                details.Add(new("HwInfo.Interface", d.InputInterface, dispPrefix));
            if (d.Gamma is double gamma)
                details.Add(new("HwInfo.Gamma", $"{gamma:0.00}", dispPrefix));
            if (d.ManufactureYear is int yr)
                details.Add(new("HwInfo.ManufactureDate",
                    d.ManufactureWeek is int wk ? $"{yr}-W{wk:00}" : yr.ToString(CultureInfo.InvariantCulture), dispPrefix));
        }
        return new HardwareInfoSection("HwInfo.Section.Display", "Tv",
            summaryLines.Count > 0 ? string.Join("\n", summaryLines) : loc["Common.NotAvailable"], details);
    }

    private HardwareInfoSection? BuildBatterySection(LocalizationService loc)
    {
        if (!_hardware.Capabilities.HasBattery) return null;
        var details = new List<HardwareInfoField>();
        var info = _hardware.Os.GetBatteryDetails();
        string summary = loc["Common.NotAvailable"];
        if (info is not null && info.DesignCapacityWh is double designWh and > 0)
        {
            double? fullWh = info.FullChargeCapacityWh is > 0 ? info.FullChargeCapacityWh : null;
            double? health = info.HealthPercent ?? (fullWh.HasValue ? Math.Clamp(fullWh.Value / designWh * 100.0, 0, 100) : null);
            string model = !string.IsNullOrWhiteSpace(info.Model) ? info.Model : info.DeviceName ?? string.Empty;

            var sumParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(model)) sumParts.Add(model);
            sumParts.Add($"{loc["HwInfo.DesignCapacity"]} {designWh:0.#} Wh");
            if (fullWh.HasValue) sumParts.Add($"{loc["HwInfo.FullCapacity"]} {fullWh.Value:0.#} Wh");
            if (health.HasValue) sumParts.Add($"{loc["HwInfo.Health"]} {health.Value:0.#}%");
            if (info.CycleCount is > 0) sumParts.Add($"{loc["HwInfo.Cycles"]} {info.CycleCount.Value}");
            summary = string.Join(" · ", sumParts);

            string mfgModel = !string.IsNullOrWhiteSpace(info.Manufacturer) && !string.IsNullOrWhiteSpace(model) &&
                              !model.Contains(info.Manufacturer, StringComparison.OrdinalIgnoreCase)
                ? $"{info.Manufacturer} {model}"
                : !string.IsNullOrWhiteSpace(model) ? model : info.Manufacturer ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(mfgModel)) details.Add(new("HwInfo.Model", mfgModel));
            if (!string.IsNullOrWhiteSpace(info.Chemistry)) details.Add(new("HwInfo.Chemistry", info.Chemistry));
            if (!string.IsNullOrWhiteSpace(info.SerialNumber)) details.Add(new("HwInfo.Serial", info.SerialNumber));
            details.Add(new("HwInfo.DesignCapacity", $"{designWh:0.#} Wh"));
            if (fullWh.HasValue) details.Add(new("HwInfo.FullCapacity", $"{fullWh.Value:0.#} Wh"));
            if (health.HasValue) details.Add(new("HwInfo.Health", $"{health.Value:0.#}%"));
            if (info.VoltageV is double v and > 0) details.Add(new("HwInfo.Voltage", $"{v:0.00} V"));
            if (info.CycleCount is > 0) details.Add(new("HwInfo.Cycles", info.CycleCount.Value.ToString(CultureInfo.InvariantCulture)));
            if (info.ManufactureDate is DateTime mfg) details.Add(new("HwInfo.ManufactureDate", mfg.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        }
        return new HardwareInfoSection("HwInfo.Section.Battery", "Battery", summary, details);
    }

    private static AudioEndpointCap? MatchAudioEndpoint(string soundDevName, List<AudioEndpointCap> endpoints, HashSet<int> used)
    {
        for (int i = 0; i < endpoints.Count; i++)
        {
            if (used.Contains(i)) continue;
            var ep = endpoints[i];
            if (ep.AdapterName.Equals(soundDevName, StringComparison.OrdinalIgnoreCase))
            {
                used.Add(i);
                return ep;
            }
        }
        // Fuzzy match common vendor pairs (e.g. "Realtek High Definition Audio" <-> "Realtek(R) Audio")
        string normDev = soundDevName.Replace("(R)", "", StringComparison.OrdinalIgnoreCase)
            .Replace("High Definition", "", StringComparison.OrdinalIgnoreCase).Trim();
        for (int i = 0; i < endpoints.Count; i++)
        {
            if (used.Contains(i)) continue;
            var ep = endpoints[i];
            string normEp = ep.AdapterName.Replace("(R)", "", StringComparison.OrdinalIgnoreCase)
                .Replace("High Definition", "", StringComparison.OrdinalIgnoreCase).Trim();
            if (!string.IsNullOrWhiteSpace(normEp) &&
                (normDev.Contains(normEp, StringComparison.OrdinalIgnoreCase) ||
                 normEp.Contains(normDev, StringComparison.OrdinalIgnoreCase)))
            {
                used.Add(i);
                return ep;
            }
        }
        return null;
    }

    private static HardwareInfoSection? BuildAudioSection(List<DriverMeta> drivers)
    {
        var summaryLines = new List<string>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var details = new List<HardwareInfoField>();
        if (AppEnvironment.IsSafeMode)
        {
            summaryLines.Add("Realtek High Definition Audio · 32-bit / 192 kHz");
            details.Add(new("Audio 1", "Realtek High Definition Audio (Realtek)"));
            details.Add(new("HwInfo.MaxAudioFormat", "32-bit / 192 kHz · 2ch", "Audio 1"));
            details.Add(new("HwInfo.Driver", "6.0.9700.1", "Audio 1"));
        }
        else
        {
            var endpoints = MediaCapabilityReader.ReadAudioEndpoints();
            var usedEp = new HashSet<int>();
            int idx = 1;
            try
            {
                using var s = new ManagementObjectSearcher("SELECT Name, Manufacturer, Status FROM Win32_SoundDevice WHERE Status = 'OK'");
                foreach (ManagementObject o in WmiQuery.Objects(s))
                {
                    string name = (o["Name"] as string ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (!seenNames.Add(name)) continue;
                    string mfg = CleanPlaceholder(o["Manufacturer"] as string);
                    var drv = drivers.FirstOrDefault(d =>
                        d.DeviceClass.Equals("MEDIA", StringComparison.OrdinalIgnoreCase) &&
                        d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                    var ep = MatchAudioEndpoint(name, endpoints, usedEp);
                    string capSum = ep?.FormatSummary() ?? string.Empty;
                    summaryLines.Add(string.IsNullOrEmpty(capSum) ? name : $"{name} · {capSum}");

                    string audioTag = $"Audio {idx++}";
                    string displayAudio = !string.IsNullOrWhiteSpace(mfg) &&
                                          !name.Contains(mfg, StringComparison.OrdinalIgnoreCase)
                        ? $"{name} ({mfg})" : name;
                    details.Add(new(audioTag, displayAudio));
                    if (ep is not null && !string.IsNullOrEmpty(ep.FormatDetail()))
                        details.Add(new("HwInfo.MaxAudioFormat", ep.FormatDetail(), audioTag));
                    if (drv is not null && !string.IsNullOrWhiteSpace(drv.Version))
                        details.Add(new("HwInfo.Driver", string.IsNullOrWhiteSpace(drv.Date) ? drv.Version : $"{drv.Version} ({drv.Date})", audioTag));
                }
            }
            catch { }

            // Include unmatched active WASAPI endpoints (e.g. USB DACs whose WMI name is generic "USB 音频 2.0").
            for (int i = 0; i < endpoints.Count; i++)
            {
                if (usedEp.Contains(i)) continue;
                var ep = endpoints[i];
                string epTitle = !string.IsNullOrWhiteSpace(ep.AdapterName) ? ep.AdapterName : ep.EndpointName;
                if (string.IsNullOrWhiteSpace(epTitle) || !seenNames.Add(epTitle)) continue;
                string capSum = ep.FormatSummary();
                summaryLines.Add(string.IsNullOrEmpty(capSum) ? epTitle : $"{epTitle} · {capSum}");
                string audioTag = $"Audio {idx++}";
                details.Add(new(audioTag, epTitle));
                if (!string.IsNullOrEmpty(ep.FormatDetail()))
                    details.Add(new("HwInfo.MaxAudioFormat", ep.FormatDetail(), audioTag));
            }
        }
        if (summaryLines.Count == 0) return null;
        return new HardwareInfoSection("HwInfo.Section.Audio", "Audio", string.Join("\n", summaryLines), details);
    }

    private static readonly string[] VirtualNicMarkers =
    [
        "virtual", "vmware", "hyper-v", "virtualbox", "vbox", "tap-windows", "wintun",
        "zerotier", "tailscale", "wireguard", "openvpn", "loopback", "wan miniport",
        "bluetooth", "vethernet", "clash", "mihomo", "sing-box", "radmin", "npcap", "hamachi", "vpn",
    ];

    private static bool IsPhysicalHardwareNic(string name, string pnpId)
    {
        if (!string.IsNullOrWhiteSpace(pnpId) &&
            !pnpId.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase) &&
            !pnpId.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase))
            return false;
        string lower = name.ToLowerInvariant();
        foreach (var marker in VirtualNicMarkers)
        {
            if (lower.Contains(marker, StringComparison.Ordinal)) return false;
        }
        return true;
    }

    private static string FormatLinkSpeed(ulong bitsPerSec)
    {
        if (bitsPerSec >= 1_000_000_000UL) return $"{bitsPerSec / 1_000_000_000.0:0.#} Gbps";
        if (bitsPerSec >= 1_000_000UL) return $"{bitsPerSec / 1_000_000.0:0} Mbps";
        return string.Empty;
    }

    private static HardwareInfoSection? BuildNetworkSection(LocalizationService loc, List<DriverMeta> drivers)
    {
        var details = new List<HardwareInfoField>();
        var summaryLines = new List<string>();
        if (AppEnvironment.IsSafeMode)
        {
            summaryLines.Add("Intel Wi-Fi 7 BE200");
            details.Add(new("NIC 1", "Intel Wi-Fi 7 BE200 · 2.4 Gbps"));
        }
        else
        {
            var ipByIndex = new Dictionary<int, string>();
            try
            {
                using var cfg = new ManagementObjectSearcher("SELECT Index, IPAddress FROM Win32_NetworkAdapterConfiguration WHERE IPEnabled = TRUE");
                foreach (ManagementObject o in WmiQuery.Objects(cfg))
                {
                    if (o["Index"] is not null && int.TryParse(o["Index"]!.ToString(), out int idx) &&
                        o["IPAddress"] is string[] ips)
                    {
                        string? ipv4 = ips.FirstOrDefault(ip => ip.Contains('.'));
                        string? ipv6 = ips.FirstOrDefault(ip => ip.Contains(':') && !ip.StartsWith("fe80:", StringComparison.OrdinalIgnoreCase))
                            ?? ips.FirstOrDefault(ip => ip.Contains(':'));
                        var addrParts = new List<string>(2);
                        if (!string.IsNullOrWhiteSpace(ipv4)) addrParts.Add(ipv4);
                        if (!string.IsNullOrWhiteSpace(ipv6)) addrParts.Add(ipv6);
                        if (addrParts.Count > 0) ipByIndex[idx] = string.Join(" · ", addrParts);
                    }
                }
            }
            catch { }

            try
            {
                using var s = new ManagementObjectSearcher(
                    "SELECT Index, Name, MACAddress, PNPDeviceID, Speed, NetConnectionStatus, PhysicalAdapter FROM Win32_NetworkAdapter WHERE PhysicalAdapter = TRUE");
                int idx = 1;
                foreach (ManagementObject o in WmiQuery.Objects(s))
                {
                    string name = (o["Name"] as string ?? string.Empty).Trim();
                    string pnpId = (o["PNPDeviceID"] as string ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(name) || !IsPhysicalHardwareNic(name, pnpId)) continue;
                    string mac = (o["MACAddress"] as string ?? string.Empty).Trim();
                    int netIdx = o["Index"] is not null && int.TryParse(o["Index"]!.ToString(), out int ni) ? ni : -1;
                    bool connected = o["NetConnectionStatus"] is not null &&
                        int.TryParse(o["NetConnectionStatus"]!.ToString(), out int st) && st == 2;
                    string speed = connected && o["Speed"] is not null && ulong.TryParse(o["Speed"]!.ToString(), out ulong bps) && bps < 1_000_000_000_000UL
                        ? FormatLinkSpeed(bps) : string.Empty;
                    string baseName = Regex.Replace(name, @"\s+#\d+$", string.Empty);
                    var drv = drivers.FirstOrDefault(d =>
                        d.DeviceClass.Equals("NET", StringComparison.OrdinalIgnoreCase) &&
                        (d.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                         d.Name.Equals(baseName, StringComparison.OrdinalIgnoreCase)));

                    var sumParts = new List<string> { name };
                    if (!string.IsNullOrWhiteSpace(speed)) sumParts.Add(speed);
                    summaryLines.Add(string.Join(" · ", sumParts));

                    string nicTag = $"NIC {idx++}";
                    details.Add(new(nicTag, name));
                    if (!string.IsNullOrWhiteSpace(speed)) details.Add(new("HwInfo.LinkSpeed", speed, nicTag));
                    if (ipByIndex.TryGetValue(netIdx, out var ipv4)) details.Add(new("HwInfo.IpAddress", ipv4, nicTag));
                    if (!string.IsNullOrWhiteSpace(mac)) details.Add(new("HwInfo.MacAddress", mac, nicTag));
                    if (drv is not null && !string.IsNullOrWhiteSpace(drv.Version))
                        details.Add(new("HwInfo.Driver", string.IsNullOrWhiteSpace(drv.Date) ? drv.Version : $"{drv.Version} ({drv.Date})", nicTag));
                }
            }
            catch { }
        }
        if (details.Count == 0) return null;
        return new HardwareInfoSection("HwInfo.Section.Network", "Network", string.Join("\n", summaryLines), details);
    }

    private static HardwareInfoSection? BuildBluetoothSection(List<DriverMeta> drivers)
    {
        var details = new List<HardwareInfoField>();
        var summaryLines = new List<string>();
        if (AppEnvironment.IsSafeMode)
        {
            summaryLines.Add("Intel(R) Wireless Bluetooth(R)");
            details.Add(new("BT 1", "Intel(R) Wireless Bluetooth(R) · 23.100.0.4"));
        }
        else
        {
            string[] skipMarkers = ["enumerator", "rfcomm", "avrcp", "a2dp", "hands-free", "headset", "pan", "device (", "transport", "protocol", "service"];
            int idx = 1;
            foreach (var d in drivers.Where(d => d.DeviceClass.Equals("BLUETOOTH", StringComparison.OrdinalIgnoreCase)))
            {
                if (!d.DeviceId.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase) &&
                    !d.DeviceId.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase) &&
                    !d.DeviceId.StartsWith(@"ACPI\", StringComparison.OrdinalIgnoreCase))
                    continue;
                string lower = d.Name.ToLowerInvariant();
                if (skipMarkers.Any(m => lower.Contains(m, StringComparison.Ordinal))) continue;
                if (summaryLines.Contains(d.Name, StringComparer.OrdinalIgnoreCase)) continue;
                summaryLines.Add(d.Name);
                string btTag = $"BT {idx++}";
                details.Add(new(btTag, d.Name));
                if (!string.IsNullOrWhiteSpace(d.Version))
                    details.Add(new("HwInfo.Driver", string.IsNullOrWhiteSpace(d.Date) ? d.Version : $"{d.Version} ({d.Date})", btTag));
            }
        }
        if (details.Count == 0) return null;
        return new HardwareInfoSection("HwInfo.Section.Bluetooth", "Bluetooth", string.Join("\n", summaryLines), details);
    }

    private static DriverMeta? MatchCameraDriver(CameraCap cam, List<DriverMeta> camDrivers)
    {
        var byName = camDrivers.FirstOrDefault(d => d.Name.Equals(cam.Name, StringComparison.OrdinalIgnoreCase));
        if (byName is not null) return byName;
        var m = Regex.Match(cam.SymbolicLink, @"vid_[0-9a-f]{4}&pid_[0-9a-f]{4}", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            string vidPid = m.Value;
            var byId = camDrivers.FirstOrDefault(d => d.DeviceId.Contains(vidPid, StringComparison.OrdinalIgnoreCase));
            if (byId is not null) return byId;
        }
        return camDrivers.FirstOrDefault(d => d.Name.Equals("USB Video Device", StringComparison.OrdinalIgnoreCase));
    }

    private static HardwareInfoSection? BuildCameraSection(List<DriverMeta> drivers)
    {
        var details = new List<HardwareInfoField>();
        var summaryLines = new List<string>();
        if (AppEnvironment.IsSafeMode)
        {
            summaryLines.Add("Integrated Camera · 1920×1080 @ 30 fps");
            details.Add(new("Camera 1", "Integrated Camera"));
            details.Add(new("HwInfo.MaxResolution", "1920×1080 @ 30 fps", "Camera 1"));
            details.Add(new("HwInfo.Driver", "10.0.22000.20426 (2026-11-29)", "Camera 1"));
        }
        else
        {
            var camDrivers = drivers
                .Where(d => d.DeviceClass.Equals("CAMERA", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var mfCams = MediaCapabilityReader.ReadCameras();
            int idx = 1;
            if (mfCams.Count > 0)
            {
                foreach (var cam in mfCams)
                {
                    string resSum = cam.FormatSummary();
                    summaryLines.Add(string.IsNullOrEmpty(resSum) ? cam.Name : $"{cam.Name} · {resSum}");
                    string camTag = $"Camera {idx++}";
                    details.Add(new(camTag, cam.Name));
                    string resDetail = cam.FormatDetail();
                    if (!string.IsNullOrEmpty(resDetail))
                        details.Add(new("HwInfo.MaxResolution", resDetail, camTag));
                    var drv = MatchCameraDriver(cam, camDrivers);
                    if (drv is not null && !string.IsNullOrWhiteSpace(drv.Version))
                        details.Add(new("HwInfo.Driver", string.IsNullOrWhiteSpace(drv.Date) ? drv.Version : $"{drv.Version} ({drv.Date})", camTag));
                }
            }
            else
            {
                bool hasNamed = camDrivers.Any(c => !c.Name.Equals("USB Video Device", StringComparison.OrdinalIgnoreCase));
                foreach (var c in camDrivers)
                {
                    if (hasNamed && c.Name.Equals("USB Video Device", StringComparison.OrdinalIgnoreCase)) continue;
                    if (summaryLines.Contains(c.Name, StringComparer.OrdinalIgnoreCase)) continue;
                    summaryLines.Add(c.Name);
                    string camTag = $"Camera {idx++}";
                    details.Add(new(camTag, c.Name));
                    if (!string.IsNullOrWhiteSpace(c.Version))
                        details.Add(new("HwInfo.Driver", string.IsNullOrWhiteSpace(c.Date) ? c.Version : $"{c.Version} ({c.Date})", camTag));
                }
            }
        }
        if (details.Count == 0) return null;
        return new HardwareInfoSection("HwInfo.Section.Camera", "Camera", string.Join("\n", summaryLines), details);
    }

    public static string FormatPlainText(HardwareInventorySnapshot snapshot, LocalizationService loc)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Clevo Open Control — {loc["HwInfo.Title"]} ({snapshot.CapturedAt:yyyy-MM-dd HH:mm:ss})");
        sb.AppendLine($"{loc["HwInfo.Model"]}: {snapshot.SystemModel}");
        sb.AppendLine($"{loc["HwInfo.Os"]}: {snapshot.OsSummary.Replace("\n", " · ")}");
        sb.AppendLine(new string('-', 60));
        foreach (var sec in snapshot.Sections)
        {
            sb.AppendLine($"[{ResolveLabel(sec.TitleKey, loc)}]");
            if (sec.Details.Count == 0)
            {
                sb.AppendLine($"  {sec.Summary}");
            }
            else
            {
                foreach (var f in sec.Details)
                    sb.AppendLine($"  {FormatFieldLabel(f, loc)}: {f.Value}");
            }
            sb.AppendLine();
        }
        return sb.ToString().TrimEnd();
    }

    public static string FormatMarkdown(HardwareInventorySnapshot snapshot, LocalizationService loc)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Clevo Open Control — {loc["HwInfo.Title"]}");
        sb.AppendLine();
        sb.AppendLine($"> {snapshot.SystemModel} · {snapshot.OsSummary.Replace("\n", " · ")} · {snapshot.CapturedAt:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine();
        foreach (var sec in snapshot.Sections)
        {
            sb.AppendLine($"## {ResolveLabel(sec.TitleKey, loc)}");
            if (sec.Details.Count == 0)
            {
                sb.AppendLine($"- {sec.Summary}");
            }
            else
            {
                foreach (var f in sec.Details)
                    sb.AppendLine($"- **{FormatFieldLabel(f, loc)}**: {f.Value}");
            }
            sb.AppendLine();
        }
        return sb.ToString().TrimEnd();
    }

    public static string FormatFieldLabel(HardwareInfoField field, LocalizationService loc)
    {
        string name = ResolveLabel(field.LabelKey, loc);
        return string.IsNullOrWhiteSpace(field.GroupPrefix) ? name : $"{field.GroupPrefix} - {name}";
    }

    private static string ResolveLabel(string key, LocalizationService loc) =>
        key.StartsWith("HwInfo.", StringComparison.Ordinal) ? loc[key] : key;
}
