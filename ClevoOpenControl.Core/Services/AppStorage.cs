// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace ClevoOpenControl.Services;

/// <summary>Shared JSON options for settings, diagnostics exports, caches and user curve files.</summary>
public static class AppJson
{
    public static JsonSerializerOptions CreateOptions() => new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static JsonSerializerOptions Options { get; } = CreateOptions();
}

public enum FileReadStatus
{
    Ok,
    Missing,
    Unsafe,
    TooLarge,
    Failed,
}

/// <summary>
/// Single document I/O layer for config files, caches, imports and exports. Reads enforce
/// size limits and refuse reparse points where applicable; writes go through a fresh
/// same-directory temporary file and atomic replace so a pre-created link cannot redirect
/// an elevated write.
/// </summary>
public static class AppFile
{
    public const long MaxConfigBytes = 4L * 1024 * 1024;
    public const long MaxImportBytes = 1L * 1024 * 1024;

    public static FileReadStatus TryReadText(string path, out string text, long maxBytes = MaxConfigBytes,
        bool checkReparse = true)
    {
        text = string.Empty;
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return FileReadStatus.Missing;
            if (checkReparse && AppEnvironment.IsReparsePointOrParent(path)) return FileReadStatus.Unsafe;
            if (!File.Exists(path)) return FileReadStatus.Missing;
            var info = new FileInfo(path);
            if (!info.Exists) return FileReadStatus.Missing;
            if (info.Length > maxBytes) return FileReadStatus.TooLarge;
            text = File.ReadAllText(path);
            return FileReadStatus.Ok;
        }
        catch
        {
            return FileReadStatus.Failed;
        }
    }

    public static string? ReadTextOrNull(string path, long maxBytes = MaxConfigBytes, bool checkReparse = true) =>
        TryReadText(path, out string text, maxBytes, checkReparse) == FileReadStatus.Ok ? text : null;

    public static FileReadStatus TryReadJson<T>(string path, out T? value, JsonSerializerOptions? options = null,
        long maxBytes = MaxConfigBytes, bool checkReparse = true)
    {
        value = default;
        var status = TryReadText(path, out string text, maxBytes, checkReparse);
        if (status != FileReadStatus.Ok) return status;
        try
        {
            value = JsonSerializer.Deserialize<T>(text, options ?? AppJson.Options);
            return value is null ? FileReadStatus.Failed : FileReadStatus.Ok;
        }
        catch
        {
            value = default;
            return FileReadStatus.Failed;
        }
    }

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

    /// <summary>Builds a ZIP archive through a temporary sibling file and replaces the target atomically.</summary>
    public static void WriteZipAtomic(string zipPath, Action<ZipArchive> write)
    {
        string temporary = PrepareAtomicWrite(zipPath, out FileStream stream);
        try
        {
            using (stream)
            {
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
                    write(archive);
            }
            File.Move(temporary, zipPath, true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
        }
    }

    /// <summary>
    /// Appends text to a log-style file, rotating to a single .1 backup once the limit is
    /// exceeded. Optionally skips a write whose text already ends the file (repeated runs).
    /// </summary>
    public static bool AppendTextRotating(string path, string text, long maxBytes, bool skipIdenticalTail = true)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrEmpty(text)) return false;
        if (AppEnvironment.IsReparsePointOrParent(path)) return false;
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length + Encoding.UTF8.GetByteCount(text) > maxBytes)
            {
                var backup = path + ".1";
                try
                {
                    if (AppEnvironment.IsReparsePoint(backup)) return false;
                    if (File.Exists(backup)) File.Delete(backup);
                    File.Move(path, backup);
                }
                catch { try { if (!AppEnvironment.IsReparsePoint(path)) File.WriteAllText(path, string.Empty); } catch { } }
            }
            if (skipIdenticalTail && File.Exists(path) && new FileInfo(path).Length > 0)
            {
                var tail = File.ReadAllText(path, Encoding.UTF8);
                if (tail.EndsWith(text, StringComparison.Ordinal)) return true;
            }
            File.AppendAllText(path, text, Encoding.UTF8);
            return true;
        }
        catch { return false; }
    }

    private static string PrepareAtomicWrite(string path, out FileStream stream)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            if (AppEnvironment.IsReparsePoint(directory)) throw new IOException("Refusing to write through a reparse point directory.");
            Directory.CreateDirectory(directory);
        }
        if (AppEnvironment.IsReparsePoint(path)) throw new IOException("Refusing to replace a reparse point.");
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096,
            FileOptions.Asynchronous);
        return temporary;
    }
}

/// <summary>Single diagnostic-log writer: bounded size, one rotated backup, duplicate suppression and retention cleanup.</summary>
public static class AppLog
{
    public const long MaxLogBytes = 512 * 1024;
    private const int MaxLogBackups = 1;
    private static readonly TimeSpan DedupWindow = TimeSpan.FromMinutes(5);
    private static readonly object Gate = new();
    private static readonly Dictionary<string, DateTime> RecentKeys = new(StringComparer.Ordinal);
    private static readonly object OnceGate = new();
    private static readonly HashSet<string> LoggedOnceKeys = new(StringComparer.Ordinal);

    public static void EnsureDirectories()
    {
        try
        {
            if (AppEnvironment.IsReparsePoint(AppEnvironment.AppDataDir) ||
                AppEnvironment.IsReparsePoint(AppEnvironment.LogDir)) return;
            Directory.CreateDirectory(AppEnvironment.AppDataDir);
            Directory.CreateDirectory(AppEnvironment.LogDir);
            Cleanup();
        }
        catch { /* logging must never break startup */ }
    }

    /// <summary>Removes stale rotated logs and trims log lines older than the retention window.</summary>
    public static void Cleanup()
    {
        try
        {
            string logDir = AppEnvironment.LogDir;
            if (!Directory.Exists(logDir) || AppEnvironment.IsReparsePoint(logDir) ||
                AppEnvironment.IsReparsePoint(AppEnvironment.AppDataDir)) return;
            int days = Math.Clamp(AppEnvironment.LogRetentionDays, 1, 30);
            var cutoffUtc = DateTime.UtcNow.AddDays(-days);
            var cutoffLocalDate = DateTime.Now.Date.AddDays(-days);
            foreach (var file in Directory.EnumerateFiles(logDir, "*.log*"))
            {
                string name = Path.GetFileName(file);
                if (!IsManagedLogFile(name)) continue;
                var info = new FileInfo(file);
                bool rotated = name.EndsWith(".1", StringComparison.OrdinalIgnoreCase);
                bool tooOld = info.LastWriteTimeUtc < cutoffUtc;
                if (tooOld || (rotated && info.Length > MaxLogBytes))
                {
                    try { info.Delete(); } catch { }
                    continue;
                }
                if (!rotated && info.Length > 0)
                    TrimExpiredLines(file, cutoffLocalDate);
            }
        }
        catch { }
    }

    /// <summary>Deletes rotated logs and empties active managed log files immediately.</summary>
    public static bool ClearAll()
    {
        try
        {
            string logDir = AppEnvironment.LogDir;
            if (!Directory.Exists(logDir) || AppEnvironment.IsReparsePoint(logDir) ||
                AppEnvironment.IsReparsePoint(AppEnvironment.AppDataDir)) return true;
            lock (Gate)
            {
                RecentKeys.Clear();
                foreach (var file in Directory.EnumerateFiles(logDir, "*.log*"))
                {
                    string name = Path.GetFileName(file);
                    if (!IsManagedLogFile(name) || AppEnvironment.IsReparsePoint(file)) continue;
                    try
                    {
                        File.Delete(file);
                    }
                    catch
                    {
                        try
                        {
                            using var stream = new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                            stream.SetLength(0);
                        }
                        catch { }
                    }
                }
            }
            return true;
        }
        catch { return false; }
    }

    private static bool IsManagedLogFile(string name) =>
        name.StartsWith("app.log", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("setup-helper.log", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("core-service.log", StringComparison.OrdinalIgnoreCase);

    internal static void TrimExpiredLines(string path, DateTime cutoffLocalDate)
    {
        try
        {
            if (AppEnvironment.IsReparsePoint(path)) return;
            string[] lines;
            lock (Gate)
            {
                using var readStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(readStream, Encoding.UTF8);
                var list = new List<string>();
                while (reader.ReadLine() is { } line) list.Add(line);
                lines = [.. list];
            }
            if (lines.Length == 0) return;

            var kept = new List<string>(lines.Length);
            bool keepCurrent = true;
            bool dropped = false;
            foreach (var line in lines)
            {
                if (TryParseLogLineDate(line, out var lineDate))
                    keepCurrent = lineDate >= cutoffLocalDate;
                if (keepCurrent) kept.Add(line);
                else dropped = true;
            }
            if (!dropped) return;

            lock (Gate)
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                stream.SetLength(0);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                foreach (var line in kept) writer.WriteLine(line);
            }
        }
        catch { }
    }

    internal static bool TryParseLogLineDate(string line, out DateTime localDate)
    {
        localDate = default;
        if (string.IsNullOrEmpty(line)) return false;
        // Standard format: "yyyy-MM-dd ..." or "[yyyy-MM-dd ...]"
        int start = line[0] == '[' ? 1 : 0;
        if (line.Length >= start + 10 &&
            DateTime.TryParseExact(line.AsSpan(start, 10), "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var parsed))
        {
            localDate = parsed.Date;
            return true;
        }
        // Legacy core-service.log format: "<unix_ms> ms=<pid> ..."
        int space = line.IndexOf(' ');
        if (space >= 12 && space <= 15 && long.TryParse(line.AsSpan(0, space), out long ms) && ms > 1_000_000_000_000L)
        {
            try
            {
                localDate = DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime.Date;
                return true;
            }
            catch { }
        }
        return false;
    }

    public static void Log(string message, Exception? ex = null, string? member = null, int line = 0)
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
            lock (Gate)
            {
                var now = DateTime.UtcNow;
                if (RecentKeys.TryGetValue(key, out var last) && now - last < DedupWindow) return;
                if (RecentKeys.Count > 256)
                {
                    foreach (var stale in RecentKeys.Where(pair => now - pair.Value >= DedupWindow)
                                 .Select(pair => pair.Key).ToArray())
                        RecentKeys.Remove(stale);
                    // All entries can be fresh under a burst of distinct messages; cap the cache
                    // so it stays bounded instead of growing with every unique key.
                    if (RecentKeys.Count >= 512) RecentKeys.Clear();
                }
                RecentKeys[key] = now;
                var text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{member ?? "?"}:{line}] {key}";
                if (ex is not null) text += Environment.NewLine + ex;
                string logDir = AppEnvironment.LogDir;
                if (AppEnvironment.IsReparsePoint(logDir) ||
                    AppEnvironment.IsReparsePoint(AppEnvironment.AppDataDir)) return;
                if (!Directory.Exists(logDir)) Directory.CreateDirectory(logDir);
                var path = Path.Combine(logDir, "app.log");
                if (!AppFile.AppendTextRotating(path, text + Environment.NewLine, MaxLogBytes, skipIdenticalTail: false)) return;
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
    public static void LogOnce(string key, string message, Exception? ex = null, string? member = null, int line = 0)
    {
        lock (OnceGate)
        {
            // Cap the key set at 1024 entries so repeated unique keys cannot grow it without limit.
            if (LoggedOnceKeys.Count >= 1024) return;
            if (!LoggedOnceKeys.Add(key)) return;
        }
        Log(message, ex, member, line);
    }
}
