// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Linq;

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// DCHU system toggle protocol: keyboard locks (packages 24/25 and AppSettings page 1),
/// camera (linear 262 and command 34), touchpad preference (linear 266) and airplane
/// hotkey/OSD gating (command 19). The Windows-side touchpad hotkey and registry read
/// stay in HardwareService.
/// </summary>
internal static class DchuSystemBackend
{
    internal static bool TryReadLiveKeyboard(out byte[] live)
    {
        live = new byte[5];
        if (!DchuProtocol.TryPackage(DchuConstants.Packages.KeyboardSettingsRead, null, out var packet)) return false;
        // Package 24 uses 0 to mark an unsupported lock feature and 1/2 for its two states.
        // Require all three lock features to be declared supported before exposing the card.
        if (!HardwareRulesNative.TryDecodeKeyboardSettings(packet, out _, out _, out _)) return false;
        Array.Copy(packet, live, 5);
        return true;
    }

    internal static bool TryReadKeyboardSettings(out bool winLock, out bool swapWinFn, out bool fnLock)
    {
        winLock = swapWinFn = fnLock = false;
        if (!TryReadLiveKeyboard(out var live)) return false;
        // live[0] Fn lock (1 = on), live[1] Win lock (2 = on), live[2] Fn/Win swap (1 = on)
        return HardwareRulesNative.TryDecodeKeyboardSettings(live, out fnLock, out winLock, out swapWinFn);
    }

    internal static bool WriteKeyboardSettings(bool winLock, bool swapWinFn, bool fnLock)
    {
        if (!TryReadLiveKeyboard(out var live)) return false;
        if (!HardwareRulesNative.BuildKeyboardRequest(winLock, swapWinFn, fnLock, live[3], live[4],
                out var target, out var requestPrefix))
            return false;
        // Package 25 carries five live bytes; preserve the two trailing firmware states from the snapshot.
        var request = new byte[DchuConstants.PacketSize];
        Array.Copy(requestPrefix, request, requestPrefix.Length);
        bool ok = DchuProtocol.TryPackage(DchuConstants.Packages.KeyboardSettingsWrite, request, out _);
        if (ok && TryReadLiveKeyboard(out var verify))
            ok = verify.Take(3).SequenceEqual(target);
        bool saved = DchuProtocol.TryWriteAppLinear(DchuConstants.Addresses.KeyboardSettingsLinear, target);
        if (saved && DchuProtocol.TryReadAppLinear(DchuConstants.Addresses.KeyboardSettingsLinear, 3, out var savedBack))
            saved = savedBack.Take(3).SequenceEqual(target);
        return ok && saved;
    }

    internal static bool TryReadTouchpad(out bool enabled)
    {
        if (DchuProtocol.TryReadAppLinear(DchuConstants.Addresses.TouchpadLinear, 1, out var data))
        {
            enabled = data[0] == 1;
            return true;
        }
        enabled = false;
        return false;
    }

    internal static void SaveTouchpadPreference(bool enabled) =>
        DchuProtocol.WriteAppLinearByte(DchuConstants.Addresses.TouchpadLinear, enabled ? (byte)1 : (byte)0);

    // Unwired Clevo _DSM 0x06 handlers can return 0 (Zero) even when the camera is on.
    // Only treat 0 from GCMD 0x06 as authoritative after we have observed 0x06 return 1.
    private static bool _camera06Confirmed;

    internal static bool TryReadCamera(out bool enabled)
    {
        if (DchuProtocol.TryGetInteger(DchuConstants.Commands.CameraState, out int hw))
        {
            if (hw == 1)
            {
                _camera06Confirmed = true;
                enabled = true;
                return true;
            }
            if (hw == 0 && _camera06Confirmed)
            {
                enabled = false;
                return true;
            }
        }
        if (DchuProtocol.TryReadAppLinear(DchuConstants.Addresses.CameraLinear, 1, out var data))
        {
            enabled = data[0] == 1;
            return true;
        }
        enabled = false;
        return false;
    }

    internal static bool SetCamera(bool enabled)
    {
        byte value = enabled ? (byte)1 : (byte)0;
        bool saved = DchuProtocol.WriteAppLinearByte(DchuConstants.Addresses.CameraLinear, value);
        // DCHU command 34 (SetCCD): 4-byte little-endian 0/1 via SetDCHU_Data.
        bool command = DchuProtocol.SetSubCommand(DchuConstants.Commands.Camera, 0, value);
        if (!command) AppEnvironment.Log($"Camera command 34 failed (saved={saved})");
        return command;
    }

    internal static bool SetAirplaneHotkey(bool enabled) => DchuProtocol.SetAirplaneHotkey(enabled);
}
