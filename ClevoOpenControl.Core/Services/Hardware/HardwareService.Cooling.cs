// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

public sealed partial class HardwareService
{
    // ---------------------------------------------------------------------
    // Power modes + linked fan mode
    // ---------------------------------------------------------------------
    public PowerMode GetPowerMode() => TryGetPowerMode(out var mode) ? mode : PowerMode.Entertainment;

    // Page 1 selects the saved profile. It is not a live EC mode indication.
    private int _acceptedPowerMode = -1;
    internal PowerMode? AcceptedPowerMode => Volatile.Read(ref _acceptedPowerMode) is >= 0 and var value
        ? (PowerMode)value : null;

    internal Func<Func<bool>, bool>? ConfirmTakeover { get; set; }
    internal bool TakeControl(Func<bool> start) => ConfirmTakeover is { } confirm ? confirm(start) : start();

    // Legacy CLEVO_GET has no power-mode readback; track commands accepted in this process.
    private int _legacyPowerMode = (int)PowerMode.Entertainment;
    private int _legacyFanMode;

    private bool _integerFanRpmSeen;

    public bool TryGetPowerMode(out PowerMode mode)
    {
        if (AppEnvironment.IsSafeMode) { mode = _mockMode; return true; }
        mode = default;
        if (Capabilities.HasLegacyClevoWmi)
        {
            if (ClevoWmiService.TryReadLegacyPowerMode(out mode)) return true;
            mode = (PowerMode)Volatile.Read(ref _legacyPowerMode);
            return true;
        }
        if (Capabilities.HasLegacyClevoEc && Capabilities.HasFanControl)
        {
            // The legacy EC has no power-mode protocol. A stable placeholder keeps the shared
            // fan-mode selector usable while every power-mode control stays hidden.
            mode = PowerMode.Quiet;
            return true;
        }
        if (Capabilities.HasLegacyDchuIntegerFan && Capabilities.HasFanControl && !Capabilities.HasDchu)
        {
            // Integer-only DCHU firmware has no AppSettings power-mode page; keep the shared
            // fan controls usable under a stable hidden profile.
            mode = PowerMode.Quiet;
            return true;
        }
        if (!DchuProtocol.TryReadApp(DchuConstants.Pages.PowerMode, 1, 1, out var data) || data[0] > 3) return false;
        mode = PowerModeExtensions.FromHardware(data[0]);
        return true;
    }

    public bool SetPowerMode(PowerMode mode)
    {
        lock (_hardwareWriteGate) { return SetPowerModeCore(mode); }
    }

    private bool SetPowerModeCore(PowerMode mode)
    {
        if (AppEnvironment.IsSafeMode)
        {
            _mockMode = mode;
            ApplyPcieAspmCore(_settings.Current.PcieAspm, mode);
            return true;
        }
        if (!Capabilities.CanSwitchPowerMode || !Enum.IsDefined(typeof(PowerMode), mode))
            return false;
        if (!GetAvailablePowerModes().Contains(mode))
        {
            AppEnvironment.Log($"Power mode {mode}: not declared by the firmware capability mask");
            return false;
        }
        if (Capabilities.HasLegacyClevoWmi)
        {
            _softwareSession = null;
            _fanHandback = null;
            bool acceptedLegacy = ClevoWmiService.TrySetLegacyPowerMode(mode);
            if (acceptedLegacy)
            {
                Volatile.Write(ref _legacyPowerMode, (int)mode);
                Volatile.Write(ref _acceptedPowerMode, (int)mode);
            }
            return acceptedLegacy;
        }
        byte value = mode.ToHardware();
        uint payload = value;
        if (mode is PowerMode.Performance or PowerMode.Entertainment)
        {
            // FnKey carries the saved Dynamic Tuning (bit 7) and Turbo Fan (bit 6) preferences
            // into cmd121/sub25 for both Performance and Entertainment modes. Only forward
            // each bit when the probe confirmed that this firmware declares the feature.
            if (Capabilities.HasDtt &&
                DchuProtocol.TryReadAppLinear(DchuConstants.Fan.DttLinear, 1, out var x288) && x288[0] == 1) payload |= 0x80;
            if (Capabilities.HasTurboFanSwitch &&
                DchuProtocol.TryReadAppLinear(DchuConstants.Fan.TurboLinear, 1, out var x1032) && x1032[0] == 1) payload |= 0x40;
        }
        _softwareSession = null;
        _fanHandback = null;
        bool accepted = ChangePowerMode(value,
            offset => DchuProtocol.TryReadApp(1, offset, 1, out var bytes) ? bytes[0] : null,
            (offset, data) => DchuProtocol.WriteAppByte(1, offset, data),
            () => DchuProtocol.SetSubCommand(DchuConstants.Commands.FanControl, DchuConstants.SubCommands.FanStatus, payload));
        Volatile.Write(ref _acceptedPowerMode, accepted ? (int)mode : -1);
        if (accepted)
        {
            if (Capabilities.HasEnergyStarSync &&
                !DchuProtocol.SetSubCommand(DchuConstants.Commands.EnergyStar, 0, EnergyStarValue(mode, Capabilities.HasQuietPlus)))
                AppEnvironment.Log($"EnergyStar CMD 79 sync not accepted for {mode}");
            ApplyPcieAspmCore(_settings.Current.PcieAspm, mode);
        }
        return accepted;
    }

    /// <summary>
    /// Maps a power mode to the FnKey <c>SetEnergyStarMode</c> (CMD 79 / 0x4F) value when
    /// firmware does not declare WMI 122 bit 30 (<c>SupportHW_P_state</c>): Performance = 0,
    /// PowerSaving or Quiet+ = 1, standard Quiet or Entertainment = 2.
    /// </summary>
    internal static uint EnergyStarValue(PowerMode mode, bool hasQuietPlus) => mode switch
    {
        PowerMode.Performance => 0u,
        PowerMode.PowerSaving => 1u,
        PowerMode.Quiet when hasQuietPlus => 1u,
        _ => 2u,
    };

    internal static bool ChangePowerMode(byte value, Func<int, byte?> read, Func<int, byte, bool> write,
        Func<bool> apply)
    {
        if (value > 3 || read(1) is not byte saved || read(16) is not byte ac) return false;
        bool Put(int offset, byte data) => write(offset, data) && read(offset) == data;
        bool attemptedAc = false;
        if (Put(1, value))
        {
            attemptedAc = true;
            if (Put(16, value) && apply()) return true;
        }
        // Even a rejected transfer can have changed its target. Verify both restored fields.
        bool restored = !attemptedAc || Put(16, ac);
        restored &= Put(1, saved);
        AppEnvironment.Log($"Power mode {value} failed; saved bytes restored={restored}");
        return false;
    }

    private static int FanSlotAddress(PowerMode mode) => AppFanModeSlotBase + FanRulesNative.SlotIndex((int)mode);

    public static bool IsFanModeAllowed(PowerMode powerMode, FanMode fanMode) =>
        FanRulesNative.IsModeAllowed((int)powerMode, (int)fanMode);

    public FanModeResult ChangeFanMode(PowerMode powerMode, FanMode fanMode, bool restoringCustom = false)
    {
        var result = FanModeResult.Rejected;
        bool Apply()
        {
            lock (_hardwareWriteGate)
            {
                // A delayed rollback must not undo F3, a later manual override or a new EC mode.
                if (!TryGetPowerMode(out var actual) || actual != powerMode ||
                    (restoringCustom && (FanAutoRestorePending || HasManualFanOverride ||
                        !TryReadLiveFanMode(out var live) || live != FanMode.Custom)))
                {
                    result = FanModeResult.ProfileChanged;
                    return false;
                }
                result = SetFanModeForPowerModeCore(powerMode, fanMode, explicitRequest: !restoringCustom);
                return result is FanModeResult.Applied or FanModeResult.HandedBack or FanModeResult.Unconfirmed;
            }
        }
        if (fanMode is FanMode.Max or FanMode.MaxQ)
        {
            if (!TakeControl(Apply) && result is (FanModeResult.Applied or FanModeResult.Unconfirmed))
                result = FanModeResult.ActivationFailed;
        }
        else Apply();
        return FanAutoRestorePending ? FanModeResult.RestorePending : result;
    }

    private static bool StoreFanByte(int address, byte value) => FanModeConfirmation.Store(value,
        () => DchuProtocol.WriteAppLinearByte(address, value),
        () => DchuProtocol.TryReadAppLinear(address, 1, out var data) ? data[0] : null, Thread.Sleep);

    private FanModeResult SetFanModeForPowerModeCore(PowerMode powerMode, FanMode fanMode, bool explicitRequest = false)
    {
        if (!IsFanModeAllowed(powerMode, fanMode)) return FanModeResult.Rejected;
        int mask = FanLayout.ManualMask;
        var result = SetFanModeCore(fanMode, out int zeroReports);
        if (result is not (FanModeResult.Applied or FanModeResult.Unconfirmed)) return result;
        if (!TryGetPowerMode(out var current) || current != powerMode || mask != FanLayout.ManualMask)
            result = FanModeResult.ProfileChanged;
        else if (!AppEnvironment.IsSafeMode && !Capabilities.HasLegacyClevoWmi && !Capabilities.HasLegacyClevoEc &&
                 !Capabilities.HasLegacyDchuIntegerFan &&
                 !StoreFanByte(FanSlotAddress(powerMode), (byte)FanRulesNative.ModeSlotValue((int)fanMode)))
            result = FanModeResult.SlotNotSaved;
        else if (!_settings.Update(s => s.FanModeByPowerMode.Set(powerMode, fanMode)))
            result = FanModeResult.PreferenceNotSaved;
        else
        {
            var handback = FanHandback.AfterSave(powerMode, fanMode, result, zeroReports, mask,
                _fanControlGeneration, _manualFanOverride, FanAutoRestorePending);
            _fanHandback = handback;
            if (handback is not null) return FanModeResult.HandedBack;
            if (explicitRequest)
                _softwareSession = SoftwareFanSession.Start(fanMode, result, zeroReports, powerMode, FanLayout, _fanControlGeneration);
            return result;
        }

        if (_manualFanOverride) RestoreFirmwareFanAutoCore();
        AppEnvironment.Log($"Fan mode {fanMode} for {powerMode}: {result}, releasePending={FanAutoRestorePending}");
        return result;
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
        // Do not commit a power-mode change on top of a stuck C1 override.
        if ((_manualFanOverride || FanAutoRestorePending) && !RestoreFirmwareFanAutoCore()) return false;
        if (!SetPowerModeCore(mode)) return false;
        if (!Capabilities.HasFanControl || SetFanModeForPowerModeCore(mode, FanMode.Auto) is
            FanModeResult.Applied or FanModeResult.HandedBack or FanModeResult.Unconfirmed) return true;
        AppEnvironment.Log($"Power mode {mode}: mode changed but automatic fan mode was not applied");
        return false;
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

    private bool IsLegacyWmiManualFanOnly => Capabilities.HasLegacyClevoWmi && Capabilities.AllowSoftwareFanCurve;

    /// <summary>Reads the live fan mode from cmd13[14]; false when the EC reports no known bitmap.</summary>
    public bool TryReadLiveFanMode(out FanMode mode)
    {
        if (Capabilities.HasLegacyDchuIntegerFan || IsLegacyWmiManualFanOnly)
        {
            // Integer and SetFanDuty-only WMI channels have no firmware mode bitmap; software curves own them.
            mode = default;
            return false;
        }
        if (Capabilities.HasLegacyClevoWmi ||
            (Capabilities.HasLegacyClevoEc && Capabilities.HasFanControl))
        {
            mode = LegacyWmiRules.FromLegacyMode(Volatile.Read(ref _legacyFanMode)) ?? FanMode.Auto;
            return true;
        }
        var live = ReadFanModeBitmap(out _, out _);
        mode = live.GetValueOrDefault();
        return live.HasValue;
    }

    private FanMode? ReadFanModeBitmap(out byte? bits, out bool zeroReport)
    {
        bits = null;
        zeroReport = false;
        if (AppEnvironment.IsSafeMode) return _mockFanMode;
        if (!DchuProtocol.TryGetBuffer(13, out var info)) return null;
        bits = info[14];
        zeroReport = SoftwareFanSession.IsZeroReport(info, FanLayout.ManualMask);
        return DecodeFanModeBits(info[14]);
    }

    private volatile FanHandback? _fanHandback;
    private volatile SoftwareFanSession? _softwareSession;
    public bool UsingSoftwareCurve => _softwareSession is not null && _manualFanOverrideFromCustom && !FanAutoRestorePending;

    public bool CanStartSoftwareCurve(PowerMode power)
    {
        lock (_hardwareWriteGate)
            return _softwareSession is { } session && session.Power == power && SoftwareSessionMatches(session);
    }

    /// <summary>
    /// Mirrors a fan schedule owned by the core service into this process so live-mode reads,
    /// software-curve state and handoff checks do not fall back to saved-only state.
    /// </summary>
    internal bool AdoptCoreSchedule(PowerMode power, bool software, int manualMask)
    {
        lock (_hardwareWriteGate)
        {
            var layout = FanLayout;
            if (AppEnvironment.IsSafeMode || !Enum.IsDefined(typeof(PowerMode), power) || !layout.CanSchedule ||
                manualMask != layout.ManualMask || FanAutoRestorePending) return false;
            _fanHandback = null;
            _manualFanMask |= layout.ManualMask;
            _manualFanOverride = true;
            _manualFanOverrideFromCustom = true;
            _forcedFanMode = -1;
            _fullDutyUnverified = false;
            _softwareSession = software ? new SoftwareFanSession(power, layout, _fanControlGeneration) : null;
            return true;
        }
    }

    /// <summary>Clears the mirrored override after the core service stopped and released it.</summary>
    internal void ReleaseCoreScheduleState()
    {
        lock (_hardwareWriteGate)
        {
            _softwareSession = null;
            _manualFanMask = 0;
            _manualFanOverride = false;
            _manualFanOverrideFromCustom = false;
            _forcedFanMode = -1;
            _fullDutyUnverified = false;
            SetRestorePending(false);
        }
    }

    /// <summary>Keeps ownership visible when the core scheduler reports a pending firmware release.</summary>
    internal void MarkCoreReleasePending()
    {
        lock (_hardwareWriteGate)
        {
            _softwareSession = null;
            _manualFanOverride = true;
            _manualFanOverrideFromCustom = false;
            _forcedFanMode = -1;
            _fullDutyUnverified = false;
            SetRestorePending(true);
        }
    }

    private bool SoftwareSessionMatches(SoftwareFanSession session)
    {
        if (Capabilities.HasLegacyDchuIntegerFan || IsLegacyWmiManualFanOnly)
        {
            return !FanAutoRestorePending && session.Layout == FanLayout &&
                session.Generation == _fanControlGeneration &&
                (!Capabilities.HasPowerModes || (TryGetPowerMode(out var fallbackPower) && fallbackPower == session.Power));
        }
        return !FanAutoRestorePending && (!_manualFanOverride || _manualFanOverrideFromCustom) &&
            TryGetPowerMode(out var power) && power == session.Power &&
            DchuProtocol.TryGetBuffer(DchuConstants.Packages.FanInfo, out var info) &&
            DchuProtocol.TryReadApp(DchuConstants.Pages.Fan, DchuConstants.Fan.ModeOffset, 1, out var mode) &&
            DchuProtocol.TryReadAppLinear(FanSlotAddress(power), 1, out var slot) &&
            session.Matches(power, FanLayout, _fanControlGeneration, info, mode[0], slot[0]);
    }

    internal bool CanResumeSoftwareCurve(PowerMode power)
    {
        lock (_hardwareWriteGate)
        {
            var layout = FanLayout;
            var settings = _settings.Current;
            if (AppEnvironment.IsSafeMode || !layout.CanSchedule || _manualFanOverride || FanAutoRestorePending ||
                !settings.ActiveFanControl || settings.FanModeByPowerMode.Get(power) != FanMode.Custom ||
                settings.MissingFanCurves(power, layout) != 0 || !IsFanModeAllowed(power, FanMode.Custom) ||
                (Capabilities.HasNoiselessMode && (!TryReadNoiselessMode(out var quiet) || quiet)) ||
                (Capabilities.HasTurboFanSwitch && (!TryReadTurboFan(out var turbo) || turbo))) return false;
            return SoftwareSessionMatches(new(power, layout, _fanControlGeneration));
        }
    }

    // A verified update handoff still needs a new command and nine matching zero
    // reports. Do not clear enhancements, change saved preferences or write tables.
    internal bool RenewSoftwareCurve(PowerMode power)
    {
        lock (_hardwareWriteGate)
        {
            if (!CanResumeSoftwareCurve(power)) return false;
            var layout = FanLayout;
            var result = SetFanModeCore(FanMode.Custom, out int zeros);
            var session = SoftwareFanSession.Start(FanMode.Custom, result, zeros, power, layout, _fanControlGeneration);
            if (session is null || !SoftwareSessionMatches(session)) return false;
            _softwareSession = session;
            return true;
        }
    }

    internal bool ScheduleStillSelected(PowerMode power, int generation, bool software)
    {
        lock (_hardwareWriteGate)
        {
            if (generation != _fanControlGeneration || FanAutoRestorePending) return false;
            if (software) return _softwareSession is { } session && session.Power == power && SoftwareSessionMatches(session);
            return TryGetPowerMode(out var profile) && profile == power && TryReadLiveFanMode(out var mode) && mode == FanMode.Custom;
        }
    }

    // Suspend invalidates even an unused request. No saved selection can renew it.
    public void CancelSoftwareCurve()
    {
        lock (_hardwareWriteGate)
        {
            _softwareSession = null;
            _fanHandback = null;
        }
    }

    public FanMode GetFanMode() => TryGetFanMode(out var mode) ? mode : FanMode.Auto;

    public bool TryGetFanMode(out FanMode mode) => TryGetFanMode(out mode, out _);

    // A saved selection is useful for display, never for authorizing a curve or scheduler write.
    public bool TryGetFanMode(out FanMode mode, out bool savedOnly) => TryGetFanMode(out mode, out savedOnly, out _);

    public bool TryGetFanMode(out FanMode mode, out bool savedOnly, out bool handedBack)
    {
        savedOnly = handedBack = false;
        int forced = _forcedFanMode;
        if (forced >= 0 && _manualFanOverride && !_manualFanOverrideFromCustom && !FanAutoRestorePending)
        {
            mode = (FanMode)forced;
            savedOnly = _fullDutyUnverified;
            return true;
        }
        if (Capabilities.HasLegacyDchuIntegerFan || IsLegacyWmiManualFanOnly)
        {
            if (UsingSoftwareCurve && _softwareSession is { } fallbackSession && CanStartSoftwareCurve(fallbackSession.Power))
            {
                mode = FanMode.Custom;
                return true;
            }
            mode = FanMode.Auto;
            return true;
        }
        if (Capabilities.HasLegacyClevoWmi ||
            (Capabilities.HasLegacyClevoEc && Capabilities.HasFanControl))
        {
            mode = LegacyWmiRules.FromLegacyMode(Volatile.Read(ref _legacyFanMode)) ?? FanMode.Auto;
            return true;
        }
        var receipt = _fanHandback;
        var live = ReadFanModeBitmap(out _, out bool zeroReport);
        mode = live.GetValueOrDefault();
        if (live.HasValue)
        {
            if (receipt is not null) Interlocked.CompareExchange(ref _fanHandback, null, receipt);
            return true;
        }
        if (UsingSoftwareCurve && _softwareSession is { } session && CanStartSoftwareCurve(session.Power))
        {
            mode = FanMode.Custom;
            return true;
        }
        if (!DchuProtocol.TryReadApp(DchuConstants.Pages.Fan, DchuConstants.Fan.ModeOffset, 1, out var data) || !Enum.IsDefined((FanMode)data[0])) return false;
        mode = (FanMode)data[0];
        if (receipt is not null)
        {
            handedBack = zeroReport && TryGetPowerMode(out var power) &&
                DchuProtocol.TryReadAppLinear(FanSlotAddress(power), 1, out var slot) &&
                receipt.Matches(power, FanLayout.ManualMask, FanControlGeneration, zeroReport, mode, slot[0]) &&
                !_manualFanOverride && !FanAutoRestorePending && ReferenceEquals(receipt, _fanHandback);
            if (!handedBack) Interlocked.CompareExchange(ref _fanHandback, null, receipt);
        }
        savedOnly = true;
        return true;
    }

    /// <summary>
    /// Sets the EC fan mode. Always releases any C1 manual override first, then sends
    /// cmd121/sub1 (EC D7) and verifies the live cmd13[14] bitmap when the firmware exposes it.
    /// If D7 is unavailable, Max/MaxQ can request 100% through C1. Check the physical
    /// channels rather than treating successful transmission as a measured fan response.
    /// </summary>
    public bool SetFanMode(FanMode mode)
    {
        lock (_hardwareWriteGate) { return SetFanModeCore(mode, out _) is FanModeResult.Applied or FanModeResult.Unconfirmed; }
    }

    private FanModeResult SetFanModeCore(FanMode mode, out int zeroReports)
    {
        zeroReports = 0;
        if (AppEnvironment.IsSafeMode) { _mockFanMode = mode; return FanModeResult.Applied; }
        if (!Enum.IsDefined(typeof(FanMode), mode)) return FanModeResult.Rejected;
        if (!Capabilities.HasFanControl) return FanModeResult.Rejected;
        if (mode == FanMode.MaxQ && !Capabilities.HasFanTurbo) return FanModeResult.Rejected;
        if (mode == FanMode.Custom && TurboFanEnabled())
        {
            AppEnvironment.Log("Fan mode Custom rejected: Turbo Fan is enabled");
            return FanModeResult.Rejected;
        }
        // Selecting a fan policy takes the fans back from a running dust routine first.
        if (_antiDustActive && !StopAntiDustCore(restoreMode: false, forceClear: false))
            return FanModeResult.Rejected;

        if (Capabilities.HasLegacyDchuIntegerFan || IsLegacyWmiManualFanOnly)
        {
            if (mode is FanMode.Silent or FanMode.MaxQ) return FanModeResult.Rejected;
            if (mode == FanMode.Custom)
            {
                if (!FanLayout.CanSchedule) return FanModeResult.Rejected;
                if ((_manualFanOverride || FanAutoRestorePending) && !RestoreFirmwareFanAutoCore())
                    return FanModeResult.RestorePending;
                _softwareSession = null;
                _fanHandback = null;
                zeroReports = FanModeConfirmation.PollCount;
                return FanModeResult.Unconfirmed;
            }
            if (mode == FanMode.Auto)
            {
                if (!RestoreFirmwareFanAutoCore())
                    return FanAutoRestorePending ? FanModeResult.RestorePending : FanModeResult.Rejected;
                return FanModeResult.Applied;
            }
            return ForceFullDuty(mode);
        }

        if (Capabilities.HasLegacyClevoWmi)
        {
            if (mode == FanMode.Custom && !Capabilities.HasLegacyFanTable)
                return FanModeResult.Rejected;
            if ((_manualFanOverride || FanAutoRestorePending) && !RestoreFirmwareFanAutoCore())
                return FanModeResult.RestorePending;
            _softwareSession = null;
            _fanHandback = null;
            int legacyValue = LegacyWmiRules.ToLegacyMode(mode);
            if (legacyValue < 0 || !ClevoWmiService.TrySetLegacyFanMode(mode))
            {
                AppEnvironment.Log($"Legacy fan mode {mode}: CLEVO_GET SystemControlFunction failed");
                return FanModeResult.Rejected;
            }
            Volatile.Write(ref _legacyFanMode, legacyValue);
            return FanModeResult.Applied;
        }
        if (Capabilities.HasLegacyClevoEc)
        {
            if (!LegacyEcRules.SupportsFanMode(mode))
            {
                AppEnvironment.Log($"Legacy EC fan mode {mode} is not supported");
                return FanModeResult.Rejected;
            }
            _softwareSession = null;
            _fanHandback = null;
            if (!LegacyEc.TrySetFanMode(mode, Capabilities.FanChannelMask))
            {
                AppEnvironment.Log($"Legacy EC fan mode {mode}: EC command 0x99 failed");
                return FanModeResult.Rejected;
            }
            Volatile.Write(ref _legacyFanMode, LegacyWmiRules.ToLegacyMode(mode));
            return FanModeResult.Applied;
        }

        // Hand the channels back to firmware before changing the EC mode. This clears stale
        // manual C1 duties from the custom scheduler or a previous Max/MaxQ override.
        if ((FanLayout.ManualMask != 0 || _manualFanOverride || FanAutoRestorePending) &&
            !RestoreFirmwareFanAutoCore()) return FanModeResult.RestorePending;

        _softwareSession = null;
        _fanHandback = null;
        int zeros = 0;
        byte? bits = null;
        FanMode? Read()
        {
            var observed = ReadFanModeBitmap(out bits, out bool zero);
            if (zero) zeros++;
            return observed;
        }
        var result = FanModeConfirmation.Request(mode,
            () => DchuProtocol.SetSubCommand(DchuConstants.Commands.FanControl, DchuConstants.SubCommands.FanMode, (uint)mode), Read,
            () => DchuProtocol.TryPrimeRead(), Thread.Sleep, out var live);
        zeroReports = zeros;
        if (result != FanModeResult.Applied)
            AppEnvironment.Log($"Fan mode {mode}: {result}, D7={bits?.ToString("X2") ?? "unreadable"}, live={live?.ToString() ?? "unknown"}");

        // Keep full speed available on ECs without a working D7 Max command. The fallback
        // owns the manual channels even if the bitmap still shows the preceding mode.
        bool fallback = mode is FanMode.Max or FanMode.MaxQ && result != FanModeResult.Applied;
        if (fallback)
        {
            // Give 121/1 time to settle before the independent manual command. Do not let
            // a late mode transition silently undo the one-shot full-speed override.
            Thread.Sleep(120);
            if (TryReadLiveFanMode(out var current) && current == mode)
            {
                fallback = false;
                result = FanModeResult.Applied;
            }
            else
            {
                result = ForceFullDuty(mode);
                if (result == FanModeResult.DutyUnconfirmed)
                {
                    if (_manualFanOverride) RestoreFirmwareFanAutoCore();
                    return result;
                }
            }
        }
        if (result == FanModeResult.Rejected) return result;
        if (StoreFanByte(4 * 256 + 5, (byte)mode)) return result;
        if (fallback) RestoreFirmwareFanAutoCore();
        AppEnvironment.Log($"Fan mode {mode}: page 4/5 not verified, releasePending={FanAutoRestorePending}");
        return FanModeResult.ModeNotSaved;
    }

    private FanModeResult ForceFullDuty(FanMode mode)
    {
        var layout = FanLayout;
        if (layout.ManualMask == 0 || !TryGetPowerMode(out var power)) return FanModeResult.DutyUnconfirmed;
        int[] duties = FanLayout.Slots(layout.ManualMask).Select(_ => 100).ToArray();
        bool StillSelected() => FanLayout == layout && !FanAutoRestorePending &&
            TryGetPowerMode(out var actual) && power == actual;
        if (!ApplyManualFanDutiesCore(duties, false)) return FanModeResult.DutyUnconfirmed;
        bool Repeat() => StillSelected() && _manualFanOverride && !_manualFanOverrideFromCustom &&
            ApplyManualFanDutiesCore(duties, false);
        var feedback = VerifyDuties(layout.ManualMask, duties, Repeat);
        if (feedback == DutyReport.Mismatch || !StillSelected()) return FanModeResult.DutyUnconfirmed;
        // No readback is not a negative acknowledgement. Keep a complete Max request
        // pending, never a partial transmission or an unverified software schedule.
        _fullDutyUnverified = feedback == DutyReport.Unavailable;
        _forcedFanMode = (int)mode;
        return _fullDutyUnverified ? FanModeResult.Unconfirmed : FanModeResult.Applied;
    }

    private DutyReport VerifyDuties(int mask, int[] duties, Func<bool>? repeatMax)
    {
        FanStatus? Read() => TryGetFanStatus(out var status, allowWmi: Capabilities.HasLegacyClevoWmi, fresh: true) ? status : null;
        var report = FanDutyFeedback.Verify(mask, duties, Read, Thread.Sleep, repeatMax, out var last);
        string actual = last is null ? "unavailable" : string.Join(",", FanLayout.Slots(mask)
            .Select(i => $"{i + 1}:{last.GetDuty(i)}%/{last.GetRpm(i)}rpm"));
        AppEnvironment.Log($"Fan duty: mask={mask:X}, target={string.Join(",", duties)}, feedback={actual}, result={report}");
        return report;
    }

    public bool IsCurrentFanSample(FanStatus? sample) => sample is not null && sample.Generation == FanControlGeneration;

    public event EventHandler? FullDutyStatusChanged;

    internal void ObserveFullDuty(FanStatus? sample)
    {
        if (_forcedFanMode < 0 || sample is not { FromDchu: true }) return;
        lock (_hardwareWriteGate)
        {
            if (!IsCurrentFanSample(sample) || _forcedFanMode < 0 || !_manualFanOverride ||
                _manualFanOverrideFromCustom || FanAutoRestorePending || _manualFanMask != FanLayout.ManualMask) return;
            bool unverified = !FanDutyFeedback.AtFullDuty(_manualFanMask, sample);
            if (_fullDutyUnverified == unverified) return;
            _fullDutyUnverified = unverified;
        }
        FullDutyStatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private volatile bool _fullDutyUnverified;
    public bool FullDutyUnverified => _fullDutyUnverified && _forcedFanMode >= 0 && _manualFanOverride && !FanAutoRestorePending;
    private volatile int _forcedFanMode = -1;
    public FanLayout FanLayout => new(Capabilities);

    // All ownership changes happen under _hardwareWriteGate. Remember the actual mask even
    // across a failed partial write or a new probe returning fewer channels.
    private int _manualFanMask;
    private volatile bool _fanAutoRestorePending;
    private int _fanControlGeneration;
    internal int FanControlGeneration => Volatile.Read(ref _fanControlGeneration);
    public bool FanAutoRestorePending => _fanAutoRestorePending;
    public event EventHandler? FanAutoRestoreStateChanged;

    private void SetRestorePending(bool pending)
    {
        if (_fanAutoRestorePending == pending) return;
        _fanAutoRestorePending = pending;
        FanAutoRestoreStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool ApplyManualFanDuty(int percent) => ApplyManualFanDuties([percent]);

    /// <summary>One duty per present slot, in ascending physical order. C1 always has a 20% floor.</summary>
    public bool ApplyManualFanDuties(IReadOnlyList<int> duties, bool fromCustomScheduler = false)
    {
        lock (_hardwareWriteGate) { return ApplyManualFanDutiesCore(duties, fromCustomScheduler); }
    }

    internal bool ApplyScheduledFanDuties(int[] duties, int mask, int generation, PowerMode power, bool software, bool initial)
    {
        lock (_hardwareWriteGate)
        {
            // A mode switch/release may have completed while this tick was sampling sensors.
            if (mask != FanLayout.ManualMask || !ScheduleStillSelected(power, generation, software)) return false;
            if (!ApplyManualFanDutiesCore(duties, fromCustomScheduler: true)) return false;
            if (!software || !initial) return true;
            return VerifyDuties(mask, duties, null) == DutyReport.Matched && ScheduleStillSelected(power, generation, software);
        }
    }

    private bool ApplyManualFanDutiesCore(IReadOnlyList<int> duties, bool fromCustomScheduler)
    {
        if (AppEnvironment.IsSafeMode) return true;
        if (Capabilities.HasLegacyClevoEc) return false;
        if (Capabilities.HasLegacyClevoWmi)
        {
            int legacyMask = FanLayout.ManualMask;
            if (legacyMask == 0 || duties is null || duties.Count == 0 || FanAutoRestorePending ||
                !ClevoWmiService.HasMethod("SetFanDuty")) return false;
            if (fromCustomScheduler && _manualFanOverride && !_manualFanOverrideFromCustom) return false;
            _fanHandback = null;
            if (!fromCustomScheduler) _fanControlGeneration++;
            int d1 = duties[0];
            int d2 = (legacyMask & 2) != 0 ? duties[Math.Min(1, duties.Count - 1)] : 0;
            int d3 = (legacyMask & 4) != 0 ? duties[Math.Min(2, duties.Count - 1)] : 0;
            _manualFanMask |= legacyMask;
            _manualFanOverride = true;
            _manualFanOverrideFromCustom = fromCustomScheduler;
            if (ClevoWmiService.TrySetLegacyFanDuty(d1, d2, d3)) return true;
            RestoreFirmwareFanAutoCore(invalidateScheduler: false);
            return false;
        }
        if (Capabilities.HasLegacyDchuIntegerFan) return ApplyIntegerFanDutiesCore(duties, fromCustomScheduler);
        int mask = FanLayout.ManualMask;
        if (mask == 0 || duties is null || duties.Count == 0 || FanAutoRestorePending) return false;
        if (fromCustomScheduler && _manualFanOverride && !_manualFanOverrideFromCustom) return false;
        _fanHandback = null;
        if (!fromCustomScheduler) _fanControlGeneration++;
        int k = 0;
        for (int slot = 0; slot < 4; slot++)
        {
            if ((mask & (1 << slot)) == 0) continue;
            // manual_duty_packet applies the 20..100 percent floor and ceiling.
            int percent = duties[Math.Min(k++, duties.Count - 1)];
            var packet = FanRulesNative.ManualDutyPacket(slot, percent);
            _manualFanMask |= mask;
            _manualFanOverride = true;
            _manualFanOverrideFromCustom = fromCustomScheduler;
            if (DchuProtocol.TrySetData(DchuConstants.Pages.Fan, packet, DchuConstants.PacketSize)) continue;
            // A rejected transport may already have applied a packet. Never leave a partial set.
            bool restored = RestoreFirmwareFanAutoCore(invalidateScheduler: false);
            AppEnvironment.Log($"Fan duty write failed at slot {slot + 1}; partial override released={restored}");
            return false;
        }
        return true;
    }

    private bool ApplyIntegerFanDutiesCore(IReadOnlyList<int> duties, bool fromCustomScheduler)
    {
        int mask = FanLayout.ManualMask;
        if (mask != DchuIntegerFanCodec.ChannelMask || duties is null || duties.Count < 2 || FanAutoRestorePending)
            return false;
        if (fromCustomScheduler && _manualFanOverride && !_manualFanOverrideFromCustom) return false;
        _fanHandback = null;
        if (!fromCustomScheduler) _fanControlGeneration++;
        int first = Math.Clamp(duties[0], 20, 100);
        int second = Math.Clamp(duties[1], 20, 100);
        _manualFanMask |= mask;
        _manualFanOverride = true;
        _manualFanOverrideFromCustom = fromCustomScheduler;
        // 0x68 writes both fans as one group; verify readback on direct overrides (scheduler
        // ticks rely on initial VerifyDuties and MaxFeedbackMisses to avoid blocking every second).
        if (DchuProtocol.TrySetData(DchuConstants.Commands.LegacyFanDuty,
                DchuIntegerFanCodec.BuildDutyPayload(first, second)) &&
            (fromCustomScheduler || WaitForIntegerFanDuty(first, second)))
            return true;
        AppEnvironment.Log($"Integer fan duty write failed or unverified target={first},{second}");
        bool restored = RestoreFirmwareFanAutoCore(invalidateScheduler: false);
        AppEnvironment.Log($"Integer fan partial override released={restored}");
        return false;
    }

    private static bool WaitForIntegerFanDuty(int first, int second)
    {
        int cpuTolerance = first == 100 ? 0 : 1;
        int gpuTolerance = second == 100 ? 0 : 1;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (attempt != 0) Thread.Sleep(attempt < 2 ? 120 : 200);
            if (!DchuIntegerFanCodec.TryReadDutyPercent(out int cpu, out int gpu)) continue;
            if (Math.Abs(cpu - first) <= cpuTolerance && Math.Abs(gpu - second) <= gpuTolerance) return true;
        }
        return false;
    }

    /// <summary>Returns the fan channels to firmware-automatic control (SetDCHU_Data 0x69 mask).</summary>
    public bool RestoreFirmwareFanAuto()
    {
        lock (_hardwareWriteGate) { return RestoreFirmwareFanAutoCore(); }
    }

    private bool RestoreFirmwareFanAutoCore(bool invalidateScheduler = true)
    {
        if (AppEnvironment.IsSafeMode) return true;
        if (_antiDustActive) StopAntiDustCore(restoreMode: false, forceClear: true);
        _softwareSession = null;
        _fanHandback = null;
        if (invalidateScheduler) _fanControlGeneration++;
        if (Capabilities.HasLegacyClevoWmi || Capabilities.HasLegacyClevoEc)
        {
            bool sent = Capabilities.HasLegacyClevoEc
                ? LegacyEc.TrySetFanMode(FanMode.Auto, Capabilities.FanChannelMask)
                : ((ClevoWmiService.HasMethod("SetFanAutoDuty") &&
                    ClevoWmiService.TrySetLegacyFanAutoDuty(_manualFanMask != 0 ? _manualFanMask : 0x0F)) ||
                   ClevoWmiService.TrySetLegacyFanMode(FanMode.Auto));
            if (sent)
            {
                Volatile.Write(ref _legacyFanMode, 0);
                _forcedFanMode = -1;
                _fullDutyUnverified = false;
                _manualFanMask = 0;
                _manualFanOverride = false;
                _manualFanOverrideFromCustom = false;
                SetRestorePending(false);
            }
            else
            {
                SetRestorePending(true);
                AppEnvironment.Log("Legacy fan automatic control restore failed: Auto rejected");
            }
            return sent;
        }
        if (Capabilities.HasLegacyDchuIntegerFan) return ReleaseIntegerFanAutoCore();
        int mask = _manualFanMask | FanLayout.ManualMask;
        return ReleaseFanMask(mask, payload => DchuProtocol.TrySetData(DchuConstants.Commands.ManualFanDuty, payload, payload.Length), Thread.Sleep);
    }

    // 0x69 only echoes the method id; require a fresh 0x63/0x64 readback as the release check.
    private bool ReleaseIntegerFanAutoCore()
    {
        byte[] payload = [0x0F, 0, 0, 0];
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (attempt != 0) Thread.Sleep(25 * attempt);
            if (!DchuProtocol.TrySetData(DchuConstants.Commands.ManualFanDuty, payload)) continue;
            if (!DchuIntegerFanCodec.TryReadTelemetry(out _, out _)) continue;
            _forcedFanMode = -1;
            _fullDutyUnverified = false;
            _manualFanMask = 0;
            _manualFanOverride = false;
            _manualFanOverrideFromCustom = false;
            SetRestorePending(false);
            return true;
        }
        _manualFanMask = DchuIntegerFanCodec.ChannelMask;
        SetRestorePending(true);
        AppEnvironment.Log("Integer fan automatic control restore failed; release pending");
        return false;
    }

    // Called under the hardware write gate. A later mode command cannot confirm a C1 release.
    internal bool ReleaseFanMask(int mask, Func<byte[], bool> release, Action<int> wait)
    {
        if (mask is <= 0 or > 15) return false;
        var payload = BitConverter.GetBytes(mask);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (attempt != 0) wait(25 * attempt);
            if (!release(payload)) continue;
            _forcedFanMode = -1;
            _fullDutyUnverified = false;
            _manualFanMask = 0;
            _manualFanOverride = false;
            _manualFanOverrideFromCustom = false;
            SetRestorePending(false);
            return true;
        }
        _manualFanMask = mask;
        SetRestorePending(true);
        AppEnvironment.Log($"Fan automatic control restore failed: 0x69 mask=0x{mask:X}, release pending");
        return false;
    }

    /// <summary>A late scheduler stop must never undo a newer Max/MaxQ manual fallback.</summary>
    public bool RestoreFirmwareFanAutoIfCustom()
    {
        if (AppEnvironment.IsSafeMode) return true;
        lock (_hardwareWriteGate)
        {
            if (_manualFanOverride && !_manualFanOverrideFromCustom) return true;
            if (!_manualFanOverrideFromCustom && !FanAutoRestorePending &&
                TryGetFanMode(out var mode) && mode != FanMode.Custom) return true;
            return RestoreFirmwareFanAutoCore();
        }
    }

    // ---------------------------------------------------------------------
    // One-shot fan dust-cleaning routine (DCHU 121/41, WMI 96 bit 7)
    // ---------------------------------------------------------------------
    private volatile bool _antiDustActive;
    private long _antiDustUntilMs;
    private FanMode? _antiDustPreviousMode;
    private Timer? _antiDustTimer;

    public bool AntiDustActive => _antiDustActive;
    public event EventHandler? AntiDustStateChanged;

    public bool StartAntiDust()
    {
        bool started;
        lock (_hardwareWriteGate) { started = StartAntiDustCore(); }
        if (started) AntiDustStateChanged?.Invoke(this, EventArgs.Empty);
        return started;
    }

    public bool StopAntiDust()
    {
        bool stopped;
        lock (_hardwareWriteGate) { stopped = StopAntiDustCore(restoreMode: true, forceClear: false); }
        if (stopped) AntiDustStateChanged?.Invoke(this, EventArgs.Empty);
        return stopped;
    }

    private bool StartAntiDustCore()
    {
        if (AppEnvironment.IsSafeMode)
        {
            _antiDustUntilMs = Environment.TickCount64 + TelemetryCadence.AntiDustDurationMs;
            _antiDustActive = true;
            _antiDustTimer?.Dispose();
            _antiDustTimer = new Timer(_ => OnAntiDustTimer(), null, TelemetryCadence.AntiDustDurationMs, Timeout.Infinite);
            return true;
        }
        if (!Capabilities.HasAntiDustFan || !Capabilities.HasDchu) return false;
        if (_antiDustActive) return true;
        FanMode? previous = TryGetFanMode(out var mode) && Enum.IsDefined(mode) ? mode : null;
        if (_manualFanOverride || FanAutoRestorePending)
        {
            if (!RestoreFirmwareFanAutoCore(invalidateScheduler: false))
            {
                AppEnvironment.Log("Fan anti-dust: could not release manual fan control");
                return false;
            }
        }
        if (!DchuProtocol.SetSubCommand(DchuConstants.Commands.FanControl, DchuConstants.SubCommands.AntiDust, 1))
        {
            AppEnvironment.Log("Fan anti-dust: firmware rejected 121/41 start");
            return false;
        }
        _antiDustPreviousMode = previous;
        _antiDustUntilMs = Environment.TickCount64 + TelemetryCadence.AntiDustDurationMs;
        _antiDustActive = true;
        _antiDustTimer?.Dispose();
        _antiDustTimer = new Timer(_ => OnAntiDustTimer(), null, TelemetryCadence.AntiDustDurationMs, Timeout.Infinite);
        AppEnvironment.Log($"Fan anti-dust started; previous fan mode={previous?.ToString() ?? "unknown"}");
        return true;
    }

    // Caller holds _hardwareWriteGate. forceClear lets the expiry path retire a routine
    // whose stop command failed, since the EC also ends the cycle on its own after ~60 s.
    private bool StopAntiDustCore(bool restoreMode, bool forceClear)
    {
        if (!_antiDustActive) return false;
        bool sent = AppEnvironment.IsSafeMode || DchuProtocol.SetSubCommand(DchuConstants.Commands.FanControl, DchuConstants.SubCommands.AntiDust, 0);
        if (!sent)
        {
            AppEnvironment.Log("Fan anti-dust: firmware rejected 121/41 stop");
            if (!forceClear) return false;
        }
        var previous = _antiDustPreviousMode;
        _antiDustActive = false;
        _antiDustUntilMs = 0;
        _antiDustPreviousMode = null;
        _antiDustTimer?.Dispose();
        _antiDustTimer = null;
        if (sent && restoreMode && !AppEnvironment.IsSafeMode && previous is { } fanMode)
        {
            // The EC leaves the fans at whatever duty the dust routine left behind;
            // re-request the prior policy so stopping really hands control back.
            var result = SetFanModeCore(fanMode, out _);
            AppEnvironment.Log($"Fan anti-dust stopped; restore {fanMode}: {result}");
        }
        return true;
    }

    private void OnAntiDustTimer()
    {
        bool stopped;
        lock (_hardwareWriteGate)
        {
            if (!_antiDustActive || Environment.TickCount64 < _antiDustUntilMs) return;
            stopped = StopAntiDustCore(restoreMode: true, forceClear: true);
        }
        if (stopped) AntiDustStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void StopAntiDustForDispose()
    {
        lock (_hardwareWriteGate)
        {
            if (!_antiDustActive)
            {
                _antiDustTimer?.Dispose();
                _antiDustTimer = null;
                return;
            }
            StopAntiDustCore(restoreMode: false, forceClear: true);
            _antiDustTimer?.Dispose();
            _antiDustTimer = null;
        }
    }

    public bool TryReadFanOffset(out int percent)
    {
        percent = 0;
        if (AppEnvironment.IsSafeMode) { percent = 0; return true; }
        if (!Capabilities.HasFanOffsetControl) return false;
        if (!DchuProtocol.TryReadApp(DchuConstants.Pages.Fan, DchuConstants.Fan.OffsetOffset, 1, out var data) || !SettingRanges.FanOffsetPercent.Contains(data[0])) return false;
        percent = data[0];
        return true;
    }

    /// <summary>Sets the CC fan speed offset (0..100 %) and stores it in the active power-mode slot.</summary>
    public bool SetFanOffset(int percent, PowerMode expectedPower)
    {
        lock (_hardwareWriteGate) { return SetFanOffsetCore(percent, expectedPower); }
    }

    private bool SetFanOffsetCore(int percent, PowerMode expectedPower)
    {
        percent = SettingRanges.FanOffsetPercent.Clamp(percent);
        if (AppEnvironment.IsSafeMode) return true;
        if (!Capabilities.HasFanOffsetControl || FanAutoRestorePending || !TryGetPowerMode(out var mode) ||
            mode != expectedPower || !TryReadLiveFanMode(out var fan) || fan != FanMode.Custom) return false;
        uint raw = (uint)FanRulesNative.PercentToRaw(percent);
        if (!DchuProtocol.SetSubCommand(DchuConstants.Commands.FanControl, DchuConstants.SubCommands.FanOffset, raw))
        {
            AppEnvironment.Log($"Fan offset {percent}% rejected by EC");
            return false;
        }
        bool ok = DchuProtocol.WriteAppByte(DchuConstants.Pages.Fan, DchuConstants.Fan.OffsetOffset, (byte)percent);
        int slot = FanRulesNative.SlotIndex((int)mode);
        if (ok) ok = DchuProtocol.WriteAppLinearByte(DchuConstants.Fan.OffsetSlotBase + slot, (byte)percent);
        return ok && TryReadFanOffset(out var verify) && verify == percent;
    }

    private bool TurboFanEnabled()
    {
        if (AppEnvironment.IsSafeMode) return _mockTurbo;
        return DchuProtocol.TryReadApp(DchuConstants.Pages.Fan, DchuConstants.Fan.TurboOffset, 1, out var turbo) && turbo[0] != 0;
    }

    public bool TryReadTurboFan(out bool enabled)
    {
        enabled = false;
        if (AppEnvironment.IsSafeMode) { enabled = _mockTurbo; return true; }
        if (!Capabilities.HasTurboFanSwitch) return false;
        if (!DchuProtocol.TryReadApp(DchuConstants.Pages.Fan, DchuConstants.Fan.TurboOffset, 1, out var data)) return false;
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
        if (!Capabilities.HasTurboFanSwitch || !TryGetPowerMode(out var power)) return false;
        if (enabled)
        {
            if (!TryGetFanMode(out var mode) || mode == FanMode.Custom)
            {
                AppEnvironment.Log("Turbo Fan rejected: fan mode unknown or Custom");
                return false;
            }
            if (TryReadNoiselessMode(out var noiseless) && noiseless)
            {
                AppEnvironment.Log("Turbo Fan rejected: Noiseless mode is active");
                return false;
            }
        }
        bool hadOld = DchuProtocol.TryReadApp(DchuConstants.Pages.Fan, DchuConstants.Fan.TurboOffset, 1, out var old);
        if (!DchuProtocol.WriteAppByte(4, 8, enabled ? (byte)1 : (byte)0))
        {
            AppEnvironment.Log("Turbo Fan save failed");
            return false;
        }
        // Re-apply the current power mode so FnKey-equivalent turbo bits are refreshed.
        bool ok = SetPowerMode(power);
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
        if (!DchuProtocol.TryReadApp(DchuConstants.Pages.Fan, DchuConstants.Fan.NoiselessOffset, 1, out var data)) return false;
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
        if ((FanLayout.ManualMask != 0 || _manualFanOverride || FanAutoRestorePending) &&
            !RestoreFirmwareFanAutoCore()) return false;
        var request = new byte[256];
        request[0] = 55;
        request[1] = enabled ? (byte)8 : (byte)0;
        if (!DchuProtocol.TryPackage(DchuConstants.Packages.NoiselessRequest, request, out _))
        {
            AppEnvironment.Log("Noiseless mode: package 55 rejected");
            return false;
        }
        if (!DchuProtocol.WriteAppByte(4, 9, enabled ? (byte)1 : (byte)0))
        {
            AppEnvironment.Log("Noiseless mode: AppSettings write failed");
            return false;
        }
        if (!DchuProtocol.WriteAppLinearByte(DchuConstants.Fan.ModeLinear, 0)) // fan mode = Auto
        {
            AppEnvironment.Log("Noiseless mode: fan mode reset failed");
            return false;
        }
        DchuProtocol.TryPackage(DchuConstants.Packages.NoiselessRestore, null, out _);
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
        TryGetFanStatus(out var status);
        return status;
    }

    private readonly object _fanStatusGate = new();
    private FanStatus? _fanStatusCached;
    private bool _fanStatusCachedResult;
    private bool _fanStatusCacheAllowWmi;
    private int _fanStatusCacheGeneration = -1;
    private long _fanStatusValidUntilMs;

    /// <summary>
    /// Distinguish transport/decode failures from a successful sample of stopped fans.
    /// Repeated readers within <see cref="TelemetryCadence.FanSampleMs"/> share one EC/WMI
    /// read; control and duty verification pass <paramref name="fresh"/> to bypass the cache.
    /// </summary>
    public bool TryGetFanStatus(out FanStatus status, bool allowWmi = true, bool fresh = false)
    {
        if (AppEnvironment.IsSafeMode)
        {
            status = new FanStatus
            {
                ReportedMask = FanLayout.ManualMask,
                HasRpm = true,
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
            return true;
        }
        long now = Environment.TickCount64;
        lock (_fanStatusGate)
        {
            int generation = FanControlGeneration;
            bool usable = !fresh && _fanStatusCachedResult && now < _fanStatusValidUntilMs &&
                          _fanStatusCacheGeneration == generation &&
                          (!allowWmi || _fanStatusCacheAllowWmi || _fanStatusCached is not null);
            if (usable && _fanStatusCached is { } cached)
            {
                status = cached.Clone();
                return true;
            }
            if (usable)
            {
                status = new FanStatus();
                return false;
            }
            FanStatus? sample = ReadFanStatusCore(generation, allowWmi, fresh);
            _fanStatusCached = sample;
            _fanStatusCachedResult = true;
            _fanStatusCacheAllowWmi = allowWmi;
            _fanStatusCacheGeneration = generation;
            _fanStatusValidUntilMs = now + (sample is null ? TelemetryCadence.FanFailureMs : TelemetryCadence.FanSampleMs);
            if (sample is null)
            {
                status = new FanStatus();
                return false;
            }
            status = sample.Clone();
            return true;
        }
    }

    private FanStatus? ReadFanStatusCore(int generation, bool allowWmi, bool fresh)
    {
        int reportedMask = FanLayout.ManualMask;
        bool hasRpm = true;
        static double? Temp(int value) => value < 0 ? null : value;
        if (CoreServiceClient.IsActive)
        {
            // The core service owns package 12 sampling, validation, decoding and its short
            // deduplication cache; the UI only wraps the sample for its generation tracking.
            if (CoreServiceClient.TryGetFanSample(fresh, out var core))
            {
                if (Capabilities.HasLegacyDchuIntegerFan && (core.Fan1Rpm > 0 || core.Fan2Rpm > 0))
                    _integerFanRpmSeen = true;
                return new FanStatus
                {
                    Generation = generation,
                    FromDchu = true,
                    ReportedMask = reportedMask,
                    HasRpm = !Capabilities.HasLegacyDchuIntegerFan || _integerFanRpmSeen,
                    Fan1Rpm = core.Fan1Rpm,
                    Fan2Rpm = core.Fan2Rpm,
                    Fan3Rpm = core.Fan3Rpm,
                    Fan4Rpm = core.Fan4Rpm,
                    Fan1Duty = core.Fan1Duty,
                    Fan2Duty = core.Fan2Duty,
                    Fan3Duty = core.Fan3Duty,
                    Fan4Duty = core.Fan4Duty,
                    CpuTemperatureC = Temp(core.CpuTempC),
                    GpuTemperatureC = Temp(core.GpuTempC),
                    Gpu2TemperatureC = Temp(core.Gpu2TempC),
                    SysTemperatureC = Temp(core.SysTempC),
                };
            }
        }
        byte[] b = [];
        bool fromDchu = false;
        if (!CoreServiceClient.IsActive && !Capabilities.HasLegacyDchuIntegerFan)
            fromDchu = DchuProtocol.TryGetBuffer(12, out b);
        if (!fromDchu)
        {
            if (Capabilities.HasLegacyDchuIntegerFan &&
                DchuIntegerFanCodec.TryReadTelemetry(out b, out reportedMask, out hasRpm))
            {
                if (hasRpm) _integerFanRpmSeen = true;
                hasRpm = _integerFanRpmSeen;
                fromDchu = true;
            }
            else if (allowWmi && Capabilities.HasClevoWmi &&
                ClevoWmiService.TryReadFanTelemetry(out b, out reportedMask, out hasRpm))
            {
            }
            else if (Capabilities.HasLegacyClevoEc && Capabilities.HasFanControl &&
                     LegacyEc.TryReadFanTelemetry(out b, out _))
            {
                reportedMask = FanLayout.ManualMask;
                hasRpm = true;
            }
            else
            {
                return null;
            }
        }
        if (!FanTelemetryNative.TryDecodeFanStatus(b, out var t)) return null;
        return new FanStatus
        {
            Generation = generation,
            FromDchu = fromDchu,
            ReportedMask = reportedMask,
            HasRpm = hasRpm,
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

    private readonly object _pchTempGate = new();
    private bool _pchTempCachedResult;
    private bool _pchTempCachedAvailable;
    private double _pchTempCached;
    private string _pchSourceCached = string.Empty;
    private long _pchTempValidUntilMs;

    /// <summary>Returns PCH temperature from PawnIO (thermal PCI/PMT); never substitutes the EC SYS sensor.</summary>
    public bool TryReadPchTemperature(out double temperatureC, out string source)
    {
        if (AppEnvironment.IsSafeMode)
        {
            temperatureC = 45;
            source = "Safe mode";
            return true;
        }
        temperatureC = 0;
        source = string.Empty;
        long now = Environment.TickCount64;
        lock (_pchTempGate)
        {
            if (_pchTempCachedResult && now < _pchTempValidUntilMs)
            {
                temperatureC = _pchTempCached;
                source = _pchSourceCached;
                return _pchTempCachedAvailable;
            }
            bool ok = CpuIdentity.IsIntel && Pch.TryRead(out temperatureC, out source);
            if (!ok && CpuIdentity.IsIntel) ok = PmtPch.TryRead(out temperatureC, out source);
            if (!ok)
            {
                temperatureC = 0;
                source = string.Empty;
            }
            _pchTempCachedResult = true;
            _pchTempCachedAvailable = ok;
            _pchTempCached = temperatureC;
            _pchSourceCached = source;
            _pchTempValidUntilMs = now + TelemetryCadence.PchMs;
            return ok;
        }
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
            long now = Environment.TickCount64;
            if (_memoryTempCheckedMs != 0 && now - _memoryTempCheckedMs < TelemetryCadence.MemorySpdMs)
            {
                if (_memoryTempListCached is { Count: > 0 })
                {
                    readings = new List<MemoryTemperatureReading>(_memoryTempListCached);
                    return true;
                }
                return false;
            }
            _memoryTempCheckedMs = now;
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

    private readonly object _cpuTempGate = new();
    private bool _cpuTempCachedResult;
    private bool _cpuTempCachedAvailable;
    private double _cpuTempCached;
    private long _cpuTempValidUntilMs;

    /// <summary>
    /// Reads CPU temperature through PawnIO IntelMSR/AMDFamily17, then the EC telemetry
    /// package (shared fan sample), then the ACPI thermal zone. Same-tick callers share the
    /// cached reading for <see cref="TelemetryCadence.CpuFastMs"/>.
    /// </summary>
    public bool TryReadCpuTemperature(out double temperatureC)
    {
        if (AppEnvironment.IsSafeMode) { temperatureC = 54; return true; }
        long now = Environment.TickCount64;
        lock (_cpuTempGate)
        {
            if (_cpuTempCachedResult && now < _cpuTempValidUntilMs)
            {
                temperatureC = _cpuTempCached;
                return _cpuTempCachedAvailable;
            }
            bool ok = ReadCpuTemperatureCore(out temperatureC);
            _cpuTempCachedResult = true;
            _cpuTempCachedAvailable = ok;
            _cpuTempCached = temperatureC;
            _cpuTempValidUntilMs = now + (ok ? TelemetryCadence.CpuFastMs : TelemetryCadence.FanFailureMs);
            return ok;
        }
    }

    private bool ReadCpuTemperatureCore(out double temperatureC)
    {
        temperatureC = 0;
        if (CoreServiceClient.IsActive)
        {
            // The core service owns the PawnIO thermal modules, caching and decoding.
            bool directSupported = CpuIdentity.IsIntel || CpuIdentity.SupportsAmdFamily17Module;
            if (directSupported &&
                CoreServiceClient.TryGetCpuTemperature((int)CpuIdentity.Vendor, CpuIdentity.Name, out temperatureC,
                    directSupported))
                return true;
        }
        else if (!CoreServiceClient.EverActive)
        {
            if (CpuIdentity.IsIntel && Msr.TryReadCpuTemperature(out temperatureC)) return true;
            if (CpuIdentity.IsAmd && AmdCpu.TryReadCpuTemperature(out temperatureC)) return true;
        }
        // Reuse the shared fan telemetry sample (EC package 12 or legacy equivalents) before
        // falling back to the slower ACPI thermal-zone WMI query.
        if ((Capabilities.HasFanControl || Capabilities.HasDchu || Capabilities.HasLegacyClevoWmi ||
             Capabilities.HasLegacyClevoEc) &&
            TryGetFanStatus(out var fan) && fan.CpuTemperatureC is { } ec)
        {
            temperatureC = ec;
            return true;
        }
        if (Capabilities.HasLegacyClevoEc && LegacyEc.TryReadCpuTemperature(out var legacyEcTemp))
        {
            temperatureC = legacyEcTemp;
            return true;
        }
        var tz = Os.GetThermalZoneTemperatureC();
        if (tz.HasValue && tz.Value is > 5 and < 115)
        {
            temperatureC = tz.Value;
            return true;
        }
        return false;
    }

    private readonly object _cpuCoreTempGate = new();
    private double[]? _cpuCoreTempCached;
    private bool _cpuCoreTempCachedResult;
    private long _cpuCoreTempValidUntilMs;

    /// <summary>Reads per-physical-core CPU temperatures from Intel thermal MSRs; NaN marks N/A cores.</summary>
    public bool TryReadCpuCoreTemperatures(out double[] temperatures)
    {
        temperatures = [];
        if (AppEnvironment.IsSafeMode)
        {
            temperatures = [52, 54, 53, 55, 51, 56, 58, 54];
            return true;
        }
        long now = Environment.TickCount64;
        lock (_cpuCoreTempGate)
        {
            if (_cpuCoreTempCachedResult && now < _cpuCoreTempValidUntilMs)
            {
                temperatures = _cpuCoreTempCached is { } cached ? (double[])cached.Clone() : [];
                return _cpuCoreTempCached is not null;
            }
            bool ok = CpuIdentity.IsIntel && Msr.TryReadCpuCoreTemperatures(out temperatures);
            _cpuCoreTempCachedResult = true;
            _cpuCoreTempCached = ok ? (double[])temperatures.Clone() : null;
            _cpuCoreTempValidUntilMs = now + (ok ? TelemetryCadence.CpuFastMs : TelemetryCadence.FanFailureMs);
            return ok;
        }
    }

    private readonly object _cpuVoltageGate = new();
    private bool _cpuVoltageCachedResult;
    private bool _cpuVoltageCachedAvailable;
    private double _cpuVoltageCached;
    private long _cpuVoltageValidUntilMs;

    /// <summary>
    /// Reads CPU core voltage: Intel IA32_PERF_STATUS through IntelMSR, or AMD SVI2 TFN through
    /// the read-only AMDFamily17 module.
    /// </summary>
    public bool TryReadCpuVoltage(out double volts)
    {
        if (AppEnvironment.IsSafeMode) { volts = 1.235; return true; }
        long now = Environment.TickCount64;
        lock (_cpuVoltageGate)
        {
            if (_cpuVoltageCachedResult && now < _cpuVoltageValidUntilMs)
            {
                volts = _cpuVoltageCached;
                return _cpuVoltageCachedAvailable;
            }
            bool ok = false;
            volts = 0;
            if (CpuIdentity.IsIntel) ok = Msr.TryReadCpuVoltage(out volts);
            else if (CpuIdentity.IsAmd) ok = AmdCpu.TryReadCpuVoltage(out volts);
            if (!ok) volts = 0;
            _cpuVoltageCachedResult = true;
            _cpuVoltageCachedAvailable = ok;
            _cpuVoltageCached = volts;
            _cpuVoltageValidUntilMs = now + (ok ? TelemetryCadence.CpuFastMs : TelemetryCadence.FanFailureMs);
            return ok;
        }
    }

    private readonly object _cpuPowerGate = new();
    private CpuRapPowerSample _cpuPowerCached;
    private bool _cpuPowerCachedResult;
    private bool _cpuPowerCachedAvailable;
    private long _cpuPowerValidUntilMs;

    /// <summary>
    /// Reads CPU package power: Intel RAPL through IntelMSR, or the AMD package energy status
    /// MSR through the read-only AMDFamily17 module.
    /// </summary>
    public bool TryReadCpuPower(out double watts)
    {
        watts = 0;
        if (AppEnvironment.IsSafeMode) { watts = 42; return true; }
        if (!TryReadCpuPowerDomains(out var sample) || sample.PackageW is not double package) return false;
        watts = package;
        return true;
    }

    /// <summary>
    /// Reads the CPU package power and any available RAPL domain channels in one sample.
    /// Telemetry and tray callers in the same tick share one RAPL read.
    /// </summary>
    public bool TryReadCpuPowerDomains(out CpuRapPowerSample sample)
    {
        sample = default;
        if (AppEnvironment.IsSafeMode)
        {
            sample = new CpuRapPowerSample(42, 32.4, 4.8, 2.4);
            return true;
        }
        long now = Environment.TickCount64;
        lock (_cpuPowerGate)
        {
            if (_cpuPowerCachedResult && now < _cpuPowerValidUntilMs)
            {
                sample = _cpuPowerCached;
                return _cpuPowerCachedAvailable;
            }
            bool ok = false;
            if (CpuIdentity.IsIntel) ok = Msr.TryReadPowerDomains(out sample);
            else if (CpuIdentity.IsAmd && AmdCpu.TryReadCpuPower(out var watts))
            {
                sample = new CpuRapPowerSample(watts, null, null, null);
                ok = true;
            }
            _cpuPowerCachedResult = true;
            _cpuPowerCachedAvailable = ok;
            _cpuPowerCached = sample;
            _cpuPowerValidUntilMs = now + (ok ? TelemetryCadence.CpuFastMs : TelemetryCadence.FanFailureMs);
            return ok;
        }
    }

    /// <summary>Reads only confirmed curve slots. An unconfirmed protocol never triggers table I/O.</summary>
    public Dictionary<int, FanCurve>? ReadFanCurves()
    {
        lock (_hardwareWriteGate)
        {
            var layout = FanLayout;
            if (layout.IsIncomplete || layout.FirmwareMask == 0) return null;
            var curves = new Dictionary<int, FanCurve>();
            if (AppEnvironment.IsSafeMode)
            {
                foreach (int slot in FanLayout.Slots(layout.FirmwareMask))
                    curves[slot] = layout.IsLegacy ? new FanCurve(FanCurve.CreateLegacyDefaultPoints()) : new FanCurve();
            }
            else if (layout.IsLegacy)
            {
                if (!TryReadLegacyTable(out var table)) return null;
                foreach (int slot in FanLayout.Slots(layout.FirmwareMask))
                    if (table.Present[slot] && table.Curve(slot).NormalizeLegacy() is { } curve) curves[slot] = curve;
            }
            else if (DchuPackageFanCodec.TryReadCurves(layout.FirmwareMask, out var modern))
            {
                foreach (var pair in modern) curves[pair.Key] = pair.Value;
            }
            return curves.Count == 0 ? null : curves;
        }
    }


    /// <summary>Returns the curves actually accepted, including EC-owned legacy endpoints.</summary>
    public bool TryWriteFanCurves(IReadOnlyDictionary<int, FanCurve> curves,
        out Dictionary<int, FanCurve> applied, PowerMode? expectedPower = null)
    {
        lock (_hardwareWriteGate)
        {
            applied = [];
            var layout = FanLayout;
            if (FanAutoRestorePending || (_manualFanOverride && !_manualFanOverrideFromCustom) ||
                layout.IsIncomplete || layout.FirmwareMask == 0 || curves is null || curves.Count == 0 ||
                !TryReadLiveFanMode(out var mode) || mode != FanMode.Custom) return false;
            if (expectedPower.HasValue && (!TryGetPowerMode(out var actual) || actual != expectedPower)) return false;
            var selected = new Dictionary<int, FanCurve>();
            foreach (int slot in FanLayout.Slots(layout.FirmwareMask))
                if (curves.TryGetValue(slot, out var curve) && curve is not null) selected.Add(slot, curve);
            if (selected.Count == 0) return false;
            if (layout.IsLegacy)
            {
                if (!AppEnvironment.IsSafeMode && !WriteLegacyFanCurvesCore(selected)) return false;
            }
            else
            {
                if (!TryGetPowerMode(out var power) || (expectedPower.HasValue && expectedPower != power)) return false;
                foreach (int slot in selected.Keys)
                {
                    if (selected[slot].Points is not { Count: FanCurve.PointCount }) return false;
                    selected[slot] = selected[slot].Normalized();
                }
                if (!AppEnvironment.IsSafeMode && !DchuPackageFanCodec.WriteCurves(selected, power.ToHardware())) return false;
            }
            applied = selected;
            return true;
        }
    }

    private bool TryReadLegacyTable(out LegacyFanNative.DecodedCurves table)
    {
        if (Capabilities.HasDchu) return DchuClassicFanCodec.TryReadTable(out table);
        if (Capabilities.HasLegacyClevoWmi) return LegacyWmiFanCodec.TryReadTable(out table);
        table = null!;
        return false;
    }

    /// <summary>Command 14 replaces the whole set. Edit T2/D2/T3/D3 only, using live command 13 endpoints.</summary>
    private bool WriteLegacyFanCurvesCore(Dictionary<int, FanCurve> curves)
    {
        if (Capabilities.HasDchu) return DchuClassicFanCodec.WriteCurves(curves);
        if (Capabilities.HasLegacyClevoWmi) return LegacyWmiFanCodec.WriteCurves(curves);
        return false;
    }
}
