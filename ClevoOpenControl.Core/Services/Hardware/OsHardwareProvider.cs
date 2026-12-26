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
public sealed partial class OsHardwareProvider : IDisposable
{
    public const string CpuUsageCounter = "CPU";

    private readonly GpuPerfCounterSampler _gpuPerfSampler = new();
    private readonly object _pdhQueriesGate = new();
    private volatile bool _disposed;
    private readonly Dictionary<(string Category, string Counter), PdhCounterQuery> _pdhQueries = new();
    private readonly object _cpuSampleGate = new();
    private long _nextCpuTelemetryMs;
    private (double? Usage, double? Frequency) _cpuTelemetry;
    private long _prevIdle, _prevKernel, _prevUser;
    private long? _cpuSampleAtMs;
    private int _cpuBaseMhzProbed;
    private double _cpuBaseMhz;

    // ---------------------------------------------------------------------
    // System identity
    // ---------------------------------------------------------------------
    public string GetSystemModel()
    {
        if (AppEnvironment.IsSafeMode) return SafeModeData.Model;
        var model = QueryFirstString("Win32_ComputerSystem", "Model");
        if (!string.IsNullOrWhiteSpace(model) && !model.Equals("System Product Name", StringComparison.OrdinalIgnoreCase))
            return model.Trim();
        return QueryFirstString("Win32_BaseBoard", "Product") ?? "Unknown";
    }

    public (string BoardName, string BoardVendor) GetBoardInfo() => AppEnvironment.IsSafeMode
        ? (SafeModeData.BoardName, SafeModeData.BoardVendor)
        : (QueryFirstString("Win32_BaseBoard", "Product") ?? string.Empty,
           QueryFirstString("Win32_BaseBoard", "Manufacturer") ?? string.Empty);

    public string GetCpuName()
    {
        if (AppEnvironment.IsSafeMode) return SafeModeData.CpuName;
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
        if (AppEnvironment.IsSafeMode) return SafeModeData.GpuName;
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
        if (AppEnvironment.IsSafeMode) return [SafeModeData.GpuName];
        lock (_gpuNamesGate)
        {
            if (_gpuNames is not null) return new List<string>(_gpuNames);
            var names = new List<string>();
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController");
                foreach (ManagementObject obj in WmiQuery.Objects(searcher))
                {
                    var n = obj["Name"]?.ToString()?.Trim();
                    if (string.IsNullOrWhiteSpace(n)) continue;
                    if (IsVirtualGpuName(n)) continue;
                    if (!names.Contains(n, StringComparer.OrdinalIgnoreCase)) names.Add(n);
                }
            }
            catch { }
            // A sleeping discrete GPU can be omitted by Win32_VideoController. PnP display nodes
            // and their friendly names remain readable without waking the GPU, so merge them to
            // keep adapter identity and sleep gating intact.
            try
            {
                foreach (var adapter in GpuAdapterEnumerator.EnumerateDisplayAdapters())
                {
                    string n = adapter.Name?.Trim() ?? string.Empty;
                    if (n.Length == 0 || IsVirtualGpuName(n)) continue;
                    if (names.Any(existing => GpuNamesMatch(existing, n))) continue;
                    names.Add(n);
                }
            }
            catch { }
            _gpuNames = names;
            return new List<string>(names);
        }
    }

    // GPU name normalization/classification lives in the Rust core (native/crates/coc-core/src/gpu_rules.rs).
    public static bool IsVirtualGpuName(string name) => GpuRulesNative.IsVirtualGpuName(name);

    /// <summary>Removes marketing suffixes such as (TM)/(R) so vendor and model checks match consistently.</summary>
    public static string NormalizeGpuName(string? name) => GpuRulesNative.NormalizeGpuName(name);

    public static bool GpuNamesMatch(string? a, string? b) => GpuRulesNative.GpuNamesMatch(a, b);

    public static bool IsNvidiaGpuName(string name) => GpuRulesNative.IsNvidiaGpuName(name);

    public static bool IsAmdGpuName(string name) => GpuRulesNative.IsAmdGpuName(name);

    public static bool IsIntelGpuName(string name) => GpuRulesNative.IsIntelGpuName(name);

    public static bool IsDiscreteGpuName(string name) => GpuRulesNative.IsDiscreteGpuName(name);

    public List<AcpiBridgeDevice> GetAcpiBridgeDevices() => GetAcpiBridgeDevices(out _);

    // An old Enum key can survive hardware removal. Only look up the current instances.
    internal List<AcpiBridgeDevice> GetAcpiBridgeDevices(out bool queryFailed)
    {
        var inventory = BridgeInventory.Detect();
        queryFailed = inventory is null;
        var result = new List<AcpiBridgeDevice>();
        if (inventory is null) return result;
        foreach (var id in inventory.DeviceIds)
        {
            var instances = inventory.Instances(id);
            var device = new AcpiBridgeDevice
            {
                DeviceId = id,
                Name = id == ClevoHardware.AcpiBridgeId ? "Acpi Bridge" : "Acpi Bridge1",
                Status = "Unknown",
                DriverVersion = "unknown",
            };
            result.Add(device);
            if (instances.Count != 1) continue;
            try
            {
                using var node = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{instances[0]}");
                if (node?.GetValue("Driver") is not string driverPath || string.IsNullOrWhiteSpace(driverPath)) continue;
                using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Class\{driverPath}");
                device.InfName = key?.GetValue("InfPath") as string ?? string.Empty;
                device.DriverVersion = key?.GetValue("DriverVersion") as string ?? "unknown";
                int flags = Convert.ToInt32(node.GetValue("ConfigFlags", 0));
                if (!string.IsNullOrWhiteSpace(device.InfName) && Version.TryParse(device.DriverVersion, out _))
                    device.Status = (flags & 1) == 0 ? "OK" : $"ConfigFlags 0x{flags:X}";
            }
            catch { /* Preserve the observed device even if reading its binding failed. */ }
        }
        return result;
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
                    foreach (ManagementObject obj in WmiQuery.Objects(searcher))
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
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out IntPtr handle) == 0 && handle != IntPtr.Zero)
            {
                try
                {
                    if (WlanEnumInterfaces(handle, IntPtr.Zero, out IntPtr list) == 0)
                    {
                        try { return list != IntPtr.Zero && Marshal.ReadInt32(list) > 0; }
                        finally { if (list != IntPtr.Zero) WlanFreeMemory(list); }
                    }
                }
                finally { WlanCloseHandle(handle, IntPtr.Zero); }
            }
        }
        catch { }
        // Fallback when the WLAN API or service is unavailable.
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, NetConnectionID, PhysicalAdapter FROM Win32_NetworkAdapter WHERE PhysicalAdapter=TRUE");
            foreach (ManagementObject obj in WmiQuery.Objects(searcher))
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
            foreach (ManagementObject obj in WmiQuery.Objects(searcher))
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
            using var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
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
            using var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
            int count = devices.Count;
            if (count == 0) return false;
            bool anyUnmuted = false;
            for (int i = 0; i < count; i++)
            {
                using var device = devices[i];
                try { if (!device.AudioEndpointVolume.Mute) anyUnmuted = true; } catch { }
            }
            bool target = anyUnmuted;
            for (int i = 0; i < count; i++)
            {
                using var device = devices[i];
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
        if (AppEnvironment.IsSafeMode) return SafeModeData.CreateSystemInfo();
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
                foreach (ManagementObject obj in WmiQuery.Objects(searcher))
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
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\Intel_ME", "SELECT FWVersion FROM ME_System");
            foreach (ManagementObject obj in WmiQuery.Objects(searcher))
            {
                string version = obj["FWVersion"]?.ToString()?.Trim() ?? string.Empty;
                if (version.Length > 0) { info.MeFirmware = version; break; }
            }
        }
        catch { }
        return info;
    }

    public bool HasBattery()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_Battery");
            foreach (ManagementObject _ in WmiQuery.Objects(searcher)) return true;
            return false;
        }
        catch { return false; }
    }

    public string? GetBatteryStatusText() => QueryFirstString("Win32_Battery", "BatteryStatus") is { } s ? s : null;

    // ---------------------------------------------------------------------
    // CPU / memory / disk
    // ---------------------------------------------------------------------
    internal (double? Usage, double? Frequency) GetCpuTelemetry()
    {
        lock (_cpuSampleGate)
        {
            // An explicit poll can follow a timer callback immediately. Reuse its pair instead
            // of replacing it with a zero-length CPU delta and a too-early PDH collection.
            if (Environment.TickCount64 < _nextCpuTelemetryMs) return _cpuTelemetry;
            _cpuTelemetry = (GetCpuUsagePercentCore(), GetCpuFrequencyMhz());
            _nextCpuTelemetryMs = Environment.TickCount64 + TelemetryCadence.CpuOsMs;
            return _cpuTelemetry;
        }
    }

    public double? GetCpuUsagePercent()
    {
        lock (_cpuSampleGate) { return GetCpuUsagePercentCore(); }
    }

    private double? GetCpuUsagePercentCore()
    {
        var previous = _cpuSampleAtMs;
        _cpuSampleAtMs = null;
        try
        {
            if (AppEnvironment.IsSafeMode || !GetSystemTimes(out var idle, out var kernel, out var user)) return null;
            long idleTicks = ToInt64(idle), kernelTicks = ToInt64(kernel), userTicks = ToInt64(user);
            long now = Environment.TickCount64;
            long idleDelta = idleTicks - _prevIdle;
            long kernelDelta = kernelTicks - _prevKernel;
            long userDelta = userTicks - _prevUser;
            _prevIdle = idleTicks; _prevKernel = kernelTicks; _prevUser = userTicks;
            _cpuSampleAtMs = now;
            if (!previous.HasValue || now - previous.Value > 30_000) return null;
            return CalculateCpuUsagePercent(idleDelta, kernelDelta, userDelta);
        }
        catch { return null; }
    }

    internal static double? CalculateCpuUsagePercent(long idleDelta, long kernelDelta, long userDelta)
    {
        // Kernel time includes idle. Missing/invalid deltas are not evidence of a 0% load.
        if (idleDelta < 0 || kernelDelta < idleDelta || userDelta < 0) return null;
        double total = (double)kernelDelta + userDelta;
        return total > 0 ? (1.0 - idleDelta / total) * 100.0 : null;
    }

    /// <summary>
    /// Frequency estimate derived from the Windows PDH "Processor Information" counters:
    /// % Processor Performance (ratio to nominal) times the reported nominal Processor
    /// Frequency. The registry ~MHz value is only a boot-time nominal frequency and
    /// WMI CurrentClockSpeed does not track live clock changes, so neither is used here.
    /// </summary>
    public double? GetCpuFrequencyMhz()
    {
        try
        {
            double performance = 0;
            bool found = false;
            var perfQuery = GetPdhQuery("Processor Information", "% Processor Performance");
            if (perfQuery is null ||
                !perfQuery.Read((instance, value) =>
                {
                    if (instance.Equals("_Total", StringComparison.OrdinalIgnoreCase) && value > 0)
                    {
                        performance = value;
                        found = true;
                    }
                }) || !found)
                return null;

            return EstimateCpuFrequencyMhz(performance, GetCpuBaseFrequencyMhz());
        }
        catch { return null; }
    }

    internal static double? EstimateCpuFrequencyMhz(double performancePercent, double nominalMhz)
    {
        if (nominalMhz is not (>= 100 and <= 20_000)) return null;
        double mhz = performancePercent / 100.0 * nominalMhz;
        return mhz is >= 100 and <= 20_000 ? mhz : null;
    }

    private double GetCpuBaseFrequencyMhz()
    {
        if (Volatile.Read(ref _cpuBaseMhzProbed) != 0) return _cpuBaseMhz;
        double baseMhz = 0;
        var query = GetPdhQuery("Processor Information", "Processor Frequency");
        if (query is null || !query.Read((instance, value) =>
            {
                if (instance.Equals("_Total", StringComparison.OrdinalIgnoreCase)) baseMhz = value;
            }) || baseMhz is not (>= 100 and <= 20_000)) return 0;
        _cpuBaseMhz = baseMhz;
        Volatile.Write(ref _cpuBaseMhzProbed, 1);
        return baseMhz;
    }

    /// <summary>
    /// Reads used memory, total memory and usage percentage from one GlobalMemoryStatusEx
    /// snapshot so the three displayed values always agree with each other.
    /// </summary>
    public bool TryGetMemoryStatus(out double usedGb, out double totalGb, out double usagePercent)
    {
        usedGb = 0; totalGb = 0; usagePercent = 0;
        try
        {
            var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (AppEnvironment.IsSafeMode || !GlobalMemoryStatusEx(ref status)) return false;
            return TryCalculateCapacity(status.ullTotalPhys, status.ullAvailPhys, out usedGb, out totalGb, out usagePercent);
        }
        catch { return false; }
    }

    public double? GetMemoryUsagePercent() =>
        TryGetMemoryStatus(out _, out _, out var usage) ? usage : null;

    public bool TryGetMemoryCapacity(out double usedGb, out double totalGb) =>
        TryGetMemoryStatus(out usedGb, out totalGb, out _);

    public double? GetDiskUsagePercent(string driveRoot = "C:\\") =>
        TryGetDiskStatus(driveRoot, out _, out _, out var usage) ? usage : null;

    public bool TryGetDiskCapacity(string driveRoot, out double usedGb, out double totalGb) =>
        TryGetDiskStatus(driveRoot, out usedGb, out totalGb, out _);

    internal static bool TryGetDiskStatus(string driveRoot, out double usedGb, out double totalGb, out double usagePercent)
    {
        usedGb = totalGb = usagePercent = 0;
        if (AppEnvironment.IsSafeMode) return false;
        try
        {
            // DriveInfo.TotalSize and AvailableFreeSpace would each take a separate snapshot.
            if (!GetDiskFreeSpaceExW(new DriveInfo(driveRoot).Name, out var available, out var total, out _)) return false;
            return TryCalculateCapacity(total, available, out usedGb, out totalGb, out usagePercent);
        }
        catch { return false; }
    }

    internal static bool TryCalculateCapacity(ulong total, ulong available, out double usedGb, out double totalGb,
        out double usagePercent)
    {
        usedGb = totalGb = usagePercent = 0;
        if (total == 0 || available > total) return false;
        const double bytesPerGb = 1024.0 * 1024.0 * 1024.0;
        totalGb = total / bytesPerGb;
        usedGb = (total - available) / bytesPerGb;
        usagePercent = usedGb / totalGb * 100.0;
        return true;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetDiskFreeSpaceExW(string root, out ulong available, out ulong total, out ulong free);

    private long _nextDiskTempCheckMs;
    private double? _diskTempCached;
    private readonly object _diskTempGate = new();
    private List<DiskTelemetry>? _diskListCached;
    private Dictionary<int, (double? Primary, double? Secondary)> _diskTemps = new();

    public double? GetDiskTemperatureC()
    {
        RefreshDiskTemperaturesIfDue();
        lock (_diskTempGate) return _diskTempCached;
    }

    /// <summary>Returns every internal fixed disk with its temperature when readable (null otherwise).</summary>
    public List<DiskTelemetry> GetDiskTelemetry() => GetDiskTelemetry(out _);

    internal List<DiskTelemetry> GetDiskTelemetry(out double? highestTemperatureC)
    {
        RefreshDiskTemperaturesIfDue();
        lock (_diskTempGate)
        {
            highestTemperatureC = _diskTempCached;
            var source = _diskListCached ?? [];
            return source.Select(d => new DiskTelemetry
            {
                Index = d.Index,
                Model = d.Model,
                Interface = d.Interface,
                SizeGb = d.SizeGb,
                TemperatureC = _diskTemps.TryGetValue(d.Index, out var temp) ? temp.Primary : null,
                Temperature2C = _diskTemps.TryGetValue(d.Index, out var second) ? second.Secondary : null,
            }).ToList();
        }
    }

    private List<DiskTelemetry> GetDiskListCached(Dictionary<int, (double? Primary, double? Secondary)> temperatures)
    {
        if (_diskListCached is { Count: > 0 }) return _diskListCached;
        var list = new List<DiskTelemetry>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Index, Model, InterfaceType, MediaType, Size FROM Win32_DiskDrive");
            foreach (ManagementObject obj in WmiQuery.Objects(searcher))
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
            {
                if (!TryReadNvmeTemperatures(drive, out var temperature, out var second)) continue;
                temperatures[drive] = (temperature, second);
                list.Add(new DiskTelemetry { Index = drive, Model = $"Disk {drive}", Interface = "NVMe" });
            }
        }
        _diskListCached = list.OrderBy(d => d.Index).ToList();
        return _diskListCached;
    }

    private void RefreshDiskTemperaturesIfDue()
    {
        lock (_diskTempGate)
        {
            if (AppEnvironment.IsSafeMode || Environment.TickCount64 < _nextDiskTempCheckMs) return;
            _nextDiskTempCheckMs = Environment.TickCount64 + TelemetryCadence.DiskTemperatureMs;
            var temps = new Dictionary<int, (double? Primary, double? Secondary)>();
            var disks = GetDiskListCached(temps);
            // 1. Native NVMe SMART/health log page per PhysicalDrive index, once per refresh.
            foreach (var disk in disks)
                if (!temps.ContainsKey(disk.Index) && TryReadNvmeTemperatures(disk.Index, out var nvmeTemp, out var nvmeSecond))
                    temps[disk.Index] = (nvmeTemp, nvmeSecond);

            // 2. Modern storage reliability counter keyed by disk number.
            if (disks.Any(d => !temps.ContainsKey(d.Index)))
            {
                try
                {
                    using var searcher = new ManagementObjectSearcher(
                        @"root\Microsoft\Windows\Storage", "SELECT DeviceId, Temperature FROM MSFT_StorageReliabilityCounter");
                    foreach (ManagementObject obj in WmiQuery.Objects(searcher))
                    {
                        string id = (obj["DeviceId"]?.ToString() ?? string.Empty).Trim()
                            .Replace("PhysicalDrive", string.Empty, StringComparison.OrdinalIgnoreCase);
                        if (!int.TryParse(id, out int index) || temps.ContainsKey(index) || !disks.Any(d => d.Index == index)) continue;
                        if (obj["Temperature"] is not null && TryToDouble(obj["Temperature"], out var t) && t > 0 && t < SensorPlausibility.MaxDiskTemperatureC)
                            temps[index] = (t, null);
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
                    foreach (ManagementObject obj in WmiQuery.Objects(searcher))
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
                            if (!temps.ContainsKey(disks[i].Index)) temps[disks[i].Index] = (legacyTemps[i], null);
                    }
                    else if (legacyTemps.Count == 1 && disks.Count == 1 && !temps.ContainsKey(disks[0].Index))
                    {
                        temps[disks[0].Index] = (legacyTemps[0], null);
                    }
                }
                catch { }
            }

            foreach (var disk in disks)
                if (!temps.ContainsKey(disk.Index)) temps[disk.Index] = (null, null);
            _diskTemps = temps;
            _diskTempCached = temps.Values
                .SelectMany(v => new[] { v.Primary, v.Secondary })
                .Where(v => v.HasValue)
                .Select(v => v!.Value)
                .DefaultIfEmpty()
                .Max();
            if (!temps.Values.Any(v => v.Primary.HasValue || v.Secondary.HasValue)) _diskTempCached = null;
            if (!_diskTempCached.HasValue) _nextDiskTempCheckMs = Environment.TickCount64 + TelemetryCadence.DiskTemperatureRetryMs;
        }
    }

    private const uint IoctlStorageQueryProperty = 0x2D1400;
    private const uint StorageDeviceProtocolSpecificProperty = 49;
    private const uint ProtocolTypeNvme = 3;
    private const uint NvmeDataTypeLogPage = 2;
    private const uint NvmeLogPageHealthInfo = 0x02;

    /// <summary>Reads the NVMe composite and second temperature sensors from the SMART/health log page.</summary>
    private static bool TryReadNvmeTemperatures(int drive, out double temperatureC, out double? secondC)
    {
        temperatureC = 0;
        secondC = null;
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
            if (dataOffset is < 40 or > 552 || start + 7 >= output.Length) return false;
            if (!NvmeHealthParser.TryReadTemperatures(output.AsSpan(start, output.Length - start),
                    out var primary, out var second)) return false;
            temperatureC = primary;
            secondC = second;
            return true;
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

    private readonly object _thermalZoneGate = new();
    private long _nextThermalZoneCheckMs;
    private double? _thermalZoneCached;

    public double? GetThermalZoneTemperatureC()
    {
        if (AppEnvironment.IsSafeMode) return null;
        // The ACPI thermal-zone WMI query costs ~100 ms and is only a fallback when PawnIO/MSR
        // is unavailable; cache it briefly so the 2 s telemetry poll does not hammer WMI.
        lock (_thermalZoneGate)
        {
            if (Environment.TickCount64 < _nextThermalZoneCheckMs) return _thermalZoneCached;
            double? result = null;
            try
            {
                using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
                using var results = searcher.Get();
                foreach (ManagementObject obj in results)
                {
                    using (obj)
                    {
                        var v = obj["CurrentTemperature"];
                        if (v is not null && TryToDouble(v, out var raw))
                        {
                            double c = raw / 10.0 - 273.15;
                            if (c > 20 && c < 110) { result = c; break; }
                        }
                    }
                }
            }
            catch { }
            _thermalZoneCached = result;
            _nextThermalZoneCheckMs = Environment.TickCount64 +
                (result.HasValue ? TelemetryCadence.ThermalZoneMs : TelemetryCadence.ThermalZoneRetryMs);
            return result;
        }
    }


    // ---------------------------------------------------------------------
    // WMI helpers
    // ---------------------------------------------------------------------
    private static string? QueryFirstString(string wmiClass, string property)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher($"SELECT {property} FROM {wmiClass}");
            foreach (ManagementObject obj in WmiQuery.Objects(searcher))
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

    [DllImport("wlanapi.dll")]
    private static extern uint WlanOpenHandle(uint dwClientVersion, IntPtr pReserved,
        out uint pdwNegotiatedVersion, out IntPtr phClientHandle);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanCloseHandle(IntPtr hClientHandle, IntPtr pReserved);

    [DllImport("wlanapi.dll")]
    private static extern uint WlanEnumInterfaces(IntPtr hClientHandle, IntPtr pReserved, out IntPtr ppInterfaceList);

    [DllImport("wlanapi.dll")]
    private static extern void WlanFreeMemory(IntPtr pMemory);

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
