// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Services;

namespace ClevoOpenControl.Tests;

internal static class AutoStartTests
{
    internal static void Run()
    {
        const string exe = @"C:\Program Files\Clevo Open Control\ClevoOpenControl.exe";
        if (!AutoStartService.IsOwnAction(exe.ToLowerInvariant(), "--autostart", exe) ||
            AutoStartService.IsOwnAction(exe, "--exit", exe) ||
            AutoStartService.IsOwnAction(@"D:\Other\ClevoOpenControl.exe", "--autostart", exe))
            throw new Exception("Logon task ownership is not restricted to this installation");

        var calls = new List<bool>();
        bool Apply(bool value) { calls.Add(value); return true; }
        bool saved = false;
        if (AutoStartService.ApplyChoice(false, true, _ => false, _ => saved = true) || saved)
            throw new Exception("Saved an unsuccessful task change");
        if (AutoStartService.ApplyChoice(true, false, Apply, _ => false) || !calls.SequenceEqual([false, true]))
            throw new Exception("Failed to restore startup after a failed save");
        calls.Clear();
        if (AutoStartService.ApplyChoice(false, true, v => Apply(v) && v, _ => false) || !calls.SequenceEqual([true, false]))
            throw new Exception("Failed rollback reported success");
        calls.Clear();
        if (!AutoStartService.ApplyChoice(false, true, Apply, v => saved = v) || !saved || !calls.SequenceEqual([true]))
            throw new Exception("Verified task choice was not persisted once");
        foreach (bool selected in new[] { true, false })
        {
            bool? pending = true; // A previous interrupted setup must not leak its selection.
            bool running = true;
            calls.Clear();
            bool Step(string step) => AutoStartService.InstallerChoice(step, v => pending = v, () => pending,
                choice => AutoStartService.ApplyChoice(running, choice, v => { running = v; return Apply(v); }, _ => true));
            if (!Step("begin") || (selected && !Step("select")) || calls.Count != 0 || !running ||
                !Step("apply") || running != selected || calls.Count != (selected ? 0 : 1))
                throw new Exception("Setup changed the task before the final choice or removed an existing enabled task");
            pending = null;
            if (Step("apply") || Step("unknown")) throw new Exception("Invalid setup choice must be rejected");
        }
        calls.Clear();
        if (!AutoStartService.ApplyChoice(false, false, Apply, _ => true, repair: true) ||
            !calls.SequenceEqual([false])) throw new Exception("Disabled task or legacy entry was left behind");
        var settings = new SettingsService();
        if (!AutoStartService.SaveChoice(settings, false) || settings.Current.AutoStart || AutoStartService.TryReadEnabled(out _))
            throw new Exception("Preview must simulate logon settings without querying tasks");
    }
}
