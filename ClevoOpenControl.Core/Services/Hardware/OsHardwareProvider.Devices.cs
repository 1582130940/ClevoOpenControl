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
        // BatteryPage and the telemetry poller can call GetBatteryDetails at the same time;
        // serialize the one-time WMI probe so both receive the same cycle count instead of
        // one seeing a half-populated cache.
        lock (_batteryCycleGate)
        {
            if (_batteryCycleQueried) return _batteryCycleCount;
            _batteryCycleQueried = true;
            try
            {
                using var cycleSearcher = new ManagementObjectSearcher(@"root\wmi", "SELECT CycleCount FROM BatteryCycleCount");
                foreach (ManagementObject obj in WmiQuery.Objects(cycleSearcher))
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
            int percent = 0;
            int batteryStatus = 0;
            int designVoltageMv = 0;
            int? chemistryCode = null;
            string? manufacturer = null;
            string? model = null;
            string? deviceName = null;
            string? serialNumber = null;
            string? uniqueId = null;
            string? chemistry = null;
            using (var searcher = new ManagementObjectSearcher("SELECT EstimatedChargeRemaining, BatteryStatus, DesignVoltage, Name, DeviceID, Chemistry FROM Win32_Battery"))
            {
                using var results = searcher.Get();
                using var first = results.Cast<ManagementObject>().FirstOrDefault();
                if (first is null) return null;
                if (first["EstimatedChargeRemaining"] is not null) int.TryParse(first["EstimatedChargeRemaining"].ToString(), out percent);
                if (first["BatteryStatus"] is not null) int.TryParse(first["BatteryStatus"].ToString(), out batteryStatus);
                if (first["DesignVoltage"] is not null) int.TryParse(first["DesignVoltage"].ToString(), out designVoltageMv);
                deviceName = NormalizeBatteryText(first["Name"]);
                model = deviceName;
                uniqueId = NormalizeBatteryText(first["DeviceID"]);
                if (first["Chemistry"] is not null && int.TryParse(first["Chemistry"].ToString(), out var code) && code > 0)
                    chemistryCode = code;
            }

            bool charging = false, discharging = false, online = false;
            double? remainingMWh = null, fullMWh = null, designMWh = null;
            double? chargeRateW = null, dischargeRateW = null, voltageV = null;
            DateTime? manufactureDate = null;

            try
            {
                using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM BatteryStatus");
                using var results = searcher.Get();
                foreach (ManagementObject obj in results)
                {
                    using (obj)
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
                using var fullResults = fullSearcher.Get();
                foreach (ManagementObject obj in fullResults)
                {
                    using (obj)
                    {
                        if (obj["FullChargedCapacity"] is not null && TryToDouble(obj["FullChargedCapacity"], out var fc) && fc > 0)
                        {
                            fullMWh = fc;
                            break;
                        }
                    }
                }
            }
            catch { /* optional WMI battery class may be absent */ }

            try
            {
                using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM BatteryStaticData");
                using var results = searcher.Get();
                foreach (ManagementObject obj in results)
                {
                    using (obj)
                    {
                        if (obj["DesignedCapacity"] is not null && TryToDouble(obj["DesignedCapacity"], out var dc) && dc > 0) designMWh = dc;
                        manufacturer = NormalizeBatteryText(obj["ManufactureName"]) ?? NormalizeBatteryText(obj["Manufacturer"]) ?? manufacturer;
                        deviceName = NormalizeBatteryText(obj["DeviceName"]) ?? deviceName;
                        model = deviceName ?? model;
                        serialNumber = NormalizeBatteryText(obj["SerialNumber"]) ?? serialNumber;
                        uniqueId = NormalizeBatteryText(obj["UniqueID"]) ?? NormalizeBatteryText(obj["UniqueId"]) ?? uniqueId;
                        chemistry = DecodeBatteryChemistry(obj["Chemistry"]) ?? chemistry;
                        manufactureDate = ParseBatteryManufactureDate(obj["ManufactureDate"]);
                        break;
                    }
                }
            }
            catch { /* optional WMI battery class may be absent */ }

            int? cycleCount = ReadBatteryCycleCount();

            var derived = BatteryRulesNative.DeriveBattery(designMWh, fullMWh, remainingMWh, voltageV,
                designVoltageMv, percent, charging, discharging, online, batteryStatus);
            double? ageYears = manufactureDate.HasValue
                ? BatteryAgeYears(manufactureDate.Value, DateTime.Now)
                : null;
            var healthState = BatteryRulesNative.ClassifyBatteryHealth(
                derived.HasHealth != 0, derived.HealthPercent, cycleCount, ageYears);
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
                ChargeRateW = chargeRateW,
                DischargeRateW = dischargeRateW,
                VoltageV = derived.HasVoltage != 0 ? derived.VoltageV : null,
                HealthPercent = derived.HasHealth != 0 ? derived.HealthPercent : null,
                HealthState = healthState,
                CycleCount = cycleCount,
                ManufactureDate = manufactureDate,
                Manufacturer = manufacturer,
                Model = model,
                DeviceName = deviceName,
                SerialNumber = serialNumber,
                UniqueId = uniqueId,
                Chemistry = chemistry,
                ChemistryCode = chemistryCode,
            };
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Battery details read failed", ex);
            return null;
        }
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
        value = Math.Clamp(value, 0, 100);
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
        if (AppEnvironment.IsSafeMode) return true;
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
}
