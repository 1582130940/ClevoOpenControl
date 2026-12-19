// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using ClevoOpenControl.Models;
using Microsoft.Win32;

namespace ClevoOpenControl.Services.Hardware;

public sealed partial class HardwareService
{
    // ---------------------------------------------------------------------
    // Power modes + linked fan mode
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
        lock (_hardwareWriteGate) { return SetPowerModeCore(mode); }
    }

    private bool SetPowerModeCore(PowerMode mode)
    {
        if (AppEnvironment.IsSafeMode) { _mockMode = mode; return true; }
        if (!Capabilities.HasDchu || !Capabilities.HasPowerModes || !Enum.IsDefined(typeof(PowerMode), mode))
            return false;
        if (!GetAvailablePowerModes().Contains(mode))
        {
            AppEnvironment.Log($"Power mode {mode}: not declared by the firmware capability mask");
            return false;
        }
        byte value = mode.ToHardware();
        // Snapshot the saved mode bytes so a rejected cmd121/25 can be rolled back instead of
        // leaving the saved preference and live EC mode out of sync.
        bool hadSaved = DchuProtocol.TryReadApp(1, 1, 1, out var oldSaved);
        bool hadAc = DchuProtocol.TryReadApp(1, 16, 1, out var oldAc);
        // Page 1 offset 1 is the saved/current mode read back by GetPowerMode; page 1 offset 16
        // is the AC preference. Both must be persisted before the immediate cmd121/sub25 switch.
        bool saved = DchuProtocol.WriteAppByte(1, 1, value);
        if (!saved && DchuProtocol.TryReadApp(1, 1, 1, out var check) && check[0] == value) saved = true;
        bool acSaved = DchuProtocol.WriteAppByte(1, 16, value);
        uint payload = value;
        if (mode is PowerMode.Performance or PowerMode.Entertainment)
        {
            // FnKey carries the saved Dynamic Tuning (bit 7) and Turbo Fan (bit 6) preferences
            // into cmd121/sub25 for both Performance and Entertainment modes. Only forward
            // each bit when the probe confirmed that this firmware declares the feature.
            if (Capabilities.HasDtt &&
                DchuProtocol.TryReadAppLinear(288, 1, out var x288) && x288[0] == 1) payload |= 0x80;
            if (Capabilities.HasTurboFanSwitch &&
                DchuProtocol.TryReadAppLinear(1032, 1, out var x1032) && x1032[0] == 1) payload |= 0x40;
        }
        bool command = DchuProtocol.SetSubCommand(121, 25, payload);
        if (!command)
        {
            if (hadSaved && oldSaved.Length > 0) DchuProtocol.WriteAppByte(1, 1, oldSaved[0]);
            if (hadAc && oldAc.Length > 0) DchuProtocol.WriteAppByte(1, 16, oldAc[0]);
            AppEnvironment.Log($"Power mode {mode}: cmd121/sub25 failed; saved bytes rolled back");
        }
        if (!saved)
            AppEnvironment.Log($"Power mode {mode}: page1[1] save failed");
        if (!acSaved)
            AppEnvironment.Log($"Power mode {mode}: page1[16] save failed");
        return saved && acSaved && command;
    }

    private static int FanSlotAddress(PowerMode mode) => AppFanModeSlotBase + FanRulesNative.SlotIndex((int)mode);

    public static bool IsFanModeAllowed(PowerMode powerMode, FanMode fanMode) =>
        FanRulesNative.IsModeAllowed((int)powerMode, (int)fanMode);

    /// <summary>
    /// Returns the fan mode linked to a power mode. Prefers the firmware per-mode slot
    /// (AppSettings page 4 offsets 70..73 as written by FnKey) and falls back to local
    /// settings; unsupported combinations resolve to Automatic.
    /// </summary>
    public FanMode GetLinkedFanMode(PowerMode powerMode)
    {
        FanMode saved = _settings.Current.FanModeByPowerMode.Get(powerMode);
        if (!AppEnvironment.IsSafeMode && DchuProtocol.TryReadAppLinear(FanSlotAddress(powerMode), 1, out var slot))
        {
            byte value = slot[0];
            // FnKey stores full speed as 0 (automatic); 0xFF means uninitialised.
            int slotMode = FanRulesNative.ModeFromSlot(value);
            if (slotMode >= 0) saved = (FanMode)slotMode;
        }
        if (!IsFanModeAllowed(powerMode, saved)) saved = FanMode.Auto;
        return saved;
    }

    public bool SetFanModeForPowerMode(PowerMode powerMode, FanMode fanMode)
    {
        lock (_hardwareWriteGate) { return SetFanModeForPowerModeCore(powerMode, fanMode); }
    }

    private bool SetFanModeForPowerModeCore(PowerMode powerMode, FanMode fanMode)
    {
        if (!IsFanModeAllowed(powerMode, fanMode)) fanMode = FanMode.Auto;
        bool ok = SetFanMode(fanMode);
        if (ok) _settings.Update(s => s.FanModeByPowerMode.Set(powerMode, fanMode));
        if (AppEnvironment.IsSafeMode) return ok;
        if (ok)
        {
            byte stored = (byte)FanRulesNative.ModeSlotValue((int)fanMode);
            DchuProtocol.WriteAppLinearByte(FanSlotAddress(powerMode), stored);
        }
        return ok;
    }

    /// <summary>
    /// Switches the EC power mode together with the automatic fan mode. Each power mode has its
    /// own firmware fan profile, so a leftover Custom/Max/Silent rule would mask the mode change.
    /// </summary>
    public bool SetPowerModeWithLinkedFan(PowerMode mode, out FanMode appliedFan)
    {
        lock (_hardwareWriteGate) { return SetPowerModeWithLinkedFanCore(mode, out appliedFan); }
    }

    private bool SetPowerModeWithLinkedFanCore(PowerMode mode, out FanMode appliedFan)
    {
        appliedFan = FanMode.Auto;
        bool modeOk = SetPowerMode(mode);
        if (!modeOk) return false;
        // SetFanMode(Auto) releases any manual PK04/C1 override and hands the channels back to
        // firmware control; the mode's remembered fan rule is also reset to Auto.
        if (SetFanModeForPowerMode(mode, FanMode.Auto))
        {
            _settings.Update(s => s.FanModeByPowerMode.Set(mode, FanMode.Auto));
        }
        else
        {
            // A rejected fan command must not turn a completed mode switch into a failure.
            AppEnvironment.Log($"Power mode {mode}: automatic fan mode was not applied");
        }
        return true;
    }

    // ---------------------------------------------------------------------
    // Fan
    // ---------------------------------------------------------------------
    /// <summary>
    /// Decodes the live EC D7 fan-mode bitmap returned by cmd13[14]:
    /// Auto 0x02, Max 0x10, Silent 0x08, MaxQ 0x01, Custom 0x04. Unknown values return null.
    /// </summary>
    private static FanMode? DecodeFanModeBits(byte bits)
    {
        int value = FanRulesNative.DecodeModeBits(bits);
        return value < 0 ? null : (FanMode)value;
    }

    /// <summary>Reads the live fan mode from cmd13[14]; false when the EC reports no known bitmap.</summary>
    public bool TryReadLiveFanMode(out FanMode mode)
    {
        mode = FanMode.Auto;
        if (AppEnvironment.IsSafeMode) { mode = _mockFanMode; return true; }
        if (!DchuProtocol.TryGetBuffer(13, out var info)) return false;
        var decoded = DecodeFanModeBits(info[14]);
        if (decoded is null) return false;
        mode = decoded.Value;
        return true;
    }

    public FanMode GetFanMode()
    {
        if (AppEnvironment.IsSafeMode) return _mockFanMode;
        if (TryReadLiveFanMode(out var live)) return live;
        // Fall back to the saved mode when this firmware does not expose cmd13[14].
        if (DchuProtocol.TryReadApp(4, 5, 1, out var data) && Enum.IsDefined(typeof(FanMode), (int)data[0]))
            return (FanMode)data[0];
        return FanMode.Auto;
    }

    /// <summary>
    /// Sets the EC fan mode. Always releases any C1 manual override first, then sends
    /// cmd121/sub1 (EC D7) and verifies the live cmd13[14] bitmap when the firmware exposes it.
    /// Firmware builds that ignore D7 (cmd13[14] stays 0x00 and duty does not move, e.g. some
    /// X58/XMG EC images) still get a working Max/MaxQ through a direct 100% C1 duty override.
    /// </summary>
    public bool SetFanMode(FanMode mode)
    {
        lock (_hardwareWriteGate) { return SetFanModeCore(mode); }
    }

    private bool SetFanModeCore(FanMode mode)
    {
        if (AppEnvironment.IsSafeMode) { _mockFanMode = mode; return true; }
        if (!Enum.IsDefined(typeof(FanMode), mode)) return false;
        if (!Capabilities.HasFanControl) return false;
        if (mode == FanMode.MaxQ && !Capabilities.HasFanTurbo) return false;
        if (mode == FanMode.Custom && TurboFanEnabled())
        {
            AppEnvironment.Log("Fan mode Custom rejected: Turbo Fan is enabled");
            return false;
        }

        // Hand the channels back to firmware before changing the EC mode. This clears stale
        // manual C1 duties from the custom scheduler or a previous Max/MaxQ override.
        if (!RestoreFirmwareFanAuto())
            AppEnvironment.Log("Fan mode: releasing manual fan override returned failure");

        static bool accepted(FanMode live, FanMode wanted) =>
            FanRulesNative.IsModeAccepted((int)wanted, (int)live);

        bool cmdOk = DchuProtocol.SetSubCommand(121, 1, (uint)mode);
        bool liveKnown = false;
        bool d7Verified = false;
        if (cmdOk)
        {
            liveKnown = TryReadLiveFanMode(out var live);
            if (liveKnown && !accepted(live, mode))
            {
                // The EC applied the previous mode; give it time to update cmd13[14] and retry once.
                bool verified = false;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (watch.ElapsedMilliseconds < 400)
                {
                    Thread.Sleep(50);
                    if (TryReadLiveFanMode(out live) && accepted(live, mode)) { verified = true; break; }
                }
                if (!verified)
                {
                    cmdOk = DchuProtocol.SetSubCommand(121, 1, (uint)mode);
                    if (cmdOk)
                    {
                        Thread.Sleep(120);
                        liveKnown = TryReadLiveFanMode(out live);
                        verified = liveKnown && accepted(live, mode);
                    }
                }
                if (!verified)
                {
                    AppEnvironment.Log($"Fan mode verification failed: requested={mode}, live={(liveKnown ? live.ToString() : "unknown")}");
                    cmdOk = false;
                }
                else d7Verified = true;
            }
            else if (liveKnown)
            {
                d7Verified = true;
            }
        }

        // Only use the PK04(1)/0xC1 manual duty channel when D7 was ignored or cannot be
        // verified. When D7 works, leave the EC's own Max/MaxQ fan strategy in control instead
        // of overriding it with a raw 100% duty.
        bool fallbackUsed = false;
        bool fallbackOk = true;
        if (mode is FanMode.Max or FanMode.MaxQ && !(cmdOk && liveKnown && d7Verified))
        {
            fallbackUsed = true;
            var duties = Enumerable.Repeat(100, Math.Clamp(Capabilities.FanCount, 1, 4)).ToArray();
            fallbackOk = ApplyManualFanDuties(duties);
            AppEnvironment.Log(fallbackOk
                ? $"Fan mode {mode}: EC mode unverified, using 100% manual duty fallback"
                : $"Fan mode {mode}: manual duty fallback failed");
            if (!fallbackOk) RestoreFirmwareFanAuto();
        }

        bool d7Effective = cmdOk && liveKnown && d7Verified;
        bool effective = mode is FanMode.Max or FanMode.MaxQ
            ? d7Effective || (fallbackUsed && fallbackOk)
            : cmdOk;
        if (!effective)
        {
            AppEnvironment.Log($"Fan mode set failed: mode={mode} cmd={cmdOk} live={(liveKnown ? "known" : "unknown")} d7={(d7Effective ? "verified" : "unverified")} fallback={fallbackUsed}/{fallbackOk}");
            return false;
        }
        bool saved = DchuProtocol.WriteAppByte(4, 5, (byte)mode);
        if (!saved && fallbackUsed && fallbackOk)
        {
            // Do not leave a full-speed manual override behind if the mode could not be saved.
            RestoreFirmwareFanAuto();
            AppEnvironment.Log($"Fan mode set failed: mode={mode} saved=false (manual fallback released)");
            return false;
        }
        if (!saved)
        {
            AppEnvironment.Log($"Fan mode set failed: mode={mode} saved=false");
            return false;
        }
        return true;
    }

    /// <summary>
    /// Direct per-fan duty override used by the custom fan scheduler.
    /// Uses the SetDCHU_Data(4) PK04(1) packet with EC command 0xC1, matching
    /// ClevoFanControl: [1, fanIndex+1, rawDuty, 0, 0, 0, 0xC1, ...]. The fan offset
    /// field (AppSettings 4/7) is a separate EC setting and is never written here.
    /// </summary>
    private int[] FanSlotIndices()
    {
        int mask = FanRulesNative.SlotMask(Capabilities.FanChannelMask, Capabilities.FanCount);
        var slots = new List<int>(4);
        for (int i = 0; i < 4; i++)
            if ((mask & (1 << i)) != 0) slots.Add(i);
        return slots.ToArray();
    }

    public bool ApplyManualFanDuty(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        return ApplyManualFanDuties([percent]);
    }

    /// <summary>
    /// Applies separate per-fan duties (20..100%) using the PK04(1)/0xC1 direct protocol.
    /// The 20% floor matches the firmware table edit rule so a bad curve cannot stop a fan.
    /// </summary>
    public bool ApplyManualFanDuties(IReadOnlyList<int> duties, bool fromCustomScheduler = false)
    {
        lock (_hardwareWriteGate) { return ApplyManualFanDutiesCore(duties, fromCustomScheduler); }
    }

    private bool ApplyManualFanDutiesCore(IReadOnlyList<int> duties, bool fromCustomScheduler)
    {
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasFanControl || duties is null || duties.Count == 0) return false;
        var slots = FanSlotIndices();
        bool ok = true;
        for (int k = 0; k < slots.Length; k++)
        {
            int percent = Math.Clamp(k < duties.Count ? duties[k] : duties[^1], FanCurve.MinDutyPercent, 100);
            var packet = FanRulesNative.ManualDutyPacket(slots[k], percent);
            // Mark the override before the call so a partial failure is still released on Dispose.
            _manualFanOverride = true;
            _manualFanOverrideFromCustom = fromCustomScheduler;
            if (!DchuProtocol.TrySetData(4, packet, 256))
            {
                ok = false;
                break;
            }
        }
        if (!ok)
        {
            // Never leave only part of the fan channels on a manual duty.
            AppEnvironment.Log($"Fan duty write failed; releasing partial override ({FanSlotIndices().Length} channels)");
            RestoreFirmwareFanAuto();
        }
        return ok;
    }

    /// <summary>Returns the fan channels to firmware-automatic control (SetDCHU_Data 0x69 mask).</summary>
    public bool RestoreFirmwareFanAuto()
    {
        lock (_hardwareWriteGate) { return RestoreFirmwareFanAutoCore(); }
    }

    private bool RestoreFirmwareFanAutoCore()
    {
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasFanControl) return false;
        uint mask = 0;
        foreach (int slot in FanSlotIndices()) mask |= 1u << slot;
        if (mask == 0) return false;
        var payload = BitConverter.GetBytes(mask);
        bool ok = DchuProtocol.TrySetData(0x69, payload, payload.Length);
        if (ok)
        {
            _manualFanOverride = false;
            _manualFanOverrideFromCustom = false;
        }
        return ok;
    }

    /// <summary>
    /// Releases a leftover custom-scheduler duty only while the EC is still in Custom mode.
    /// A delayed scheduler deactivation must not clear a Max/MaxQ 100% fallback after the user
    /// has already switched to another fan mode.
    /// </summary>
    public bool RestoreFirmwareFanAutoIfCustom()
    {
        if (AppEnvironment.IsSafeMode) return true;
        lock (_hardwareWriteGate)
        {
            if (!Capabilities.HasFanControl) return false;
            bool confirmedNonCustom = false;
            if (TryReadLiveFanMode(out var live))
                confirmedNonCustom = live != FanMode.Custom;
            else if (DchuProtocol.TryReadApp(4, 5, 1, out var saved) &&
                     Enum.IsDefined(typeof(FanMode), (int)saved[0]))
                confirmedNonCustom = (FanMode)saved[0] != FanMode.Custom;
            // A custom-scheduler duty written after the EC mode changed must still be released;
            // a Max/MaxQ fallback duty is intentional and stays active in its own mode.
            if (confirmedNonCustom && !_manualFanOverrideFromCustom) return true;
            return RestoreFirmwareFanAuto();
        }
    }

    public bool TryReadFanOffset(out int percent)
    {
        percent = 0;
        if (AppEnvironment.IsSafeMode) { percent = 0; return true; }
        if (!Capabilities.HasFanOffsetControl) return false;
        if (!DchuProtocol.TryReadApp(4, 7, 1, out var data) || data[0] > 100) return false;
        percent = data[0];
        return true;
    }

    /// <summary>Sets the CC fan speed offset (0..100 %) and stores it in the active power-mode slot.</summary>
    public bool SetFanOffset(int percent)
    {
        lock (_hardwareWriteGate) { return SetFanOffsetCore(percent); }
    }

    private bool SetFanOffsetCore(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasFanOffsetControl) return false;
        uint raw = (uint)FanRulesNative.PercentToRaw(percent);
        if (!DchuProtocol.SetSubCommand(121, 14, raw))
        {
            AppEnvironment.Log($"Fan offset {percent}% rejected by EC");
            return false;
        }
        bool ok = DchuProtocol.WriteAppByte(4, 7, (byte)percent);
        var mode = GetPowerMode();
        int slot = mode switch { PowerMode.PowerSaving => 1, PowerMode.Performance => 2, PowerMode.Entertainment => 3, _ => 0 };
        if (ok) ok = DchuProtocol.WriteAppLinearByte(1098 + slot, (byte)percent);
        return ok && TryReadFanOffset(out var verify) && verify == percent;
    }

    private bool TurboFanEnabled()
    {
        if (AppEnvironment.IsSafeMode) return _mockTurbo;
        return DchuProtocol.TryReadApp(4, 8, 1, out var turbo) && turbo[0] != 0;
    }

    public bool TryReadTurboFan(out bool enabled)
    {
        enabled = false;
        if (AppEnvironment.IsSafeMode) { enabled = _mockTurbo; return true; }
        if (!Capabilities.HasTurboFanSwitch) return false;
        if (!DchuProtocol.TryReadApp(4, 8, 1, out var data)) return false;
        enabled = data[0] != 0;
        return true;
    }

    /// <summary>CC Turbo Fan switch (AppSettings 4/8 + power-mode command bit 0x40).</summary>
    public bool SetTurboFan(bool enabled)
    {
        lock (_hardwareWriteGate) { return SetTurboFanCore(enabled); }
    }

    private bool SetTurboFanCore(bool enabled)
    {
        if (AppEnvironment.IsSafeMode) { _mockTurbo = enabled; return true; }
        if (!Capabilities.HasTurboFanSwitch) return false;
        if (enabled)
        {
            if (GetFanMode() == FanMode.Custom)
            {
                AppEnvironment.Log("Turbo Fan rejected: Custom fan mode is active");
                return false;
            }
            if (TryReadNoiselessMode(out var noiseless) && noiseless)
            {
                AppEnvironment.Log("Turbo Fan rejected: Noiseless mode is active");
                return false;
            }
        }
        bool hadOld = DchuProtocol.TryReadApp(4, 8, 1, out var old);
        if (!DchuProtocol.WriteAppByte(4, 8, enabled ? (byte)1 : (byte)0))
        {
            AppEnvironment.Log("Turbo Fan save failed");
            return false;
        }
        // Re-apply the current power mode so FnKey-equivalent turbo bits are refreshed.
        bool ok = SetPowerMode(GetPowerMode());
        if (!ok && hadOld && old.Length > 0)
            DchuProtocol.WriteAppByte(4, 8, old[0]);
        return ok && TryReadTurboFan(out var verify) && verify == enabled;
    }

    /// <summary>Reads the Noiseless (quiet fan) flag stored in AppSettings page 4 offset 9.</summary>
    public bool TryReadNoiselessMode(out bool enabled)
    {
        enabled = false;
        if (AppEnvironment.IsSafeMode) { enabled = _mockNoiseless; return true; }
        if (!Capabilities.HasNoiselessMode) return false;
        if (!DchuProtocol.TryReadApp(4, 9, 1, out var data)) return false;
        enabled = data[0] != 0;
        return true;
    }

    /// <summary>
    /// Enables or disables CC's Noiseless mode (same sequence as CC 4.0):
    /// package 4 [55, 8/0] (PD power level), AppSettings 4/9 = 1/0, fan mode Auto, refresh package [54].
    /// </summary>
    public bool SetNoiselessMode(bool enabled)
    {
        lock (_hardwareWriteGate) { return SetNoiselessModeCore(enabled); }
    }

    private bool SetNoiselessModeCore(bool enabled)
    {
        if (AppEnvironment.IsSafeMode) { _mockNoiseless = enabled; return true; }
        if (!Capabilities.HasNoiselessMode) return false;
        if (enabled && TurboFanEnabled())
        {
            AppEnvironment.Log("Noiseless mode rejected: Turbo Fan is enabled");
            return false;
        }
        // Drop any Max/MaxQ or custom-scheduler manual duty before handing control back to EC.
        RestoreFirmwareFanAuto();
        var request = new byte[256];
        request[0] = 55;
        request[1] = enabled ? (byte)8 : (byte)0;
        if (!DchuProtocol.TryPackage(55, request, out _))
        {
            AppEnvironment.Log("Noiseless mode: package 55 rejected");
            return false;
        }
        if (!DchuProtocol.WriteAppByte(4, 9, enabled ? (byte)1 : (byte)0))
        {
            AppEnvironment.Log("Noiseless mode: AppSettings write failed");
            return false;
        }
        if (!DchuProtocol.WriteAppLinearByte(1029, 0)) // fan mode = Auto
        {
            AppEnvironment.Log("Noiseless mode: fan mode reset failed");
            return false;
        }
        DchuProtocol.TryPackage(54, null, out _);
        return TryReadNoiselessMode(out var verify) && verify == enabled;
    }

    /// <summary>Turns off Noiseless mode and Turbo fan together before a fan mode change.</summary>
    public bool ClearFanEnhancements()
    {
        lock (_hardwareWriteGate)
        {
            bool ok = true;
            if (TryReadNoiselessMode(out var noiseless) && noiseless && !SetNoiselessMode(false)) ok = false;
            if (TryReadTurboFan(out var turbo) && turbo && !SetTurboFan(false)) ok = false;
            return ok;
        }
    }

    public FanStatus GetFanStatus()
    {
        if (AppEnvironment.IsSafeMode)
        {
            return new FanStatus
            {
                Fan1Rpm = 1850,
                Fan2Rpm = 1720,
                Fan3Rpm = 0,
                Fan4Rpm = 0,
                Fan1Duty = 48,
                Fan2Duty = 45,
                CpuTemperatureC = 54,
                GpuTemperatureC = 46,
                SysTemperatureC = 45,
            };
        }
        if (!DchuProtocol.TryGetBuffer(12, out var b))
        {
            if (Capabilities.HasClevoWmi && ClevoWmiService.TryReadFanTelemetry(out var wmi)) b = wmi;
            else return new FanStatus();
        }
        if (!FanTelemetryNative.TryDecodeFanStatus(b, out var t)) return new FanStatus();
        static double? Temp(int value) => value < 0 ? null : value;
        return new FanStatus
        {
            Fan1Rpm = t.Fan1Rpm,
            Fan2Rpm = t.Fan2Rpm,
            Fan3Rpm = t.Fan3Rpm,
            Fan4Rpm = t.Fan4Rpm,
            Fan1Duty = t.Fan1Duty,
            Fan2Duty = t.Fan2Duty,
            Fan3Duty = t.Fan3Duty,
            Fan4Duty = t.Fan4Duty,
            CpuTemperatureC = Temp(t.CpuTempC),
            GpuTemperatureC = Temp(t.GpuTempC),
            Gpu2TemperatureC = Temp(t.Gpu2TempC),
            SysTemperatureC = Temp(t.SysTempC),
        };
    }

    /// <summary>Returns PCH temperature from PawnIO (thermal PCI/PMT); never substitutes the EC SYS sensor.</summary>
    public bool TryReadPchTemperature(out double temperatureC, out string source)
    {
        if (AppEnvironment.IsSafeMode)
        {
            temperatureC = 45;
            source = "Safe mode";
            return true;
        }
        if (CpuIdentity.IsIntel && Pch.TryRead(out temperatureC, out source))
            return true;
        if (CpuIdentity.IsIntel && PmtPch.TryRead(out temperatureC, out source))
            return true;
        temperatureC = 0;
        source = string.Empty;
        return false;
    }

    /// <summary>
    /// Reads DDR5 SPD5118 DIMM temperatures through PawnIO SMBus (cached for 10 seconds so
    /// telemetry polling does not hammer the SMBus). One reading per installed temperature hub.
    /// </summary>
    public bool TryReadMemoryTemperatures(out List<MemoryTemperatureReading> readings)
    {
        readings = [];
        if (AppEnvironment.IsSafeMode)
        {
            readings = [new MemoryTemperatureReading { SmbusAddress = 0x50, TemperatureC = 43 },
                        new MemoryTemperatureReading { SmbusAddress = 0x51, TemperatureC = 41 }];
            return true;
        }
        if (!CpuIdentity.IsIntel) return false;
        lock (_memoryTempGate)
        {
            if ((DateTime.UtcNow - _memoryTempCheckedUtc).TotalSeconds < 10)
            {
                if (_memoryTempListCached is { Count: > 0 })
                {
                    readings = new List<MemoryTemperatureReading>(_memoryTempListCached);
                    return true;
                }
                return false;
            }
            _memoryTempCheckedUtc = DateTime.UtcNow;
            if (MemoryTemp.TryReadAll(out var found) && found.Count > 0)
            {
                _memoryTempListCached = found;
                _memoryTempCached = found.Max(r => r.TemperatureC);
                _memoryTempSource = $"PawnIO SMBus (SPD5118 ×{found.Count})";
                readings = new List<MemoryTemperatureReading>(found);
                return true;
            }
            _memoryTempListCached = null;
            _memoryTempCached = null;
            _memoryTempSource = string.Empty;
            return false;
        }
    }

    /// <summary>Reads the highest DDR5 SPD5118 DIMM temperature (kept for capability probes).</summary>
    public bool TryReadMemoryTemperature(out double temperatureC, out string source)
    {
        temperatureC = 0;
        source = string.Empty;
        if (!TryReadMemoryTemperatures(out var readings) || readings.Count == 0) return false;
        temperatureC = readings.Max(r => r.TemperatureC);
        source = $"PawnIO SMBus (SPD5118 ×{readings.Count})";
        return true;
    }

    /// <summary>Reads the EC firmware version through the InsydeDCHU package channel (FnKey protocol).</summary>
    public bool TryReadEcVersion(out string version)
    {
        version = string.Empty;
        if (AppEnvironment.IsSafeMode) { version = "1.00.00"; return true; }
        return DchuProtocol.TryReadEcVersion(out version);
    }

    /// <summary>Reads Fn-lock support and state from the firmware (package subcommand 24).</summary>
    public bool TryReadFnLock(out bool supported, out bool locked)
    {
        if (AppEnvironment.IsSafeMode) { supported = true; locked = false; return true; }
        return DchuProtocol.TryReadFnLock(out supported, out locked);
    }

    /// <summary>
    /// Reads CPU temperature through PawnIO IntelMSR on Intel CPUs, then the OS thermal zone,
    /// then the EC telemetry package so AMD/other platforms keep a temperature when available.
    /// </summary>
    public bool TryReadCpuTemperature(out double temperatureC)
    {
        temperatureC = 0;
        if (AppEnvironment.IsSafeMode) { temperatureC = 54; return true; }
        if (CpuIdentity.IsIntel && Msr.TryReadCpuTemperature(out temperatureC)) return true;
        if (CpuIdentity.IsAmd && AmdCpu.TryReadCpuTemperature(out temperatureC)) return true;
        // The EC telemetry package is cheap; the ACPI thermal-zone WMI query is a last resort.
        if (DchuProtocol.TryGetBuffer(12, out var telemetry) && telemetry.Length > 18)
        {
            double? ec = PlausibleTemp(telemetry[18]);
            if (ec.HasValue)
            {
                temperatureC = ec.Value;
                return true;
            }
        }
        var tz = Os.GetThermalZoneTemperatureC();
        if (tz.HasValue && tz.Value is > 5 and < 115)
        {
            temperatureC = tz.Value;
            return true;
        }
        return false;
    }

    /// <summary>Reads per-physical-core CPU temperatures from Intel thermal MSRs; NaN marks N/A cores.</summary>
    public bool TryReadCpuCoreTemperatures(out double[] temperatures)
    {
        temperatures = [];
        if (AppEnvironment.IsSafeMode)
        {
            temperatures = [52, 54, 53, 55, 51, 56, 58, 54];
            return true;
        }
        if (!CpuIdentity.IsIntel) return false;
        return Msr.TryReadCpuCoreTemperatures(out temperatures);
    }

    /// <summary>
    /// Reads CPU core voltage: Intel IA32_PERF_STATUS through IntelMSR, or AMD SVI2 TFN through
    /// the read-only AMDFamily17 module.
    /// </summary>
    public bool TryReadCpuVoltage(out double volts)
    {
        volts = 0;
        if (AppEnvironment.IsSafeMode) { volts = 1.235; return true; }
        if (CpuIdentity.IsIntel) return Msr.TryReadCpuVoltage(out volts);
        if (CpuIdentity.IsAmd) return AmdCpu.TryReadCpuVoltage(out volts);
        return false;
    }

    /// <summary>
    /// Reads CPU package power: Intel RAPL through IntelMSR, or the AMD package energy status
    /// MSR through the read-only AMDFamily17 module.
    /// </summary>
    public bool TryReadCpuPower(out double watts)
    {
        watts = 0;
        if (AppEnvironment.IsSafeMode) { watts = 42; return true; }
        if (CpuIdentity.IsIntel) return Msr.TryReadPackagePower(out watts);
        if (CpuIdentity.IsAmd) return AmdCpu.TryReadCpuPower(out watts);
        return false;
    }

    private sealed class RawFanTable
    {
        public byte[] Bytes { get; init; } = new byte[112];
        // [8..13]: idle RPM, max RPM, turbo max RPM (u16 big-endian each).
        public int MaxRpm => (Bytes[10] << 8) | Bytes[11];
        public int TurboMaxRpm => (Bytes[12] << 8) | Bytes[13];
    }

    /// <summary>Reads fan tables on explicit user request (fan curve panel).</summary>
    public Dictionary<int, FanCurve>? ReadFanCurves()
    {
        lock (_hardwareWriteGate) { return ReadFanCurvesCore(); }
    }

    private Dictionary<int, FanCurve>? ReadFanCurvesCore()
    {
        if (AppEnvironment.IsSafeMode)
        {
            var mock = new Dictionary<int, FanCurve>();
            for (int i = 0; i < Capabilities.FanCount; i++)
            {
                mock[i] = Capabilities.HasLegacyFanTable
                    ? new FanCurve { Points = FanCurve.CreateLegacyDefaultPoints() }
                    : new FanCurve();
            }
            return mock;
        }
        if (Capabilities.HasLegacyFanTable) return ReadLegacyFanCurvesCore();
        var tables = ReadFanTablesRaw();
        if (tables is null) return null;
        var result = new Dictionary<int, FanCurve>();
        for (int i = 0; i < 4; i++)
        {
            var t = tables[i];
            if (t is null) continue;
            if (!FanTableNative.TryDecodeCurve(t.Bytes, out var temperatures, out var duties)) continue;
            var curve = new FanCurve();
            for (int j = 0; j < FanCurve.PointCount; j++)
            {
                curve.Points[j] = new FanCurvePoint
                {
                    Temperature = temperatures[j],
                    Duty = duties[j],
                };
            }
            result[i] = curve;
        }
        return result.Count > 0 ? result : null;
    }

    /// <summary>
    /// Compatibility fallback: reads the classic 4-point fan curve table from command 13.
    /// Three channels (CPU, GPU1, GPU2) live at offsets 0x10..0x27.
    /// </summary>
    private Dictionary<int, FanCurve>? ReadLegacyFanCurvesCore()
    {
        if (!DchuProtocol.TryGetBuffer(13, out var buf) || !LegacyFanNative.TryDecode(buf, out var decoded))
            return null;
        var result = new Dictionary<int, FanCurve>();
        for (int fan = 0; fan < LegacyFanNative.ChannelCount; fan++)
        {
            if (!decoded.Present[fan]) continue;
            var curve = new FanCurve { Points = new List<FanCurvePoint>(FanCurve.LegacyPointCount) };
            for (int point = 0; point < FanCurve.LegacyPointCount; point++)
            {
                curve.Points.Add(new FanCurvePoint
                {
                    Temperature = decoded.Temperatures[fan, point],
                    Duty = decoded.DutyPercent(fan, point),
                });
            }
            result[fan] = curve;
        }
        return result.Count > 0 ? result : null;
    }

    private RawFanTable?[]? ReadFanTablesRaw()
    {
        lock (_hardwareWriteGate) { return ReadFanTablesRawCore(); }
    }

    private RawFanTable?[]? ReadFanTablesRawCore()
    {
        if (!DchuProtocol.TryPackage(40, null, out var f12)) return null;
        byte[] f34 = new byte[256];
        if (Capabilities.FanCount >= 3 || (Capabilities.FanChannelMask & 0x0C) != 0)
            DchuProtocol.TryPackage(42, null, out f34);
        var result = new RawFanTable?[4];
        if (IsValidTable(f12, 0)) result[0] = new RawFanTable { Bytes = f12[..112] };
        if (IsValidTable(f12, 128)) result[1] = new RawFanTable { Bytes = f12.Skip(128).Take(112).ToArray() };
        if (IsValidTable(f34, 0)) result[2] = new RawFanTable { Bytes = f34[..112] };
        if (IsValidTable(f34, 128)) result[3] = new RawFanTable { Bytes = f34.Skip(128).Take(112).ToArray() };
        return result;
    }

    private static bool IsValidTable(byte[] data, int offset = 0) => FanTableNative.IsValidTable(data, offset);
    private static bool IsValidTable(byte[] table) => table.Length >= FanTableNative.TableSize && FanTableNative.IsValidTable(table, 0);

    /// <summary>
    /// Writes custom fan curves using the verified Clevo/Insyde 10-level RPM table layout:
    /// table[0] = 128 + fanIndex * 16 + power mode, rising/falling temperatures at 22..31 and
    /// 32..41, falling/rising RPMs (u16 BE) at 42..61 and 62..81, edit markers at 82..111.
    /// </summary>
    public bool WriteFanCurves(IReadOnlyDictionary<int, FanCurve> curves)
    {
        lock (_hardwareWriteGate) { return WriteFanCurvesCore(curves); }
    }

    private bool WriteFanCurvesCore(IReadOnlyDictionary<int, FanCurve> curves)
    {
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasFanControl || curves.Count == 0) return false;
        if (GetFanMode() != FanMode.Custom)
        {
            AppEnvironment.Log("Fan curve write rejected: EC is not in Custom fan mode");
            return false;
        }
        if (Capabilities.HasLegacyFanTable) return WriteLegacyFanCurvesCore(curves);
        var raw = ReadFanTablesRaw();
        if (raw is null) return false;
        var tables = new byte[4][];
        var modified = new bool[4];
        byte powerModeId = GetPowerMode().ToHardware();
        for (int i = 0; i < 4; i++)
        {
            tables[i] = raw[i]?.Bytes.ToArray() ?? new byte[112];
            if (!curves.TryGetValue(i, out var curve) || curve is null) continue;
            if (raw[i] is null) continue; // fan table not present on this device
            var normalized = curve.Normalized();
            if (normalized.Points.Count < FanCurve.PointCount)
            {
                AppEnvironment.Log($"Fan curve write rejected: fan {i + 1} has fewer than {FanCurve.PointCount} points");
                return false;
            }
            var temperatures = new int[FanCurve.PointCount];
            var duties = new int[FanCurve.PointCount];
            for (int j = 0; j < FanCurve.PointCount; j++)
            {
                temperatures[j] = normalized.Points[j].Temperature;
                duties[j] = normalized.Points[j].Duty;
            }
            int applied = FanTableNative.ApplyCurve(tables[i], i, powerModeId, temperatures, duties);
            if (applied != 0)
            {
                if (applied == FanTableNative.InvalidTemperatures)
                    AppEnvironment.Log($"Fan curve write rejected: fan {i + 1} temperatures must be strictly increasing within 0-100°C");
                else
                    AppEnvironment.Log($"Fan curve write rejected: fan {i + 1} table encoding failed ({applied})");
                return false;
            }
            modified[i] = true;
        }
        if (!modified.Any(m => m)) return false;

        bool need12 = modified[0] || modified[1];
        bool need34 = modified[2] || modified[3];
        byte[] BuildFanPayload(int a, int b)
        {
            var payload = new byte[256];
            if (raw[a] is not null) Array.Copy(raw[a]!.Bytes, 0, payload, 16, 112);
            if (raw[b] is not null) Array.Copy(raw[b]!.Bytes, 0, payload, 128, 112);
            return payload;
        }
        var payload12 = need12 ? BuildFanPayload(0, 1) : null;
        var payload34 = need34 ? BuildFanPayload(2, 3) : null;
        bool ok12 = true, ok34 = true;
        if (need12)
        {
            var write12 = new byte[256];
            Array.Copy(tables[0], 0, write12, 16, 112);
            Array.Copy(tables[1], 0, write12, 128, 112);
            ok12 = DchuProtocol.TryPackage(41, write12, out _);
        }
        if (need34)
        {
            var write34 = new byte[256];
            Array.Copy(tables[2], 0, write34, 16, 112);
            Array.Copy(tables[3], 0, write34, 128, 112);
            ok34 = DchuProtocol.TryPackage(43, write34, out _);
        }
        bool RollbackFanTables(bool attempt12, bool attempt34)
        {
            bool restored = true;
            if (attempt12 && payload12 is not null) restored &= DchuProtocol.TryPackage(41, payload12, out _);
            if (attempt34 && payload34 is not null) restored &= DchuProtocol.TryPackage(43, payload34, out _);
            return restored;
        }
        if (!(ok12 && ok34))
        {
            bool restored = RollbackFanTables(ok12 && need12, ok34 && need34);
            AppEnvironment.Log($"Fan curve write failed: package41={ok12} package43={ok34} rollback={(restored ? "ok" : "failed")}");
            return false;
        }
        var readBack = ReadFanTablesRaw();
        if (readBack is null)
        {
            bool restored = RollbackFanTables(need12, need34);
            AppEnvironment.Log($"Fan curve write verification failed: table read unavailable, rollback={(restored ? "ok" : "failed")}");
            return false;
        }
        for (int i = 0; i < 4; i++)
        {
            if (!modified[i]) continue;
            if (readBack[i] is null || !readBack[i]!.Bytes.AsSpan().SequenceEqual(tables[i]))
            {
                bool restored = RollbackFanTables(need12, need34);
                AppEnvironment.Log($"Fan curve write verification failed: fan {i + 1} readback differs, rollback={(restored ? "ok" : "failed")}");
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Compatibility fallback: writes the classic 4-point fan curve via command 14.
    /// Only middle points (T2/D2, T3/D3) and the R2 slope are sent; T1/T4 stay EC-owned.
    /// The EC replaces the whole table, so live channels are merged and absent ones skipped.
    /// </summary>
    private bool WriteLegacyFanCurvesCore(IReadOnlyDictionary<int, FanCurve> curves)
    {
        if (!DchuProtocol.TryGetBuffer(13, out var before) || !LegacyFanNative.TryDecode(before, out var current))
        {
            AppEnvironment.Log("Legacy fan curve write failed: command 13 read unavailable");
            return false;
        }
        var temps = new int[LegacyFanNative.ChannelCount, FanCurve.LegacyPointCount];
        var duties = new int[LegacyFanNative.ChannelCount, FanCurve.LegacyPointCount];
        var present = new bool[LegacyFanNative.ChannelCount];
        for (int fan = 0; fan < LegacyFanNative.ChannelCount; fan++)
        {
            present[fan] = current.Present[fan];
            for (int point = 0; point < FanCurve.LegacyPointCount; point++)
            {
                temps[fan, point] = current.Temperatures[fan, point];
                duties[fan, point] = current.DutyPercent(fan, point);
            }
        }
        var originalTemps = (int[,])temps.Clone();
        var originalDuties = (int[,])duties.Clone();
        var originalPresent = (bool[])present.Clone();
        var modified = new bool[LegacyFanNative.ChannelCount];
        for (int fan = 0; fan < LegacyFanNative.ChannelCount; fan++)
        {
            if (!curves.TryGetValue(fan, out var curve) || curve is null) continue;
            if (!current.Present[fan]) continue; // channel absent in the EC table; leave it alone
            var normalized = curve.NormalizeLegacy();
            if (normalized is null)
            {
                AppEnvironment.Log($"Legacy fan curve write rejected: fan {fan + 1} needs 4 points with T2 < T3 and non-decreasing duties");
                return false;
            }
            for (int point = 0; point < FanCurve.LegacyPointCount; point++)
            {
                temps[fan, point] = normalized.Points[point].Temperature;
                duties[fan, point] = normalized.Points[point].Duty;
            }
            modified[fan] = true;
        }
        if (!modified.Any(m => m)) return false;
        if (!LegacyFanNative.TryEncode(temps, duties, present, out var payload, out var encodeError))
        {
            AppEnvironment.Log($"Legacy fan curve write rejected: encode error {encodeError}");
            return false;
        }
        byte[]? restorePayload = LegacyFanNative.TryEncode(originalTemps, originalDuties, originalPresent, out var restore, out _)
            ? restore : null;
        if (!DchuProtocol.TrySetData(14, payload, 256))
        {
            AppEnvironment.Log("Legacy fan curve write failed: command 14 rejected");
            return false;
        }
        if (!DchuProtocol.TryGetBuffer(13, out var after) || !LegacyFanNative.TryDecode(after, out var readBack))
        {
            bool restored = restorePayload is not null && DchuProtocol.TrySetData(14, restorePayload, 256);
            AppEnvironment.Log($"Legacy fan curve write verification failed: readback unavailable, rollback={(restored ? "ok" : "failed")}");
            return false;
        }
        for (int fan = 0; fan < LegacyFanNative.ChannelCount; fan++)
        {
            if (!present[fan]) continue;
            int writeBase = 2 + fan * 4;
            bool matches = readBack.Temperatures[fan, 1] == payload[writeBase]
                && readBack.DutiesRaw[fan, 1] == payload[writeBase + 1]
                && readBack.Temperatures[fan, 2] == payload[writeBase + 2]
                && readBack.DutiesRaw[fan, 2] == payload[writeBase + 3];
            if (matches) continue;
            bool restored = restorePayload is not null && DchuProtocol.TrySetData(14, restorePayload, 256);
            AppEnvironment.Log($"Legacy fan curve write verification failed: fan {fan + 1} readback differs, rollback={(restored ? "ok" : "failed")}");
            return false;
        }
        return true;
    }
}
