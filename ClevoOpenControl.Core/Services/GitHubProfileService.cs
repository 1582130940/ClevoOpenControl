// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace ClevoOpenControl.Services;

public sealed class GitHubProfileInfo
{
    public string Login { get; set; } = AppEnvironment.GitHubOwner;
    public string Name { get; set; } = string.Empty;
    public string AvatarUrl { get; set; } = string.Empty;
    public string AvatarPath { get; set; } = string.Empty;
    public DateTimeOffset FetchedAtUtc { get; set; }
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Login : Name;
}

/// <summary>
/// Caches the GitHub profile (login, display name, avatar) in the app data directory and
/// refreshes it at most once per day from the public GitHub API. Offline runs keep using the
/// cached copy; safe mode never performs network access or writes.
/// </summary>
public static class GitHubProfileService
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(24);
    private static readonly TimeSpan FailureRetryInterval = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions CacheJsonOptions = new() { WriteIndented = true };
    private static readonly object Gate = new();
    private static readonly HttpClient ApiHttp = CreateApiClient();
    private static readonly HttpClient AvatarHttp = CreateAvatarClient();
    private static GitHubProfileInfo? _cached;
    private static DateTimeOffset _lastAttemptUtc;

    public static string ProfileUrl => $"https://github.com/{AppEnvironment.GitHubOwner}";

    private static HttpClient CreateApiClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(8),
            MaxResponseContentBufferSize = 4 * 1024 * 1024,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"{AppEnvironment.AppId}/{AppEnvironment.VersionOnly}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private static HttpClient CreateAvatarClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(8),
            MaxResponseContentBufferSize = 2 * 1024 * 1024 + 64 * 1024,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"{AppEnvironment.AppId}/{AppEnvironment.VersionOnly}");
        client.DefaultRequestHeaders.Accept.ParseAdd("image/*");
        return client;
    }

    private static string CachePath => Path.Combine(AppEnvironment.AppDataDir, "github-profile.json");
    private static string AvatarPath => Path.Combine(AppEnvironment.AppDataDir, "github-avatar.png");

    public static GitHubProfileInfo GetCached()
    {
        lock (Gate)
        {
            if (_cached is not null) return Clone(_cached);
            _cached = ReadCache();
            return Clone(_cached);
        }
    }

    public static async Task<GitHubProfileInfo> RefreshAsync(CancellationToken cancellationToken = default)
    {
        var cached = GetCached();
        if (AppEnvironment.IsSafeMode) return cached;
        bool hasAvatar = !string.IsNullOrWhiteSpace(cached.AvatarPath) &&
                         File.Exists(cached.AvatarPath) && !AppEnvironment.IsReparsePoint(cached.AvatarPath);
        if (cached.FetchedAtUtc != default && DateTimeOffset.UtcNow - cached.FetchedAtUtc < RefreshInterval &&
            (hasAvatar || string.IsNullOrWhiteSpace(cached.AvatarUrl)))
            return cached;
        lock (Gate)
        {
            if (_lastAttemptUtc != default && DateTimeOffset.UtcNow - _lastAttemptUtc < FailureRetryInterval)
                return cached;
            _lastAttemptUtc = DateTimeOffset.UtcNow;
        }

        try
        {
            string apiUrl = $"https://api.github.com/users/{AppEnvironment.GitHubOwner}";
            using var response = await ApiHttp.GetAsync(apiUrl, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            var root = json.RootElement;
            string login = root.TryGetProperty("login", out var loginProp) ? loginProp.GetString() ?? string.Empty : string.Empty;
            string name = root.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? string.Empty : string.Empty;
            string avatarUrl = root.TryGetProperty("avatar_url", out var avatarProp) ? avatarProp.GetString() ?? string.Empty : string.Empty;
            if (string.IsNullOrWhiteSpace(login)) login = AppEnvironment.GitHubOwner;

            string savedAvatar = string.Empty;
            if (!string.IsNullOrWhiteSpace(avatarUrl) &&
                Uri.TryCreate(avatarUrl, UriKind.Absolute, out var avatarUri) &&
                avatarUri.Scheme == Uri.UriSchemeHttps)
            {
                try
                {
                    byte[]? bytes = await DownloadAvatarAsync(avatarUri, cancellationToken).ConfigureAwait(false);
                    if (bytes is not null && IsSupportedAvatar(bytes))
                    {
                        await AppEnvironment.WriteAllBytesAtomicAsync(AvatarPath, bytes, cancellationToken).ConfigureAwait(false);
                        savedAvatar = AvatarPath;
                    }
                }
                catch (Exception ex)
                {
                    AppEnvironment.Log("GitHub avatar download failed", ex);
                    if (File.Exists(AvatarPath) && !AppEnvironment.IsReparsePoint(AvatarPath)) savedAvatar = AvatarPath;
                }
            }
            var info = new GitHubProfileInfo
            {
                Login = login,
                Name = name,
                AvatarUrl = avatarUrl,
                AvatarPath = savedAvatar,
                FetchedAtUtc = DateTimeOffset.UtcNow,
            };
            lock (Gate)
            {
                _cached = info;
                WriteCache(info);
            }
            return Clone(info);
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("GitHub profile refresh failed", ex);
            return cached;
        }
    }

    private static async Task<byte[]?> DownloadAvatarAsync(Uri uri, CancellationToken cancellationToken)
    {
        using var response = await AvatarHttp.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;
        Uri? finalUri = response.RequestMessage?.RequestUri;
        if (finalUri is null || finalUri.Scheme != Uri.UriSchemeHttps) return null;
        if (response.Content.Headers.ContentLength is > 2_000_000) return null;
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read <= 0) break;
            if (memory.Length + read > 2_000_000) return null;
            memory.Write(buffer, 0, read);
        }
        return memory.ToArray();
    }

    private static bool IsSupportedAvatar(byte[] bytes)
    {
        if (bytes.Length is <= 0 or > 2_000_000) return false;
        bool png = bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;
        bool jpeg = bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF;
        bool gif = bytes.Length >= 6 && bytes[0] == (byte)'G' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F';
        bool bmp = bytes.Length >= 2 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M';
        return png || jpeg || gif || bmp;
    }

    private static GitHubProfileInfo ReadCache()
    {
        var fallback = DefaultProfile();
        if (AppEnvironment.IsSafeMode) return fallback;
        try
        {
            if (!File.Exists(CachePath) || AppEnvironment.IsReparsePointOrParent(CachePath)) return fallback;
            var cacheInfo = new FileInfo(CachePath);
            if (!cacheInfo.Exists || cacheInfo.Length > 256 * 1024) return fallback;
            var info = JsonSerializer.Deserialize<GitHubProfileInfo>(File.ReadAllText(CachePath));
            if (info is null || string.IsNullOrWhiteSpace(info.Login)) return fallback;
            // Never trust an arbitrary path from the cache file: only the managed avatar path is valid.
            if (!string.IsNullOrWhiteSpace(info.AvatarPath))
            {
                string expected = Path.GetFullPath(AvatarPath);
                string actual = string.Empty;
                try { actual = Path.GetFullPath(info.AvatarPath); } catch { }
                if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase) ||
                    AppEnvironment.IsReparsePoint(expected) || !File.Exists(expected))
                    info.AvatarPath = string.Empty;
            }
            return info;
        }
        catch { return fallback; }
    }

    private static void WriteCache(GitHubProfileInfo info)
    {
        try
        {
            string json = JsonSerializer.Serialize(info, CacheJsonOptions);
            AppEnvironment.WriteAllTextAtomic(CachePath, json);
        }
        catch { }
    }

    private static GitHubProfileInfo DefaultProfile() => new()
    {
        Login = AppEnvironment.GitHubOwner,
        Name = AppEnvironment.GitHubOwner,
        FetchedAtUtc = default,
    };

    private static GitHubProfileInfo Clone(GitHubProfileInfo info) => new()
    {
        Login = info.Login,
        Name = info.Name,
        AvatarUrl = info.AvatarUrl,
        AvatarPath = info.AvatarPath,
        FetchedAtUtc = info.FetchedAtUtc,
    };
}
