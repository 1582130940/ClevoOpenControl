// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;
using ClevoOpenControl.Services;
using ClevoOpenControl.Services.Hardware;

namespace ClevoOpenControl.Tests;

internal static class LightingTests
{
    internal static void Run()
    {
        Check(AppEnvironment.IsSafeMode, "Lighting tests require safe mode");
        SnapshotIsDetached();
        PerKeyAndBarShareOnePage();
        MissingDataKeepsFallbacks();
        ZoneLayoutsAreDistinct();
        WhiteAndBarOnlyReads();
        PerKeyFnHighlightSet();
        LightBarColorCommands();
        DchuLightBarReadAndPacket();
        WritesAreScopedToSuccessfulOperations();
        Check(DchuProtocol.LoadedPath is null, "Lighting tests must not load a DCHU transport");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void SnapshotIsDetached()
    {
        var saved = new AppSettings { LastLitKeyboard = new KeyboardState(), LastLitLightBar = new LightBarSnapshot() };
        var snapshot = new LightingHardwareSnapshot(saved);
        snapshot.Keyboard.PerKeyColors[0] = 42;
        snapshot.Keyboard.ZoneColors[0] = 43;
        snapshot.Keyboard.LightBarColorsByEffect[LightBarEffect.Scan] = 44;
        snapshot.LastLitKeyboard!.PerKeyColors[0] = 45;
        snapshot.LastLitLightBar!.Color = 46;
        Check(saved.Keyboard.PerKeyColors[0] == 0x0000FF && saved.Keyboard.ZoneColors[0] == 0x0000FF &&
              saved.Keyboard.LightBarColorsByEffect[LightBarEffect.Scan] == 0x0000FF &&
              saved.LastLitKeyboard.PerKeyColors[0] == 0x0000FF && saved.LastLitLightBar.Color == 0x0000FF,
            "Page edits must not mutate settings or restore slots");
    }

    private static void PerKeyAndBarShareOnePage()
    {
        var caps = new HardwareCapabilities
        {
            KeyboardBackend = KeyboardBackend.PerKey,
            HasKeyboardLed = true,
            HasPerKeyCustomColors = true,
            HasKeyboardSleepTimer = true,
            HasLightBar = true,
        };
        var first = new byte[256];
        first[32] = (byte)KeyboardEffect.Blink;
        first[34] = 2;
        first[35] = 4;
        first[80] = first[36] = first[56] = 1;
        new byte[] { 1, 2, 3 }.CopyTo(first, 37);
        new byte[] { 0xAB, 0xCD, 0xEF }.CopyTo(first, 57);
        new byte[] { 4, 3, 0, 1, 7 }.CopyTo(first, 108);
        var colors = Enumerable.Range(0, 120).Select(i => 0x010203 * (i + 1)).ToArray();
        var matrix = LightingRulesNative.BuildPerKeyMatrix(colors);
        matrix.AsSpan(0, 128).CopyTo(first.AsSpan(128));
        byte[] second = matrix[128..];
        var reads = new List<int>();
        byte[] Read(int page)
        {
            reads.Add(page);
            return page switch { 2 => first, 3 => second, _ => throw new Exception("Unexpected lighting page") };
        }

        var state = new KeyboardState { BreatheColor = 0x654321 };
        state.LightBarColorsByEffect[LightBarEffect.Wave] = 0xABCDEF;
        HardwareService.ReadLightingPages(state, caps, null, true, Read);
        Check(reads.SequenceEqual([2, 3]), "Keyboard, matrix and bar must share page 2");
        Check(state is
        {
            Effect: KeyboardEffect.Blink, Speed: 3, Brightness: 4, Enabled: true, BlinkCustom: true,
            BlinkColor: 0xABCDEF, BreatheColor: 0x654321, SleepTimerEnabled: true, SleepTimerSeconds: 3723
        },
            "Per-key offsets, zero-based speed, saved colors or H:M:S decoding");
        Check(state.PerKeyColors.SequenceEqual(colors), "All 120 padded LED entries should round-trip across the page boundary");
        Check(state is { LightBarEffect: LightBarEffect.Scan, LightBarBrightness: 0, LightBarSpeed: 3, LightBarColor: 0x8000FF } &&
              state.LightBarColorsByEffect[LightBarEffect.Static] == 0xFF0000 &&
              state.LightBarColorsByEffect[LightBarEffect.Wave] == 0xABCDEF, "Static/scan palette or app-only color memory");

        reads.Clear();
        var startup = new KeyboardState();
        HardwareService.ReadLightingPages(startup, caps, null, false, Read);
        Check(reads.SequenceEqual([2, 3]) && startup.PerKeyColors.SequenceEqual(colors), "Custom blink needs its actual matrix on startup");
        reads.Clear();
        first[32] = (byte)KeyboardEffect.Wave;
        first[34] = 0;
        HardwareService.ReadLightingPages(startup, caps, null, false, Read);
        Check(reads.SequenceEqual([2]) && startup.Speed == 1, "An ordinary keyboard read should not fetch page 3");
    }

    private static void MissingDataKeepsFallbacks()
    {
        var caps = new HardwareCapabilities
        {
            KeyboardBackend = KeyboardBackend.PerKey,
            HasKeyboardLed = true,
            HasPerKeyCustomColors = true,
            HasLightBar = true,
        };
        var state = new KeyboardState { Effect = KeyboardEffect.Snake, Brightness = 3, LightBarEffect = LightBarEffect.Random };
        state.PerKeyColors[119] = 0x123456;
        byte[]?[] missingPages = [null, new byte[255]];
        foreach (var missing in missingPages)
        {
            int reads = 0;
            HardwareService.ReadLightingPages(state, caps, null, true, page =>
            {
                Check(page == 2 && ++reads == 1, "Never retry failed page 2 for the bar or matrix");
                return missing;
            });
            Check(reads == 1 && state.Effect == KeyboardEffect.Snake && state.Brightness == 3, "Keep saved values on missing/short page 2");
        }
        var page2 = new byte[256];
        page2[32] = 255;
        page2[35] = 255;
        page2[108] = 9;
        HardwareService.ReadLightingPages(state, caps, null, true, page => page == 2 ? page2 : null);
        Check(state.Effect == KeyboardEffect.Snake && state.Brightness == 3 && state.PerKeyColors[119] == 0x123456 &&
              state.LightBarEffect == LightBarEffect.Random, "Invalid fields, invalid bar and missing matrix must not clobber saved values");
        HardwareService.ReadLightingPages(state, caps, null, true, page => page == 2 ? page2 : new byte[256]);
        Check(state.PerKeyColors[119] == 0x123456, "An uninitialized matrix should keep the saved colors");
    }

    private static void ZoneLayoutsAreDistinct()
    {
        var page = new byte[256];
        page[32] = 3; // Legacy fade, modern random.
        page[34] = 2;
        page[35] = 3;
        page[80] = 1;
        new byte[] { 0xAA, 0xBB, 0xCC }.CopyTo(page, 81);
        new byte[] { 1, 1, 2, 3, 0, 4, 5, 6, 1, 7, 8, 9 }.CopyTo(page, 84);
        new byte[] { 10, 11, 12, 16, 17, 18 }.CopyTo(page, 10);
        new byte[] { 13, 14, 15 }.CopyTo(page, 27);
        var caps = new HardwareCapabilities { HasKeyboardLed = true, HasLegacyRgbEffects = true };
        byte[] Read(int number) => number == 2 ? page : throw new Exception("Zone keyboard requested the per-key matrix");
        foreach (var backend in new[] { KeyboardBackend.LegacySingleZone, KeyboardBackend.LegacyMultiZone, KeyboardBackend.MultiZone })
        {
            caps.KeyboardBackend = backend;
            var state = new KeyboardState();
            HardwareService.ReadLightingPages(state, caps, null, true, Read);
            Check(state.Enabled && state.Speed == 2 && state.Brightness == 3 && state.ZoneColors[0] == 0x010203, "Zone keyboard controls");
            if (backend == KeyboardBackend.MultiZone)
            {
                Check(state.Effect == KeyboardEffect.Random && state.ZoneColors.SequenceEqual(
                    [0x010203, 0x040506, 0x070809, 0x0A0B0C, 0x0D0E0F, 0x101112]), "Modern six-zone address order");
            }
            else
            {
                Check(state.Effect == KeyboardEffect.FadeInOut && state.DefaultColor == 0xAABBCC &&
                      state.ZoneColors[1] == 0x0000FF && state.ZoneColors[2] == (backend == KeyboardBackend.LegacySingleZone ? 0x0000FF : 0x070809),
                    "Legacy mode byte and flags must not be overwritten by modern zone offsets");
            }
        }
    }

    private static void WhiteAndBarOnlyReads()
    {
        static byte[] NoRead(int page) => throw new Exception($"Unexpected lighting page {page}");
        var caps = new HardwareCapabilities();
        var state = new KeyboardState();
        HardwareService.ReadLightingPages(state, caps, null, true, NoRead);
        caps.KeyboardBackend = KeyboardBackend.WhiteOnly;
        caps.HasKeyboardLed = true;
        foreach (int max in new[] { 2, 5 })
        {
            caps.KeyboardBrightnessMax = max;
            state = new KeyboardState { Brightness = 9, SleepTimerEnabled = true };
            HardwareService.ReadLightingPages(state, caps, null, true, NoRead);
            Check(state.Brightness == max && state is
            {
                Enabled: true, Speed: 1, Effect: KeyboardEffect.Custom,
                DefaultColor: 0xFFFFFF, SleepTimerEnabled: false
            }, "White-only fallback and device brightness limit");
            HardwareService.ReadLightingPages(state, caps, 0, true, NoRead);
            Check(!state.Enabled && state.Brightness == 0, "A live white level of zero means off");
            HardwareService.ReadLightingPages(state, caps, max, true, NoRead);
            Check(state.Enabled && state.Brightness == max, "White brightness must not be clipped to RGB's four steps");
        }
        var page = new byte[256];
        new byte[] { 5, 2, 4, 1, 7 }.CopyTo(page, 108);
        state.LightBarColorsByEffect[LightBarEffect.Color] = 0x00FFFF;
        caps.HasLightBar = true;
        int count = 0;
        HardwareService.ReadLightingPages(state, caps, 5, true, n => n == 2 && ++count == 1 ? page : NoRead(n));
        Check(count == 1 && state.Brightness == 5 && state.LightBarEffect == LightBarEffect.Color && state.LightBarColor == 0x00FFFF,
            "White + bar should not decode RGB fields or use the static slot for firmware mode 5");
        caps.KeyboardBackend = KeyboardBackend.None;
        caps.HasKeyboardLed = false;
        page[108] = 0;
        HardwareService.ReadLightingPages(state, caps, null, true, n => n == 2 ? page : NoRead(n));
        Check(state.Brightness == 5 && state.LightBarColor == 0xFF0000, "A bar-only snapshot must not overwrite keyboard fields");
    }

    private static void PerKeyFnHighlightSet()
    {
        var cells = PerKeyHidService.FnHighlightCells;
        Check(cells.Count == 19 && cells.Distinct().Count() == cells.Count &&
              cells.All(cell => PerKeyHidService.IsFnHighlightLed((cell >> 5) * 20 + (cell & 0x1F))),
            "Fn highlight cells must map to distinct row-major LED indices");
        Check(PerKeyHidService.IsFnHighlightLed(1) && PerKeyHidService.IsFnHighlightLed(12) &&
              PerKeyHidService.IsFnHighlightLed(102) && !PerKeyHidService.IsFnHighlightLed(81) &&
              !PerKeyHidService.IsFnHighlightLed(100),
            "Fn highlight must use the 829x Fn key set, including the left Fn key");
    }

    // A read-only Scan picker is a UI policy, not a change to the firmware plan.
    private static void LightBarColorCommands()
    {
        byte[] existing = new byte[19];
        existing[3] = 1;
        existing[4] = 7;
        foreach (var effect in Enum.GetValues<LightBarEffect>())
        {
            int mode = HardwareService.MapLightBarEffect(effect);
            var plan = LightingRulesNative.BuildLightBarPlan(mode, 3, 2, 4, existing);
            bool sendsColor = effect is LightBarEffect.Static or LightBarEffect.Scan;
            Check(plan.Commands.Length == (sendsColor ? 4 : 3) && plan.Commands[0] is [1, 2] &&
                plan.Commands[1] is [var command] && command == mode + 5 && plan.Commands[^1] is [2, 4] &&
                (!sendsColor || plan.Commands[2] is [3, 4]), $"Unexpected color command plan for {effect}");
            Check(plan.State[3] == (effect == LightBarEffect.Static ? 4 : 1) &&
                plan.State[4] == (effect == LightBarEffect.Scan ? 4 : 7), $"Wrong persisted color slots for {effect}");
        }
    }

    private static void DchuLightBarReadAndPacket()
    {
        var page = new byte[256];
        page[104] = 1;
        page[105] = 0x12;
        page[106] = 0x34;
        page[107] = 0x56;
        var caps = new HardwareCapabilities { HasLightBar = true, HasDchuLightBar = true };
        var state = new KeyboardState { LightBarBrightness = 3 };
        HardwareService.ReadLightingPages(state, caps, null, false, n => n == 2 ? page : null);
        Check(state.LightBarEffect == LightBarEffect.Static && state.LightBarBrightness == 3 &&
              state.LightBarColor == 0x123456 && state.LightBarColorsByEffect[LightBarEffect.Static] == 0x123456,
            "DCHU light bar AppSettings offsets 104..107 failed to decode");
        page[104] = 0;
        HardwareService.ReadLightingPages(state, caps, null, false, n => n == 2 ? page : null);
        Check(state.LightBarBrightness == 0, "Disabled DCHU light bar must report zero brightness");
        Check(LightBarBackend.BuildDchuPacket(0, 0xFF0000) == 0xF6000000u &&
              (LightBarBackend.BuildDchuPacket(4, 0xFF0000) >> 24) == 0xF6u &&
              LightBarBackend.BuildDchuEnablePacket(false, false) == 0xE0000007u &&
              LightBarBackend.BuildDchuEnablePacket(true, false) == 0xE0009007u &&
              LightBarBackend.BuildDchuEnablePacket(false, true) == 0xE0073007u &&
              LightBarBackend.BuildDchuEnablePacket(true, true) == 0xE007B007u &&
              DchuProtocolRulesNative.ValidateSetData(103, BitConverter.GetBytes(LightBarBackend.BuildDchuPacket(4, 0x00FF00)), 4) &&
              DchuProtocolRulesNative.ValidateSetData(103, [0x10, 0x20, 0x30, 0xF3], 4),
            "DCHU light bar (0xF6/0xE0) and logo (0xF3) command-103 packets must pass protocol validation");
    }

    private static void WritesAreScopedToSuccessfulOperations()
    {
        var settings = new SettingsService();
        var saved = new AppSettings { Language = "test" };
        settings.Replace(saved); // Safe mode: in-memory only.
        using var hardware = new HardwareService(settings);
        var caps = hardware.Capabilities;
        caps.IsClevoPlatform = caps.HasKeyboardLed = caps.HasPerKeyCustomColors = caps.HasKeyboardSleepTimer = caps.HasLightBar = true;
        caps.KeyboardBackend = KeyboardBackend.PerKey;
        var stale = hardware.ReadLightingSnapshot().Keyboard;
        var bar = new LightBarSnapshot { Effect = LightBarEffect.Scan, Speed = 3, Brightness = 4, Color = 0xFF0000 };
        Check(hardware.ApplyLightBarAndSave(bar), "Apply light bar");
        Check(hardware.ApplyKeyboardSleepTimerAndSave(true, 91), "Apply timer");
        stale.Effect = KeyboardEffect.Custom;
        stale.PerKeyColors[10] = 0x123456;
        stale.BreatheColor = 0xAABBCC;
        Check(hardware.ApplyKeyboardAndSave(stale), "Apply keyboard");
        stale.PerKeyColors[10] = 0;
        Check(hardware.ApplyKeyboardSpeedAndSave(3), "Apply speed");
        Check(saved.Keyboard is
        {
            Effect: KeyboardEffect.Custom, Speed: 3, SleepTimerEnabled: true, SleepTimerSeconds: 91,
            LightBarEffect: LightBarEffect.Scan, LightBarBrightness: 4, LightBarSpeed: 3, LightBarColor: 0xFF0000, BreatheColor: 0x0000FF
        } &&
              saved.Keyboard.PerKeyColors[10] == 0x123456 && saved.Language == "test", "Stale keyboard data must not overwrite unrelated fields");
        var lit = hardware.ReadLightingSnapshot().Keyboard;
        Check(lit.SleepTimerSeconds == 91 && lit.LightBarEffect == LightBarEffect.Scan && lit.Speed == 3, "Safe mode must preserve independent edits");
        var off = lit.Clone();
        off.Brightness = 0;
        off.Enabled = false;
        Check(hardware.ApplyKeyboardAndSave(off, lit), "Keyboard off");
        Check(hardware.ApplyLightBarAndSave(new LightBarSnapshot { Effect = bar.Effect, Speed = bar.Speed, Brightness = 0, Color = bar.Color }, bar), "Bar off");
        lit.PerKeyColors[10] = 0;
        bar.Color = 0;
        Check(saved.LastLitKeyboard?.PerKeyColors[10] == 0x123456 && saved.LastLitLightBar?.Color == 0xFF0000, "Restore slots must be cloned");

        caps.HasLightBar = caps.HasPerKeyCustomColors = caps.HasKeyboardSleepTimer = false;
        Check(!hardware.ApplyKeyboardAndSave(stale) && !hardware.ApplyKeyboardSpeedAndSave(1) &&
              !hardware.ApplyKeyboardSleepTimerAndSave(false, 30) && !hardware.ApplyLightBarAndSave(bar) &&
              hardware.ResetKeyboardDefaults() is null && !hardware.ResetLightBarDefaults(), "Reject unsupported writes and resets");
        Check(saved.Keyboard is { Brightness: 0, Speed: 3, SleepTimerSeconds: 91, LightBarBrightness: 0, LightBarColor: 0xFF0000 } &&
              saved.LastLitKeyboard is not null && saved.LastLitLightBar is not null, "Failed operations must not change settings or restore slots");
        caps.HasLightBar = caps.HasPerKeyCustomColors = caps.HasKeyboardSleepTimer = true;
        Check(!hardware.ApplyKeyboardSleepTimerAndSave(false, 43201) && saved.Keyboard.SleepTimerSeconds == 91, "Reject times beyond 12 hours");
        Check(hardware.ResetKeyboardDefaults() is not null && saved.LastLitKeyboard is null && saved.LastLitLightBar?.Color == 0xFF0000 &&
              saved.Keyboard.LightBarEffect == LightBarEffect.Scan && saved.Keyboard.LightBarBrightness == 0 &&
              saved.Keyboard.LightBarColorsByEffect[LightBarEffect.Scan] == 0xFF0000, "Keyboard reset must preserve bar and its memory");
        Check(hardware.ApplyKeyboardAndSave(off, stale) && hardware.ResetLightBarDefaults() && saved.LastLitLightBar is null &&
              saved.LastLitKeyboard is not null && saved.Keyboard.Brightness == 0 && saved.Keyboard.LightBarEffect == LightBarEffect.Static,
            "Bar reset must preserve keyboard and its restore slot");

        caps.KeyboardBackend = KeyboardBackend.WhiteOnly;
        caps.KeyboardBrightnessMax = 5;
        var white = new KeyboardState { Brightness = 5, Speed = 1 };
        int previousSpeed = saved.Keyboard.Speed;
        Check(hardware.ApplyKeyboardAndSave(white) && saved.Keyboard.Brightness == 5 &&
              !hardware.ApplyKeyboardSpeedAndSave(2) && !hardware.ApplyKeyboardSleepTimerAndSave(true, 15) &&
              saved.Keyboard.Speed == previousSpeed, "White-only writes change brightness, not RGB speed or sleep settings");
    }
}
