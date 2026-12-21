// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Xml;
using System.Xml.Linq;
using ClevoOpenControl.Models;
using Microsoft.Win32;

namespace ClevoOpenControl.Services;

/// <summary>
/// Reads existing Control Center settings (registry + C:\ComboKey\profile_Fan.xml) so the
/// user's current configuration can be imported. Unsupported CC options are ignored.
/// </summary>
public sealed class CcCompatibilityService
{
    public sealed class Snapshot
    {
        public string? Language { get; set; }
        public string? CurrentMode { get; set; }
        public int? FanMode { get; set; }
        public int? KeyboardBrightness { get; set; }
        public int? KeyboardSpeed { get; set; }
        public int? KeyboardMode { get; set; }
        public int? KeyboardStatus { get; set; }
        public int? KeyboardSleepTimerRaw { get; set; }
        public (int R, int G, int B)? BreathColor { get; set; }
        public (int R, int G, int B)? BlinkColor { get; set; }
        public (int R, int G, int B)? RippleColor { get; set; }
        public (int R, int G, int B)? FnColor { get; set; }
        public (int R, int G, int B)? FadeColor { get; set; }
        public (int R, int G, int B)? StaticColor { get; set; }
        public List<ImportedFanProfile> FanProfiles { get; } = [];
        public List<string> Warnings { get; } = [];
    }

    public sealed class ImportedFanProfile
    {
        public int PowerModeId { get; set; }
        public int FanId { get; set; }
        public string Name { get; set; } = string.Empty;
        public Dictionary<int, byte[]> DutyTemp { get; set; } = [];
    }

    public bool IsControlCenterInstalled()
    {
        try
        {
            if (Directory.Exists(@"C:\Program Files (x86)\ControlCenter")) return true;
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\ControlCenter2.0");
            return key is not null;
        }
        catch { return false; }
    }

    public Snapshot ReadSnapshot()
    {
        var s = new Snapshot();
        if (AppEnvironment.IsSafeMode) return s;
        try
        {
            using var cc = Registry.CurrentUser.OpenSubKey(@"Software\ControlCenter2.0");
            if (cc is not null)
            {
                s.Language = cc.GetValue("language")?.ToString();
                s.CurrentMode = cc.GetValue("CurrentMode")?.ToString();
                s.KeyboardBrightness = TryInt(cc.GetValue("LED\0KBbrightness")) ?? TryInt(ReadValue(cc, "LED", "KBbrightness"));
                s.KeyboardSpeed = TryInt(ReadValue(cc, "LED", "KBSpeed"));
                s.KeyboardMode = TryInt(ReadValue(cc, "LED", "EffectMode"));
                s.KeyboardStatus = TryInt(ReadValue(cc, "LED", "KBStatus"));
                s.KeyboardSleepTimerRaw = TryInt(ReadValue(cc, "LED", "KBSleepTimer"));
                s.StaticColor = ReadColor(cc, "LED\\PKB\\Static");
                s.BreathColor = ReadColor(cc, "LED\\PKB", "Breath");
                s.BlinkColor = ReadColor(cc, "LED\\PKB", "Blink");
                s.RippleColor = ReadColor(cc, "LED\\PKB", "Ripple");
                s.FnColor = ReadColor(cc, "LED\\PKB", "Fn");
                s.FadeColor = ReadColor(cc, "LED\\PKB", "Fade");
                using var ec = cc.OpenSubKey("EC");
                s.FanMode = TryInt(ec?.GetValue("FanMode"));
            }
        }
        catch (Exception ex) { s.Warnings.Add("Registry: " + ex.Message); }

        try
        {
            var profile = Path.Combine(AppEnvironment.ComboKeyDir, "profile_Fan.xml");
            if (File.Exists(profile))
            {
                if (AppEnvironment.IsReparsePointOrParent(profile)) s.Warnings.Add("Unsafe profile_Fan.xml path");
                else ReadFanXml(profile, s);
            }
        }
        catch (Exception ex) { s.Warnings.Add("profile_Fan.xml: " + ex.Message); }
        return s;
    }

    private static object? ReadValue(RegistryKey cc, string subKey, string name)
    {
        using var k = cc.OpenSubKey(subKey);
        return k?.GetValue(name);
    }

    private static int? TryInt(object? value)
    {
        if (value is null) return null;
        try { return Convert.ToInt32(value); } catch { return null; }
    }

    private static (int R, int G, int B)? ReadColor(RegistryKey cc, string subKey, string? prefix = null)
    {
        using var k = cc.OpenSubKey(subKey);
        if (k is null) return null;
        string p = prefix ?? string.Empty;
        int? r = TryInt(k.GetValue(p + "R"));
        int? g = TryInt(k.GetValue(p + "G"));
        int? b = TryInt(k.GetValue(p + "B"));
        if (r.HasValue || g.HasValue || b.HasValue)
            return (Math.Clamp(r ?? 0, 0, 255), Math.Clamp(g ?? 0, 0, 255), Math.Clamp(b ?? 0, 0, 255));
        return null;
    }

    private static void ReadFanXml(string path, Snapshot s)
    {
        var fileInfo = new FileInfo(path);
        if (!fileInfo.Exists || fileInfo.Length > 2 * 1024 * 1024)
        {
            s.Warnings.Add("profile_Fan.xml: file missing or larger than 2 MB");
            return;
        }
        using var reader = XmlReader.Create(path, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 2 * 1024 * 1024,
        });
        var doc = XDocument.Load(reader);
        var root = doc.Root;
        if (root is null) return;
        foreach (var node in root.Elements())
        {
            if (s.FanProfiles.Count >= 256) break;
            var profile = new ImportedFanProfile
            {
                PowerModeId = int.TryParse(node.Attribute("PowerModeID")?.Value, out var pm) ? pm : 0,
                FanId = int.TryParse(node.Attribute("FanID")?.Value, out var fid) ? fid : 0,
                Name = node.Attribute("Name")?.Value ?? string.Empty,
            };
            foreach (var child in node.Elements("CustomFan"))
            {
                int module = int.TryParse(child.Attribute("FanModule")?.Value, out var m) ? m : 0;
                int index = int.TryParse(child.Attribute("index")?.Value, out var idx) ? idx : -1;
                int duty = int.TryParse(child.Attribute("duty")?.Value, out var d) ? d : 0;
                int temp = int.TryParse(child.Attribute("temp")?.Value, out var t) ? t : 0;
                if (index < 0 || index >= FanCurve.PointCount) continue;
                if (!profile.DutyTemp.TryGetValue(module, out var arr))
                {
                    arr = new byte[20];
                    profile.DutyTemp[module] = arr;
                }
                arr[index * 2] = (byte)Math.Clamp(duty, 0, 100);
                arr[index * 2 + 1] = (byte)Math.Clamp(temp, 0, 120);
            }
            s.FanProfiles.Add(profile);
        }
    }

    /// <summary>Merges readable CC values into our settings. Returns true if anything changed.</summary>
    public bool ImportInto(Snapshot s, AppSettings settings)
    {
        bool changed = false;
        if (!string.IsNullOrWhiteSpace(s.Language))
        {
            string lang = s.Language.ToLowerInvariant() switch
            {
                var l when l.Contains("zh-cn") || l.Contains("zh_cn") => "zh-CN",
                var l when l.Contains("zh-tw") || l.Contains("zh_tw") => "zh-TW",
                var l when l.StartsWith("en") => "en",
                _ => "auto",
            };
            settings.Language = lang;
            changed = true;
        }
        if (s.CurrentMode is not null)
        {
            settings.LastPowerMode = s.CurrentMode.ToLowerInvariant() switch
            {
                "performance" => PowerMode.Performance,
                "powersaving" => PowerMode.PowerSaving,
                "quiet" or "quiet_plus" => PowerMode.Quiet,
                _ => PowerMode.Entertainment,
            };
            changed = true;
        }
        if (s.FanMode is >= 0 and <= 9 && Enum.IsDefined(typeof(FanMode), s.FanMode.Value))
        {
            settings.FanModeByPowerMode.Set(settings.LastPowerMode, (FanMode)s.FanMode.Value);
            changed = true;
        }
        if (s.KeyboardBrightness is >= 0 and <= 4) { settings.Keyboard.Brightness = s.KeyboardBrightness.Value; changed = true; }
        if (s.KeyboardSpeed is >= 1 and <= 3) { settings.Keyboard.Speed = s.KeyboardSpeed.Value; changed = true; }
        if (s.KeyboardMode is not null && Enum.IsDefined(typeof(KeyboardEffect), s.KeyboardMode.Value))
        {
            settings.Keyboard.Effect = (KeyboardEffect)s.KeyboardMode.Value;
            changed = true;
        }
        if (s.KeyboardStatus is not null) { settings.Keyboard.Enabled = s.KeyboardStatus.Value != 0; changed = true; }
        if (s.KeyboardSleepTimerRaw is not null)
        {
            int raw = s.KeyboardSleepTimerRaw.Value;
            bool disabled = (raw & unchecked((int)0x80000000)) != 0;
            int seconds = raw & 0x0FFFFFFF;
            if (seconds >= 5) settings.Keyboard.SleepTimerSeconds = seconds;
            settings.Keyboard.SleepTimerEnabled = !disabled;
            changed = true;
        }
        if (s.BreathColor is { } bc) { settings.Keyboard.BreatheColor = Rgb(bc); changed = true; }
        if (s.BlinkColor is { } bl) { settings.Keyboard.BlinkColor = Rgb(bl); changed = true; }
        if (s.RippleColor is { } rc) { settings.Keyboard.RippleColor = Rgb(rc); changed = true; }
        if (s.FnColor is { } fc) { settings.Keyboard.FnColor = Rgb(fc); changed = true; }
        if (s.FadeColor is { } fd) { settings.Keyboard.FadeColor = Rgb(fd); changed = true; }
        if (s.StaticColor is { } sc) { settings.Keyboard.DefaultColor = Rgb(sc); changed = true; }

        if (s.FanProfiles.Count > 0)
        {
            foreach (var profile in s.FanProfiles)
            {
                PowerMode mode = PowerModeExtensions.FromHardware((byte)Math.Clamp(profile.PowerModeId, 0, 3));
                int fan = profile.FanId is >= 0 and <= 3 ? profile.FanId : 0;
                foreach (var (module, arr) in profile.DutyTemp)
                {
                    if (module is < 0 or > 3) continue;
                    // FanModule names the physical fan (0..3) inside the power-mode profile.
                    int fanIndex = module >= 0 ? module : fan;
                    var curve = settings.GetFanCurve(mode, fanIndex);
                    for (int i = 0; i < FanCurve.PointCount; i++)
                    {
                        curve.Points[i].Duty = arr[i * 2];
                        curve.Points[i].Temperature = arr[i * 2 + 1];
                    }
                    changed = true;
                }
            }
        }
        return changed;
    }

    private static int Rgb((int R, int G, int B) c) => (c.R << 16) | (c.G << 8) | c.B;
}
