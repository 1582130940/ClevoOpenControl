// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

namespace ClevoOpenControl.Services.Hardware;

public static partial class DchuProtocol
{
    private static bool ValidateAppRange(int page, int offset, int length)
    {
        int pageCount = AppSettingsCapacity / PacketSize;
        if (page < 0 || page >= pageCount) return false;
        if (offset < 0 || offset >= PacketSize) return false;
        if (length <= 0 || length > PacketSize) return false;
        return offset + length <= PacketSize;
    }

    private static bool ValidateLinearRange(int address, int length)
    {
        if (address < 0 || address >= AppSettingsCapacity) return false;
        if (length <= 0 || length > PacketSize) return false;
        return address % PacketSize + length <= PacketSize;
    }

    private static bool ValidateSetData(int cmd, byte[] payload, int length)
    {
        if (length <= 0 || length > PacketSize || length != payload.Length) return false;
        uint value = length >= 4
            ? (uint)(payload[0] | (payload[1] << 8) | (payload[2] << 16))
            : 0;
        byte sub = length >= 4 ? payload[3] : (byte)0;
        switch (cmd)
        {
            case 4:
                // PK04(1) manual fan duty packet, EC command 0xC1.
                if (length != PacketSize) return false;
                if (payload[0] != 1 || payload[1] is < 1 or > 4 || payload[6] != 0xC1) return false;
                for (int i = 3; i < PacketSize; i++)
                    if (i != 6 && payload[i] != 0) return false;
                return true;
            case 34:
                // SetCCD (camera): 4-byte little-endian 0/1, sub-command 0.
                return length == 4 && sub == 0 && value <= 1;
            case 103:
                // Legacy keyboard RGB/15-color controller packet. Only the controller's known
                // sub-commands are accepted; the payload is a 24-bit value.
                if (length != 4) return false;
                return sub is 0xE0 or 0xF0 or 0xF1 or 0xF2 or 0xF4 or 0x70 or 0x10 or 0x33 or 0xB0 or 0x80 or 0xA0;
            case 121:
                // P001 system-control channel: only the commands this app uses.
                if (length != 4) return false;
                return sub switch
                {
                    1 => value is 0 or 1 or 2 or 5 or 6,              // fan mode D7
                    14 => value <= 255,                               // fan offset raw percent
                    24 => value == 0 || ((value & 0xFF) == 0xFF && (value >> 8) is >= 5 and <= 43200), // sleep timer
                    25 => value <= 0xFF && (value & ~0xC3u) == 0,     // power mode + turbo/DTT bits
                    _ => false,
                };
            case 0x69:
                // Return fan channels to firmware automatic control: bitmask bits 0..3 only.
                if (length != 4) return false;
                return value is >= 1 and <= 0x0F;
            default:
                return false;
        }
    }

    private static bool IsAllowedPackage(int subCommand) => subCommand is
        1 or 8 or 21 or 22 or 24 or 25 or 30 or 31 or 40 or 41 or 42 or 43 or 44 or 54 or 55;

    private static bool IsMutatingPackage(int subCommand) => subCommand is
        22 or 25 or 31 or 41 or 43 or 44 or 54 or 55;

    private static int PackageDuplicateWindow(int subCommand) => subCommand switch
    {
        22 => 500,
        31 => 300,
        41 or 43 => 300,
        25 => 50,
        44 => 30,
        54 or 55 => 100,
        _ => 50,
    };

    private static bool IsAbsentTable(byte[] data, int offset)
    {
        for (int i = 0; i < 112; i++)
            if (data[offset + i] != 0) return false;
        return true;
    }

    private static bool ValidateFanTableBlock(byte[] data, int offset)
    {
        if (offset < 0 || offset + 112 > data.Length) return false;
        if (data[offset] == 0) return IsAbsentTable(data, offset);
        int maxRpm = (data[offset + 10] << 8) | data[offset + 11];
        if (maxRpm <= 0 || maxRpm > 20000) return false;
        int previousTemp = -1;
        for (int j = 0; j < 10; j++)
        {
            int temp = data[offset + 32 + j];
            if (temp > 100 || temp <= previousTemp) return false;
            if (data[offset + 22 + j] > 100) return false;
            int fallingRpm = (data[offset + 42 + j * 2] << 8) | data[offset + 43 + j * 2];
            int risingRpm = (data[offset + 62 + j * 2] << 8) | data[offset + 63 + j * 2];
            if (fallingRpm > maxRpm || risingRpm > maxRpm) return false;
            previousTemp = temp;
        }
        return true;
    }

    private static bool ValidateFanTablePair(byte[] data)
    {
        bool firstAbsent = IsAbsentTable(data, 16);
        bool secondAbsent = IsAbsentTable(data, 128);
        if (firstAbsent && secondAbsent) return false;
        return ValidateFanTableBlock(data, 16) && ValidateFanTableBlock(data, 128);
    }

    private static bool ValidatePackageInput(int subCommand, byte[]? input)
    {
        if (!IsAllowedPackage(subCommand)) return false;
        if (input is not null && input.Length > PacketSize) return false;
        switch (subCommand)
        {
            case 22:
                return input is { Length: >= 2 } && input[1] is >= 1 and <= 4;
            case 25:
                return input is { Length: >= 6 } &&
                       input[1] is >= 1 and <= 2 &&
                       input[2] is >= 1 and <= 2 &&
                       input[3] is >= 1 and <= 2;
            case 31:
                return input is { Length: >= 4 } &&
                       input[1] <= 1 &&
                       input[2] is >= 1 and <= 100 &&
                       input[3] is >= 1 and <= 100 &&
                       input[2] < input[3];
            case 41:
            case 43:
                return input is { Length: 256 } && ValidateFanTablePair(input);
            case 44:
                return input is { Length: >= 37 } &&
                       input[1] is >= 1 and <= 7 &&
                       input[2] is >= 1 and <= 3 &&
                       input[16] <= 4;
            case 55:
                return input is { Length: >= 2 } && input[1] is 0 or 8;
            default:
                return true;
        }
    }

    private static bool IsEcVersionRequest(byte[] payload)
    {
        if (payload.Length != PacketSize) return false;
        if (payload[0] != 1 || payload[1] is < 1 or > 3 || payload[6] != 222) return false;
        for (int i = 0; i < PacketSize; i++)
            if (i != 0 && i != 1 && i != 6 && payload[i] != 0) return false;
        return true;
    }
}
