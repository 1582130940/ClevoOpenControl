// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class LightingTransactionTests
{
    private sealed class Device : ILightingTransport
    {
        internal readonly byte[] Data = new byte[1024];
        internal int? FailAt;
        internal int? CorruptAt;
        internal bool RejectTimer;
        internal bool RejectEffect;
        internal bool AcceptLegacyDchu;
        internal int White = 2;
        internal KeyboardState? LastEffect;
        internal int LegacyWords;
        internal readonly List<uint> LegacyDchuWords = [];
        internal readonly List<uint> Timers = [];
        internal readonly List<KeyboardEffect> Effects = [];
        internal readonly List<byte[]> Zones = [];
        internal readonly List<bool> BarCommands = [];
        internal readonly List<bool> BootLightCommands = [];
        internal int Writes;
        internal int? MissingPage;

        internal Device()
        {
            Data[544] = (byte)KeyboardEffect.Wave;
            Data[546] = 1;
            Data[547] = 3;
            Data[592] = 1;
            Data[548] = 1;
            Data[551] = 30;
            new byte[] { 0, 2, 3, 6, 7 }.CopyTo(Data, 620);
            for (int i = 640; i < Data.Length; i++) Data[i] = (byte)(i % 253);
        }

        public byte[]? ReadPage(int page) => page == MissingPage ? null : Data.AsSpan(page * 256, 256).ToArray();
        public bool WriteApp(int address, byte[] bytes)
        {
            Writes++;
            bytes.CopyTo(Data, address);
            if (CorruptAt == address) { Data[address] ^= 1; CorruptAt = null; }
            if (FailAt != address) return true;
            FailAt = null;
            return false;
        }

        public bool SetTimer(uint command)
        {
            Timers.Add(command);
            if (!RejectTimer) return true;
            RejectTimer = false;
            return false;
        }

        public bool SetBootLight(bool enabled)
        {
            BootLightCommands.Add(enabled);
            return true;
        }

        public int? ReadWhite() => White;
        public bool SetWhite(int level) { White = level; return true; }
        public bool SetPerKey(KeyboardState state)
        {
            Effects.Add(state.Effect);
            LastEffect = state.Clone();
            if (!RejectEffect) return true;
            RejectEffect = false;
            return false;
        }

        public bool SetLevel(int brightness, int speedIndex, bool enabled) => true;
        public bool SetZones(byte[] payload) { Zones.Add(payload.ToArray()); return true; }
        public bool SetLegacyDchu(uint packet)
        {
            if (!AcceptLegacyDchu) return false;
            LegacyDchuWords.Add(packet);
            return true;
        }
        public bool SetLegacyWmi(uint packet) { LegacyWords++; return true; }
        public bool SetBar(int mode, int brightness, int speed, int palette, bool restoring)
        {
            BarCommands.Add(restoring);
            var plan = LightingRulesNative.BuildLightBarPlan(mode, brightness, speed, palette, Data[620..639]);
            return WriteApp(620, plan.State);
        }
    }

    internal static void Run()
    {
        if (!AppEnvironment.IsSafeMode) throw new Exception("A fake lighting transport requires preview mode");
        var settings = new SettingsService();
        var device = new Device();
        var original = device.Data.ToArray();
        int saves = 0;
        using var hardware = new HardwareService(settings, device, _ => { saves++; return false; });
        var caps = hardware.Capabilities;
        caps.HasDchu = caps.HasPackageChannel = caps.HasKeyboardLed = caps.HasPerKeyCustomColors = true;
        caps.IsClevoPlatform = caps.HasKeyboardSleepTimer = caps.HasLightBar = true;
        caps.KeyboardBackend = KeyboardBackend.PerKey;
        var custom = new KeyboardState { Effect = KeyboardEffect.Custom, Brightness = 4, Speed = 2 };
        void Check(bool result, int expectedSaves, string step)
        {
            if (result || !device.Data.SequenceEqual(original) || saves != expectedSaves || DchuProtocol.LoadedPath is not null)
                throw new Exception($"{step}: result={result}, cacheEqual={device.Data.SequenceEqual(original)}, saves={saves}/{expectedSaves}, backendLoaded={DchuProtocol.LoadedPath is not null}");
        }
        device.FailAt = 549;
        Check(hardware.ApplyKeyboardSleepTimerAndSave(true, 90), 0, "partial timer write");
        if (device.Timers.Count != 0) throw new Exception("Timer sent after staging failed");
        device.RejectTimer = true;
        Check(hardware.ApplyKeyboardSleepTimerAndSave(true, 91), 0, "timer rejected");
        if (!device.Timers.SequenceEqual(new uint[] { (91u << 8) | 255, (30u << 8) | 255 }))
            throw new Exception("Previous timer was not replayed");
        device.MissingPage = 3;
        Check(hardware.ApplyKeyboardAndSave(custom), 0, "missing page 3");
        device.MissingPage = null;
        device.FailAt = 768;
        Check(hardware.ApplyKeyboardAndSave(custom), 0, "partial matrix");
        device.RejectEffect = true;
        Check(hardware.ApplyKeyboardAndSave(custom), 0, "HID failure");
        if (!device.Effects.SequenceEqual([KeyboardEffect.Custom, KeyboardEffect.Wave]))
            throw new Exception("HID restore did not use the previous effect");
        device.CorruptAt = 544;
        Check(hardware.ApplyKeyboardAndSave(custom), 0, "readback mismatch");
        Check(hardware.ApplyKeyboardAndSave(custom), 1, "disk failure");
        caps.KeyboardBackend = KeyboardBackend.WhiteOnly;
        caps.KeyboardBrightnessMax = 5;
        Check(hardware.ApplyKeyboardAndSave(custom), 2, "white brightness");
        if (device.White != 2) throw new Exception("White brightness did not roll back");
        caps.KeyboardBackend = KeyboardBackend.MultiZone;
        caps.MultiZoneCount = 4;
        Check(hardware.ApplyKeyboardAndSave(custom), 3, "zones");
        if (device.Zones.Count != 2) throw new Exception("Expected both zone edit and restore");
        caps.KeyboardBackend = KeyboardBackend.LegacySingleZone;
        caps.LegacyRgbKeyboard = caps.HasClevoWmi = true;
        Check(hardware.ApplyKeyboardAndSave(custom), 4, "legacy WMI fallback");
        Check(hardware.ApplyLightBarAndSave(new LightBarSnapshot { Brightness = 1 }), 5, "light bar");
        if (!device.BarCommands.SequenceEqual([false, true])) throw new Exception("Bar restore was suppressed");
        if (device.LegacyWords != 3) throw new Exception("An unset classic zone must not replay a template color");

        caps.LegacyRgbKeyboard = false;
        caps.KeyboardBackend = KeyboardBackend.PerKey;
        device.Effects.Clear();
        device.Data[544] = original[544] = 0xFE;
        Check(hardware.ApplyKeyboardAndSave(custom), 6, "unknown prior effect");
        if (!device.Effects.SequenceEqual([KeyboardEffect.Custom]))
            throw new Exception("Invalid prior mode was replayed as a default effect");
        device.Data[544] = original[544] = (byte)KeyboardEffect.Breathe;
        device.Data[564] = original[564] = 1;
        Check(hardware.ApplyKeyboardAndSave(custom), 7, "zero prior RGB");
        if (device.LastEffect is not { Effect: KeyboardEffect.Breathe, BreatheCustom: true, BreatheColor: 0 })
            throw new Exception("UI defaults replaced zero RGB during compensation");

        var edit = new LightingWrite(device);
        if (!edit.Write(544, 1, 2, 3, 4) || !edit.Write(545, 9, 8) || !edit.Verify())
            throw new Exception("Overlapping ranges did not verify the last staged values");
        device.Data[545] ^= 1;
        if (edit.Verify()) throw new Exception("Readback missed an overwritten byte");
        edit.Rollback();
        if (!device.Data.SequenceEqual(original)) throw new Exception("Overlapping writes corrupted the preimage");

        using var bootHardware = new HardwareService(settings, device, _ => true);
        var bootCaps = bootHardware.Capabilities;
        bootCaps.IsClevoPlatform = bootCaps.HasDchu = bootCaps.HasKeyboardLed = bootCaps.HasPerKeyCustomColors = true;
        bootCaps.KeyboardBackend = KeyboardBackend.PerKey;
        bootCaps.HasKeyboardBootLight = true;
        if (!bootHardware.ApplyKeyboardBootLightAndSave(false) ||
            !device.BootLightCommands.SequenceEqual([false]))
            throw new Exception("Boot light command did not apply");
        if (!bootHardware.ApplyKeyboardBootLightAndSave(true) ||
            !device.BootLightCommands.SequenceEqual([false, true]) || !device.Data.SequenceEqual(original))
            throw new Exception("Boot light command must not write an AppSettings mirror");

        // Failed settings save must roll back the boot-light command to its prior value.
        device.BootLightCommands.Clear();
        using var failingSaveBoot = new HardwareService(settings, device, _ => false);
        var failingCaps = failingSaveBoot.Capabilities;
        failingCaps.IsClevoPlatform = failingCaps.HasDchu = failingCaps.HasKeyboardLed = failingCaps.HasPerKeyCustomColors = true;
        failingCaps.KeyboardBackend = KeyboardBackend.PerKey;
        failingCaps.HasKeyboardBootLight = true;
        if (failingSaveBoot.ApplyKeyboardBootLightAndSave(false) ||
            !device.BootLightCommands.SequenceEqual([false, true]))
            throw new Exception("Boot light command did not roll back after settings save failure");

        // Losing HasKeyboardBootLight must reset BootLightEnabled to default during migration.
        var migrated = new AppSettings();
        migrated.Keyboard.BootLightEnabled = false;
        var noBootCaps = new HardwareCapabilities
        {
            IsClevoPlatform = true,
            HasDchu = true,
            HasKeyboardLed = true,
            KeyboardBackend = KeyboardBackend.PerKey,
            HasPerKeyCustomColors = true,
            HasKeyboardBootLight = false,
            CanMigrateHardwareSettings = true,
            CanMigrateKeyboardSettings = true,
        };
        var migration = HardwareConfigMigrator.Migrate(migrated, noBootCaps, previousLegacyFanTable: false, hadPreviousCapabilitySnapshot: true);
        if (!migrated.Keyboard.BootLightEnabled || !migration.Changed)
            throw new Exception("Hardware migration did not reset unsupported keyboard boot-light preference");

        // DCHU 103/0xF6 light bar: failed save must roll back both 0xF6/0xE0 commands and page 2 offsets 104..107.
        device.AcceptLegacyDchu = true;
        device.LegacyDchuWords.Clear();
        device.Data[616] = original[616] = 1;
        device.Data[617] = original[617] = 0x10;
        device.Data[618] = original[618] = 0x20;
        device.Data[619] = original[619] = 0x30;
        using var dchuBarHardware = new HardwareService(settings, device, _ => false);
        var dchuBarCaps = dchuBarHardware.Capabilities;
        dchuBarCaps.IsClevoPlatform = dchuBarCaps.HasDchu = dchuBarCaps.HasLightBar = dchuBarCaps.HasDchuLightBar = true;
        if (dchuBarHardware.ApplyLightBarAndSave(new LightBarSnapshot { Effect = LightBarEffect.Wave, Brightness = 4, Color = 0xFF0000 }) ||
            !device.Data.SequenceEqual(original) ||
            device.LegacyDchuWords.Count != 4 ||
            (device.LegacyDchuWords[0] >> 24) != 0xF6u ||
            device.LegacyDchuWords[1] != 0xE007B007u ||
            (device.LegacyDchuWords[2] >> 24) != 0xF6u ||
            device.LegacyDchuWords[3] != 0xE007B007u)
            throw new Exception("DCHU light bar apply/rollback did not replay 0xF6/0xE0 or restore page 2");
    }
}
