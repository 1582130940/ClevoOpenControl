// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;

namespace ClevoOpenControl.Services;

/// <summary>Application paths, version formatting and lightweight file logging.</summary>
public static class AppEnvironment
{
    public const string AppName = "Clevo Open Control";
    public const string AppId = "ClevoOpenControl";
    public const string GitHubOwner = "1582130940";
    public const string GitHubRepo = "ClevoOpenControl";

    public static bool IsSafeMode { get; private set; }
    public static bool IsAutoStartLaunch { get; private set; }

    public static string AppDataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppId);

    public static string LogDir { get; } = Path.Combine(AppDataDir, "logs");
    public static string SettingsFile { get; } = Path.Combine(AppDataDir, "settings.json");
    public static string BaseDirectory { get; } = AppContext.BaseDirectory;
    public static string ComboKeyDir { get; } = @"C:\ComboKey";

    public static void ParseArgs(string[] args)
    {
        IsSafeMode = args.Any(a => a.Equals("--safe-mode", StringComparison.OrdinalIgnoreCase));
        IsAutoStartLaunch = args.Any(a => a.Equals("--autostart", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Returns "0.0.0.14 1234abcd" built from InformationalVersion set by the build script.</summary>
    public static string VersionDisplay
    {
        get
        {
            var asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
            var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
            {
                var plus = info.IndexOf('+');
                if (plus > 0)
                {
                    var ver = info[..plus];
                    var hash = info[(plus + 1)..];
                    if (hash.Length > 8) hash = hash[..8];
                    return $"{ver} {hash}";
                }
            }

            var v = asm.GetName().Version;
            var fallback = v is null ? "0.0.0.14" : $"{Math.Max(v.Major, 0)}.{v.Minor}.{v.Build}.{Math.Max(v.Revision, 0)}";
            return $"{fallback} 00000000";
        }
    }

    public static string VersionOnly => VersionDisplay.Split(' ')[0];
    public static string CommitShort => VersionDisplay.Split(' ').LastOrDefault() ?? "00000000";

    public static string ReleaseUrl => $"https://github.com/{GitHubOwner}/{GitHubRepo}/releases/latest";

    public static void EnsureDirectories()
    {
        try
        {
            Directory.CreateDirectory(AppDataDir);
            Directory.CreateDirectory(LogDir);
        }
        catch { /* logging must never break startup */ }
    }

    public static void Log(string message, Exception? ex = null)
    {
        try
        {
            EnsureDirectories();
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}";
            if (ex is not null) line += $" | {ex.GetType().Name}: {ex.Message}";
            File.AppendAllText(Path.Combine(LogDir, "app.log"), line + Environment.NewLine, Encoding.UTF8);
        }
        catch { }
    }

    public static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Log("OpenUrl failed", ex); }
    }

    public static string HexColor(int rgb) => $"#{rgb & 0xFFFFFF:X6}";

    public static bool TryParseHexColor(string? text, out int rgb)
    {
        rgb = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().TrimStart('#');
        if (s.Length == 3) s = string.Concat(s.Select(c => $"{c}{c}"));
        if (s.Length != 6 || !int.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out var value)) return false;
        rgb = value & 0xFFFFFF;
        return true;
    }
}
