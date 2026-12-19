// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using ClevoOpenControl.Models;
using Microsoft.Win32;
using NAudio.CoreAudioApi;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Read-mostly operating-system hardware access (WMI, GDI, CoreAudio, PDH).
/// All methods swallow failures and return null/false so unsupported metrics stay hidden.
/// </summary>
public sealed class OsHardwareProvider : IDisposable
{
    public const string CpuUsageCounter = "CPU";

    private readonly GpuPerfCounterSampler _gpuPerfSampler = new();
    private readonly GpuPerfCounterSampler _npuPerfSampler = new();
    private long _prevIdle, _prevKernel, _prevUser;
    private bool _hasCpuSample;
    private bool _batteryCycleQueried;
    private int? _batteryCycleCount;

    // ---------------------------------------------------------------------
    // System identity
    // ---------------------------------------------------------------------
    public string GetSystemModel()
    {
        var model = QueryFirstString("Win32_ComputerSystem", "Model");
        if (!string.IsNullOrWhiteSpace(model) && !model.Equals("System Product Name", StringComparison.OrdinalIgnoreCase))
            return model.Trim();
        return QueryFirstString("Win32_BaseBoard", "Product") ?? "Unknown";
    }

    public (string BoardName, string BoardVendor) GetBoardInfo() =>
        (QueryFirstString("Win32_BaseBoard", "Product") ?? string.Empty,
         QueryFirstString("Win32_BaseBoard", "Manufacturer") ?? string.Empty);

    public string GetCpuName()
    {
        var name = QueryFirstString("Win32_Processor", "Name");
        if (string.IsNullOrWhiteSpace(name))
        {
            try { name = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) as string; }
            catch { }
        }
        return string.IsNullOrWhiteSpace(name) ? "CPU" : name.Trim();
    }

    public string GetGpuName()
    {
        var names = GetGpuNames();
        // Prefer a discrete GPU over integrated or virtual display adapters.
        var preferred = names.FirstOrDefault(IsDiscreteGpuName) ?? names.FirstOrDefault();
        return preferred ?? "GPU";
    }

    private readonly object _gpuNamesGate = new();
    private List<string>? _gpuNames;

    /// <summary>Returns present, non-virtual display adapter names reported by Windows.</summary>
    public List<string> GetGpuNames()
    {
        lock (_gpuNamesGate)
        {
            if (_gpuNames is not null) return new List<string>(_gpuNames);
            var names = new List<string>();
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController");
                foreach (ManagementObject obj in searcher.Get())
                {
                    var n = obj["Name"]?.ToString()?.Trim();
                    if (string.IsNullOrWhiteSpace(n)) continue;
                    if (IsVirtualGpuName(n)) continue;
                    if (!names.Contains(n, StringComparer.OrdinalIgnoreCase)) names.Add(n);
                }
            }
            catch { }
            _gpuNames = names;
            return new List<string>(names);
        }
    }

    public static bool IsVirtualGpuName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        return name.Contains("Oray", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("GameViewer", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Remote Display", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Parsec", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Removes marketing suffixes such as (TM)/(R) so vendor and model checks match consistently.</summary>
    public static string NormalizeGpuName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        string text = System.Text.RegularExpressions.Regex.Replace(name, @"\((?:TM|R)\)|[®™]", string.Empty,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
    }

    public static bool GpuNamesMatch(string? a, string? b)
    {
        string na = NormalizeGpuName(a), nb = NormalizeGpuName(b);
        if (na.Length == 0 || nb.Length == 0) return false;
        return na.Equals(nb, StringComparison.OrdinalIgnoreCase) ||
               na.Contains(nb, StringComparison.OrdinalIgnoreCase) ||
               nb.Contains(na, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsNvidiaGpuName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string n = NormalizeGpuName(name);
        return n.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ||
               n.Contains("GeForce", StringComparison.OrdinalIgnoreCase) ||
               n.Contains("Quadro", StringComparison.OrdinalIgnoreCase) ||
               n.StartsWith("RTX ", StringComparison.OrdinalIgnoreCase) ||
               n.StartsWith("GTX ", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsAmdGpuName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string n = NormalizeGpuName(name);
        return n.Contains("AMD", StringComparison.OrdinalIgnoreCase) ||
               n.Contains("Radeon", StringComparison.OrdinalIgnoreCase) ||
               n.Contains("FirePro", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsIntelGpuName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string n = NormalizeGpuName(name);
        return n.Contains("Intel", StringComparison.OrdinalIgnoreCase) ||
               n.Contains("Iris", StringComparison.OrdinalIgnoreCase) ||
               n.Contains("UHD Graphics", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsDiscreteGpuName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (IsNvidiaGpuName(name)) return true;
        string n = NormalizeGpuName(name);
        if (n.Contains("FirePro", StringComparison.OrdinalIgnoreCase)) return true;
        if (System.Text.RegularExpressions.Regex.IsMatch(n, @"\bRadeon\s+(?:RX|Pro)\b",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return true;
        // Intel Arc A/B-series discrete cards; "Arc Graphics" without a model is an integrated GPU.
        return System.Text.RegularExpressions.Regex.IsMatch(n, @"\bArc(?:\s+Pro)?\s+[AB]\d",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    /// <summary>Reads present Insyde ACPI bridge devices (ACPI\CLV0001 and ACPI\CLV0002) from the PnP registry.</summary>
    public List<AcpiBridgeDevice> GetAcpiBridgeDevices()
    {
        var result = new List<AcpiBridgeDevice>();
        foreach (var (baseId, enumKey, deviceName) in new[]
                 {
                     (@"ACPI\CLV0001", @"ACPI\CLV0001", "Acpi Bridge"),
                     (@"ACPI\CLV0002", @"ACPI\CLV0002", "Acpi Bridge1"),
                 })
        {
            try
            {
                using var enumRoot = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{enumKey}");
                if (enumRoot is null) continue;
                foreach (var instance in enumRoot.GetSubKeyNames())
                {
                    using var node = enumRoot.OpenSubKey(instance);
                    if (node is null) continue;
                    string driverPath = node.GetValue("Driver")?.ToString() ?? string.Empty;
                    string version = "unknown";
                    string infName = string.Empty;
                    if (!string.IsNullOrWhiteSpace(driverPath))
                    {
                        try
                        {
                            using var classKey = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Class\{driverPath}");
                            version = classKey?.GetValue("DriverVersion")?.ToString() ?? "unknown";
                            infName = classKey?.GetValue("InfPath")?.ToString() ?? string.Empty;
                        }
                        catch { }
                    }
                    int configFlags = 0;
                    try { configFlags = Convert.ToInt32(node.GetValue("ConfigFlags", 0)); } catch { }
                    bool ok = (configFlags & 0x1) == 0;
                    result.Add(new AcpiBridgeDevice
                    {
                        Name = deviceName,
                        DeviceId = baseId,
                        Status = ok ? "OK" : $"ConfigFlags 0x{configFlags:X}",
                        DriverVersion = version,
                        InfName = infName,
                    });
                }
            }
            catch { }
        }
        return result.GroupBy(d => d.DeviceId).Select(g => g.First())
            .OrderBy(d => d.DeviceId, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private readonly object _npuGate = new();
    private bool _npuProbed;
    private GpuAdapterInfo? _npuDevice;

    /// <summary>
    /// Finds a present NPU/ComputeAccelerator device. Intel AI Boost and AMD NPU drivers both
    /// register under the ComputeAccelerator class, so the class is authoritative and the name
    /// keywords are only a fallback for drivers or Windows builds that do not expose it.
    /// </summary>
    public string? FindNpuName() => GetNpuDevice()?.Name;

    private GpuAdapterInfo? GetNpuDevice()
    {
        lock (_npuGate)
        {
            if (_npuProbed) return _npuDevice;
            _npuProbed = true;
            try
            {
                var devices = GpuAdapterEnumerator.EnumerateComputeAccelerators();
                if (devices.Count > 0) _npuDevice = devices[0];
            }
            catch { }
            if (_npuDevice is null)
            {
                try
                {
                    using var searcher = new ManagementObjectSearcher(
                        "SELECT Name, PNPClass, DeviceID FROM Win32_PnPEntity WHERE PNPClass='ComputeAccelerator' OR Name LIKE '%NPU%' OR Name LIKE '%AI Boost%' OR Name LIKE '%Neural%' OR Name LIKE '%XDNA%'");
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        var name = obj["Name"]?.ToString()?.Trim();
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        string pnpClass = obj["PNPClass"]?.ToString() ?? string.Empty;
                        if (!pnpClass.Equals("ComputeAccelerator", StringComparison.OrdinalIgnoreCase) &&
                            !LooksLikeNpuName(name))
                            continue;
                        string deviceId = obj["DeviceID"]?.ToString() ?? string.Empty;
                        _npuDevice = new GpuAdapterInfo(deviceId, name, null, null);
                        break;
                    }
                }
                catch { }
            }
            return _npuDevice;
        }
    }

    private static bool LooksLikeNpuName(string name) =>
        name.Contains("NPU", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("AI Boost", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Neural", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("XDNA", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads the Clevo model ID from PCI subsystem IDs (vendor 0x1558, model in the upper
    /// 16 bits), like CppKeyboardColour's --model detector. Purely read-only registry access.
    /// </summary>
    public int GetClevoModelId()
    {
        try
        {
            using var pci = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\PCI");
            if (pci is null) return 0;
            foreach (var instance in pci.GetSubKeyNames())
            {
                int idx = instance.IndexOf("SUBSYS_", StringComparison.OrdinalIgnoreCase);
                if (idx < 0 || instance.Length < idx + 14) continue;
                string hex = instance.Substring(idx + 7, 8);
                if (!uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out uint subsys)) continue;
                if ((subsys & 0xFFFF) != 0x1558) continue;
                int model = (int)((subsys >> 16) & 0xFFFF);
                if (model != 0) return model;
            }
        }
        catch { }
        return 0;
    }

    public bool HasWirelessAdapter()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, NetConnectionID, PhysicalAdapter FROM Win32_NetworkAdapter WHERE PhysicalAdapter=TRUE");
            foreach (ManagementObject obj in searcher.Get())
            {
                var name = obj["Name"]?.ToString() ?? string.Empty;
                if (name.Contains("Wireless", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("Wi-Fi", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("WLAN", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("WiFi", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch { }
        return false;
    }

    public bool HasCameraDevice()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_PnPEntity WHERE PNPClass='Camera' OR PNPClass='Image' OR Name LIKE '%Camera%'");
            foreach (ManagementObject obj in searcher.Get())
            {
                var name = obj["Name"]?.ToString() ?? string.Empty;
                if (name.Contains("Camera", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("Webcam", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("Integrated IR", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch { }
        return false;
    }

    public bool HasPrecisionTouchpad()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\PrecisionTouchPad\Status");
            return key is not null;
        }
        catch { return false; }
    }

    public bool HasMicrophone()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
            return devices.Count > 0;
        }
        catch { return false; }
    }

    /// <summary>Toggles mute on all active capture endpoints; if any endpoint is unmuted, all are muted.</summary>
    public bool TryToggleMicrophoneMute(out bool muted)
    {
        muted = false;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
            if (devices.Count == 0) return false;
            bool anyUnmuted = false;
            foreach (var device in devices)
            {
                try { if (!device.AudioEndpointVolume.Mute) anyUnmuted = true; } catch { }
            }
            bool target = anyUnmuted;
            foreach (var device in devices)
            {
                try { device.AudioEndpointVolume.Mute = target; } catch { }
            }
            muted = target;
            return true;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Microphone mute toggle failed", ex);
            return false;
        }
    }

    public SystemInfoSnapshot GetSystemInfo()
    {
        var info = new SystemInfoSnapshot
        {
            Model = GetSystemModel(),
            CpuName = GetCpuName(),
        };
        try
        {
            using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\\DESCRIPTION\\System\\BIOS");
            if (bios is not null)
            {
                string S(string name) => bios.GetValue(name)?.ToString()?.Trim() ?? string.Empty;
                info.Manufacturer = S("SystemManufacturer");
                info.ProductName = S("SystemProductName");
                info.Family = S("SystemFamily");
                info.Sku = S("SystemSKU");
                info.BiosVendor = S("BIOSVendor");
                info.BiosVersion = S("BIOSVersion");
                info.BiosDate = S("BIOSReleaseDate");
                info.BoardManufacturer = S("BaseBoardManufacturer");
                info.BoardProduct = S("BaseBoardProduct");
                info.BoardVersion = S("BaseBoardVersion");
                if (bios.GetValue("ECFirmwareMajorRelease") is not null || bios.GetValue("ECFirmwareMinorRelease") is not null)
                {
                    int major = Convert.ToInt32(bios.GetValue("ECFirmwareMajorRelease", 0));
                    int minor = Convert.ToInt32(bios.GetValue("ECFirmwareMinorRelease", 0));
                    info.EcFirmware = $"1.{major:00}.{minor:00}";
                }
            }
        }
        catch { }
        try
        {
            info.BoardSerial = QueryFirstString("Win32_BaseBoard", "SerialNumber") ?? string.Empty;
            info.SerialNumber = QueryFirstString("Win32_BIOS", "SerialNumber") ?? string.Empty;
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT UUID, IdentifyingNumber FROM Win32_ComputerSystemProduct");
                foreach (ManagementObject obj in searcher.Get())
                {
                    info.Uuid = obj["UUID"]?.ToString()?.Trim() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(info.SerialNumber))
                        info.SerialNumber = obj["IdentifyingNumber"]?.ToString()?.Trim() ?? string.Empty;
                    break;
                }
            }
            catch { }
        }
        catch { }
        try
        {
            var gpus = GetGpuNames();
            info.GpuNames = gpus.Count > 0 ? string.Join(" / ", gpus) : GetGpuName();
        }
        catch { info.GpuNames = GetGpuName(); }
        try
        {
            using var cv = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion");
            string product = cv?.GetValue("ProductName")?.ToString() ?? "Windows";
            string display = cv?.GetValue("DisplayVersion")?.ToString() ?? string.Empty;
            string build = cv?.GetValue("CurrentBuild")?.ToString() ?? Environment.OSVersion.Version.Build.ToString();
            if (product.StartsWith("Windows 10", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(build, out var buildNo) && buildNo >= 22000)
                product = "Windows 11" + product["Windows 10".Length..];
            string ubr = cv?.GetValue("UBR")?.ToString() ?? string.Empty;
            string buildText = string.IsNullOrEmpty(ubr) ? build : $"{build}.{ubr}";
            info.OsProduct = product;
            info.OsDisplayVersion = display;
            info.OsBuild = buildText;
            info.OsVersion = $"{product} {display} ({buildText})".Trim();
        }
        catch { info.OsVersion = Environment.OSVersion.VersionString; }
        try
        {
            var bridges = GetAcpiBridgeDevices();
            info.AcpiBridges = bridges.Count == 0
                ? string.Empty
                : string.Join(" · ", bridges.Select(b =>
                    $"{b.DeviceId.Replace(@"ACPI\", "", StringComparison.OrdinalIgnoreCase)} {b.DriverVersion}" +
                    (string.Equals(b.Status, "OK", StringComparison.OrdinalIgnoreCase) ? string.Empty : $" ({b.Status})")));
        }
        catch { }
        info.DchuDll = DchuProtocol.LoadedPath ?? string.Empty;
        return info;
    }

    public bool HasBattery()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_Battery");
            return searcher.Get().Count > 0;
        }
        catch { return false; }
    }

    public string? GetBatteryStatusText() => QueryFirstString("Win32_Battery", "BatteryStatus") is { } s ? s : null;

    // ---------------------------------------------------------------------
    // CPU / memory / disk
    // ---------------------------------------------------------------------
    public double? GetCpuUsagePercent()
    {
        try
        {
            if (!GetSystemTimes(out var idle, out var kernel, out var user)) return null;
            long idleTicks = ToInt64(idle), kernelTicks = ToInt64(kernel), userTicks = ToInt64(user);
            if (!_hasCpuSample)
            {
                _prevIdle = idleTicks; _prevKernel = kernelTicks; _prevUser = userTicks; _hasCpuSample = true;
                return 0;
            }
            long idleDelta = idleTicks - _prevIdle;
            long kernelDelta = kernelTicks - _prevKernel;
            long userDelta = userTicks - _prevUser;
            long total = kernelDelta + userDelta;
            _prevIdle = idleTicks; _prevKernel = kernelTicks; _prevUser = userTicks;
            if (total <= 0) return 0;
            double usage = (1.0 - (double)idleDelta / total) * 100.0;
            return Math.Clamp(usage, 0, 100);
        }
        catch { return null; }
    }

    public double? GetCpuFrequencyMhz()
    {
        try
        {
            var raw = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "~MHz", null);
            if (raw is int i && i > 0) return i;
        }
        catch { }
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT CurrentClockSpeed FROM Win32_Processor");
            foreach (ManagementObject obj in searcher.Get())
            {
                var v = obj["CurrentClockSpeed"];
                if (v is uint u && u > 0) return u;
            }
        }
        catch { }
        return null;
    }

    public double? GetMemoryUsagePercent()
    {
        try
        {
            var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (!GlobalMemoryStatusEx(ref status)) return null;
            return status.ullTotalPhys == 0 ? null : (1.0 - (double)status.ullAvailPhys / status.ullTotalPhys) * 100.0;
        }
        catch { return null; }
    }

    public bool TryGetMemoryCapacity(out double usedGb, out double totalGb)
    {
        usedGb = 0; totalGb = 0;
        try
        {
            var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (!GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0) return false;
            totalGb = status.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
            usedGb = (status.ullTotalPhys - status.ullAvailPhys) / (1024.0 * 1024.0 * 1024.0);
            return true;
        }
        catch { return false; }
    }

    public double? GetDiskUsagePercent(string driveRoot = "C:\\")
    {
        try
        {
            var di = new DriveInfo(driveRoot);
            if (!di.IsReady || di.TotalSize <= 0) return null;
            return (1.0 - (double)di.AvailableFreeSpace / di.TotalSize) * 100.0;
        }
        catch { return null; }
    }

    public bool TryGetDiskCapacity(string driveRoot, out double usedGb, out double totalGb)
    {
        usedGb = 0; totalGb = 0;
        try
        {
            var di = new DriveInfo(driveRoot);
            if (!di.IsReady || di.TotalSize <= 0) return false;
            totalGb = di.TotalSize / (1024.0 * 1024.0 * 1024.0);
            usedGb = (di.TotalSize - di.AvailableFreeSpace) / (1024.0 * 1024.0 * 1024.0);
            return true;
        }
        catch { return false; }
    }

    private DateTime _diskTempCheckedUtc = DateTime.MinValue;
    private double? _diskTempCached;
    private readonly object _diskTempGate = new();
    private List<DiskTelemetry>? _diskListCached;
    private Dictionary<int, double?> _diskTemps = new();

    public double? GetDiskTemperatureC()
    {
        RefreshDiskTemperaturesIfDue();
        lock (_diskTempGate) return _diskTempCached;
    }

    /// <summary>Returns every internal fixed disk with its temperature when readable (null otherwise).</summary>
    public List<DiskTelemetry> GetDiskTelemetry()
    {
        RefreshDiskTemperaturesIfDue();
        lock (_diskTempGate)
        {
            var source = _diskListCached ?? new List<DiskTelemetry>();
            return source.Select(d => new DiskTelemetry
            {
                Index = d.Index,
                Model = d.Model,
                Interface = d.Interface,
                SizeGb = d.SizeGb,
                TemperatureC = _diskTemps.TryGetValue(d.Index, out var temp) ? temp : null,
            }).ToList();
        }
    }

    private List<DiskTelemetry> GetDiskListCached()
    {
        if (_diskListCached is not null) return _diskListCached;
        var list = new List<DiskTelemetry>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Index, Model, InterfaceType, MediaType, Size FROM Win32_DiskDrive");
            foreach (ManagementObject obj in searcher.Get())
            {
                string media = (obj["MediaType"] as string ?? string.Empty).Trim();
                string iface = (obj["InterfaceType"] as string ?? string.Empty).Trim();
                // Internal fixed disks only; skip card readers, SD cards and USB drives.
                if (!media.Contains("Fixed", StringComparison.OrdinalIgnoreCase) && media.Length > 0) continue;
                if (iface.Equals("USB", StringComparison.OrdinalIgnoreCase)) continue;
                if (!TryToDouble(obj["Index"], out var indexValue)) continue;
                int index = (int)Math.Round(indexValue);
                if (index < 0) continue;
                double? sizeGb = null;
                if (TryToDouble(obj["Size"], out var bytes) && bytes > 0)
                    sizeGb = bytes / (1024.0 * 1024.0 * 1024.0);
                string model = (obj["Model"] as string ?? string.Empty).Trim();
                if (model.Length == 0) model = $"Disk {index}";
                list.Add(new DiskTelemetry { Index = index, Model = model, Interface = iface, SizeGb = sizeGb });
            }
        }
        catch { }
        if (list.Count == 0)
        {
            // WMI unavailable: keep NVMe drives that answer the SMART log page directly.
            for (int drive = 0; drive < 16; drive++)
                if (TryReadNvmeTemperatureC(drive, out _))
                    list.Add(new DiskTelemetry { Index = drive, Model = $"Disk {drive}", Interface = "NVMe" });
        }
        _diskListCached = list.OrderBy(d => d.Index).ToList();
        return _diskListCached;
    }

    private void RefreshDiskTemperaturesIfDue()
    {
        lock (_diskTempGate)
        {
            var now = DateTime.UtcNow;
            if ((now - _diskTempCheckedUtc).TotalSeconds < 15) return;
            _diskTempCheckedUtc = now;
            var disks = GetDiskListCached();
            var temps = new Dictionary<int, double?>();
            // 1. Native NVMe SMART/health log page per PhysicalDrive index.
            foreach (var disk in disks)
                if (TryReadNvmeTemperatureC(disk.Index, out var nvmeTemp)) temps[disk.Index] = nvmeTemp;

            // 2. Modern storage reliability counter keyed by disk number.
            if (disks.Any(d => !temps.ContainsKey(d.Index)))
            {
                try
                {
                    using var searcher = new ManagementObjectSearcher(
                        @"root\Microsoft\Windows\Storage", "SELECT DeviceId, Temperature FROM MSFT_StorageReliabilityCounter");
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        string id = (obj["DeviceId"]?.ToString() ?? string.Empty).Trim()
                            .Replace("PhysicalDrive", string.Empty, StringComparison.OrdinalIgnoreCase);
                        if (!int.TryParse(id, out int index) || temps.ContainsKey(index)) continue;
                        if (obj["Temperature"] is not null && TryToDouble(obj["Temperature"], out var t) && t > 0 && t < 100)
                            temps[index] = t;
                    }
                }
                catch { }
            }

            // 3. Legacy SMART attributes (SATA/ATA drives).
            if (disks.Any(d => !temps.ContainsKey(d.Index)))
            {
                try
                {
                    using var searcher = new ManagementObjectSearcher(@"root\wmi",
                        "SELECT VendorSpecific FROM MSStorageDriver_ATAPISmartData");
                    var legacyTemps = new List<double>();
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        if (obj["VendorSpecific"] is not byte[] data) continue;
                        double? found = null;
                        for (int offset = 2; offset + 12 <= data.Length; offset += 12)
                        {
                            byte attr = data[offset];
                            if (attr is not (194 or 190)) continue; // temperature / airflow temperature
                            int raw = attr == 194 ? data[offset + 5] : data[offset + 5] & 0x7F;
                            if (raw is > 0 and < 100) found = raw;
                        }
                        if (found.HasValue) legacyTemps.Add(found.Value);
                    }
                    if (legacyTemps.Count == disks.Count && disks.Count > 0)
                    {
                        for (int i = 0; i < disks.Count; i++)
                            if (!temps.ContainsKey(disks[i].Index)) temps[disks[i].Index] = legacyTemps[i];
                    }
                    else if (legacyTemps.Count == 1 && disks.Count == 1 && !temps.ContainsKey(disks[0].Index))
                    {
                        temps[disks[0].Index] = legacyTemps[0];
                    }
                }
                catch { }
            }

            foreach (var disk in disks)
                if (!temps.ContainsKey(disk.Index)) temps[disk.Index] = null;
            _diskTemps = temps;
            var values = temps.Values.Where(v => v.HasValue).Select(v => v!.Value).ToList();
            _diskTempCached = values.Count > 0 ? values.Max() : null;
        }
    }

    private const uint IoctlStorageQueryProperty = 0x2D1400;
    private const uint StorageDeviceProtocolSpecificProperty = 49;
    private const uint ProtocolTypeNvme = 3;
    private const uint NvmeDataTypeLogPage = 2;
    private const uint NvmeLogPageHealthInfo = 0x02;

    /// <summary>Reads the NVMe composite temperature (SMART/health log page bytes 1-2, Kelvin).</summary>
    private static bool TryReadNvmeTemperatureC(int drive, out double temperatureC)
    {
        temperatureC = 0;
        IntPtr handle = InvalidHandle;
        try
        {
            string path = $@"\\.\PhysicalDrive{drive}";
            handle = CreateFileW(path, 0, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (handle == IntPtr.Zero || handle == InvalidHandle) return false;

            // Input: STORAGE_PROPERTY_QUERY (PropertyId + QueryType) followed immediately by
            // STORAGE_PROTOCOL_SPECIFIC_DATA, which starts at AdditionalParameters (offset 8).
            var input = new byte[8 + 40];
            WriteUInt32(input, 0, StorageDeviceProtocolSpecificProperty);
            WriteUInt32(input, 4, 0); // PropertyStandardQuery
            WriteUInt32(input, 8, ProtocolTypeNvme);
            WriteUInt32(input, 12, NvmeDataTypeLogPage);
            WriteUInt32(input, 16, NvmeLogPageHealthInfo);
            WriteUInt32(input, 20, 0);
            WriteUInt32(input, 24, 40); // ProtocolDataOffset = sizeof(STORAGE_PROTOCOL_SPECIFIC_DATA)
            WriteUInt32(input, 28, 512);

            // Output: STORAGE_PROTOCOL_DATA_DESCRIPTOR { Version, Size, STORAGE_PROTOCOL_SPECIFIC_DATA }
            // followed by the 512-byte SMART/health log page.
            var output = new byte[8 + 40 + 512];
            if (!DeviceIoControl(handle, IoctlStorageQueryProperty, input, (uint)input.Length,
                    output, (uint)output.Length, out _, IntPtr.Zero))
                return false;

            uint dataOffset = ReadUInt32(output, 8 + 16);
            int start = 8 + (int)dataOffset;
            if (dataOffset is < 40 or > 552 || start + 2 >= output.Length) return false;
            int kelvin = output[start + 1] | (output[start + 2] << 8);
            if (kelvin is < 250 or > 400) return false;
            temperatureC = kelvin - 273.15;
            return temperatureC is > -10 and < 125;
        }
        catch { return false; }
        finally
        {
            if (handle != IntPtr.Zero && handle != InvalidHandle) CloseHandle(handle);
        }
    }

    private static void WriteUInt32(byte[] buffer, int offset, uint value) =>
        BitConverter.GetBytes(value).CopyTo(buffer, offset);

    private static uint ReadUInt32(byte[] buffer, int offset) =>
        BitConverter.ToUInt32(buffer, offset);

    private const uint FileShareRead = 0x1;
    private const uint FileShareWrite = 0x2;
    private const uint OpenExisting = 3;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(IntPtr hDevice, uint dwIoControlCode, byte[] lpInBuffer,
        uint nInBufferSize, byte[] lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    public double? GetThermalZoneTemperatureC()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            foreach (ManagementObject obj in searcher.Get())
            {
                var v = obj["CurrentTemperature"];
                if (v is not null && TryToDouble(v, out var raw))
                {
                    double c = raw / 10.0 - 273.15;
                    if (c > 20 && c < 110) return c;
                }
            }
        }
        catch { }
        return null;
    }

    // ---------------------------------------------------------------------
    // GPU / NPU telemetry (read-only)
    // ---------------------------------------------------------------------
    private static string? ResolveNvidiaSmi() => NvidiaSmiLocator.Find();

    public bool TryGetNvidiaTelemetry(out double? usage, out double? clockMhz, out double? tempC, out double? powerW,
        out double? memUsedMb, out double? memTotalMb, out double? memClockMhz, out double? memTempC)
    {
        usage = clockMhz = tempC = powerW = memUsedMb = memTotalMb = memClockMhz = memTempC = null;
        try
        {
            var nvidiaSmi = ResolveNvidiaSmi();
            if (nvidiaSmi is null) return false;

            if (TryRunNvidiaTelemetry(nvidiaSmi,
                    "--query-gpu=utilization.gpu,clocks.current.graphics,clocks.current.memory,temperature.gpu,temperature.memory,power.draw,memory.used,memory.total --format=csv,noheader,nounits",
                    out var parts) && parts.Length >= 8)
            {
                usage = ParseDoubleOrNull(parts[0]);
                clockMhz = ParseDoubleOrNull(parts[1]);
                memClockMhz = ParseDoubleOrNull(parts[2]);
                tempC = ParseDoubleOrNull(parts[3]);
                memTempC = ParseDoubleOrNull(parts[4]);
                powerW = ParseDoubleOrNull(parts[5]);
                memUsedMb = ParseDoubleOrNull(parts[6]);
                memTotalMb = ParseDoubleOrNull(parts[7]);
                return true;
            }
            // Older drivers without memory clock/temperature fields: fall back to the 6-field query.
            if (TryRunNvidiaTelemetry(nvidiaSmi,
                    "--query-gpu=utilization.gpu,clocks.current.graphics,temperature.gpu,power.draw,memory.used,memory.total --format=csv,noheader,nounits",
                    out parts) && parts.Length >= 6)
            {
                usage = ParseDoubleOrNull(parts[0]);
                clockMhz = ParseDoubleOrNull(parts[1]);
                tempC = ParseDoubleOrNull(parts[2]);
                powerW = ParseDoubleOrNull(parts[3]);
                memUsedMb = ParseDoubleOrNull(parts[4]);
                memTotalMb = ParseDoubleOrNull(parts[5]);
                return true;
            }
            return false;
        }
        catch { return false; }
    }

    private static bool TryRunNvidiaTelemetry(string nvidiaSmi, string arguments, out string[] parts)
    {
        parts = [];
        var psi = new ProcessStartInfo(nvidiaSmi, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var proc = Process.Start(psi);
        if (proc is null) return false;
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(1500))
        {
            try { proc.Kill(true); } catch { }
            try { Task.WaitAll(new Task[] { stdoutTask, stderrTask }, 500); } catch { }
            return false;
        }
        if (proc.ExitCode != 0) { try { stderrTask.Wait(500); } catch { } return false; }
        string text;
        try { text = stdoutTask.Wait(1000) ? stdoutTask.Result : string.Empty; }
        catch { return false; }
        try { stderrTask.Wait(500); } catch { }
        var line = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(line)) return false;
        parts = line.Split(',', StringSplitOptions.TrimEntries);
        return parts.Length > 0;
    }

    /// <summary>
    /// Reads the NVIDIA board power limit range and active ceiling through read-only nvidia-smi
    /// queries. Newer drivers report power.limit (software requested limit) as N/A until software
    /// sets one, while enforced.power.limit carries the active ceiling; older drivers only support
    /// the legacy CSV field order, and some builds only expose the values in "-q -d POWER".
    /// All three layouts are handled so the power-limit card is not hidden when power.limit is N/A.
    /// </summary>
    public bool TryGetNvidiaPowerLimits(out GpuPowerLimitInfo info)
    {
        info = new GpuPowerLimitInfo();
        try
        {
            var nvidiaSmi = ResolveNvidiaSmi();
            if (nvidiaSmi is null) return false;

            if (RunNvidiaSmi(nvidiaSmi,
                    ["--query-gpu=power.limit,enforced.power.limit,power.default_limit,power.min_limit,power.max_limit", "--format=csv,noheader,nounits"],
                    out var output, out var exitCode) && exitCode == 0 &&
                TryParseNvidiaPowerCsv(output, modern: true, out info))
                return true;

            if (RunNvidiaSmi(nvidiaSmi,
                    ["--query-gpu=power.limit,power.min_limit,power.max_limit,power.default_limit", "--format=csv,noheader,nounits"],
                    out output, out exitCode) && exitCode == 0 &&
                TryParseNvidiaPowerCsv(output, modern: false, out info))
                return true;

            if (RunNvidiaSmi(nvidiaSmi, ["-q", "-d", "POWER"], out var details, out exitCode) && exitCode == 0 &&
                TryParseNvidiaPowerDetails(details, out info))
                return true;

            return false;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("NVIDIA power limit query failed", ex);
            return false;
        }
    }

    private static bool TryParseNvidiaPowerCsv(string output, bool modern, out GpuPowerLimitInfo info)
    {
        info = new GpuPowerLimitInfo();
        var line = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(line)) return false;
        var parts = line.Split(',', StringSplitOptions.TrimEntries);
        double? requested, enforced, def, min, max;
        if (modern)
        {
            if (parts.Length < 5) return false;
            requested = ParseDoubleOrNull(parts[0]);
            enforced = ParseDoubleOrNull(parts[1]);
            def = ParseDoubleOrNull(parts[2]);
            min = ParseDoubleOrNull(parts[3]);
            max = ParseDoubleOrNull(parts[4]);
        }
        else
        {
            if (parts.Length < 3) return false;
            requested = ParseDoubleOrNull(parts[0]);
            enforced = null;
            min = ParseDoubleOrNull(parts[1]);
            max = ParseDoubleOrNull(parts[2]);
            def = parts.Length > 3 ? ParseDoubleOrNull(parts[3]) : null;
        }
        return BuildGpuPowerLimitInfo(enforced ?? requested ?? def, min, max, def, requested, enforced, out info);
    }

    private static bool TryParseNvidiaPowerDetails(string output, out GpuPowerLimitInfo info)
    {
        info = new GpuPowerLimitInfo();
        double? current = null, requested = null, def = null, min = null, max = null;
        bool inGpuBlock = false;
        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("GPU Power Readings", StringComparison.OrdinalIgnoreCase))
            {
                inGpuBlock = true;
                continue;
            }
            if (!inGpuBlock) continue;
            if (line.StartsWith("Power Samples", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("GPU Memory Power Readings", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Module Power Readings", StringComparison.OrdinalIgnoreCase))
                break;
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var label = line[..colon].Trim();
            if (label.Equals("Current Power Limit", StringComparison.OrdinalIgnoreCase)) current = ParseNvidiaWatts(line[(colon + 1)..]);
            else if (label.Equals("Requested Power Limit", StringComparison.OrdinalIgnoreCase)) requested = ParseNvidiaWatts(line[(colon + 1)..]);
            else if (label.Equals("Default Power Limit", StringComparison.OrdinalIgnoreCase)) def = ParseNvidiaWatts(line[(colon + 1)..]);
            else if (label.Equals("Min Power Limit", StringComparison.OrdinalIgnoreCase)) min = ParseNvidiaWatts(line[(colon + 1)..]);
            else if (label.Equals("Max Power Limit", StringComparison.OrdinalIgnoreCase)) max = ParseNvidiaWatts(line[(colon + 1)..]);
        }
        return BuildGpuPowerLimitInfo(current ?? requested ?? def, min, max, def, requested, current, out info);
    }

    private static double? ParseNvidiaWatts(string text)
    {
        var cleaned = text.Trim();
        if (cleaned.Length == 0 || cleaned.StartsWith("N/A", StringComparison.OrdinalIgnoreCase)) return null;
        if (cleaned.EndsWith("W", StringComparison.OrdinalIgnoreCase)) cleaned = cleaned[..^1].Trim();
        return ParseDoubleOrNull(cleaned);
    }

    private static bool BuildGpuPowerLimitInfo(double? current, double? min, double? max, double? def,
        double? requested, double? enforced, out GpuPowerLimitInfo info)
    {
        info = new GpuPowerLimitInfo();
        if (current is null || min is null || max is null) return false;
        if (max <= 0 || min < 0 || min > max) return false;
        if (current < min - 0.5 || current > max + 0.5) return false;
        double defaultW = def is { } d && d >= min && d <= max ? d : current.Value;
        info = new GpuPowerLimitInfo
        {
            CurrentW = current.Value,
            MinW = min.Value,
            MaxW = max.Value,
            DefaultW = defaultW,
            RequestedW = requested is { } r && r >= min && r <= max ? r : null,
            EnforcedW = enforced is { } e && e >= min && e <= max ? e : null,
        };
        return true;
    }

    /// <summary>Sets the NVIDIA board power limit with nvidia-smi -pl and verifies the read-back.</summary>
    public bool SetNvidiaPowerLimit(double watts)
    {
        if (!double.IsFinite(watts) || watts <= 0 || watts > 1000) return false;
        try
        {
            var nvidiaSmi = ResolveNvidiaSmi();
            if (nvidiaSmi is null) return false;
            if (!TryGetNvidiaPowerLimits(out var before)) return false;
            if (before.MaxW - before.MinW < 0.5) return false;
            if (watts < before.MinW - 0.5 || watts > before.MaxW + 0.5) return false;
            if (!RunNvidiaSmi(nvidiaSmi, ["-pl", watts.ToString("0.##", CultureInfo.InvariantCulture)], out var output, out var exitCode) || exitCode != 0)
            {
                if (!string.IsNullOrWhiteSpace(output))
                    AppEnvironment.Log("nvidia-smi -pl output: " + output.Trim());
                return false;
            }
            if (!TryGetNvidiaPowerLimits(out var after)) return false;
            double? requested = after.RequestedW;
            double? enforced = after.EnforcedW ?? after.CurrentW;
            bool verified = (requested.HasValue && Math.Abs(requested.Value - watts) <= 2.0) ||
                            (enforced.HasValue && Math.Abs(enforced.Value - watts) <= 2.0);
            if (!verified)
                AppEnvironment.Log($"NVIDIA power limit read-back mismatch: requested {watts:0.##} W, " +
                                   $"software {(requested.HasValue ? $"{requested.Value:0.##} W" : "n/a")}, " +
                                   $"enforced {(enforced.HasValue ? $"{enforced.Value:0.##} W" : "n/a")}");
            return verified;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("NVIDIA power limit update failed", ex);
            return false;
        }
    }

    private static bool RunNvidiaSmi(string executable, IReadOnlyList<string> arguments, out string output, out int exitCode)
    {
        output = string.Empty;
        exitCode = -1;
        try
        {
            var psi = new ProcessStartInfo(executable)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var arg in arguments) psi.ArgumentList.Add(arg);
            using var proc = Process.Start(psi);
            if (proc is null) return false;
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(2500))
            {
                try { proc.Kill(true); } catch { }
                try { Task.WaitAll(new Task[] { stdoutTask, stderrTask }, 500); } catch { }
                return false;
            }
            output = stdoutTask.Wait(1000) ? stdoutTask.Result : string.Empty;
            var error = stderrTask.Wait(1000) ? stderrTask.Result : string.Empty;
            exitCode = proc.ExitCode;
            if (exitCode != 0)
            {
                var detail = !string.IsNullOrWhiteSpace(error) ? error.Trim() : output.Trim();
                if (!string.IsNullOrWhiteSpace(detail))
                    AppEnvironment.Log($"nvidia-smi failed (exit {exitCode}): {detail}");
            }
            return true;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("nvidia-smi invocation failed: " + ex.Message);
            return false;
        }
    }

    public double? TryGetPerfCounterMax(string categoryName, string counterName, Func<string, bool>? instanceFilter = null)
    {
        try
        {
            var category = new PerformanceCounterCategory(categoryName);
            var instances = category.GetInstanceNames();
            if (instances.Length == 0) return null;
            double max = 0;
            bool any = false;
            foreach (var instance in instances)
            {
                if (instanceFilter is not null && !instanceFilter(instance)) continue;
                try
                {
                    using var counter = new PerformanceCounter(categoryName, counterName, instance, readOnly: true);
                    var v = counter.NextValue();
                    if (v >= 0 && v < 1000) { max = Math.Max(max, v); any = true; }
                }
                catch { }
            }
            return any ? max : null;
        }
        catch { return null; }
    }

    public double? TryGetPerfCounterSum(string categoryName, string counterName, bool isBytes = false,
        Func<string, bool>? instanceFilter = null)
    {
        try
        {
            var category = new PerformanceCounterCategory(categoryName);
            var instances = category.GetInstanceNames();
            if (instances.Length == 0) return null;
            double sum = 0;
            bool any = false;
            foreach (var instance in instances)
            {
                if (instanceFilter is not null && !instanceFilter(instance)) continue;
                try
                {
                    using var counter = new PerformanceCounter(categoryName, counterName, instance, readOnly: true);
                    var v = counter.NextValue();
                    if (v >= 0 && (!isBytes || v < 1e13)) { sum += v; any = true; }
                }
                catch { }
            }
            return any ? sum : null;
        }
        catch { return null; }
    }

    private readonly object _gpuAdaptersGate = new();
    private List<GpuAdapterInfo>? _gpuAdaptersCached;
    private DateTime _gpuAdaptersCheckedUtc = DateTime.MinValue;

    /// <summary>Present, non-virtual display adapters with their perf counter LUIDs (cached briefly).</summary>
    public IReadOnlyList<GpuAdapterInfo> GetGpuAdapters()
    {
        lock (_gpuAdaptersGate)
        {
            if (_gpuAdaptersCached is not null &&
                DateTime.UtcNow - _gpuAdaptersCheckedUtc < TimeSpan.FromSeconds(10))
                return _gpuAdaptersCached;
            _gpuAdaptersCached = GpuAdapterEnumerator.EnumerateDisplayAdapters();
            _gpuAdaptersCheckedUtc = DateTime.UtcNow;
            return _gpuAdaptersCached;
        }
    }

    public GpuAdapterInfo? FindGpuAdapter(string? gpuName)
    {
        var adapters = GetGpuAdapters();
        if (adapters.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(gpuName))
        {
            var match = adapters.FirstOrDefault(a => GpuNamesMatch(a.Name, gpuName));
            if (match is not null) return match;
        }
        return adapters.FirstOrDefault(a => a.IsDiscrete) ?? adapters[0];
    }

    /// <summary>Samples per-adapter GPU utilization when its LUID is known; otherwise all engines.</summary>
    public double? SampleGpuUtilization(GpuAdapterInfo? adapter)
    {
        if (adapter is { Luid: not null })
            return _gpuPerfSampler.SampleMaxUtilization(inst => adapter.MatchesPerfCounterInstance(inst));
        return _gpuPerfSampler.SampleMaxUtilization(_ => true);
    }

    public double? TryGetNpuUsagePercent()
    {
        var npu = GetNpuDevice();
        if (npu is null || npu.Luid is null) return null;
        // Windows exposes NPU utilization through the same GPU Engine perf counters used for
        // GPUs (engine type Neural) keyed by the ComputeAccelerator adapter LUID. Keep its counter
        // cache separate from the GPU sampler so each filter does not prune the other's instances.
        return _npuPerfSampler.SampleMaxUtilization(inst =>
            npu.MatchesPerfCounterInstance(inst) &&
            (inst.Contains("engtype_Neural", StringComparison.OrdinalIgnoreCase) ||
             inst.Contains("engtype_Compute", StringComparison.OrdinalIgnoreCase)));
    }

    public void Dispose()
    {
        _gpuPerfSampler.Dispose();
        _npuPerfSampler.Dispose();
    }

    private MemoryHardwareInfo? _memoryInfo;
    private bool _memoryProbeDone;

    /// <summary>Reads installed module count, populated slots, memory type and speed from SMBIOS/WMI.</summary>
    public MemoryHardwareInfo? GetMemoryHardwareInfo()
    {
        if (_memoryProbeDone) return _memoryInfo;
        _memoryProbeDone = true;
        try
        {
            var info = new MemoryHardwareInfo();
            int count = 0, speedMax = 0;
            double totalGb = 0;
            int typeCode = 0;
            using (var searcher = new ManagementObjectSearcher(
                "SELECT DeviceLocator, BankLabel, Manufacturer, PartNumber, Capacity, SMBIOSMemoryType, Speed, ConfiguredClockSpeed FROM Win32_PhysicalMemory"))
            {
                foreach (ManagementObject obj in searcher.Get())
                {
                    count++;
                    double? capacityGb = null;
                    if (TryToDouble(obj["Capacity"], out var capacity) && capacity > 0)
                    {
                        capacityGb = capacity / (1024.0 * 1024.0 * 1024.0);
                        totalGb += capacityGb.Value;
                    }
                    int? configured = null;
                    if (TryToDouble(obj["ConfiguredClockSpeed"], out var clock) && clock > 0)
                    {
                        configured = (int)Math.Round(clock);
                        speedMax = Math.Max(speedMax, configured.Value);
                    }
                    int? rated = null;
                    if (TryToDouble(obj["Speed"], out var speed) && speed > 0)
                    {
                        rated = (int)Math.Round(speed);
                        if (rated > speedMax) speedMax = rated.Value;
                    }
                    int type = 0;
                    if (obj["SMBIOSMemoryType"] is not null) int.TryParse(obj["SMBIOSMemoryType"]!.ToString(), out type);
                    if (type != 0) typeCode = type;
                    info.ModuleDetails.Add(new MemoryModuleInfo
                    {
                        Locator = (obj["DeviceLocator"] as string ?? string.Empty).Trim(),
                        BankLabel = (obj["BankLabel"] as string ?? string.Empty).Trim(),
                        Manufacturer = (obj["Manufacturer"] as string ?? string.Empty).Trim(),
                        PartNumber = (obj["PartNumber"] as string ?? string.Empty).Trim(),
                        CapacityGb = capacityGb,
                        SpeedMts = configured ?? rated,
                    });
                }
            }
            if (count == 0) return _memoryInfo = null;
            int slots = count;
            try
            {
                using var arraySearcher = new ManagementObjectSearcher("SELECT MemoryDevices FROM Win32_PhysicalMemoryArray");
                foreach (ManagementObject obj in arraySearcher.Get())
                {
                    if (TryToDouble(obj["MemoryDevices"], out var devices) && devices > 0)
                    {
                        slots = (int)Math.Round(devices);
                        break;
                    }
                }
            }
            catch { }
            info.Modules = count;
            info.Slots = Math.Max(slots, count);
            info.SpeedMts = speedMax;
            info.TotalGb = totalGb;
            info.Type = typeCode switch
            {
                18 => "DDR",
                19 => "DDR2",
                20 => "DDR2",
                21 => "DDR2",
                24 => "DDR3",
                26 => "DDR4",
                27 => "LPDDR",
                28 => "LPDDR2",
                29 => "LPDDR3",
                30 => "LPDDR4",
                34 => "DDR5",
                35 => "LPDDR5",
                36 => "LPDDR5X",
                _ => string.Empty,
            };
            _memoryInfo = info;
        }
        catch { _memoryInfo = null; }
        return _memoryInfo;
    }

    public double? GetGpuMemoryTotalMb(string? gpuName)
    {
        try
        {
            if ((gpuName is null || IsNvidiaGpuName(gpuName)) &&
                TryGetNvidiaTelemetry(out _, out _, out _, out _, out var _, out var total, out _, out _) && total.HasValue)
                return total;
        }
        catch { }
        try
        {
            var adapters = new List<(string Name, double? AdapterRamMb)>();
            using (var searcher = new ManagementObjectSearcher("SELECT Name, AdapterRAM FROM Win32_VideoController"))
            {
                foreach (ManagementObject obj in searcher.Get())
                {
                    string name = obj["Name"]?.ToString()?.Trim() ?? string.Empty;
                    if (name.Length == 0 || IsVirtualGpuName(name)) continue;
                    double? mb = null;
                    if (TryToDouble(obj["AdapterRAM"], out var bytes) && bytes > 0)
                        mb = bytes / (1024.0 * 1024.0);
                    adapters.Add((name, mb));
                }
            }
            if (adapters.Count == 0) return null;

            (string? Name, double? AdapterRamMb) selected = (null, null);
            if (!string.IsNullOrWhiteSpace(gpuName))
            {
                selected = adapters.FirstOrDefault(a => GpuNamesMatch(a.Name, gpuName));
                if (selected.Name is null && IsDiscreteGpuName(gpuName))
                    selected = adapters.FirstOrDefault(a => IsDiscreteGpuName(a.Name));
                if (selected.Name is null) return null;
            }
            else
            {
                selected = adapters.FirstOrDefault(a => IsDiscreteGpuName(a.Name));
                if (selected.Name is null) selected = adapters[0];
            }

            // Prefer the driver's QWORD memory size; AdapterRAM is a uint32 and saturates at 4 GB.
            var reg = ReadGpuMemoryFromRegistry(selected.Name!);
            if (reg is > 0) return reg;
            if (selected.AdapterRamMb is { } ram && ram > 0 && ram < 4094) return ram;
            return null;
        }
        catch { return null; }
    }

    private static double? ReadGpuMemoryFromRegistry(string name)
    {
        try
        {
            string target = NormalizeGpuName(name);
            if (target.Length == 0) return null;
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (key is null) return null;
            foreach (var subName in key.GetSubKeyNames())
            {
                if (!int.TryParse(subName, out _)) continue;
                using var sub = key.OpenSubKey(subName);
                string desc = NormalizeGpuName(sub?.GetValue("DriverDesc")?.ToString());
                if (desc.Length == 0) continue;
                if (!desc.Equals(target, StringComparison.OrdinalIgnoreCase) &&
                    !desc.Contains(target, StringComparison.OrdinalIgnoreCase) &&
                    !target.Contains(desc, StringComparison.OrdinalIgnoreCase)) continue;
                object? qw = sub?.GetValue("HardwareInformation.qwMemorySize");
                double? mb = qw switch
                {
                    long l when l > 0 => l / (1024.0 * 1024.0),
                    int i when i > 0 => i / (1024.0 * 1024.0),
                    byte[] bytes when bytes.Length >= 8 => BitConverter.ToUInt64(bytes, 0) / (1024.0 * 1024.0),
                    string s when ulong.TryParse(s, out var u) && u > 0 => u / (1024.0 * 1024.0),
                    _ => null,
                };
                if (mb is > 0) return mb;
            }
        }
        catch { }
        return null;
    }

    // ---------------------------------------------------------------------
    // Battery
    // ---------------------------------------------------------------------
    private int? ReadBatteryCycleCount()
    {
        if (_batteryCycleQueried) return _batteryCycleCount;
        _batteryCycleQueried = true;
        try
        {
            using var cycleSearcher = new ManagementObjectSearcher(@"root\wmi", "SELECT CycleCount FROM BatteryCycleCount");
            foreach (ManagementObject obj in cycleSearcher.Get())
            {
                if (obj["CycleCount"] is not null && int.TryParse(obj["CycleCount"].ToString(), out var cycles) && cycles > 0)
                {
                    _batteryCycleCount = cycles;
                    break;
                }
            }
        }
        catch { /* optional battery cycle class may be absent */ }
        return _batteryCycleCount;
    }

    /// <summary>
    /// BatteryStaticData exposes ManufactureDate as a WMI datetime; some ACPI/BIOS stacks
    /// return a packed integer (YYYYMMDD) or days since 1980 instead, so normalize defensively.
    /// Invalid or future values return null so the UI shows a dash rather than a wrong date.
    /// </summary>
    private static DateTime? ParseBatteryManufactureDate(object? value)
    {
        if (value is null) return null;
        DateTime parsed;
        if (value is DateTime dt)
        {
            parsed = dt;
        }
        else
        {
            string text = value.ToString()?.Trim() ?? string.Empty;
            if (text.Length == 0) return null;
            parsed = default;
            bool cimParsed = text.Length >= 8 && text[..8].All(char.IsDigit) &&
                             DateTime.TryParseExact(text[..8], "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture,
                                 System.Globalization.DateTimeStyles.None, out parsed);
            if (!cimParsed &&
                !DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeLocal, out parsed))
            {
                if (!long.TryParse(text, System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out long number)) return null;
                parsed = DecodeBatteryDateNumber(number);
            }
        }
        if (parsed.Year < 1990 || parsed.Year > DateTime.Now.Year + 1) return null;
        return parsed.Date;
    }

    private static DateTime DecodeBatteryDateNumber(long value)
    {
        if (value is >= 19800101 and <= 21001231)
        {
            int year = (int)(value / 10000);
            int month = (int)((value / 100) % 100);
            int day = (int)(value % 100);
            if (month is >= 1 and <= 12 && day is >= 1 and <= 31)
            {
                try { return new DateTime(year, month, day); } catch { }
            }
        }
        if (value is > 0 and < 30000)
            return new DateTime(1980, 1, 1).AddDays(value);
        return DateTime.MinValue;
    }

    public BatteryDetailedInfo? GetBatteryDetails()
    {
        try
        {
            int percent = 0;
            int batteryStatus = 0;
            int designVoltageMv = 0;
            string? manufacturer = null;
            string? model = null;
            using (var searcher = new ManagementObjectSearcher("SELECT EstimatedChargeRemaining, BatteryStatus, DesignVoltage, Name, DeviceID FROM Win32_Battery"))
            {
                var first = searcher.Get().Cast<ManagementObject>().FirstOrDefault();
                if (first is null) return null;
                if (first["EstimatedChargeRemaining"] is not null) int.TryParse(first["EstimatedChargeRemaining"].ToString(), out percent);
                if (first["BatteryStatus"] is not null) int.TryParse(first["BatteryStatus"].ToString(), out batteryStatus);
                if (first["DesignVoltage"] is not null) int.TryParse(first["DesignVoltage"].ToString(), out designVoltageMv);
                model = first["Name"]?.ToString();
            }

            bool charging = false, discharging = false, online = false;
            double? remainingMWh = null, fullMWh = null, designMWh = null;
            double? chargeRateW = null, dischargeRateW = null, voltageV = null;
            DateTime? manufactureDate = null;

            try
            {
                using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM BatteryStatus");
                foreach (ManagementObject obj in searcher.Get())
                {
                    if (obj["PowerOnline"] is bool po) online = po;
                    if (obj["Charging"] is bool ch) charging = ch;
                    if (obj["Discharging"] is bool dis) discharging = dis;
                    if (obj["RemainingCapacity"] is not null && TryToDouble(obj["RemainingCapacity"], out var rem)) remainingMWh = rem;
                    if (obj["Voltage"] is not null && TryToDouble(obj["Voltage"], out var volt) && volt > 0) voltageV = volt / 1000.0;
                    if (obj["ChargeRate"] is not null && TryToDouble(obj["ChargeRate"], out var cr) && cr > 0) chargeRateW = cr / 1000.0;
                    if (obj["DischargeRate"] is not null && TryToDouble(obj["DischargeRate"], out var dr) && dr > 0) dischargeRateW = dr / 1000.0;
                    break;
                }
            }
            catch { }

            if (!charging && !discharging)
            {
                // Fall back to Win32_Battery status codes.
                charging = batteryStatus is 6 or 7 or 8 or 9;
                discharging = batteryStatus is 1 or 4 or 5;
                online = batteryStatus is 2 or 3 or 6 or 7 or 8 or 9;
            }

            try
            {
                using var fullSearcher = new ManagementObjectSearcher(@"root\wmi", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity");
                foreach (ManagementObject obj in fullSearcher.Get())
                {
                    if (obj["FullChargedCapacity"] is not null && TryToDouble(obj["FullChargedCapacity"], out var fc) && fc > 0)
                    {
                        fullMWh = fc;
                        break;
                    }
                }
            }
            catch { /* optional WMI battery class may be absent */ }

            try
            {
                using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM BatteryStaticData");
                foreach (ManagementObject obj in searcher.Get())
                {
                    if (obj["DesignedCapacity"] is not null && TryToDouble(obj["DesignedCapacity"], out var dc) && dc > 0) designMWh = dc;
                    manufacturer = obj["Manufacturer"]?.ToString();
                    model ??= obj["DeviceName"]?.ToString();
                    manufactureDate = ParseBatteryManufactureDate(obj["ManufactureDate"]);
                    break;
                }
            }
            catch { /* optional WMI battery class may be absent */ }

            int? cycleCount = ReadBatteryCycleCount();

            // Some ACPI batteries fail the static-data query; fall back to the design voltage
            // and capacity reported through the standard battery class when possible.
            double? designWh = designMWh.HasValue ? designMWh.Value / 1000.0 : null;
            double? fullWh = fullMWh.HasValue ? fullMWh.Value / 1000.0 : null;
            double? currentWh = remainingMWh.HasValue ? remainingMWh.Value / 1000.0 : null;
            long? designMah = designMWh.HasValue && voltageV is > 0 ? (long)Math.Round(designMWh.Value / voltageV.Value) : null;
            long? fullMah = fullMWh.HasValue && voltageV is > 0 ? (long)Math.Round(fullMWh.Value / voltageV.Value) : null;
            long? currentMah = remainingMWh.HasValue && voltageV is > 0 ? (long)Math.Round(remainingMWh.Value / voltageV.Value) : null;
            if (designMWh is null && fullMWh.HasValue && designVoltageMv > 0)
            {
                // Keep design capacity visible as the full-charge capacity when ACPI omits it.
                designWh = fullWh;
            }

            // Some firmware reports a full-charge capacity slightly above the design value
            // (new or re-calibrated cells). Health is capped at 100% so 102-103% never appears.
            double? healthPercent = designMWh is > 0 && fullMWh is > 0
                ? Math.Clamp(fullMWh.Value / designMWh.Value * 100.0, 0, 100)
                : null;

            // On AC without charging (e.g. charge protection holding at 70–80%), report OnAc
            // instead of claiming FullyCharged unless the battery is actually full.
            string statusText = charging ? "Charging"
                : discharging ? "Discharging"
                : online ? (percent >= 99 ? "FullyCharged" : "OnAc")
                : batteryStatus is 2 or 3 ? (percent >= 99 ? "FullyCharged" : "OnAc")
                : "Unknown";
            return new BatteryDetailedInfo
            {
                Percent = percent,
                StatusText = statusText,
                IsCharging = charging,
                IsOnAc = online,
                CurrentCapacityMah = currentMah,
                FullChargeCapacityMah = fullMah,
                DesignCapacityMah = designMah,
                CurrentCapacityWh = currentWh,
                FullChargeCapacityWh = fullWh,
                DesignCapacityWh = designWh,
                ChargeRateW = chargeRateW,
                DischargeRateW = dischargeRateW,
                VoltageV = voltageV ?? (designVoltageMv > 0 ? designVoltageMv / 1000.0 : null),
                HealthPercent = healthPercent,
                CycleCount = cycleCount,
                ManufactureDate = manufactureDate,
                Manufacturer = manufacturer,
                Model = model,
            };
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Battery details read failed", ex);
            return null;
        }
    }

    // ---------------------------------------------------------------------
    // Brightness / volume / gamma
    // ---------------------------------------------------------------------
    public bool TryGetBrightness(out int brightness)
    {
        brightness = 0;
        try
        {
            var scope = new ManagementScope(@"\\.\root\wmi");
            using var cls = new ManagementClass(scope, new ManagementPath("WmiMonitorBrightness"), null);
            foreach (ManagementObject obj in cls.GetInstances())
            {
                if (obj["CurrentBrightness"] is not null)
                {
                    brightness = Convert.ToInt32(obj["CurrentBrightness"]);
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    public bool TrySetBrightness(int value)
    {
        value = Math.Clamp(value, 0, 100);
        try
        {
            var scope = new ManagementScope(@"\\.\root\wmi");
            using var cls = new ManagementClass(scope, new ManagementPath("WmiMonitorBrightnessMethods"), null);
            foreach (ManagementObject obj in cls.GetInstances())
            {
                obj.InvokeMethod("WmiSetBrightness", [1u, (byte)value]);
                return true;
            }
        }
        catch (Exception ex) { AppEnvironment.Log("Set brightness failed", ex); }
        return false;
    }

    public bool TryGetVolume(out int volume, out bool muted)
    {
        volume = 0; muted = false;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            if (!enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)) return false;
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var ep = device.AudioEndpointVolume;
            volume = (int)Math.Round(ep.MasterVolumeLevelScalar * 100.0);
            muted = ep.Mute;
            return true;
        }
        catch { return false; }
    }

    public bool TrySetVolume(int volume, bool? mute = null)
    {
        volume = Math.Clamp(volume, 0, 100);
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            if (!enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)) return false;
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var ep = device.AudioEndpointVolume;
            ep.MasterVolumeLevelScalar = (float)(volume / 100.0);
            if (mute.HasValue) ep.Mute = mute.Value;
            return true;
        }
        catch (Exception ex) { AppEnvironment.Log("Set volume failed", ex); return false; }
    }

    public bool TryGetBlueLightPercent(out double percent)
    {
        percent = 0;
        var dcs = GetDisplayDcs();
        try
        {
            var ramp = new GAMMARAMP { Red = new ushort[256], Green = new ushort[256], Blue = new ushort[256] };
            foreach (var (dc, _) in dcs)
            {
                if (!GetDeviceGammaRamp(dc, ref ramp)) continue;
                // Clevo CC uses gamma 1.0..2.0; estimate the continuous percent from the blue midpoint.
                double b = ramp.Blue[127] / 65535.0;
                double gamma = b > 0 ? Math.Log(b) / Math.Log(0.5) : 1.0;
                double value = Math.Round(Math.Clamp((gamma - 1.0) * 100.0, 0, 100));
                // A neutral ramp reads back as ~1% because 256*127 is not an exact half-scale value.
                percent = value <= 2.0 ? 0 : value;
                return true;
            }
            return false;
        }
        catch { return false; }
        finally { ReleaseDisplayDcs(dcs); }
    }

    public bool TrySetBlueLightPercent(double percent)
    {
        if (!double.IsFinite(percent)) return false;
        percent = Math.Clamp(percent, 0, 100);
        var dcs = GetDisplayDcs();
        try
        {
            if (dcs.Count == 0) return false;
            // Continuous blue-channel gamma from 1.0 (off) to 2.0 (full filter), matching Clevo CC.
            // At 0% gamma is 1.0, restoring a neutral identity ramp.
            double gamma = 1.0 + percent / 100.0;
            int applied = 0;
            foreach (var (dc, _) in dcs)
            {
                var ramp = new GAMMARAMP { Red = new ushort[256], Green = new ushort[256], Blue = new ushort[256] };
                for (int i = 0; i < 256; i++)
                {
                    ramp.Red[i] = (ushort)(256 * i);
                    ramp.Green[i] = (ushort)(256 * i);
                    ramp.Blue[i] = (ushort)Math.Clamp(256.0 / gamma * i, 0, 65535);
                }
                if (SetDeviceGammaRamp(dc, ref ramp)) applied++;
            }
            return applied > 0;
        }
        catch (Exception ex) { AppEnvironment.Log("Set gamma ramp failed", ex); return false; }
        finally { ReleaseDisplayDcs(dcs); }
    }

    /// <summary>
    /// One DC per active Windows display device (\\\\.\\DISPLAYn), falling back to the desktop DC.
    /// Gamma ramps are a driver-neutral GDI feature, so the same path works on Intel, AMD and
    /// NVIDIA adapters and covers multi-monitor setups where GetDC(NULL) only addresses one screen.
    /// </summary>
    private static List<(IntPtr Dc, bool Created)> GetDisplayDcs()
    {
        var result = new List<(IntPtr Dc, bool Created)>();
        try
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (uint index = 0; index < 32; index++)
            {
                var device = new DISPLAY_DEVICE { cb = (uint)Marshal.SizeOf<DISPLAY_DEVICE>() };
                if (!EnumDisplayDevicesW(null, index, ref device, 0)) break;
                if ((device.StateFlags & 0x1) == 0 || string.IsNullOrWhiteSpace(device.DeviceName)) continue;
                if (!seen.Add(device.DeviceName)) continue;
                IntPtr dc = CreateDCW("DISPLAY", device.DeviceName, null, IntPtr.Zero);
                if (dc != IntPtr.Zero) result.Add((dc, true));
            }
        }
        catch { }
        if (result.Count == 0)
        {
            IntPtr desktop = GetDC(IntPtr.Zero);
            if (desktop != IntPtr.Zero) result.Add((desktop, false));
        }
        return result;
    }

    private static void ReleaseDisplayDcs(List<(IntPtr Dc, bool Created)> dcs)
    {
        foreach (var (dc, created) in dcs)
        {
            try
            {
                if (created) DeleteDC(dc);
                else ReleaseDC(IntPtr.Zero, dc);
            }
            catch { }
        }
        dcs.Clear();
    }

    // ---------------------------------------------------------------------
    // WMI helpers
    // ---------------------------------------------------------------------
    private static string? QueryFirstString(string wmiClass, string property)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher($"SELECT {property} FROM {wmiClass}");
            foreach (ManagementObject obj in searcher.Get())
            {
                var value = obj[property]?.ToString();
                if (!string.IsNullOrWhiteSpace(value)) return value;
            }
        }
        catch { }
        return null;
    }

    private static bool TryToDouble(object? value, out double result)
    {
        result = 0;
        if (value is null) return false;
        try
        {
            result = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            return true;
        }
        catch { return false; }
    }

    private static double? ParseDoubleOrNull(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();
        if (text.StartsWith('[') && text.EndsWith(']')) text = text[1..^1].Trim();
        if (text.Length == 0 || text.Equals("N/A", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("Not Supported", StringComparison.OrdinalIgnoreCase))
            return null;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return value;
        return null;
    }

    private static long ToInt64(FILETIME ft) => ((long)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;

    // ---------------------------------------------------------------------
    // Native interop
    // ---------------------------------------------------------------------
    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME { public uint dwLowDateTime; public uint dwHighDateTime; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct GAMMARAMP
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public ushort[] Red;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public ushort[] Green;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public ushort[] Blue;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public uint cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevicesW(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateDCW(string? lpszDriver, string lpszDevice, string? lpszOutput, IntPtr lpInitData);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME idleTime, out FILETIME kernelTime, out FILETIME userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool GetDeviceGammaRamp(IntPtr hDC, ref GAMMARAMP lpRamp);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool SetDeviceGammaRamp(IntPtr hDC, ref GAMMARAMP lpRamp);

    private static readonly IntPtr InvalidHandle = new(-1);
}
