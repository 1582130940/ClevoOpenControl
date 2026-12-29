// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Clevo X58xWNx light bar HID and AppSettings profile. The 048D:8911 controller stores a
/// 19-byte state block and always expects a full 64-byte feature report; the descriptor on
/// some X58xWNx units advertises a shorter report length than the MCU actually accepts.
/// </summary>
internal static class X58xWNxLightBarProfile
{
    internal const int StateAddress = DchuConstants.Addresses.LightBarState; // page 2 offset 108
    internal const int StateLength = 19;
    internal const int ReportLength = 64;
    internal const byte ReportId = 0xCD;
    internal const byte Command = 0xE2;
    internal const int FirmwareModeMax = 5;
    internal const int BrightnessMax = 4;
    internal const int SpeedMin = 1;
    internal const int SpeedMax = 3;
    internal const int PaletteMin = 1;
    internal const int PaletteMax = 7;

    internal static bool IsStateValid(byte[] state) => LightingRulesNative.LightBarStateValid(state);
}
