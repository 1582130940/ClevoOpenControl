// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Decoded DCHU capability packet. Version 1.0 adds the flag block and SKU feature bytes;
/// version 0.0 packets carry only the legacy header and are accepted for compatibility.
/// </summary>
internal sealed class DchuCapabilitySnapshot
{
    private readonly byte[] _packet;

    internal DchuCapabilitySnapshot(byte[]? packet, bool fromCache)
    {
        _packet = packet is { Length: >= DchuConstants.PacketSize } ? packet : [];
        FromCache = fromCache;
    }

    internal bool HasPacket => _packet.Length >= DchuConstants.PacketSize;
    internal bool FromCache { get; }
    internal bool IsExtended => HasPacket && _packet[0] == 1 && _packet[1] == 0;
    internal bool HasFlagBlock => IsExtended && _packet.AsSpan(2, 13).ContainsAnyExcept((byte)0);
    internal byte[] Packet => _packet;

    internal int MultiZoneBits => IsExtended && _packet.Length > 23 ? _packet[23] : 0;
    internal int PowerModeBits => HasPacket && _packet.Length > 17 ? _packet[17] & 15 : 0;
    internal bool QuietPlusPageFlag => IsExtended && _packet.Length > 17 && (_packet[17] & CapabilityMasks.Cap17QuietPlus) != 0;
    internal bool PcieAspmPageFlag => IsExtended && _packet.Length > 16 && (_packet[16] & CapabilityMasks.Cap16PcieAspm) != 0;
    internal bool TurboFanPageFlag => IsExtended && _packet.Length > 16 && (_packet[16] & CapabilityMasks.Cap16TurboFan) != 0;
    internal bool GpuSwitchPageFlag => HasPacket && _packet.Length > 18 && (_packet[18] & CapabilityMasks.Cap18GpuSwitch) != 0;
    internal bool NoiselessPageFlag => IsExtended && _packet.Length > 20 && (_packet[20] & CapabilityMasks.Cap20Noiseless) != 0;
    internal bool FnLockDefaultPageFlag => IsExtended && _packet.Length > 21 && (_packet[21] & CapabilityMasks.Cap21FnLockDefault) != 0;
    internal bool Fn09HotkeyDisablePageFlag => IsExtended && _packet.Length > 21 && (_packet[21] & CapabilityMasks.Cap21Fn09HotkeyDisable) != 0;
    internal bool LogoACoverPageFlag => IsExtended && _packet.Length > 23 && (_packet[23] & CapabilityMasks.Cap23LogoACover) != 0;
    internal bool LightBarPageFlag => IsExtended && _packet.Length > 23 && (_packet[23] & CapabilityMasks.Cap23LightBar) != 0;
}

internal readonly record struct DchuFlagState(
    uint Wmi16,
    uint Wmi96,
    uint Wmi122,
    bool CpuKnown,
    bool PlatformKnown,
    bool KeyboardKnown);

internal static class DchuCapabilities
{
    /// <summary>Prefers the live package-8 capability packet and falls back to cached page 7.</summary>
    internal static DchuCapabilitySnapshot Read()
    {
        if (DchuProtocol.TryGetCapabilities(out var live)) return new(live, fromCache: false);
        if (DchuProtocol.TryGetCachedCapabilities(out var cached)) return new(cached, fromCache: true);
        return new(null, fromCache: false);
    }

    /// <summary>
    /// Resolves WMI 16/96/122 feature flags. A live packet carries the flag block at the
    /// same offsets as cached page 7; otherwise (or when the packet has no flag block)
    /// integer commands are queried individually. A cached flag can select a compatible
    /// path but never proves a feature unsupported.
    /// </summary>
    internal static DchuFlagState ResolveFlags(DchuCapabilitySnapshot snapshot)
    {
        uint? Flag(int command, int offset, bool wide = false)
        {
            if (snapshot.HasFlagBlock && !snapshot.FromCache)
                return wide ? BitConverter.ToUInt32(snapshot.Packet, offset) : BitConverter.ToUInt16(snapshot.Packet, offset);
            return DchuProtocol.TryGetInteger(command, out int value) ? (uint)value : null;
        }

        uint? cpu = Flag(DchuConstants.Commands.CapabilityCpuFlags, 13);
        uint? platform = Flag(DchuConstants.Commands.CapabilityPlatformFlags, 10);
        uint? keyboard = Flag(DchuConstants.Commands.CapabilityKeyboardFlags, 6, wide: true);
        uint wmi16 = cpu ?? (snapshot.HasFlagBlock ? BitConverter.ToUInt16(snapshot.Packet, 13) : 0u);
        uint wmi96 = platform ?? (snapshot.HasFlagBlock ? BitConverter.ToUInt16(snapshot.Packet, 10) : 0u);
        uint wmi122 = keyboard ?? (snapshot.HasFlagBlock ? BitConverter.ToUInt32(snapshot.Packet, 6) : 0u);
        return new(wmi16, wmi96, wmi122, cpu.HasValue, platform.HasValue, keyboard.HasValue);
    }
}
