// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class FanTransportTests
{
    internal static void Run()
    {
        var reply = new byte[256];
        new byte[] { 40, 0, 60, 91, 80, 135, 99, 255 }.CopyTo(reply, 0x10);
        new byte[] { 35, 0, 55, 91, 85, 195, 95, 255 }.CopyTo(reply, 0x20);
        for (int raw = 0; raw < 256; raw++)
        {
            reply[0x13] = reply[0x15] = (byte)raw;
            if (!LegacyFanNative.TryDecode(reply, out var current) || !current.TryBuildRestorePayload(out var restore) ||
                !DchuProtocolRulesNative.ValidateSetData(14, restore, restore.Length) ||
                restore[3] != raw || restore[5] != raw || restore[11] != 91 || restore[13] != 195 ||
                !current.Matches(restore, current)) throw new Exception($"Lost original duty {raw}");
            var changed = restore.ToArray();
            changed[3] = changed[5] = (byte)LegacyFanNative.PercentToRaw(current.DutyPercent(0, 1));
            current.PreserveRawDuties(changed, 0, current.DutyPercent(0, 1), current.DutyPercent(0, 2));
            if (!changed.SequenceEqual(restore)) throw new Exception($"Unedited field changed at {raw}");
            changed[11] ^= 1;
            if (current.Matches(changed, current)) throw new Exception("Incorrect rollback accepted");
        }

        using var hardware = new HardwareService(new SettingsService());
        var masks = new List<int>();
        if (hardware.ReleaseFanMask(9, bytes => { masks.Add(BitConverter.ToInt32(bytes)); return false; }, _ => { }) ||
            !hardware.FanAutoRestorePending || !masks.SequenceEqual([9, 9, 9]))
            throw new Exception("Failed release lost the pending state or changed the slot mask");
        if (!hardware.ReleaseFanMask(9, bytes => BitConverter.ToInt32(bytes) == 9, _ => { }) || hardware.FanAutoRestorePending)
            throw new Exception("A confirmed release should clear the pending state");

        var page = new Dictionary<int, byte> { [1] = 1, [16] = 3 };
        var writes = new List<int>();
        bool Write(int offset, byte data) { writes.Add(offset); page[offset] = data; return true; }
        static bool Unexpected() => throw new Exception("Command issued without a verified snapshot");
        if (HardwareService.ChangePowerMode(2, i => i == 1 ? page[i] : null, Write, Unexpected) || writes.Count != 0)
            throw new Exception("Missing snapshot should stop all writes");
        if (HardwareService.ChangePowerMode(2, i => page[i], (i, v) => Write(i, v) && v != 2, Unexpected) ||
            !writes.SequenceEqual([1, 1]) || page[1] != 1) throw new Exception("First write failure did not short circuit");
        writes.Clear();
        if (HardwareService.ChangePowerMode(2, i => page[i], Write, () => false) ||
            !writes.SequenceEqual([1, 16, 16, 1]) || page[1] != 1 || page[16] != 3)
            throw new Exception("Power mode command failure did not roll back both fields");
    }
}
