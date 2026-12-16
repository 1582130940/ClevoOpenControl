// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using ClevoOpenControl.Models;
using Microsoft.Win32;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Capability-gated hardware facade. Probe only uses read-only DCHU/OS calls; all mutating
/// operations are invoked explicitly by the user. Unsupported features remain disabled and
/// hidden by the UI.
/// </summary>
public sealed class HardwareService
{
    private const int AppKeyMode = 544;
    private const int AppKeySpeed = 546;
    private const int AppKeyBrightness = 547;
    private const int AppKeyEnabled = 592;
    private const int AppKeySleepEnabled = 548;
    private const int AppKeySleepTime = 549;
    private const int AppBreatheStatus = 564;
    private const int AppBreatheColor = 565;
    private const int AppBlinkStatus = 568;
    private const int AppBlinkColor = 569;
    private const int AppRippleStatus = 560;
    private const int AppRippleColor = 561;
    private const int AppFnColor = 557;
    private const int AppFadeStatus = 553;
    private const int AppFadeColor = 554;
    private const int AppPerKeyStatus = 307;

    public OsHardwareProvider Os { get; } = new();
    public HardwareCapabilities Capabilities { get; private set; } = new();
    public bool IsInitialized { get; private set; }

    // Safe-mode state used only when --safe-mode is passed for UI development/tests.
    private PowerMode _mockMode = PowerMode.Entertainment;
    private FanMode _mockFanMode = FanMode.Custom;
    private bool _mockWinLock, _mockFnLock;
    private bool _mockTouchpad = true, _mockCamera = true, _mockAirplane;
    private KeyboardState _mockKeyboard = new() { Effect = KeyboardEffect.Wave, Speed = 2, Brightness = 3 };
    private readonly GpuSwitchInfo _mockGpu = new()
    {
        CurrentMode = GpuMode.Hybrid, SupportsIntegrated = true, SupportsHybrid = true, SupportsDiscrete = true, SupportsDynamic = true,
    };
    private readonly ChargeModeInfo _mockCharge = new()
    {
        Enabled = false, StartPercent = 70, StopPercent = 80,
        AllowedStarts = [40, 50, 60, 70, 80, 90], AllowedStops = [50, 60, 70, 80, 90, 100],
    };

    public async Task InitializeAsync()
    {
        var caps = await Task.Run(ProbeCapabilities);
        Capabilities = caps;
        IsInitialized = true;
    }

    private HardwareCapabilities ProbeCapabilities()
    {
        string model = Os.GetSystemModel();
        var (boardName, boardVendor) = Os.GetBoardInfo();
        string cpuName = Os.GetCpuName();
        string gpuName = Os.GetGpuName();
        string? npuName = Os.FindNpuName();
        bool hasBattery = Os.HasBattery();
        bool hasBrightness = Os.TryGetBrightness(out _);
        bool hasVolume = Os.TryGetVolume(out _, out _);
        var acpiDevices = Os.GetAcpiBridgeDevices();
        bool hasWireless = Os.HasWirelessAdapter();
        double? diskTemp = Os.GetDiskTemperatureC();
        double? thermalTemp = Os.GetThermalZoneTemperatureC();
        bool nvidia = Os.TryGetNvidiaTelemetry(out var gpuUsage, out var gpuClock, out var gpuTemp, out var gpuPower, out var gpuMemUsed, out var gpuMemTotal);
        bool hasNpuUsage = npuName is not null && Os.TryGetNpuUsagePercent().HasValue;

        if (AppEnvironment.IsSafeMode)
        {
            return new HardwareCapabilities
            {
                IsSafeMode = true,
                HasDchu = true,
                HasPowerModes = true,
                HasFanControl = true,
                FanCount = 2,
                HasFanTurbo = true,
                HasPl1Pl2 = true,
                HasGpuSwitch = true,
                GpuIntegratedSupported = true,
                GpuHybridSupported = true,
                GpuDiscreteSupported = true,
                HasTouchpadControl = true,
                HasCameraControl = true,
                HasAirplaneControl = true,
                HasKeyboardSettings = true,
                KeyboardBackend = KeyboardBackend.PerKey,
                HasKeyboardLed = true,
                HasLightBar = true,
                HasKeyboardSleepTimer = true,
                HasBattery = true,
                HasBatteryChargeMode = true,
                HasBatteryChargePower = true,
                HasBrightness = true,
                HasBlueLightFilter = true,
                HasVolume = true,
                HasCpuTemperature = true,
                HasCpuPower = true,
                HasGpuTemperature = true,
                HasGpuPower = true,
                HasNpu = npuName is not null,
                HasNpuUsage = nvidia,
                HasMemoryTemperature = true,
                HasDiskTemperature = true,
                HasPchTemperature = true,
                NpuName = npuName,
                AcpiDevices = acpiDevices,
                Model = model,
                BoardName = boardName,
                BoardVendor = boardVendor,
                CpuName = cpuName,
                GpuName = gpuName,
                Notes = "Safe mode (hardware writes disabled)",
            };
        }

        bool hasDchu = DchuProtocol.TryGetBuffer(12, out var buf12) || DchuProtocol.TryGetBuffer(13, out _);
        if (hasDchu && !DchuProtocol.TryGetBuffer(12, out buf12)) buf12 = new byte[256];

        byte[]? cap = null;
        if (hasDchu && DchuProtocol.TryReadApp(7, 0, 256, out var capBuffer)) cap = capBuffer;

        // Keyboard type / LED capabilities (CC 4.0 init path).
        int kbType = 0;
        if (hasDchu && DchuProtocol.TryGetBuffer(13, out var buf13)) kbType = buf13[15];
        if (kbType is 3 or 19 or 35 or 51 or 243) kbType = 3;

        bool perKey = hasDchu && DchuProtocol.TryReadAppLinear(AppPerKeyStatus, 1, out var pk) && pk[0] == 0;
        bool multiZone = !perKey && kbType != 0 && hasDchu && DchuProtocol.TryReadAppLinear(AppKeyMode, 1, out _);
        KeyboardBackend backend = perKey ? KeyboardBackend.PerKey : multiZone ? KeyboardBackend.MultiZone : KeyboardBackend.None;

        bool lightBar = hasDchu && cap is not null && ((cap[23] & 0x08) != 0 || (cap[23] & 0x20) != 0);
        lightBar |= ReadCcHotkeyFlag("SupportLightbar") || ReadCcHotkeyFlag("Support3LedKB");

        bool fanControl = hasDchu && (buf12[2] != 0 || buf12[3] != 0 || buf12[4] != 0 || buf12[5] != 0 || buf12[16] != 0 || buf12[19] != 0);
        int fanCount = (buf12[36] != 0 || buf12[37] != 0) ? 4 : 2;
        bool fanTurbo = fanControl && hasDchu && DchuProtocol.TryReadApp(4, 9, 1, out var boost) && boost[0] != 0xFF;
        if (fanControl && ReadCcRegistry(@"Software\ControlCenter2.0\EC", "SupportMaxQ_FAN") == "1") fanTurbo = true;

        bool pl1Pl2 = hasDchu && TryReadPl1Pl2(out _, out _);

        bool gpuSwitch = hasDchu && cap is not null && (cap[18] & 0x01) != 0;
        bool touchpad = hasDchu && ((cap is not null && (cap[21] & 0x20) != 0) || Os.HasPrecisionTouchpad());
        bool camera = hasDchu && DchuProtocol.TryReadAppLinear(300, 1, out var cam) && cam[0] != 0;
        bool winFn = hasDchu && DchuProtocol.TryReadAppLinear(292, 3, out _);
        bool airplane = hasDchu && hasWireless;

        return new HardwareCapabilities
        {
            IsSafeMode = false,
            HasDchu = hasDchu,
            HasPowerModes = hasDchu,
            HasFanControl = fanControl,
            FanCount = fanCount,
            HasFanTurbo = fanTurbo,
            HasPl1Pl2 = pl1Pl2,
            HasGpuSwitch = gpuSwitch,
            HasTouchpadControl = touchpad,
            HasCameraControl = camera,
            HasAirplaneControl = airplane,
            HasKeyboardSettings = winFn,
            KeyboardBackend = backend,
            HasKeyboardLed = backend != KeyboardBackend.None,
            HasLightBar = lightBar,
            HasKeyboardSleepTimer = backend != KeyboardBackend.None,
            HasBattery = hasBattery,
            HasBatteryChargeMode = hasDchu && hasBattery,
            HasBatteryChargePower = hasBattery && nvidia || hasBattery,
            HasBrightness = hasBrightness,
            HasBlueLightFilter = true,
            HasVolume = hasVolume,
            HasCpuTemperature = thermalTemp.HasValue,
            HasCpuPower = false,
            HasGpuTemperature = nvidia && gpuTemp.HasValue,
            HasGpuPower = nvidia && gpuPower.HasValue,
            HasNpu = npuName is not null,
            HasNpuUsage = hasNpuUsage,
            HasMemoryTemperature = false,
            HasDiskTemperature = diskTemp.HasValue,
            HasPchTemperature = false,
            NpuName = npuName,
            AcpiDevices = acpiDevices,
            Model = model,
            BoardName = boardName,
            BoardVendor = boardVendor,
            CpuName = cpuName,
            GpuName = gpuName,
            Notes = hasDchu ? string.Empty : "Insyde ACPI bridge not detected",
        };
    }

    private static bool ReadCcHotkeyFlag(string name)
    {
        try { return Convert.ToString(Registry.CurrentUser.OpenSubKey(@"Software\hotkey")?.GetValue(name)) == "1"; }
        catch { return false; }
    }

    private static string? ReadCcRegistry(string subKey, string value)
    {
        try { return Registry.CurrentUser.OpenSubKey(subKey)?.GetValue(value)?.ToString(); }
        catch { return null; }
    }

    // ---------------------------------------------------------------------
    // Power modes
    // ---------------------------------------------------------------------
    public PowerMode GetPowerMode()
    {
        if (AppEnvironment.IsSafeMode) return _mockMode;
        if (DchuProtocol.TryReadApp(1, 1, 1, out var data))
            return PowerModeExtensions.FromHardware(data[0]);
        return PowerMode.Entertainment;
    }

    public bool SetPowerMode(PowerMode mode)
    {
        if (AppEnvironment.IsSafeMode) { _mockMode = mode; return true; }
        byte value = mode.ToHardware();
        bool ok = DchuProtocol.WriteAppByte(1, 1, value);
        uint payload = value;
        if (mode == PowerMode.Performance)
        {
            // FnKey service ORs optional low-refresh / turbo bits into DCHU command 121/25.
            if (DchuProtocol.TryReadAppLinear(288, 1, out var x288) && x288[0] == 1) payload |= 0x80;
            if (DchuProtocol.TryReadAppLinear(1032, 1, out var x1032) && x1032[0] == 1) payload |= 0x40;
        }
        bool ok2 = DchuProtocol.SetSubCommand(121, 25, payload);
        return ok || ok2;
    }

    // ---------------------------------------------------------------------
    // Fan
    // ---------------------------------------------------------------------
    public FanMode GetFanMode()
    {
        if (AppEnvironment.IsSafeMode) return _mockFanMode;
        if (DchuProtocol.TryReadApp(4, 5, 1, out var data) && Enum.IsDefined(typeof(FanMode), (int)data[0]))
            return (FanMode)data[0];
        return FanMode.Auto;
    }

    public bool SetFanMode(FanMode mode)
    {
        if (AppEnvironment.IsSafeMode) { _mockFanMode = mode; return true; }
        return DchuProtocol.WriteAppByte(4, 5, (byte)mode);
    }

    /// <summary>Direct fan duty override used by the low-latency custom fan scheduler.</summary>
    public bool ApplyManualFanDuty(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasFanControl) return false;
        int normalized = (int)Math.Round(255.0 * percent / 100.0);
        bool ok = DchuProtocol.SetSubCommand(121, 14, (uint)normalized);
        ok |= DchuProtocol.WriteAppByte(4, 7, (byte)percent);
        return ok;
    }

    public bool SetFanBoost(bool enabled)
    {
        if (AppEnvironment.IsSafeMode) return true;
        bool ok = DchuProtocol.WriteAppByte(4, 9, enabled ? (byte)1 : (byte)0);
        var zero = new byte[1];
        ok |= DchuProtocol.SetSubCommand(1029, 1, 0);
        return ok;
    }

    public FanStatus GetFanStatus()
    {
        if (AppEnvironment.IsSafeMode)
        {
            return new FanStatus { Fan1Rpm = 1850, Fan2Rpm = 1720, Fan3Rpm = 0, Fan4Rpm = 0, Fan1Duty = 48, Fan2Duty = 45 };
        }
        if (!DchuProtocol.TryGetBuffer(12, out var b)) return new FanStatus();
        return new FanStatus
        {
            Fan1Rpm = (b[2] << 8) | b[3],
            Fan2Rpm = (b[4] << 8) | b[5],
            Fan3Rpm = (b[6] << 8) | b[7],
            Fan4Rpm = (b[36] << 8) | b[37],
            Fan1Duty = b[16],
            Fan2Duty = b[19],
            Fan3Duty = b[22],
            Fan4Duty = b[38],
        };
    }

    private sealed class RawFanTable
    {
        public byte[] Bytes { get; init; } = new byte[112];
        public int MaxRpm => (Bytes[8] << 8) | Bytes[9];
        public int TurboMaxRpm => (Bytes[12] << 8) | Bytes[13];
    }

    /// <summary>Reads fan tables on explicit user request (fan curve panel).</summary>
    public Dictionary<int, FanCurve>? ReadFanCurves()
    {
        if (AppEnvironment.IsSafeMode)
        {
            var mock = new Dictionary<int, FanCurve>();
            for (int i = 0; i < Capabilities.FanCount; i++) mock[i] = new FanCurve();
            return mock;
        }
        var tables = ReadFanTablesRaw();
        if (tables is null) return null;
        var result = new Dictionary<int, FanCurve>();
        for (int i = 0; i < 4; i++)
        {
            var t = tables[i];
            if (t is null || !IsValidTable(t.Bytes)) continue;
            var curve = new FanCurve();
            int max = t.MaxRpm > 0 ? t.MaxRpm : 4000;
            for (int j = 0; j < FanCurve.PointCount; j++)
            {
                int temp = t.Bytes[32 + j];
                int dutyRpm = (t.Bytes[42 + j * 2] << 8) | t.Bytes[43 + j * 2];
                if (temp == 0 && dutyRpm == 0)
                {
                    curve.Points[j] = FanCurve.CreateDefaultPoints()[j];
                    continue;
                }
                curve.Points[j] = new FanCurvePoint
                {
                    Temperature = Math.Clamp(temp, 0, 120),
                    Duty = Math.Clamp((int)Math.Round(dutyRpm * 100.0 / max), 0, 100),
                };
            }
            result[i] = curve;
        }
        return result.Count > 0 ? result : null;
    }

    private RawFanTable?[]? ReadFanTablesRaw()
    {
        if (!DchuProtocol.TryPackage(40, null, out var f12)) return null;
        byte[] f34 = new byte[256];
        if (Capabilities.FanCount >= 3) DchuProtocol.TryPackage(42, null, out f34);
        var result = new RawFanTable?[4];
        if (IsValidTable(f12, 0)) result[0] = new RawFanTable { Bytes = f12[..112] };
        if (IsValidTable(f12, 128)) result[1] = new RawFanTable { Bytes = f12.Skip(128).Take(112).ToArray() };
        if (IsValidTable(f34, 0)) result[2] = new RawFanTable { Bytes = f34[..112] };
        if (IsValidTable(f34, 128)) result[3] = new RawFanTable { Bytes = f34.Skip(128).Take(112).ToArray() };
        return result;
    }

    private static bool IsValidTable(byte[] data, int offset = 0) => data.Length >= offset + 112 && data[offset] != 0;
    private static bool IsValidTable(byte[] table) => table.Length >= 112 && table[0] != 0;

    /// <summary>Writes custom fan curves using the same 256-byte package layout as CC 4.0.</summary>
    public bool WriteFanCurves(IReadOnlyDictionary<int, FanCurve> curves)
    {
        if (AppEnvironment.IsSafeMode) return true;
        var raw = ReadFanTablesRaw();
        if (raw is null) return false;
        var tables = new byte[4][];
        for (int i = 0; i < 4; i++)
        {
            tables[i] = raw[i]?.Bytes.ToArray() ?? new byte[112];
            if (!curves.TryGetValue(i, out var curve)) continue;
            if (tables[i][0] == 0) continue; // not present on this device
            int max = (tables[i][8] << 8) | tables[i][9];
            if (max <= 0) max = 4000;
            for (int j = 0; j < FanCurve.PointCount; j++)
            {
                var p = curve.Points.ElementAtOrDefault(j) ?? new FanCurvePoint { Temperature = 50, Duty = 50 };
                int prevTemp = j == 0 ? 0 : tables[i][32 + j - 1];
                int temp = j == 0
                    ? Math.Clamp(p.Temperature, 0, 110)
                    : Math.Clamp(p.Temperature, Math.Min(110, prevTemp + 1), 110);
                int duty = Math.Clamp(p.Duty, 0, 100);
                int rpm = (int)Math.Round(max * duty / 100.0);
                tables[i][22 + j] = (byte)(j == 0 ? 0 : Math.Min(110, prevTemp + 1));
                tables[i][32 + j] = (byte)temp;
                tables[i][42 + j * 2] = (byte)(rpm >> 8);
                tables[i][43 + j * 2] = (byte)rpm;
                tables[i][62 + j * 2] = (byte)(rpm >> 8);
                tables[i][63 + j * 2] = (byte)rpm;
                tables[i][82 + j] = 26;
                tables[i][92 + j] = 10;
                tables[i][102 + j] = 0x61;
            }
        }

        var payload12 = new byte[256];
        Array.Copy(tables[0], 0, payload12, 16, 112);
        Array.Copy(tables[1], 0, payload12, 128, 112);
        bool ok = DchuProtocol.TryPackage(41, payload12, out _);

        bool ok2 = false;
        if (tables[2][0] != 0 || tables[3][0] != 0)
        {
            var payload34 = new byte[256];
            Array.Copy(tables[2], 0, payload34, 16, 112);
            Array.Copy(tables[3], 0, payload34, 128, 112);
            ok2 = DchuProtocol.TryPackage(43, payload34, out _);
        }
        return ok || ok2;
    }

    // ---------------------------------------------------------------------
    // PL1 / PL2 (optional, only exposed when current values read back plausibly)
    // ---------------------------------------------------------------------
    public bool TryReadPl1Pl2(out int pl1, out int pl2)
    {
        pl1 = 0; pl2 = 0;
        if (AppEnvironment.IsSafeMode) { pl1 = 55; pl2 = 90; return true; }
        if (!DchuProtocol.TryReadApp(6, 110, 2, out var b1)) return false;
        if (!DchuProtocol.TryReadApp(6, 112, 4, out var b2)) return false;
        int a = BitConverter.ToUInt16(b1, 0);
        int b = BitConverter.ToInt32(b2, 0);
        if (a < 5 || a > 300 || b < 5 || b > 400) return false;
        pl1 = a; pl2 = b;
        return true;
    }

    public bool SetPl1Pl2(int pl1, int pl2)
    {
        if (AppEnvironment.IsSafeMode) return true;
        pl1 = Math.Clamp(pl1, 5, 250);
        pl2 = Math.Clamp(pl2, 5, 350);
        // CC 4.0 CpuocViewModel writes Int32 values to DCHU AppSettings 6/33 (PL1) and 6/37 (PL2),
        // then flags the profile as saved at 6/32.
        bool ok = DchuProtocol.TryWriteApp(6, 33, BitConverter.GetBytes(pl1));
        ok |= DchuProtocol.TryWriteApp(6, 37, BitConverter.GetBytes(pl2));
        ok |= DchuProtocol.WriteAppByte(6, 32, 1);
        return ok;
    }

    // ---------------------------------------------------------------------
    // GPU switch
    // ---------------------------------------------------------------------
    public GpuSwitchInfo? GetGpuSwitchInfo()
    {
        if (AppEnvironment.IsSafeMode) return _mockGpu;
        if (!DchuProtocol.TryPackage(21, null, out var o)) return null;
        byte current = o[0];
        byte mask = o[1];
        if (current == 0 && mask == 0) return null;
        GpuMode mode = current switch
        {
            1 => GpuMode.Integrated,
            2 => GpuMode.Discrete,
            3 => GpuMode.Hybrid,
            4 => GpuMode.Dynamic,
            _ => GpuMode.Hybrid,
        };
        return new GpuSwitchInfo
        {
            CurrentMode = mode,
            SupportsIntegrated = (mask & 0x01) != 0,
            SupportsDiscrete = (mask & 0x02) != 0,
            SupportsHybrid = (mask & 0x0C) != 0,
            SupportsDynamic = (mask & 0x08) != 0,
        };
    }

    public bool SetGpuMode(GpuMode mode, bool dynamicSupported)
    {
        if (AppEnvironment.IsSafeMode) return true;
        byte hardware = mode switch
        {
            GpuMode.Integrated => 1,
            GpuMode.Discrete => 2,
            GpuMode.Hybrid => dynamicSupported ? (byte)4 : (byte)3,
            _ => 3,
        };
        var payload = new byte[2];
        payload[1] = hardware;
        return DchuProtocol.TryPackage(22, payload, out _);
    }

    // ---------------------------------------------------------------------
    // System toggles (DCHU 292/299/300 + package 25)
    // ---------------------------------------------------------------------
    public (bool WinKeyLock, bool SwapWinFn, bool FnKeyLock) ReadKeyboardSettings()
    {
        if (AppEnvironment.IsSafeMode) return (_mockWinLock, false, _mockFnLock);
        if (!DchuProtocol.TryReadAppLinear(292, 3, out var d)) return (false, false, false);
        return (d[0] == 1, d[1] == 2, d[2] == 1);
    }

    public bool WriteKeyboardSettings(bool winLock, bool swapWinFn, bool fnLock)
    {
        if (AppEnvironment.IsSafeMode) { _mockWinLock = winLock; _mockFnLock = fnLock; return true; }
        byte[] data = [(byte)(winLock ? 1 : 2), (byte)(swapWinFn ? 2 : 1), (byte)(fnLock ? 1 : 2)];
        bool ok = DchuProtocol.TryWriteAppLinear(292, data);
        ok |= WritePackage25();
        return ok;
    }

    public bool ReadTouchpad()
    {
        if (AppEnvironment.IsSafeMode) return _mockTouchpad;
        if (DchuProtocol.TryReadAppLinear(299, 1, out var d)) return d[0] == 1;
        try { return Convert.ToInt32(Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\PrecisionTouchPad\Status")?.GetValue("Enabled", 0)) == 1; }
        catch { return false; }
    }

    public bool SetTouchpad(bool enabled)
    {
        if (AppEnvironment.IsSafeMode) { _mockTouchpad = enabled; return true; }
        bool ok = DchuProtocol.WriteAppLinearByte(299, enabled ? (byte)1 : (byte)2);
        ok |= WritePackage25();
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\PrecisionTouchPad\Status");
            key?.SetValue("Enabled", enabled ? 1 : 0, RegistryValueKind.DWord);
        }
        catch (Exception ex) { AppEnvironment.Log("Touchpad registry update failed", ex); }
        return ok;
    }

    public bool ReadCamera()
    {
        if (AppEnvironment.IsSafeMode) return _mockCamera;
        if (DchuProtocol.TryReadAppLinear(300, 1, out var d)) return d[0] == 1;
        return false;
    }

    public bool SetCamera(bool enabled)
    {
        if (AppEnvironment.IsSafeMode) { _mockCamera = enabled; return true; }
        bool ok = DchuProtocol.WriteAppLinearByte(300, enabled ? (byte)1 : (byte)2);
        ok |= WritePackage25();
        return ok;
    }

    public bool ReadAirplaneMode()
    {
        if (AppEnvironment.IsSafeMode) return _mockAirplane;
        if (DchuProtocol.TryReadApp(1, 10, 1, out var d)) return d[0] == 1;
        return false;
    }

    public bool SetAirplaneMode(bool enabled)
    {
        if (AppEnvironment.IsSafeMode) { _mockAirplane = enabled; return true; }
        bool ok = DchuProtocol.SetSubCommand(121, 26, enabled ? 1u : 0u);
        ok |= DchuProtocol.SetSubCommand(109, 0, 0);
        return ok;
    }

    private bool WritePackage25()
    {
        var settings = ReadKeyboardSettings();
        bool touchpad = ReadTouchpad();
        bool camera = ReadCamera();
        var payload = new byte[6];
        payload[1] = (byte)(settings.WinKeyLock ? 1 : 2);
        payload[2] = (byte)(settings.SwapWinFn ? 2 : 1);
        payload[3] = (byte)(settings.FnKeyLock ? 1 : 2);
        payload[4] = (byte)(touchpad ? 1 : 2);
        payload[5] = (byte)(camera ? 1 : 2);
        return DchuProtocol.TryPackage(25, payload, out _);
    }

    // ---------------------------------------------------------------------
    // Battery charge mode (package 30 read / 31 write)
    // ---------------------------------------------------------------------
    public ChargeModeInfo? GetChargeModeInfo()
    {
        if (AppEnvironment.IsSafeMode) return _mockCharge;
        if (!DchuProtocol.TryPackage(30, null, out var o)) return null;
        if (o[0] > 1 && o[1] == 0 && o[2] == 0) return null;
        var starts = new List<int>();
        var stops = new List<int>();
        for (int i = 16; i < 32; i++) if (o[i] > 0) starts.Add(o[i]);
        for (int i = 32; i < 48; i++) if (o[i] > 0) stops.Add(o[i]);
        if (starts.Count == 0 || stops.Count == 0)
        {
            for (int p = 40; p <= 95; p += 5) starts.Add(p);
            for (int p = 45; p <= 100; p += 5) stops.Add(p);
        }
        return new ChargeModeInfo
        {
            Enabled = o[0] == 1,
            StartPercent = o[1] == 0 ? starts[^1] : o[1],
            StopPercent = o[2] == 0 ? 100 : o[2],
            AllowedStarts = starts,
            AllowedStops = stops,
        };
    }

    public bool SetChargeMode(BatteryChargeMode mode, int start, int stop, ChargeModeInfo? current)
    {
        if (AppEnvironment.IsSafeMode) return true;
        byte status;
        byte s, e;
        switch (mode)
        {
            case BatteryChargeMode.Maximum:
                status = 0;
                s = (byte)(current?.AllowedStarts.LastOrDefault() ?? 100);
                if (s == 0) s = 100;
                e = 100;
                break;
            case BatteryChargeMode.Recommended:
                status = 1;
                s = NearestAllowed(current?.AllowedStarts, 70);
                e = NearestAllowed(current?.AllowedStops, 80);
                break;
            default:
                status = 1;
                s = (byte)Math.Clamp(start, 40, 99);
                e = (byte)Math.Clamp(stop, s + 1, 100);
                break;
        }
        var payload = new byte[4];
        payload[1] = status; // payload[0] is replaced by the package sub-command (31)
        payload[2] = s;
        payload[3] = e;
        return DchuProtocol.TryPackage(31, payload, out _);
    }

    private static byte NearestAllowed(IReadOnlyList<int>? allowed, int target)
    {
        if (allowed is null || allowed.Count == 0) return (byte)target;
        return (byte)allowed.OrderBy(v => Math.Abs(v - target)).First();
    }

    // ---------------------------------------------------------------------
    // Keyboard / light bar (CC 4.0 AppSettings protocol)
    // ---------------------------------------------------------------------
    public KeyboardState ReadKeyboardState()
    {
        var state = new KeyboardState();
        if (AppEnvironment.IsSafeMode) return CloneState(_mockKeyboard);
        if (Capabilities.KeyboardBackend == KeyboardBackend.None) return state;

        if (DchuProtocol.TryReadAppLinear(AppKeyMode, 1, out var mode))
            state.Effect = (KeyboardEffect)mode[0];
        if (DchuProtocol.TryReadAppLinear(AppKeySpeed, 1, out var speed) && speed[0] is >= 1 and <= 3) state.Speed = speed[0];
        if (DchuProtocol.TryReadAppLinear(AppKeyBrightness, 1, out var bright) && bright[0] <= 4) state.Brightness = bright[0];
        if (DchuProtocol.TryReadAppLinear(AppKeyEnabled, 1, out var en)) state.Enabled = en[0] != 0;
        if (DchuProtocol.TryReadAppLinear(AppKeySleepEnabled, 1, out var st)) state.SleepTimerEnabled = st[0] != 0;
        if (DchuProtocol.TryReadAppLinear(AppKeySleepTime, 3, out var tm))
        {
            int minutes = tm[0] * 60 + tm[1] + tm[2] / 60;
            state.SleepTimerMinutes = minutes >= 5 ? minutes : 30;
        }

        if (DchuProtocol.TryReadAppLinear(AppBreatheStatus, 1, out var bs)) state.BreatheCustom = bs[0] != 0;
        if (DchuProtocol.TryReadAppLinear(AppBreatheColor, 3, out var bc)) state.BreatheColor = Rgb(bc, 0);
        if (DchuProtocol.TryReadAppLinear(AppBlinkStatus, 1, out var bls)) state.BlinkCustom = bls[0] != 0;
        if (DchuProtocol.TryReadAppLinear(AppBlinkColor, 3, out var blc)) state.BlinkColor = Rgb(blc, 0);
        if (DchuProtocol.TryReadAppLinear(AppRippleStatus, 1, out var rs)) state.RippleCustom = rs[0] != 0;
        if (DchuProtocol.TryReadAppLinear(AppRippleColor, 3, out var rc)) state.RippleColor = Rgb(rc, 0);
        if (DchuProtocol.TryReadAppLinear(AppFadeStatus, 1, out var fs)) state.FadeCustom = fs[0] != 0;
        if (DchuProtocol.TryReadAppLinear(AppFadeColor, 3, out var fc)) state.FadeColor = Rgb(fc, 0);
        if (DchuProtocol.TryReadAppLinear(AppFnColor, 3, out var fnc)) state.FnColor = Rgb(fnc, 0);

        // Multi-zone zone colors (also used for the light bar zones).
        int[] zoneRegs = [597, 601, 605, 522, 539, 525];
        for (int i = 0; i < zoneRegs.Length; i++)
        {
            if (DchuProtocol.TryReadAppLinear(zoneRegs[i], 3, out var z)) state.ZoneColors[i] = Rgb(z, 0);
        }
        return state;
    }

    private static KeyboardState CloneState(KeyboardState s) => new()
    {
        Effect = s.Effect, Speed = s.Speed, Brightness = s.Brightness, Enabled = s.Enabled,
        SleepTimerEnabled = s.SleepTimerEnabled, SleepTimerMinutes = s.SleepTimerMinutes,
        BreatheCustom = s.BreatheCustom, BreatheColor = s.BreatheColor,
        BlinkCustom = s.BlinkCustom, BlinkColor = s.BlinkColor,
        RippleCustom = s.RippleCustom, RippleColor = s.RippleColor,
        FadeCustom = s.FadeCustom, FadeColor = s.FadeColor, FnColor = s.FnColor, DefaultColor = s.DefaultColor,
        ZoneColors = [.. s.ZoneColors], LightBarEffect = s.LightBarEffect,
        LightBarBrightness = s.LightBarBrightness, LightBarSpeed = s.LightBarSpeed, LightBarColor = s.LightBarColor,
    };

    public bool SetKeyboardBrightness(int brightness)
    {
        brightness = Math.Clamp(brightness, 0, 4);
        if (AppEnvironment.IsSafeMode) { _mockKeyboard.Brightness = brightness; _mockKeyboard.Enabled = brightness > 0; return true; }
        bool ok = DchuProtocol.WriteAppLinearByte(AppKeyBrightness, (byte)brightness);
        ok |= DchuProtocol.WriteAppLinearByte(AppKeyEnabled, brightness > 0 ? (byte)1 : (byte)0);
        if (Capabilities.KeyboardBackend == KeyboardBackend.MultiZone)
        {
            var state = ReadKeyboardState();
            state.Brightness = brightness;
            state.Enabled = brightness > 0;
            ok |= WriteMultiZone(state);
        }
        return ok;
    }

    public bool SetKeyboardSpeed(int speed)
    {
        speed = Math.Clamp(speed, 1, 3);
        if (AppEnvironment.IsSafeMode) { _mockKeyboard.Speed = speed; return true; }
        return DchuProtocol.WriteAppLinearByte(AppKeySpeed, (byte)speed);
    }

    public bool SetKeyboardSleepTimer(bool enabled, int minutes)
    {
        minutes = Math.Clamp(minutes, 5, 720);
        if (AppEnvironment.IsSafeMode) { _mockKeyboard.SleepTimerEnabled = enabled; _mockKeyboard.SleepTimerMinutes = minutes; return true; }
        bool ok = DchuProtocol.WriteAppLinearByte(AppKeySleepEnabled, enabled ? (byte)1 : (byte)0);
        ok |= DchuProtocol.WriteAppLinearBytes(AppKeySleepTime, (byte)(minutes / 60), (byte)(minutes % 60), 0);
        return ok;
    }

    public bool ApplyKeyboardState(KeyboardState state)
    {
        if (AppEnvironment.IsSafeMode) { _mockKeyboard = CloneState(state); return true; }
        if (Capabilities.KeyboardBackend == KeyboardBackend.None) return false;
        bool ok = false;
        int effect = (int)state.Effect;

        if (Capabilities.KeyboardBackend == KeyboardBackend.PerKey)
        {
            ok |= DchuProtocol.WriteAppLinearByte(AppKeyMode, (byte)effect);
            switch (state.Effect)
            {
                case KeyboardEffect.Breathe:
                    ok |= DchuProtocol.WriteAppLinearByte(AppBreatheStatus, state.BreatheCustom ? (byte)1 : (byte)0);
                    if (state.BreatheCustom) ok |= DchuProtocol.WriteAppLinearBytes(AppBreatheColor, RgbBytes(state.BreatheColor));
                    break;
                case KeyboardEffect.Blink:
                    ok |= DchuProtocol.WriteAppLinearByte(AppBlinkStatus, state.BlinkCustom ? (byte)1 : (byte)0);
                    if (state.BlinkCustom) ok |= DchuProtocol.WriteAppLinearBytes(AppBlinkColor, RgbBytes(state.BlinkColor));
                    break;
                case KeyboardEffect.Ripple:
                    // CC 4.0 writes ripple status to address 561 (read uses 560) and the RGB value to 561.
                    ok |= DchuProtocol.WriteAppLinearByte(AppRippleColor, state.RippleCustom ? (byte)1 : (byte)0);
                    if (state.RippleCustom) ok |= DchuProtocol.WriteAppLinearBytes(AppRippleColor, RgbBytes(state.RippleColor));
                    break;
                case KeyboardEffect.FadeInOut:
                    ok |= DchuProtocol.WriteAppLinearByte(AppFadeStatus, state.FadeCustom ? (byte)1 : (byte)0);
                    if (state.FadeCustom) ok |= DchuProtocol.WriteAppLinearBytes(AppFadeColor, RgbBytes(state.FadeColor));
                    break;
                case KeyboardEffect.Fn:
                    ok |= DchuProtocol.WriteAppLinearBytes(AppFnColor, RgbBytes(state.FnColor));
                    break;
                case KeyboardEffect.Custom:
                    ok |= DchuProtocol.WriteAppLinearBytes(593, RgbBytes(state.DefaultColor));
                    break;
            }
        }
        else if (Capabilities.KeyboardBackend == KeyboardBackend.MultiZone)
        {
            ok |= WriteMultiZone(state);
        }
        return ok;
    }

    private bool WriteMultiZone(KeyboardState state)
    {
        // CC 4.0 multizone command: package 44, 37 bytes.
        var buf = new byte[37];
        buf[1] = (byte)MapMultiZoneEffect(state.Effect);
        buf[2] = (byte)Math.Clamp(state.Speed, 1, 3);
        if (!state.Enabled || state.Brightness == 0)
        {
            buf[16] = 0; buf[32] = 0; buf[36] = 0;
        }
        else
        {
            buf[16] = (byte)Math.Clamp(state.Brightness, 1, 4);
            if (Capabilities.HasLightBar)
            {
                buf[32] = (byte)Math.Clamp(state.LightBarBrightness, 1, 4);
                buf[36] = (byte)Math.Clamp(state.LightBarBrightness, 1, 4);
            }
        }
        for (int i = 0; i < 4; i++)
        {
            var c = RgbBytes(state.ZoneColors.ElementAtOrDefault(i));
            buf[17 + i * 3] = c[0]; buf[18 + i * 3] = c[1]; buf[19 + i * 3] = c[2];
        }
        // Zone 5 / 6 = light bar (if supported).
        if (Capabilities.HasLightBar)
        {
            var lb = RgbBytes(state.LightBarColor);
            buf[29] = lb[0]; buf[30] = lb[1]; buf[31] = lb[2];
            buf[33] = lb[0]; buf[34] = lb[1]; buf[35] = lb[2];
        }
        return DchuProtocol.TryPackage(44, buf, out _);
    }

    private static int MapMultiZoneEffect(KeyboardEffect effect) => effect switch
    {
        KeyboardEffect.Wave => 1,
        KeyboardEffect.Breathe => 2,
        KeyboardEffect.Random => 3,
        KeyboardEffect.Scan => 4,
        KeyboardEffect.Ripple => 5,
        KeyboardEffect.Snake => 6,
        KeyboardEffect.Custom => 7,
        _ => 0,
    };

    public bool ApplyLightBar(LightBarEffect effect, int brightness, int speed, int color)
    {
        brightness = Math.Clamp(brightness, 0, 4);
        speed = Math.Clamp(speed, 1, 3);
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasLightBar) return false;
        if (Capabilities.KeyboardBackend == KeyboardBackend.MultiZone)
        {
            var state = ReadKeyboardState();
            state.LightBarEffect = effect;
            state.LightBarBrightness = brightness;
            state.LightBarSpeed = speed;
            state.LightBarColor = color;
            var buf = new byte[37];
            buf[1] = (byte)MapLightBarEffect(effect);
            buf[2] = (byte)speed;
            buf[16] = (byte)Math.Clamp(state.Brightness, 0, 4);
            for (int i = 0; i < 4; i++)
            {
                var z = RgbBytes(state.ZoneColors.ElementAtOrDefault(i));
                buf[17 + i * 3] = z[0]; buf[18 + i * 3] = z[1]; buf[19 + i * 3] = z[2];
            }
            var lb = RgbBytes(color);
            buf[29] = lb[0]; buf[30] = lb[1]; buf[31] = lb[2];
            buf[32] = (byte)brightness;
            buf[33] = lb[0]; buf[34] = lb[1]; buf[35] = lb[2];
            buf[36] = (byte)brightness;
            return DchuProtocol.TryPackage(44, buf, out _);
        }

        // Per-key models with light bar: zone 5/6 registers plus shared mode/speed.
        bool ok = DchuProtocol.WriteAppLinearBytes(539, RgbBytes(color));
        ok |= DchuProtocol.WriteAppLinearBytes(525, RgbBytes(color));
        ok |= DchuProtocol.WriteAppLinearByte(AppKeySpeed, (byte)speed);
        return ok;
    }

    private static int MapLightBarEffect(LightBarEffect effect) => effect switch
    {
        LightBarEffect.Wave => 1,
        LightBarEffect.Breathe => 2,
        LightBarEffect.Random => 3,
        LightBarEffect.Scan => 4,
        LightBarEffect.Color => 7,
        _ => 0,
    };

    private static int Rgb(byte[] data, int offset) =>
        (data[offset] << 16) | (data[offset + 1] << 8) | data[offset + 2];

    private static byte[] RgbBytes(int rgb) =>
        [(byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF)];

    // ---------------------------------------------------------------------
    // Lock key state (read-only)
    // ---------------------------------------------------------------------
    [DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);

    public static (bool Caps, bool Num, bool Scroll) GetLockKeyStates()
    {
        bool caps = (GetKeyState(0x14) & 0x0001) != 0;
        bool num = (GetKeyState(0x90) & 0x0001) != 0;
        bool scroll = (GetKeyState(0x91) & 0x0001) != 0;
        return (caps, num, scroll);
    }
}

