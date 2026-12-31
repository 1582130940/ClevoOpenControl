// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Safe wrapper around InsydeDCHU.dll. The app loads its own bundled package-capable copy
/// (with SetDCHU_DataEx) and validates the required exports before use; the older copy
/// installed by the AcpiBridge1 driver package belongs to CCDCHUService and is never loaded.
/// Native read/write calls receive a 4096-byte scratch container: the vendor DLL copies the
/// first payload byte after the 256-byte packet (the 1025-byte SetDCHU_DataEx layout) and
/// community references observed some builds writing their full internal block beyond the
/// caller's 256-byte buffer. The packet copy still only trusts bytes 0..256.
/// Every call is fenced: command/sub-command allow-lists, payload size and range checks,
/// duplicate suppression, and sliding-window read/write rate limits run before the DLL call.
/// </summary>
public static partial class DchuProtocol
{
    private const int AppSettingsCapacity = 4096;
    private const int PacketSize = 256;
    private const int DriverScratchSize = 4096;

    private static readonly byte[] CapabilityRequestPrefix = [8];

    // ---------------------------------------------------------------------
    // Compatibility read helpers
    // ---------------------------------------------------------------------
    public static bool TryGetBuffer(int cmd, out byte[] buffer)
    {
        buffer = new byte[PacketSize];
        if (!DchuProtocolRulesNative.IsAllowedGetBuffer(cmd))
        {
            AppEnvironment.Log($"EC fence: GetDCHU_Data_Buffer({cmd}) is not an allowed read command");
            return false;
        }
        if (AppEnvironment.IsSafeMode || !EnsureLoaded() || _getBuffer is null) return false;
        try
        {
            lock (LoadGate)
            {
                if (cmd == DchuConstants.Packages.FanTelemetry && FanSample.TryCopy(Environment.TickCount64, buffer)) return true;
                if (!AllowCommandReadLocked()) return false;
                int status = _getBuffer(cmd, Scratch.Reset());
                if (status != cmd || !Scratch.CopyPacket(buffer)) return false;
                if (cmd == DchuConstants.Packages.FanTelemetry) FanSample.Store(Environment.TickCount64, buffer);
                return true;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"GetDCHU_Data_Buffer({cmd}) unavailable", ex);
            return false;
        }
    }

    /// <summary>
    /// Performs the vendor keyboard/capability page warm-up read (GetDCHU_Data_Integer(70))
    /// that Control Center's BaseKB::GetWmi13 issues before GetDCHU_Data_Buffer(13). The
    /// return value is intentionally ignored. Read-only and fenced like every other read.
    /// </summary>
    public static bool TryPrimeRead()
    {
        if (AppEnvironment.IsSafeMode || !EnsureLoaded() || _getInteger is null) return false;
        try
        {
            lock (LoadGate)
            {
                if (!AllowCommandReadLocked()) return false;
                int value = 0;
                _getInteger(DchuConstants.Commands.PrimeRead, ref value);
                return true;
            }
        }
        catch { return false; }
    }

    public static bool TryGetInteger(int cmd, out int value)
    {
        value = 0;
        if (!DchuProtocolRulesNative.IsAllowedGetInteger(cmd))
        {
            AppEnvironment.Log($"EC fence: GetDCHU_Data_Integer({cmd}) is not an allowed read command");
            return false;
        }
        if (AppEnvironment.IsSafeMode || !EnsureLoaded() || _getInteger is null) return false;
        try
        {
            lock (LoadGate)
            {
                if (!AllowCommandReadLocked()) return false;
                if (cmd is DchuConstants.Commands.PrimeRead or DchuConstants.Commands.LegacyFanInfoCpu or
                    DchuConstants.Commands.LegacyFanInfoGpu or DchuConstants.Commands.LegacyFanRpm)
                {
                    // GetAP (0x46), legacy integer fan info (0x63/0x64) and legacy RPM (0x70) return
                    // the value in the scratch integer; several DLL builds also echo 0 as status.
                    int raw = 0;
                    int rawStatus = _getInteger(cmd, ref raw);
                    if (rawStatus == 0 && raw == 0) return false;
                    value = raw;
                    return true;
                }
                if (cmd == DchuConstants.Commands.CameraState)
                {
                    // Direct AcpiBridge IOCTL echoes cmd (6) on success so 0 (off) is unambiguous.
                    // Legacy InsydeDCHU.dll echoes value (0 on both off and error), so only 1/2 are
                    // unambiguous when coming from the DLL; 0 falls back to AppSettings.
                    int raw = int.MinValue;
                    int rawStatus = _getInteger(cmd, ref raw);
                    if (raw is not (0 or 1 or 2)) return false;
                    if (rawStatus == cmd || (rawStatus > 0 && rawStatus == raw))
                    {
                        value = raw;
                        return true;
                    }
                    return false;
                }
                int result = cmd is DchuConstants.Commands.WhiteKeyboardBrightness or DchuConstants.Commands.ChargeLegacy ? int.MinValue : value;
                int status = _getInteger(cmd, ref result);
                if (cmd == DchuConstants.Commands.WhiteKeyboardBrightness)
                {
                    if (!ValidWhiteReading(status, result)) return false;
                    value = result;
                    return true;
                }
                if (cmd == DchuConstants.Commands.ChargeLegacy)
                {
                    // Legacy charge read (Control Center 3.x): some DLL builds return the packed
                    // data value as status while older builds echo the command ID and fill result.
                    if (status <= 0 || result == int.MinValue) return false;
                    if (status != cmd && status != result) return false;
                    value = result;
                    return true;
                }
                // Verified contract: GetDCHU_Data_Integer echoes the payload; 0 means failure.
                if (status == 0 || result == int.MinValue || status != result) return false;
                value = result;
                return true;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"GetDCHU_Data_Integer({cmd}) unavailable", ex);
            return false;
        }
    }

    public static bool TryReadApp(int package, int subCommand, int length, out byte[] data)
    {
        data = [];
        if (!ValidateAppRange(package, subCommand, length))
        {
            AppEnvironment.Log($"EC fence: ReadAppSettings({package},{subCommand},{length}) out of range");
            return false;
        }
        data = new byte[length];
        if (AppEnvironment.IsSafeMode || !EnsureLoaded() || _readSettings is null) return false;
        try
        {
            lock (LoadGate)
            {
                if (!AllowCommandReadLocked()) return false;
                if (_readSettings(package, subCommand, length, Scratch.Reset()) != AppSettingsCapacity) return false;
                Scratch.CopyPrefix(data);
                return true;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"ReadAppSettings({package},{subCommand}) unavailable", ex);
            return false;
        }
    }

    public static bool TryWriteApp(int package, int subCommand, byte[] payload)
    {
        if (payload is null || !ValidateAppRange(package, subCommand, payload.Length))
        {
            AppEnvironment.Log($"EC fence: WriteAppSettings({package},{subCommand}) out of range");
            return false;
        }
        if (AppEnvironment.IsSafeMode || !EnsureLoaded() || _writeSettings is null) return false;
        try
        {
            lock (LoadGate)
            {
                if (!AllowAppWriteLocked()) return false;
                long now = Environment.TickCount64;
                var key = (package, subCommand);
                if (RecentAppWrites.TryGetValue(key, out var last) &&
                    now - last.Tick < 50 && last.Data.AsSpan().SequenceEqual(payload))
                    return true;
                // A failed call may have partially changed firmware. Never deduplicate a rollback.
                InvalidateSamplesLocked();
                int status = _writeSettings(package, subCommand, payload.Length, payload);
                if (status == 1)
                {
                    RecentAppWrites[key] = (payload.ToArray(), now);
                }
                return status == 1;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"WriteAppSettings({package},{subCommand}) failed", ex);
            return false;
        }
    }

    public static bool TrySetData(int cmd, byte[]? payload) => TrySetData(cmd, payload, payload?.Length ?? 0);

    public static bool TrySetData(int cmd, byte[]? payload, int length)
    {
        if (payload is null || !ValidateSetData(cmd, payload, length))
        {
            AppEnvironment.Log($"EC fence: SetDCHU_Data({cmd}, len={length}) rejected by command/payload validation");
            return false;
        }
        if (AppEnvironment.IsSafeMode || !EnsureLoaded() || _setData is null) return false;
        try
        {
            lock (LoadGate)
            {
                if (!AllowCommandWriteLocked()) return false;
                string key = cmd switch
                {
                    4 => $"pk04:{payload[1]}",
                    14 => "fan14",
                    103 => $"kb103:{payload[3]:X2}",
                    118 => $"sys118:{payload[3]}",
                    121 => $"sys121:{payload[3]}",
                    39 => "kbWhite",
                    70 => "events",
                    79 => "energy79",
                    34 => "cmd34",
                    0x68 => "fan68",
                    0x69 => "cmd69",
                    _ => $"cmd{cmd}",
                };
                int duplicateWindow = cmd switch
                {
                    4 => 80,
                    14 => 150,
                    103 => 15,
                    118 => 120,
                    121 => 40,
                    39 => 50,
                    70 => 100,
                    79 => 80,
                    34 => 100,
                    0x68 => 80,
                    0x69 => 60,
                    _ => 50,
                };
                uint hash = HashPayload(cmd, payload, length);
                if (IsDuplicateMutationLocked(key, hash, duplicateWindow)) return true;
                InvalidateSamplesLocked();
                int status = _setData(cmd, payload, length);
                // 0 = transport failure; negative/Ones rejected (EC unavailable can return 0xFFFFFFFF).
                if (status > 0)
                {
                    RecordMutationLocked(key, hash);
                    return true;
                }
                return false;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"SetDCHU_Data({cmd}) failed", ex);
            return false;
        }
    }

    /// <summary>
    /// Clevo package command channel (SetDCHU_DataEx command 4). <paramref name="subCommand"/>
    /// is written into payload byte 0, matching CC's SetWMIPackageEx layout. Output is
    /// validated against the 4096-byte scratch container so an unfilled output is rejected.
    /// </summary>
    public static bool TryPackage(int subCommand, byte[]? input, out byte[] output)
    {
        output = new byte[PacketSize];
        if (!ValidatePackageInput(subCommand, input))
        {
            AppEnvironment.Log($"EC fence: package {subCommand} rejected by command/payload validation");
            return false;
        }
        if (AppEnvironment.IsSafeMode || !EnsureLoaded() || _setDataEx is null) return false;
        try
        {
            var inBuf = new byte[PacketSize];
            if (input is not null)
                Array.Copy(input, inBuf, Math.Min(input.Length, inBuf.Length));
            inBuf[0] = (byte)subCommand;
            lock (LoadGate)
            {
                uint packageHash = 0;
                string packageKey = string.Empty;
                if (IsMutatingPackage(subCommand))
                {
                    if (!AllowCommandWriteLocked()) return false;
                    packageKey = $"pkg:{subCommand}";
                    packageHash = HashPayload(subCommand, inBuf, PacketSize);
                    if (IsDuplicateMutationLocked(packageKey, packageHash, PackageDuplicateWindow(subCommand)))
                    {
                        if (RecentPackageOutputs.TryGetValue(packageKey, out var cached) && cached.Length == PacketSize)
                            Array.Copy(cached, output, PacketSize);
                        return true;
                    }
                    InvalidateSamplesLocked();
                }
                else if (!AllowCommandReadLocked())
                {
                    return false;
                }
                if (_setDataEx(4, inBuf, PacketSize, Scratch.Reset()) != 4 || !Scratch.CopyPacket(output)) return false;
                if (IsMutatingPackage(subCommand))
                {
                    RecordMutationLocked(packageKey, packageHash);
                    RecentPackageOutputs[packageKey] = output.ToArray();
                }
                return true;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log($"SetDCHU_DataEx(4,{subCommand}) failed", ex);
            return false;
        }
    }

    /// <summary>
    /// Sends an already-built 256-byte packet through SetDCHU_DataEx(4, ...) without
    /// overwriting byte 0. FnKey's EC version query uses [1, batch, 0, 0, 0, 0, 222];
    /// its response is returned in bytes 1..5 (byte 0 is the transport status).
    /// </summary>
    public static bool TryPackageRaw(byte[] payload, out byte[] output)
    {
        output = new byte[PacketSize];
        if (!IsEcVersionRequest(payload))
        {
            AppEnvironment.Log("EC fence: raw package request is not the allowed EC version query");
            return false;
        }
        if (AppEnvironment.IsSafeMode || !EnsureLoaded() || _setDataEx is null) return false;
        try
        {
            var inBuf = new byte[PacketSize];
            Array.Copy(payload, inBuf, Math.Min(payload.Length, inBuf.Length));
            lock (LoadGate)
            {
                if (!AllowCommandReadLocked()) return false;
                if (_setDataEx(4, inBuf, PacketSize, Scratch.Reset()) != 4 || !Scratch.CopyPacket(output)) return false;
                return true;
            }
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("SetDCHU_DataEx(4, raw packet) failed", ex);
            return false;
        }
    }

    /// <summary>
    /// Reads the EC firmware version string exactly like FnKey does: three package 222 packets
    /// with payload [1, batch, 0, 0, 0, 0, 222] return five ASCII bytes each, prefixed with "1.".
    /// </summary>
    public static bool TryReadEcVersion(out string version)
    {
        version = string.Empty;
        if (AppEnvironment.IsSafeMode)
        {
            version = "1.00.00";
            return true;
        }
        try
        {
            var bytes = new byte[24];
            // Keep the three version fragments contiguous so an interleaved fan/lighting write
            // cannot change the EC package state between batches.
            lock (LoadGate)
            {
                for (int batch = 1; batch <= 3; batch++)
                {
                    var payload = new byte[256];
                    payload[0] = 1;
                    payload[1] = (byte)batch;
                    payload[6] = 222;
                    if (!TryPackageRaw(payload, out var response)) return false;
                    for (int i = 0; i < 5; i++) bytes[(batch - 1) * 5 + i] = response[1 + i];
                }
            }
            string text = System.Text.Encoding.ASCII.GetString(bytes).Split('$')[0].Trim('\0', ' ');
            if (text.Length == 0 || text.Any(c => c < 0x20 || c > 0x7E)) return false;
            version = "1." + text;
            return true;
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("EC version read failed", ex);
            return false;
        }
    }

    /// <summary>
    /// Reads firmware Fn-lock support/state (package subcommand 24). Response byte 0 is
    /// 1 when Fn Lock is enabled, 2 when disabled, anything else means unsupported.
    /// </summary>
    public static bool TryReadFnLock(out bool supported, out bool locked)
    {
        supported = false;
        locked = false;
        if (AppEnvironment.IsSafeMode)
        {
            supported = true;
            locked = false;
            return true;
        }
        if (!TryPackage(DchuConstants.Packages.KeyboardSettingsRead, null, out var response)) return false;
        if (response[0] is not (1 or 2)) return false;
        supported = true;
        locked = response[0] == 1;
        return true;
    }

    /// <summary>
    /// Live BIOS capability packet via SetDCHU_DataEx(4) with request byte 0 = 8.
    /// Matches upstream behavior: never trust the stale page-7 AppSettings cache.
    /// </summary>
    public static bool TryGetCapabilities(out byte[] capabilityPacket)
    {
        capabilityPacket = new byte[PacketSize];
        if (!TryPackage(8, CapabilityRequestPrefix, out var packet)) return false;
        if (!IsValidCapabilityPacket(packet)) return false;
        capabilityPacket = packet;
        return true;
    }

    /// <summary>
    /// Compatibility fallback: reads the cached AppSettings page 7 capability block used by
    /// Control Center 3.x FanSpeedSetting when the live package 8 query is unavailable.
    /// </summary>
    public static bool TryGetCachedCapabilities(out byte[] capabilityPacket)
    {
        capabilityPacket = new byte[PacketSize];
        if (!TryReadApp(7, 0, PacketSize, out var cached)) return false;
        if (!IsValidCapabilityPacket(cached)) return false;
        capabilityPacket = cached;
        return true;
    }

    private static bool IsValidCapabilityPacket(byte[] packet)
    {
        if (packet.Length < PacketSize || packet.All(b => b == 0)) return false;
        // Known versions: 0.0 (legacy) or 1.0 (extended); other headers are rejected.
        return (packet[0] == 0 && packet[1] == 0) || (packet[0] == 1 && packet[1] == 0);
    }

    internal static bool ValidWhiteReading(int status, int value) =>
        value is >= 0 and <= 5 && (status == 61 || (status > 0 && status == value));

    // The vendor API is synchronous. Keep one pinned 4 KiB block behind LoadGate, never
    // exposing it to a caller, even for the mirrored packet byte at offset 256.
    private static readonly OutputScratch Scratch = new();
    private static readonly FanSampleCache FanSample = new();

    internal sealed class OutputScratch
    {
        private readonly byte[] _bytes = GC.AllocateUninitializedArray<byte>(DriverScratchSize, pinned: true);

        internal IntPtr Reset()
        {
            _bytes.AsSpan().Fill(0xA5);
            _bytes[PacketSize] = 0x5A;
            return Marshal.UnsafeAddrOfPinnedArrayElement(_bytes, 0);
        }

        internal bool CopyPacket(byte[] packet)
        {
            if (_bytes[0] != _bytes[PacketSize] || packet.Length != PacketSize) return false;
            CopyPrefix(packet);
            return true;
        }

        internal void CopyPrefix(byte[] target) => _bytes.AsSpan(0, target.Length).CopyTo(target);
    }

    internal sealed class FanSampleCache
    {
        private readonly byte[] _sample = new byte[PacketSize];
        private long? _tick;

        internal void Store(long tick, byte[] packet)
        {
            packet.CopyTo(_sample, 0);
            _tick = tick;
        }

        internal bool TryCopy(long tick, byte[] target)
        {
            if (_tick is not long at || tick - at is < 0 or >= 75) return false;
            _sample.CopyTo(target, 0);
            return true;
        }

        internal void Clear() => _tick = null;
    }

    internal static void InvalidateSamples()
    {
        lock (LoadGate) InvalidateSamplesLocked();
    }

    private static void InvalidateSamplesLocked()
    {
        FanSample.Clear();
        RecentAppWrites.Clear();
        RecentPackageOutputs.Clear();
        RecentMutations.Clear();
    }

    // Helpers for fixed-size writes.
    public static bool WriteAppByte(int package, int subCommand, byte value)
    {
        byte[] data = [value];
        return TryWriteApp(package, subCommand, data);
    }

    public static bool WriteAppBytes(int package, int subCommand, params byte[] value) =>
        TryWriteApp(package, subCommand, value);

    // CC 4.0 refers to many Application Settings by a 16-bit linear address (package = addr / 256, sub = addr % 256).
    // TryReadApp/TryWriteApp already reject page/offset bounds and page crossings, which is
    // the same rule as a linear range check; no second native validation call is needed.
    public static bool TryReadAppLinear(int address, int length, out byte[] data) =>
        TryReadApp(address / PacketSize, address % PacketSize, length, out data);

    public static bool TryWriteAppLinear(int address, byte[] payload) =>
        TryWriteApp(address / PacketSize, address % PacketSize, payload);

    public static bool WriteAppLinearByte(int address, byte value)
    {
        byte[] data = [value];
        return TryWriteAppLinear(address, data);
    }

    public static bool WriteAppLinearBytes(int address, params byte[] value) =>
        TryWriteAppLinear(address, value);

    public static bool SetSubCommand(int cmd, int subCommand, uint value)
    {
        if (cmd <= 0 || subCommand is < 0 or > 255 || value > 0xFFFFFFu)
        {
            AppEnvironment.Log($"EC fence: SetSubCommand({cmd},{subCommand},0x{value:X}) out of range");
            return false;
        }
        var data = new byte[4];
        data[0] = (byte)(value & 0xFF);
        data[1] = (byte)((value >> 8) & 0xFF);
        data[2] = (byte)((value >> 16) & 0xFF);
        data[3] = (byte)subCommand;
        return TrySetData(cmd, data);
    }

    /// <summary>
    /// Writes white-only keyboard brightness through Clevo command 0x27 (argument = 0..5,
    /// no sub-command). Callers gate this on the detected KB type 1; models without the
    /// 0x7A bit 0x4000 maximum-steps flag only accept 0..2.
    /// </summary>
    public static bool SetWhiteKeyboardBrightness(int level) =>
        SetSubCommand(DchuConstants.Commands.WhiteKeyboardBrightnessSet, 0, (uint)level);

    /// <summary>
    /// Enables or disables the firmware airplane hotkey/OSD (Clevo command 19, value 0/1).
    /// Used only when the platform declares WMI 122 bit 6 and no WLAN interface is present.
    /// </summary>
    public static bool SetAirplaneHotkey(bool enabled) => SetSubCommand(DchuConstants.Commands.AirplaneHotkey, 0, enabled ? 1u : 0u);

    /// <summary>
    /// Enables BIOS Fn hotkey event delivery (Clevo command 0x46). GetAP wakes the EC
    /// notification path after cold boot/resume; older builds also accept the zero write.
    /// The app sends both at listener startup, after reconnect and after every resume.
    /// </summary>
    public static bool TryEnableKeyEvents()
    {
        if (AppEnvironment.IsSafeMode) return false;
        bool read = TryGetInteger(DchuConstants.Commands.EnableKeyEvents, out _);
        bool write = SetSubCommand(DchuConstants.Commands.EnableKeyEvents, 0, 0);
        return read || write;
    }
}
