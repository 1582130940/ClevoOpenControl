// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using ClevoOpenControl.Models;

namespace ClevoOpenControl.Services.Hardware;

// All I/O used by a lighting edit. Tests supply the entire transport, never a mixture
// of mock and real commands. No HID, WMI or package-44 live readback is assumed.
internal interface ILightingTransport
{
    byte[]? ReadPage(int page);
    bool WriteApp(int address, byte[] bytes);
    bool SetTimer(uint command);
    bool SetBootLight(bool enabled);
    int? ReadWhite();
    bool SetWhite(int level);
    bool SetPerKey(KeyboardState state);
    bool SetLevel(int brightness, int speedIndex, bool enabled);
    bool SetZones(byte[] payload);
    bool SetLegacyDchu(uint packet);
    bool SetLegacyWmi(uint packet);
    bool SetBar(int mode, int brightness, int speed, int palette, bool restoring);
}

/// <summary>
/// One operation under the hardware write gate. Keep exact preimages, including zeroes,
/// matrix padding and inactive slots. A failed transport call may already have mutated
/// the device, so register compensation BEFORE each attempt. Never write a whole shared page.
/// </summary>
internal sealed class LightingWrite(ILightingTransport io)
{
    internal ILightingTransport Io => io;
    private readonly Dictionary<int, byte[]?> _original = [];
    private readonly List<(int Address, byte[] Expected)> _writes = [];
    private readonly List<(string Name, Func<bool>? Restore)> _commands = [];

    internal byte[]? Page(int page)
    {
        if (!_original.TryGetValue(page, out var data))
            _original[page] = data = io.ReadPage(page) is { Length: 256 } raw ? raw.ToArray() : null;
        return data;
    }

    // LightBarService performs its own AppSettings write as part of Apply.
    internal bool Expect(int address, byte[] bytes)
    {
        if (Page(address / 256) is null || address % 256 + bytes.Length > 256) return false;
        _writes.Add((address, bytes.ToArray()));
        return true;
    }

    internal bool Write(int address, params byte[] bytes) => Expect(address, bytes) && io.WriteApp(address, bytes);

    internal bool Send(string name, Func<bool> send, Func<bool>? restore)
    {
        _commands.Add((name, restore));
        return send();
    }

    internal bool Verify(bool restoring = false)
    {
        bool ok = true;
        foreach (var group in _writes.GroupBy(w => w.Address / 256))
        {
            byte[]? page = null;
            try { page = io.ReadPage(group.Key); }
            catch (Exception ex) { Report($"page {group.Key} read failed: {ex.Message}"); }
            // Later writes may replace part of an earlier range during a reset.
            // Verify only the final value at each touched offset, never page padding.
            var expected = new Dictionary<int, byte>();
            foreach (var (address, bytes) in group)
                for (int i = 0; i < bytes.Length; ++i)
                {
                    int offset = address % 256 + i;
                    expected[offset] = restoring ? _original[group.Key]![offset] : bytes[i];
                }
            if (page is { Length: 256 } && expected.All(pair => page[pair.Key] == pair.Value)) continue;
            Report($"{(restoring ? "rollback" : "write")} could not be verified on page {group.Key}");
            ok = false;
        }
        return ok;
    }

    internal void Rollback()
    {
        // Restore live commands first: the bar operation can itself change its persisted
        // block. Then put back the exact bytes, not a re-encoded UI/saved-settings snapshot.
        for (int i = _commands.Count - 1; i >= 0; --i)
        {
            var (name, restore) = _commands[i];
            if (restore is null) Report($"{name} rollback skipped: no confirmed previous value");
            else Attempt(name, restore);
        }
        for (int i = _writes.Count - 1; i >= 0; --i)
        {
            var (address, bytes) = _writes[i];
            var original = _original[address / 256]!.AsSpan(address % 256, bytes.Length).ToArray();
            Attempt($"AppSettings {address}", () => io.WriteApp(address, original));
        }
        Verify(restoring: true);
    }

    private static void Attempt(string name, Func<bool> restore)
    {
        try { if (!restore()) Report($"{name} rollback failed"); }
        catch (Exception ex) { Report($"{name} rollback failed: {ex.Message}"); }
    }

    internal static void Report(string message)
    {
        if (!AppEnvironment.IsSafeMode) AppEnvironment.Log("Lighting: " + message);
    }
}
