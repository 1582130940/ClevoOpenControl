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

public sealed partial class OsHardwareProvider
{
    private readonly object _memoryInfoGate = new();
    private MemoryHardwareInfo? _memoryInfo;
    private bool _memoryProbeDone;

    /// <summary>Reads installed module count, populated slots, memory type and speed from SMBIOS/WMI.</summary>
    public MemoryHardwareInfo? GetMemoryHardwareInfo()
    {
        lock (_memoryInfoGate) { return GetMemoryHardwareInfoCore(); }
    }

    private MemoryHardwareInfo? GetMemoryHardwareInfoCore()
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
                foreach (ManagementObject obj in WmiQuery.Objects(searcher))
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
                        Manufacturer = JedecVendorRegistry.Normalize(obj["Manufacturer"] as string),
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
                foreach (ManagementObject obj in WmiQuery.Objects(arraySearcher))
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

    public double? GetGpuMemoryTotalMb(string? gpuName, int? nvidiaIndex = null)
    {
        try
        {
            if (nvidiaIndex is int index)
            {
                var sample = GetNvidiaTelemetrySample(index);
                if (sample.MemTotalMb.HasValue) return sample.MemTotalMb;
            }
            else if ((gpuName is null || IsNvidiaGpuName(gpuName)) &&
                TryGetNvidiaTelemetry(out _, out _, out _, out _, out var _, out var total, out _, out _) && total.HasValue)
                return total;
        }
        catch { }
        try
        {
            var adapters = new List<(string Name, double? AdapterRamMb)>();
            using (var searcher = new ManagementObjectSearcher("SELECT Name, AdapterRAM FROM Win32_VideoController"))
            {
                foreach (ManagementObject obj in WmiQuery.Objects(searcher))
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
            using var key = Registry.LocalMachine.OpenSubKey(WindowsGuids.DisplayClassRegistryPath);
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
    // Detach values before WmiQuery disposes each object. Optional properties vary by
    // firmware; a missing/unreadable field must not discard the rest of the row.
    internal sealed class BatteryRow : Dictionary<string, object?>
    {
        internal BatteryRow() : base(StringComparer.OrdinalIgnoreCase) { }

        internal string? Text(string field) => NormalizeBatteryText(this.GetValueOrDefault(field));
        internal string? Instance => Text("InstanceName");
        internal int? Number(string field, int min = 0, int max = int.MaxValue) =>
            int.TryParse(Text(field), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) &&
            n >= min && n <= max ? n : null;
    }

    private static List<BatteryRow> ReadBatteryRows(string className, string scope = @"root\wmi")
    {
        var rows = new List<BatteryRow>();
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, $"SELECT * FROM {className}");
            foreach (var obj in WmiQuery.Objects(searcher))
            {
                var row = new BatteryRow();
                foreach (PropertyData property in obj.Properties)
                {
                    try
                    {
                        if (property.Value is { } value) row[property.Name] = value;
                    }
                    catch { /* Keep the other properties even if this provider cannot marshal one. */ }
                }
                if (row.Count > 0 && row.GetValueOrDefault("Active") is not false) rows.Add(row);
            }
        }
        catch { /* Each battery class is optional. */ }
        return rows;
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
        if (parsed.Year < 1990 || parsed.Date > DateTime.Today) return null;
        return parsed.Date;
    }

    private static DateTime DecodeBatteryDateNumber(long value)
    {
        if (!BatteryRulesNative.TryDecodeBatteryDateNumber(value, out int year, out int month, out int day))
            return DateTime.MinValue;
        return new DateTime(year, month, day);
    }

    private static string? NormalizeBatteryText(object? value)
    {
        var text = value?.ToString()?.Trim();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    /// <summary>
    /// BatteryStaticData.Chemistry is a four-character ACPI chemistry code stored as a
    /// little-endian DWORD (for example 0x4E4F694C = "LiON"). Return the printable code and
    /// let the UI map known values to localized names.
    /// </summary>
    private static string? DecodeBatteryChemistry(object? value)
    {
        try
        {
            if (value is null) return null;
            if (value is string text)
            {
                text = text.Trim();
                if (text.Length == 0) return null;
                if (uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint numeric))
                    return DecodeBatteryChemistryCode(numeric);
                return text;
            }
            if (value is byte[] bytes && bytes.Length >= 4)
            {
                var chars = new char[4];
                for (int i = 0; i < 4; i++) chars[i] = (char)bytes[i];
                string code = new string(chars).Trim('\0', ' ');
                return code.Length == 4 && code.All(c => c is >= ' ' and <= '~') ? code : null;
            }
            if (value is IConvertible)
            {
                uint numeric = Convert.ToUInt32(value, CultureInfo.InvariantCulture);
                return numeric == 0 ? null : DecodeBatteryChemistryCode(numeric);
            }
        }
        catch { }
        return null;
    }

    private static string? DecodeBatteryChemistryCode(uint code)
    {
        byte[] bytes = BitConverter.GetBytes(code);
        var chars = new char[4];
        for (int i = 0; i < 4; i++) chars[i] = (char)bytes[i];
        string text = new string(chars).Trim('\0', ' ');
        return text.Length == 4 && text.All(c => c is >= ' ' and <= '~') ? text : null;
    }

    public BatteryDetailedInfo? GetBatteryDetails()
    {
        if (AppEnvironment.IsSafeMode) return SafeModeData.CreateBatteryDetails();
        try
        {
            return BuildBatteryDetails(
                ReadBatteryRows("Win32_Battery", @"root\cimv2"),
                ReadBatteryRows("BatteryStatus"), ReadBatteryRows("BatteryStaticData"),
                ReadBatteryRows("BatteryFullChargedCapacity"), ReadBatteryRows("BatteryCycleCount"));
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Battery details read failed", ex);
            return null;
        }
    }

    internal static BatteryDetailedInfo? BuildBatteryDetails(
        IReadOnlyList<BatteryRow> batteries, IReadOnlyList<BatteryRow> statuses,
        IReadOnlyList<BatteryRow> staticData, IReadOnlyList<BatteryRow> fullCharges,
        IReadOnlyList<BatteryRow> cycles)
    {
        var battery = batteries.FirstOrDefault();
        string? deviceId = battery?.Text("DeviceID");
        string? pnp = battery?.Text("PNPDeviceID") ?? battery?.Instance;
        var instances = statuses.Concat(staticData).Concat(fullCharges).Concat(cycles)
            .Select(row => row.Instance).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        // Win32_Battery can expose a PnP path (without the WMI _0 suffix) or the
        // pack's UniqueID. Never join root\wmi classes by enumeration order or model.
        static bool Same(string? a, string? b) => a != null && a.Equals(b, StringComparison.OrdinalIgnoreCase);
        static BatteryRow? Only(IEnumerable<BatteryRow> matches)
        {
            var rows = matches.Take(2).ToArray();
            return rows.Length == 1 ? rows[0] : null;
        }
        string? ResolvePath(string? path) => path == null ? null :
            instances.FirstOrDefault(id => Same(path, id)) ?? instances.FirstOrDefault(id => Same(path + "_0", id));

        var pack = Only(staticData.Where(row => Same(deviceId, row.Text("UniqueID"))));
        string? instance;
        if (battery == null)
        {
            instance = instances.FirstOrDefault();
            if (instance == null) return null;
        }
        else if (pnp != null)
        {
            instance = ResolvePath(pnp);
            if (pack?.Instance != null && !Same(instance, pack.Instance)) instance = null;
        }
        else
        {
            // Even one row per class is not a match if neither identity is available.
            instance = pack?.Instance ?? ResolvePath(deviceId);
        }

        BatteryRow? Match(IReadOnlyList<BatteryRow> rows) =>
            instance == null ? null : Only(rows.Where(row => Same(instance, row.Instance)));
        var data = Match(staticData) ?? (pack?.Instance == null ? pack : null);
        var status = Match(statuses);
        var full = Match(fullCharges);
        var cycle = Match(cycles);

        // A hot swap can reuse the same instance path between class queries.
        int? tag = data?.Number("Tag", 1) ?? status?.Number("Tag", 1) ?? full?.Number("Tag", 1);
        bool ChangedPack(BatteryRow? row) => tag.HasValue && row?.Number("Tag", 1) is int other && other != tag;
        if (ChangedPack(status)) status = null;
        if (ChangedPack(full)) full = null;
        int? cycleCount = ChangedPack(cycle) ? null : cycle?.Number("CycleCount");

        int? percent = battery?.Number("EstimatedChargeRemaining", 0, 100);
        int batteryStatus = battery?.Number("BatteryStatus", 1, 11) ?? 0;
        bool? chargingFlag = status?.GetValueOrDefault("Charging") as bool?;
        bool? dischargingFlag = status?.GetValueOrDefault("Discharging") as bool?;
        bool charging = chargingFlag ?? (dischargingFlag != true && batteryStatus is 6 or 7 or 8 or 9);
        bool discharging = dischargingFlag ?? (chargingFlag != true && batteryStatus is 1 or 4 or 5);
        bool online = status?.GetValueOrDefault("PowerOnline") as bool? ?? (batteryStatus is 2 or 3 or 6 or 7 or 8 or 9);
        int? designMWh = data?.Number("DesignedCapacity", 1) ?? battery?.Number("DesignCapacity", 1);
        int? fullMWh = full?.Number("FullChargedCapacity", 1) ?? battery?.Number("FullChargeCapacity", 1);
        int? remainingMWh = status?.Number("RemainingCapacity");
        int? designVoltageMv = battery?.Number("DesignVoltage", 1) ?? data?.Number("DesignedVoltage", 1)
            ?? data?.Number("DesignVoltage", 1);
        int? liveVoltageMv = status?.Number("Voltage", 1);

        var derived = BatteryRulesNative.DeriveBattery(designMWh, fullMWh, remainingMWh, liveVoltageMv / 1000.0,
            designVoltageMv ?? 0, percent ?? -1, charging, discharging, online, batteryStatus);
        var manufactureDate = ParseBatteryManufactureDate(data?.GetValueOrDefault("ManufactureDate"));
        double? ageYears = manufactureDate.HasValue ? BatteryAgeYears(manufactureDate.Value, DateTime.Now) : null;
        var deviceName = data?.Text("DeviceName") ?? battery?.Text("Name");
        return new BatteryDetailedInfo
        {
            Percent = percent,
            StatusText = BatteryRulesNative.StatusText(derived.StatusCode),
            IsCharging = charging,
            IsOnAc = online,
            CurrentCapacityMah = derived.HasCurrentMah != 0 ? derived.CurrentMah : null,
            FullChargeCapacityMah = derived.HasFullMah != 0 ? derived.FullMah : null,
            DesignCapacityMah = derived.HasDesignMah != 0 ? derived.DesignMah : null,
            CurrentCapacityWh = derived.HasCurrentWh != 0 ? derived.CurrentWh : null,
            FullChargeCapacityWh = derived.HasFullWh != 0 ? derived.FullWh : null,
            DesignCapacityWh = derived.HasDesignWh != 0 ? derived.DesignWh : null,
            ChargeRateW = status?.Number("ChargeRate") / 1000.0,
            DischargeRateW = status?.Number("DischargeRate") / 1000.0,
            VoltageV = liveVoltageMv / 1000.0,
            HealthPercent = derived.HasHealth != 0 ? derived.HealthPercent : null,
            HealthState = BatteryRulesNative.ClassifyBatteryHealth(
                derived.HasHealth != 0, derived.HealthPercent, cycleCount, ageYears),
            CycleCount = cycleCount,
            ManufactureDate = manufactureDate,
            Manufacturer = data?.Text("ManufactureName") ?? data?.Text("Manufacturer"),
            Model = deviceName,
            DeviceName = deviceName,
            SerialNumber = data?.Text("SerialNumber"),
            UniqueId = data?.Text("UniqueID") ?? deviceId,
            Chemistry = DecodeBatteryChemistry(data?.GetValueOrDefault("Chemistry")),
            ChemistryCode = battery?.Number("Chemistry", 1, 8),
        };
    }

    /// <summary>
    /// Control Center 3.x BatteryUtility age formula: packed dates are
    /// `(year - 1980) * 512 + month * 32 + day` and the difference is divided by 512.
    /// </summary>
    private static double BatteryAgeYears(DateTime manufactured, DateTime now)
    {
        static double Encode(DateTime value) => (value.Year - 1980) * 512 + value.Month * 32 + value.Day;
        return Math.Round((Encode(now) - Encode(manufactured)) / 512.0, 1);
    }

    // ---------------------------------------------------------------------
    // Brightness / volume / gamma
    // ---------------------------------------------------------------------
    public bool TryGetBrightness(out int brightness)
    {
        brightness = AppEnvironment.IsSafeMode ? SafeModeData.BrightnessPercent : 0;
        if (AppEnvironment.IsSafeMode) return true;
        try
        {
            var scope = new ManagementScope(@"\\.\root\wmi");
            using var cls = new ManagementClass(scope, new ManagementPath("WmiMonitorBrightness"), null);
            using var instances = cls.GetInstances();
            foreach (ManagementObject obj in instances)
            {
                using (obj)
                {
                    if (obj["CurrentBrightness"] is not null)
                    {
                        brightness = Convert.ToInt32(obj["CurrentBrightness"]);
                        return true;
                    }
                }
            }
        }
        catch { }
        return false;
    }

    public bool TrySetBrightness(int value)
    {
        if (AppEnvironment.IsSafeMode) return true;
        value = SettingRanges.Brightness.Clamp(value);
        try
        {
            var scope = new ManagementScope(@"\\.\root\wmi");
            using var cls = new ManagementClass(scope, new ManagementPath("WmiMonitorBrightnessMethods"), null);
            using var instances = cls.GetInstances();
            foreach (ManagementObject obj in instances)
            {
                using (obj)
                {
                    obj.InvokeMethod("WmiSetBrightness", [1u, (byte)value]);
                    return true;
                }
            }
        }
        catch (Exception ex) { AppEnvironment.Log("Set brightness failed", ex); }
        return false;
    }

    public bool TryGetVolume(out int volume, out bool muted)
    {
        if (AppEnvironment.IsSafeMode)
        {
            volume = SafeModeData.VolumePercent;
            muted = false;
            return true;
        }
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
        if (AppEnvironment.IsSafeMode) return true;
        volume = SettingRanges.Volume.Clamp(volume);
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
        if (AppEnvironment.IsSafeMode)
        {
            percent = SafeModeData.BlueLightPercent;
            return true;
        }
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
                double value = Math.Round(SettingRanges.BlueLight.Clamp((gamma - 1.0) * 100.0));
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
        if (AppEnvironment.IsSafeMode) return true;
        if (!double.IsFinite(percent)) return false;
        percent = SettingRanges.BlueLight.Clamp(percent);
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
}
