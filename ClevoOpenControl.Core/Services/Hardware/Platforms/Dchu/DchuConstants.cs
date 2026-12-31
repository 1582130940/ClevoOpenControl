// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services.Hardware;

/// <summary>
/// Named Clevo DCHU command, AppSettings page/offset and linear-address constants shared by
/// the fan, lighting, power and system partials. Linear addresses are page * 256 + offset.
/// </summary>
public static class DchuConstants
{
    public const int PacketSize = 256;
    public const int AppSettingsCapacity = 4096;

    public static int PageOffset(int page, int offset) => page * PacketSize + offset;

    public static class Pages
    {
        public const int PowerMode = 1;
        public const int Fan = 4;
        public const int Power = 6;
        public const int KeyboardMatrixFirst = 2;
        public const int KeyboardMatrixSecond = 3;
    }

    public static class Fan
    {
        public const int ModeOffset = 5;
        public const int OffsetOffset = 7;
        public const int TurboOffset = 8;
        public const int NoiselessOffset = 9;
        public const int ModeLinear = Pages.Fan * PacketSize + ModeOffset;      // 1029
        public const int TurboLinear = Pages.Fan * PacketSize + TurboOffset;    // 1032
        public const int OffsetLinear = Pages.Fan * PacketSize + OffsetOffset;  // 1031
        public const int OffsetSlotBase = 1098;
        public const int DttLinear = 288;
    }

    public static class Addresses
    {
        public const int TouchpadLinear = 266;
        public const int CameraLinear = 262;
        public const int KeyboardSettingsLinear = 292;
        public const int LightBarState = 620;
        public const int PerKeyMatrix = 640;
    }

    public static class Commands
    {
        public const int CameraState = 6;
        public const int CapabilityCpuFlags = 16;
        public const int CapabilityPlatformFlags = 96;
        public const int CapabilityKeyboardFlags = 122;
        public const int ChargeLegacy = 119;
        public const int ChargeLegacyWrite = 118;
        public const int WhiteKeyboardBrightness = 61;
        public const int PrimeRead = 70;
        public const int EnergyStar = 79;
        public const int Camera = 34;
        public const int LegacyLighting = 103;
        public const int FanControl = 121;
        public const int FanControlPacket = 1;
        public const int LegacyFanInfoCpu = 0x63;
        public const int LegacyFanInfoGpu = 0x64;
        public const int LegacyFanDuty = 0x68;
        public const int ManualFanDuty = 0x69;
        public const int LegacyFanRpm = 0x70;
        public const int LegacyFanTable = 14;
        public const int WhiteKeyboardBrightnessSet = 0x27;
        public const int AirplaneHotkey = 19;
        public const int EnableKeyEvents = 0x46;
    }

    public static class SubCommands
    {
        public const int FanMode = 1;
        public const int FanOffset = 14;
        public const int KeyboardSleepTimer = 24;
        public const int FanStatus = 25;
        public const int KeyboardBootLight = 0x1E;
        public const int AntiDust = 41;
        public const int LegacyKeyboardBootLight = 0xF7;
    }

    public static class Packages
    {
        public const int FanTelemetry = 12;
        public const int FanInfo = 13;
        public const int ChargeLegacyRead = 17;
        public const int ReportedPower = 18;
        public const int GpuSwitch = 21;
        public const int GpuSwitchSet = 22;
        public const int KeyboardSettingsRead = 24;
        public const int KeyboardSettingsWrite = 25;
        public const int ChargeRead = 30;
        public const int ChargeWrite = 31;
        public const int FanTableReadBase = 40;
        public const int FanTableWriteBase = 41;
        public const int RgbZones = 44;
        public const int NoiselessRestore = 54;
        public const int NoiselessRequest = 55;
    }
}
