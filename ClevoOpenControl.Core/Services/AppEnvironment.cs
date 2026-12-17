// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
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
    private const long MaxLogBytes = 512 * 1024;
    private const int MaxLogBackups = 1;
    private static readonly TimeSpan LogDedupWindow = TimeSpan.FromSeconds(30);
    private static readonly object LogGate = new();
    private static string _lastLogKey = string.Empty;
    private static DateTime _lastLogUtc = DateTime.MinValue;
    private static int _logRetentionDays = 3;

    /// <summary>Number of days to keep log files; configurable in Settings (3 / 7 / 15 / 30).</summary>
    public static int LogRetentionDays
    {
        get => _logRetentionDays;
        set => _logRetentionDays = value is 3 or 7 or 15 or 30 ? value : 3;
    }

    /// <summary>Deletes logs older than the current retention setting.</summary>
    public static void ApplyLogRetention() => CleanupLogs();
    public static string BaseDirectory { get; } = AppContext.BaseDirectory;
    public static string ComboKeyDir { get; } = @"C:\ComboKey";

    public static void ParseArgs(string[] args)
    {
        IsSafeMode = args.Any(a => a.Equals("--safe-mode", StringComparison.OrdinalIgnoreCase));
        IsAutoStartLaunch = args.Any(a => a.Equals("--autostart", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Returns "0.0.2.10 1234abcd" built from InformationalVersion set by the build script.</summary>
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
            var fallback = v is null ? "0.0.2.10" : $"{Math.Max(v.Major, 0)}.{v.Minor}.{v.Build}.{Math.Max(v.Revision, 0)}";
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
            CleanupLogs();
        }
        catch { /* logging must never break startup */ }
    }

    /// <summary>Removes stale rotated logs and logs older than the retention window.</summary>
    private static void CleanupLogs()
    {
        try
        {
            if (!Directory.Exists(LogDir)) return;
            var cutoff = DateTime.UtcNow.AddDays(-Math.Clamp(_logRetentionDays, 1, 30));
            foreach (var file in Directory.EnumerateFiles(LogDir, "*.log*"))
            {
                string name = Path.GetFileName(file);
                if (!name.StartsWith("app.log", StringComparison.OrdinalIgnoreCase) &&
                    !name.StartsWith("setup-helper.log", StringComparison.OrdinalIgnoreCase)) continue;
                var info = new FileInfo(file);
                bool rotated = name.EndsWith(".1", StringComparison.OrdinalIgnoreCase);
                bool tooOld = info.LastWriteTimeUtc < cutoff;
                if (tooOld || (rotated && info.Length > MaxLogBytes))
                {
                    try { info.Delete(); } catch { }
                }
            }
        }
        catch { }
    }

    /// <summary>
    /// Appends one log line with size rotation (one .1 backup) and short duplicate suppression
    /// so repeated errors do not spam the disk or grow logs unbounded. Logging is event-driven;
    /// there is no periodic telemetry logging.
    /// </summary>
    public static void Log(string message, Exception? ex = null)
    {
        try
        {
            var key = ex is null ? message : $"{message} | {ex.GetType().Name}: {ex.Message}";
            lock (LogGate)
            {
                var now = DateTime.UtcNow;
                if (key == _lastLogKey && now - _lastLogUtc < LogDedupWindow) return;
                _lastLogKey = key;
                _lastLogUtc = now;
                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {key}";
                if (!Directory.Exists(LogDir)) Directory.CreateDirectory(LogDir);
                var path = Path.Combine(LogDir, "app.log");
                if (File.Exists(path) && new FileInfo(path).Length + Encoding.UTF8.GetByteCount(line) + 2 > MaxLogBytes)
                {
                    var backup = path + ".1";
                    try
                    {
                        if (File.Exists(backup)) File.Delete(backup);
                        File.Move(path, backup);
                    }
                    catch { try { File.WriteAllText(path, string.Empty); } catch { } }
                }
                File.AppendAllText(path, line + Environment.NewLine, Encoding.UTF8);
                // Keep at most MaxLogBackups rotated files.
                for (int i = MaxLogBackups + 1; i <= MaxLogBackups + 4; i++)
                {
                    var extra = $"{path}.{i}";
                    if (File.Exists(extra)) { try { File.Delete(extra); } catch { } }
                }
            }
        }
        catch { }
    }

    /// <summary>
    /// Releases unused managed heap and trims the process working set (pages can be paged out
    /// and faulted back on demand). Called after startup settles, when hiding to the tray and
    /// when minimizing; this keeps the tray footprint close to the true live set.
    /// </summary>
    public static void TrimWorkingSet()
    {
        try
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false, compacting: false);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
        }
        catch { }
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize);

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
