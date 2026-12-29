// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using ClevoOpenControl.Models;
using ClevoOpenControl.Services.Hardware;
using ClevoOpenControl.Services;

namespace ClevoOpenControl.Tests;

internal static class FnTests
{
    private sealed class Source(bool direct, bool registered) : IFnHotkeySource
    {
        public bool IsDirect => direct;
        public bool Closed { get; private set; }
        public string StatusText => "mock";
        public bool Register() => registered;
        public bool Pump(CancellationToken token, int timeout, Action<int> receive) => false;
        public void Dispose() => Closed = true;
    }

    internal static void Run()
    {
        var settings = new AppSettings();
        bool Reject(Action<AppSettings> mutate) { mutate(settings); return false; }
        if (HardwareService.ApplyFnBrightness(0, level => level == 0, Reject, out bool notSaved) || !notSaved ||
            settings.Keyboard.Brightness != 0 || settings.Keyboard.Enabled)
            throw new Exception("Fn brightness save failure was not reported");
        if (HardwareService.ApplyFnBrightness(2, _ => false, _ => throw new Exception(), out notSaved) || notSaved)
            throw new Exception("A rejected Fn write was treated as a preference failure");

        var toggleSettings = new SettingsService();
        using var toggleHardware = new HardwareService(toggleSettings);
        toggleHardware.InitializeAsync().GetAwaiter().GetResult();
        if (!toggleHardware.TryToggleKeyboardBrightness(out int offLevel, out bool toggleSaved) || offLevel != 0 || toggleSaved ||
            !toggleHardware.TryToggleKeyboardBrightness(out int onLevel, out _) || onLevel <= 0 ||
            !toggleHardware.SyncKeyboardBrightness(out int syncedLevel, out _) || syncedLevel != onLevel)
            throw new Exception("Keyboard backlight toggle or sync failed");

        foreach (bool failEnable in new[] { true, false })
        {
            int armed = 0, ready = 0;
            using var retry = new FnHotkeyConnection(() => ++armed > 1 || !failEnable,
                value => value == 0 || ++ready > 1 || failEnable);
            if (retry.TryAttach(new Source(true, true), default) || !retry.TryAttach(new Source(true, true), default) ||
                armed != (failEnable ? 2 : 1) || ready != (failEnable ? 1 : 2))
                throw new Exception("Transient Fn activation failure poisoned the listener");
        }
        int attempts = 0;
        using var unavailable = new FnHotkeyConnection(() => { attempts++; return false; }, _ => true);
        for (int i = 0; i < 10; i++) unavailable.TryAttach(new Source(true, true), default);
        if (attempts != 3 || !unavailable.TryAttach(new Source(false, true), default))
            throw new Exception("Unbounded enable retries or loss of the event log fallback");
        int reenables = 0;
        using var rearm = new FnHotkeyConnection(() => { reenables++; return true; }, _ => true);
        if (!rearm.TryAttach(new Source(true, true), default) || reenables != 1 || !rearm.Reenable() || reenables != 2)
            throw new Exception("Fn event re-enable failed");
        using var rearmLog = new FnHotkeyConnection(() => { reenables++; return true; }, _ => true);
        if (!rearmLog.TryAttach(new Source(false, true), default) || rearmLog.Reenable() || reenables != 3)
            throw new Exception("Fn event re-enable ran without a direct listener");
        int enables = 0;
        var changes = new List<byte>();
        using var session = new FnHotkeyConnection(() => ++enables > 0, value => { changes.Add(value); return true; });
        var failed = new Source(true, false);
        var log = new Source(false, true);
        if (session.TryAttach(failed, default) || !failed.Closed || enables != 0 || !session.TryAttach(log, default) ||
            session.TryAttach(new Source(true, false), default) || session.Source != log || log.Closed)
            throw new Exception("Invalid ACPI registration displaced the working fallback");
        if (!session.TryAttach(new Source(true, true), default) || !log.Closed || enables != 1)
            throw new Exception("Redundant BIOS enable or leaked log handle");
        session.Disconnect(bridgeLost: true);
        if (!changes.SequenceEqual(new byte[] { 1, 0 }) || !session.TryAttach(new Source(false, true), default) || enables != 2 ||
            session.TryAttach(new Source(true, true), new CancellationToken(true)))
            throw new Exception("Incorrect readiness ownership or cancellation");
        if (FnHotkeyService.ValidNotification(false, 8) || FnHotkeyService.ValidNotification(true, 1) ||
            !FnHotkeyService.ValidNotification(true, 4) || !FnHotkeyService.ValidNotification(true, 8) ||
            !FnHotkeyService.IsBridgePath(@"\\?\ACPI#CLV0001#42#{mock}") || FnHotkeyService.IsBridgePath(@"\\?\ACPI#OTHER#1") ||
            FnHotkeyConnection.BackoffMs(99) != 30000) throw new Exception("Invalid bridge, record length or retry limit");
        var entry = new byte[160];
        BitConverter.GetBytes(160).CopyTo(entry, 0);
        entry[8] = 1;
        entry[26] = 1;
        entry[36] = 104;
        Encoding.Unicode.GetBytes("PowerBIOSServer_Out\0").CopyTo(entry, 56);
        Encoding.Unicode.GetBytes("Arg001^-257\0").CopyTo(entry, 104);
        uint cursor = 1;
        var events = new List<int>();
        FnHotkeyService.ParseRecords(entry, 160, default, ref cursor, events.Add);
        FnHotkeyService.ParseRecords(entry, 160, default, ref cursor, events.Add);
        if (cursor != 2 || !events.SequenceEqual([-257])) throw new Exception("Stale log event replay");
        var claim = new byte[160];
        BitConverter.GetBytes(160).CopyTo(claim, 0);
        claim[8] = 1;
        claim[26] = 1;
        claim[36] = 104;
        Encoding.Unicode.GetBytes("CCDCHUService\0").CopyTo(claim, 56);
        Encoding.Unicode.GetBytes("dchu^110\0").CopyTo(claim, 104);
        uint claimCursor = 1;
        int claims = 0;
        FnHotkeyService.ParseRecords(claim, 160, default, ref claimCursor, _ => { }, () => claims++);
        FnHotkeyService.ParseRecords(claim, 160, default, ref claimCursor, _ => { }, () => claims++);
        if (claimCursor != 2 || claims != 1) throw new Exception("DCHUService OutLog claim was not detected once");
    }
}
