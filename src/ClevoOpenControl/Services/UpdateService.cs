// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using Octokit;

namespace ClevoOpenControl.Services;

public sealed class UpdateCheckResult
{
    public bool Success { get; init; }
    public bool UpdateAvailable { get; init; }
    public string CurrentVersion { get; init; } = string.Empty;
    public string? LatestVersion { get; init; }
    public string? ReleaseTitle { get; init; }
    public string? ReleaseNotes { get; init; }
    public string? ReleaseUrl { get; init; }
    public DateTimeOffset? PublishedAt { get; init; }
    public string? Error { get; init; }
}

/// <summary>Checks GitHub Releases via Octokit (default update channel) and caches the last result.</summary>
public sealed class UpdateService
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(10);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private UpdateCheckResult? _cached;
    private DateTime _cachedAtUtc = DateTime.MinValue;

    public UpdateCheckResult? Cached => _cached;

    public async Task<UpdateCheckResult> CheckAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        var current = AppEnvironment.VersionOnly;
        if (!force && _cached is not null && DateTime.UtcNow - _cachedAtUtc < CacheLifetime)
            return _cached;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!force && _cached is not null && DateTime.UtcNow - _cachedAtUtc < CacheLifetime)
                return _cached;

            try
            {
                var client = new GitHubClient(new ProductHeaderValue(AppEnvironment.AppId));
                var release = await client.Repository.Release.GetLatest(AppEnvironment.GitHubOwner, AppEnvironment.GitHubRepo)
                    .WaitAsync(cancellationToken).ConfigureAwait(false);
                var latest = (release.TagName ?? release.Name ?? string.Empty).TrimStart('v', 'V');
                bool newer = CompareVersions(latest, current) > 0;
                var result = new UpdateCheckResult
                {
                    Success = true,
                    UpdateAvailable = newer,
                    CurrentVersion = current,
                    LatestVersion = string.IsNullOrWhiteSpace(latest) ? release.Name : latest,
                    ReleaseTitle = release.Name,
                    ReleaseNotes = release.Body,
                    ReleaseUrl = release.HtmlUrl,
                    PublishedAt = release.PublishedAt,
                };
                _cached = result;
                _cachedAtUtc = DateTime.UtcNow;
                return result;
            }
            catch (Exception ex)
            {
                AppEnvironment.Log("Update check failed", ex);
                if (_cached is not null)
                {
                    // Keep presenting previously fetched release notes when offline.
                    return new UpdateCheckResult
                    {
                        Success = false,
                        UpdateAvailable = _cached.UpdateAvailable,
                        CurrentVersion = current,
                        LatestVersion = _cached.LatestVersion,
                        ReleaseTitle = _cached.ReleaseTitle,
                        ReleaseNotes = _cached.ReleaseNotes,
                        ReleaseUrl = _cached.ReleaseUrl,
                        PublishedAt = _cached.PublishedAt,
                        Error = ex.Message,
                    };
                }
                return new UpdateCheckResult
                {
                    Success = false,
                    CurrentVersion = current,
                    Error = ex.Message,
                };
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public static int CompareVersions(string? a, string? b)
    {
        var pa = Parse(a);
        var pb = Parse(b);
        for (int i = 0; i < 4; i++)
        {
            int cmp = pa[i].CompareTo(pb[i]);
            if (cmp != 0) return cmp;
        }
        return 0;
    }

    private static int[] Parse(string? text)
    {
        var result = new int[4];
        if (string.IsNullOrWhiteSpace(text)) return result;
        var core = text.Split('-', '+')[0];
        var parts = core.Split('.');
        for (int i = 0; i < 4 && i < parts.Length; i++)
            int.TryParse(parts[i], out result[i]);
        return result;
    }
}
