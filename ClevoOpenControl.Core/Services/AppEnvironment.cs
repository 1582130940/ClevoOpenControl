// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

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

    /// <summary>True when the current process has an elevated administrator token.</summary>
    public static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    public static string BaseDirectory { get; } = AppContext.BaseDirectory;
    public static string InstallDirectory { get; } = NormalizeDirectoryPath(BaseDirectory);
    public static string DriverDirectory => Path.Combine(InstallDirectory, "drivers");
    /// <summary>
    /// True when running from an installed copy registered by the installer. Local source/build
    /// outputs keep their data and logs beside the binaries so they never mix with installed logs.
    /// </summary>
    public static bool IsInstalledCopy { get; } = DetectInstalledCopy();
    public static string UserDataRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppId);
    private static string DataRoot { get; } = IsInstalledCopy ? UserDataRoot : Path.Combine(InstallDirectory, "data");
    public static string AppDataDir => IsSafeMode ? Path.Combine(DataRoot, "preview") : DataRoot;
    public static string LogDir => IsSafeMode ? Path.Combine(AppDataDir, "logs") : IsInstalledCopy ? Path.Combine(UserDataRoot, "logs") : Path.Combine(InstallDirectory, "logs");
    public static string SettingsFile => Path.Combine(AppDataDir, "settings.json");
    private const long MaxLogBytes = 512 * 1024;
    private const int MaxLogBackups = 1;
    private static readonly TimeSpan LogDedupWindow = TimeSpan.FromMinutes(5);
    private static readonly object LogGate = new();
    private static readonly Dictionary<string, DateTime> RecentLogKeys = new(StringComparer.Ordinal);
    private static readonly object LogOnceGate = new();
    private static readonly HashSet<string> LoggedOnceKeys = new(StringComparer.Ordinal);
    private static int _logRetentionDays = 3;

    /// <summary>Number of days to keep log files; configurable in Settings (3 / 7 / 15 / 30).</summary>
    public static int LogRetentionDays
    {
        get => _logRetentionDays;
        set => _logRetentionDays = value is 3 or 7 or 15 or 30 ? value : 3;
    }

    /// <summary>Deletes logs older than the current retention setting.</summary>
    public static void ApplyLogRetention() => CleanupLogs();
    public static string ComboKeyDir { get; } = @"C:\ComboKey";

    public static void ParseArgs(string[] args)
    {
        IsSafeMode = args.Any(a => a.Equals("--safe-mode", StringComparison.OrdinalIgnoreCase));
        IsAutoStartLaunch = args.Any(a => a.Equals("--autostart", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Application version and abbreviated source revision.</summary>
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
            var fallback = v is null ? "0.0.0.0" : $"{Math.Max(v.Major, 0)}.{v.Minor}.{v.Build}.{Math.Max(v.Revision, 0)}";
            return $"{fallback} 00000000";
        }
    }

    public static string VersionOnly => VersionDisplay.Split(' ')[0];
    public static string CommitShort => VersionDisplay.Split(' ').LastOrDefault() ?? "00000000";

    private const string ReleasesPage = $"https://github.com/{GitHubOwner}/{GitHubRepo}/releases";
    public static string ReleaseUrl => ReleasesPage + "/latest";

    public static string ResolveReleaseUrl(string? savedUrl, string? cachedUrl)
    {
        // A web URL in saved settings or a feed is not necessarily a release page for this project.
        static string? ReleasePage(string? url)
        {
            if (!TryGetWebUri(url, out var uri) || !uri.IsWellFormedOriginalString()) return null;
            string page = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
            return page.Equals(ReleasesPage, StringComparison.OrdinalIgnoreCase) ||
                   page.Equals(ReleaseUrl, StringComparison.OrdinalIgnoreCase) ||
                   page.StartsWith(ReleasesPage + "/tag/", StringComparison.OrdinalIgnoreCase)
                ? uri.AbsoluteUri : null;
        }

        return ReleasePage(savedUrl) ?? ReleasePage(cachedUrl) ?? ReleaseUrl;
    }

    public static void EnsureDirectories()
    {
        try
        {
            if (IsReparsePoint(AppDataDir) || IsReparsePoint(LogDir)) return;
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
            if (!Directory.Exists(LogDir) || IsReparsePoint(LogDir) || IsReparsePoint(AppDataDir)) return;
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
    /// Appends one diagnostic line. Use this for failures, incomplete/partial results and
    /// exceptional state changes; normal successful actions stay silent because the UI already
    /// confirms them. Duplicate messages are suppressed for five minutes so polling failures do
    /// not flood the file.
    /// </summary>
    public static void Log(string message, Exception? ex = null,
        [CallerMemberName] string? member = null, [CallerLineNumber] int line = 0)
    {
        try
        {
            string key = message;
            if (ex is not null)
            {
                var chain = new StringBuilder();
                for (var current = ex; current is not null; current = current.InnerException)
                {
                    if (chain.Length > 0) chain.Append(" -> ");
                    chain.Append(current.GetType().Name).Append(": ").Append(current.Message);
                }
                key = $"{message} | {chain}";
            }
            if (key.Length > 4096) key = key[..4096];
            key = key.Replace('\r', ' ').Replace('\n', ' ');
            lock (LogGate)
            {
                var now = DateTime.UtcNow;
                if (RecentLogKeys.TryGetValue(key, out var last) && now - last < LogDedupWindow) return;
                if (RecentLogKeys.Count > 256)
                {
                    foreach (var stale in RecentLogKeys.Where(pair => now - pair.Value >= LogDedupWindow)
                                 .Select(pair => pair.Key).ToArray())
                        RecentLogKeys.Remove(stale);
                    // All entries can be fresh under a burst of distinct messages; cap the cache
                    // so it stays bounded instead of growing with every unique key.
                    if (RecentLogKeys.Count >= 512) RecentLogKeys.Clear();
                }
                RecentLogKeys[key] = now;
                var text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{member ?? "?"}:{line}] {key}";
                if (ex is not null) text += Environment.NewLine + ex;
                if (IsReparsePoint(LogDir) || IsReparsePoint(AppDataDir)) return;
                if (!Directory.Exists(LogDir)) Directory.CreateDirectory(LogDir);
                var path = Path.Combine(LogDir, "app.log");
                if (IsReparsePoint(path)) return;
                if (File.Exists(path) && new FileInfo(path).Length + Encoding.UTF8.GetByteCount(text) + 2 > MaxLogBytes)
                {
                    var backup = path + ".1";
                    try
                    {
                        if (IsReparsePoint(backup)) return;
                        if (File.Exists(backup)) File.Delete(backup);
                        File.Move(path, backup);
                    }
                    catch { try { if (!IsReparsePoint(path)) File.WriteAllText(path, string.Empty); } catch { } }
                }
                File.AppendAllText(path, text + Environment.NewLine, Encoding.UTF8);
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

    /// <summary>Logs a diagnostic once per process; used for repeated unhandled hotkey events.</summary>
    public static void LogOnce(string key, string message, Exception? ex = null,
        [CallerMemberName] string? member = null, [CallerLineNumber] int line = 0)
    {
        lock (LogOnceGate)
        {
            // Cap the key set at 1024 entries so repeated unique keys cannot grow it without limit.
            if (LoggedOnceKeys.Count >= 1024) return;
            if (!LoggedOnceKeys.Add(key)) return;
        }
        Log(message, ex, member, line);
    }

    private static bool DetectInstalledCopy()
    {
        try
        {
            string current = InstallDirectory;
            foreach (RegistryHive hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            {
                foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    try
                    {
                        using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                        using var key = baseKey.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{AppId}");
                        if (key?.GetValue("InstallLocation") is string location && !string.IsNullOrWhiteSpace(location))
                        {
                            string installDir = NormalizeDirectoryPath(location.Trim());
                            if (string.Equals(current, installDir, StringComparison.OrdinalIgnoreCase)) return true;
                        }
                    }
                    catch { }
                }
            }
            if (File.Exists(Path.Combine(current, "uninstall.exe"))) return true;
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            return IsSameOrUnder(current, programFiles) || IsSameOrUnder(current, programFilesX86);
        }
        catch
        {
            return false;
        }
    }

    private static string NormalizeDirectoryPath(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static string TrimDirectory(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    public static bool IsSameOrUnder(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(root)) return false;
        string normalizedPath = TrimDirectory(Path.GetFullPath(path));
        string normalizedRoot = TrimDirectory(Path.GetFullPath(root));
        return normalizedPath.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
               normalizedPath.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True when the path exists and is a symbolic link, junction or other reparse point.
    /// Missing paths return false; unexpected attribute errors fail closed.
    /// </summary>
    public static bool IsReparsePoint(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            return (attributes & FileAttributes.ReparsePoint) != 0;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch { return true; }
    }

    /// <summary>True when the path or its parent directory is a reparse point.</summary>
    public static bool IsReparsePointOrParent(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (IsReparsePoint(path)) return true;
        try
        {
            string? parent = Path.GetDirectoryName(Path.GetFullPath(path));
            return !string.IsNullOrEmpty(parent) && IsReparsePoint(parent);
        }
        catch { return true; }
    }

    /// <summary>
    /// Writes a file through a fresh same-directory temporary file and an atomic replace, so a
    /// pre-created link at the temporary path cannot redirect an elevated write.
    /// </summary>
    public static void WriteAllTextAtomic(string path, string text) =>
        WriteAllBytesAtomic(path, Encoding.UTF8.GetBytes(text));

    public static void WriteAllBytesAtomic(string path, ReadOnlySpan<byte> data)
    {
        string temporary = PrepareAtomicWrite(path, out FileStream stream);
        try
        {
            using (stream)
            {
                stream.Write(data);
                stream.Flush(flushToDisk: false);
            }
            File.Move(temporary, path, true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
        }
    }

    public static async Task WriteAllBytesAtomicAsync(string path, byte[] data, CancellationToken cancellationToken = default)
    {
        string temporary = PrepareAtomicWrite(path, out FileStream stream);
        try
        {
            using (stream)
            {
                await stream.WriteAsync(data.AsMemory(), cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            File.Move(temporary, path, true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
        }
    }

    private static string PrepareAtomicWrite(string path, out FileStream stream)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            if (IsReparsePoint(directory)) throw new IOException("Refusing to write through a reparse point directory.");
            Directory.CreateDirectory(directory);
        }
        if (IsReparsePoint(path)) throw new IOException("Refusing to replace a reparse point.");
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096,
            FileOptions.Asynchronous);
        return temporary;
    }

    /// <summary>Accepts only absolute http/https URLs for shell launching.</summary>
    public static bool TryGetWebUri(string? url, out Uri uri)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            uri = null!;
            return false;
        }
        uri = parsed;
        return true;
    }

    public static void OpenUrl(string url)
    {
        try
        {
            // Only hand web URLs to the shell; never pass file:, script or custom URI schemes
            // that could be supplied by release metadata or cached profile data.
            if (!TryGetWebUri(url, out var uri))
            {
                Log("OpenUrl rejected non-http(s) URL");
                return;
            }
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex) { Log("OpenUrl failed", ex); }
    }

    /// <summary>
    /// Resolves a Windows system tool from System32 instead of relying on PATH or the current
    /// directory, so a working-directory or PATH hijack cannot substitute sc.exe/pnputil.exe.
    /// </summary>
    public static string SystemTool(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || Path.IsPathRooted(fileName)) return fileName;
        string system = Path.Combine(Environment.SystemDirectory, fileName);
        if (File.Exists(system)) return system;
        if (fileName.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase))
        {
            string legacy = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            if (File.Exists(legacy)) return legacy;
        }
        // Keep the absolute System32 path even when missing so Process.Start cannot fall back
        // to a same-named executable from PATH or the current directory.
        return system;
    }

    /// <summary>
    /// Resolves Windows PowerShell 5.1 first (present on every supported Windows build), then
    /// PowerShell 7 in its standard install locations. The AppX cleanup script is written to run
    /// on both versions.
    /// </summary>
    public static string? FindPowerShell()
    {
        string legacy = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (File.Exists(legacy)) return legacy;
        string system = Path.Combine(Environment.SystemDirectory, "powershell.exe");
        if (File.Exists(system)) return system;
        // Resolve PowerShell 7 from the Windows-known Program Files folder only; environment
        // variables such as ProgramW6432 can be influenced by the unprivileged parent process.
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            string candidate = Path.Combine(programFiles, "PowerShell", "7", "pwsh.exe");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public static bool RestartSystem()
    {
        if (IsSafeMode) return false;
        try
        {
            Process.Start(new ProcessStartInfo(SystemTool("shutdown.exe"), "/r /t 0")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            return true;
        }
        catch (Exception ex)
        {
            Log("Restart request failed", ex);
            return false;
        }
    }

    internal static ProcessStartInfo? CreateFolderStartInfo(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return null;
        // Pass the folder itself to the shell, not an argument for Explorer to parse.
        return new ProcessStartInfo(NormalizeDirectoryPath(path)) { UseShellExecute = true, Verb = "open" };
    }

    public static bool OpenFolder(string path, bool createIfMissing = false)
    {
        try
        {
            var info = CreateFolderStartInfo(path);
            if (info is null) return false;
            if (createIfMissing) Directory.CreateDirectory(info.FileName);
            if (!Directory.Exists(info.FileName)) return false;
            Process.Start(info);
            return true;
        }
        catch (Exception ex) { Log("Open folder failed", ex); return false; }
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
