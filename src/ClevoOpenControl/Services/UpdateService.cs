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

/// <summary>Checks GitHub Releases via Octokit (default update channel).</summary>
public sealed class UpdateService
{
    public async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        var current = AppEnvironment.VersionOnly;
        try
        {
            var client = new GitHubClient(new ProductHeaderValue(AppEnvironment.AppId));
            var release = await client.Repository.Release.GetLatest(AppEnvironment.GitHubOwner, AppEnvironment.GitHubRepo);
            var latest = (release.TagName ?? release.Name ?? string.Empty).TrimStart('v', 'V');
            bool newer = CompareVersions(latest, current) > 0;
            return new UpdateCheckResult
            {
                Success = true,
                UpdateAvailable = newer,
                CurrentVersion = current,
                LatestVersion = latest,
                ReleaseTitle = release.Name,
                ReleaseNotes = release.Body,
                ReleaseUrl = release.HtmlUrl,
                PublishedAt = release.PublishedAt,
            };
        }
        catch (Exception ex)
        {
            AppEnvironment.Log("Update check failed", ex);
            return new UpdateCheckResult
            {
                Success = false,
                CurrentVersion = current,
                Error = ex.Message,
            };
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
