// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using System.Text.Json;

namespace ClevoOpenControl.Services;

public sealed class UpdateCheckResult
{
    public bool Success { get; init; }
    public bool HasRelease { get; init; } = true;
    public bool UpdateAvailable { get; init; }
    public string CurrentVersion { get; init; } = string.Empty;
    public string? LatestVersion { get; init; }
    public string? ReleaseTitle { get; init; }
    public string? ReleaseNotes { get; init; }
    public string? ReleaseUrl { get; init; }
    public DateTimeOffset? PublishedAt { get; init; }
    public string? Error { get; init; }
}

/// <summary>
/// Checks GitHub Releases without consuming the unauthenticated API rate limit.
/// The public releases Atom feed and latest-release redirect are used first; the GitHub REST API
/// is used as a fallback over plain HttpClient to avoid shipping a large API client dependency.
/// </summary>
public sealed class UpdateService
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(10);
    private static readonly HttpClient Http = CreateClient(autoRedirect: true);
    private static readonly HttpClient NoRedirectHttp = CreateClient(autoRedirect: false);
    private static readonly HttpClient ApiHttp = CreateApiClient();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private UpdateCheckResult? _cached;
    private DateTime _cachedAtUtc = DateTime.MinValue;

    public UpdateCheckResult? Cached => _cached;

    private static HttpClient CreateClient(bool autoRedirect)
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = autoRedirect };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 4 * 1024 * 1024,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"{AppEnvironment.AppId}/{AppEnvironment.VersionOnly}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/atom+xml, application/xml, text/html;q=0.9, */*;q=0.5");
        return client;
    }

    private static HttpClient CreateApiClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 4 * 1024 * 1024,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"{AppEnvironment.AppId}/{AppEnvironment.VersionOnly}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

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
                var webResult = await CheckViaWebAsync(current, cancellationToken).ConfigureAwait(false);
                _cached = webResult;
                _cachedAtUtc = DateTime.UtcNow;
                return webResult;
            }
            catch (Exception ex)
            {
                AppEnvironment.Log("Update check (web) failed, trying GitHub API", ex);
            }

            try
            {
                string apiUrl = $"https://api.github.com/repos/{AppEnvironment.GitHubOwner}/{AppEnvironment.GitHubRepo}/releases/latest";
                using var response = await ApiHttp.GetAsync(apiUrl, cancellationToken).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    var noRelease = CreateNoReleaseResult(current);
                    _cached = noRelease;
                    _cachedAtUtc = DateTime.UtcNow;
                    return noRelease;
                }
                response.EnsureSuccessStatusCode();
                using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
                var root = json.RootElement;
                string? tag = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() : null;
                string? title = root.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
                string? notes = root.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() : null;
                string? url = root.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString() : null;
                DateTimeOffset? published = root.TryGetProperty("published_at", out var publishedProp) &&
                    publishedProp.TryGetDateTimeOffset(out var parsedPublished)
                    ? parsedPublished : null;
                var result = CreateResult(current, tag, title, notes, url, published);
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
                        HasRelease = _cached.HasRelease,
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

    private static async Task<UpdateCheckResult> CheckViaWebAsync(string current, CancellationToken cancellationToken)
    {
        string feedUrl = $"https://github.com/{AppEnvironment.GitHubOwner}/{AppEnvironment.GitHubRepo}/releases.atom";
        var xml = await Http.GetStringAsync(feedUrl, cancellationToken).ConfigureAwait(false);
        var doc = XDocument.Parse(xml);
        XNamespace ns = "http://www.w3.org/2005/Atom";
        var entry = doc.Root?.Elements(ns + "entry").FirstOrDefault();
        if (entry is not null)
        {
            string title = entry.Element(ns + "title")?.Value ?? string.Empty;
            string link = entry.Elements(ns + "link")
                .FirstOrDefault(e => (string?)e.Attribute("rel") is null or "alternate")
                ?.Attribute("href")?.Value ?? string.Empty;
            string id = entry.Element(ns + "id")?.Value ?? string.Empty;
            string html = entry.Element(ns + "content")?.Value ?? entry.Element(ns + "summary")?.Value ?? string.Empty;
            string notes = HtmlToText(html);
            DateTimeOffset? published = DateTimeOffset.TryParse(
                entry.Element(ns + "updated")?.Value ?? entry.Element(ns + "published")?.Value,
                out var parsed) ? parsed : null;
            string? tag = ExtractTag(link) ?? ExtractTag(id);
            string? latest = NormalizeVersion(tag ?? title);
            bool newer = !string.IsNullOrWhiteSpace(latest) && CompareVersions(latest, current) > 0;
            return new UpdateCheckResult
            {
                Success = true,
                HasRelease = true,
                UpdateAvailable = newer,
                CurrentVersion = current,
                LatestVersion = string.IsNullOrWhiteSpace(latest) ? title : latest,
                ReleaseTitle = title,
                ReleaseNotes = notes,
                ReleaseUrl = string.IsNullOrWhiteSpace(link) ? AppEnvironment.ReleaseUrl : link,
                PublishedAt = published,
            };
        }

        // Empty feed: distinguish "no releases published yet" from a network failure.
        string latestUrl = $"https://github.com/{AppEnvironment.GitHubOwner}/{AppEnvironment.GitHubRepo}/releases/latest";
        using var request = new HttpRequestMessage(HttpMethod.Get, latestUrl);
        using var response = await NoRedirectHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        var location = response.Headers.Location?.ToString() ?? string.Empty;
        if (location.Contains("/releases/tag/", StringComparison.OrdinalIgnoreCase))
        {
            string? tag = ExtractTag(location);
            string absoluteUrl = location.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? location
                : $"https://github.com/{location.TrimStart('/')}";
            return CreateResult(current, tag, tag, null, absoluteUrl, null);
        }
        if ((int)response.StatusCode is >= 300 and < 400 || response.IsSuccessStatusCode)
            return CreateNoReleaseResult(current);
        response.EnsureSuccessStatusCode();
        return CreateNoReleaseResult(current);
    }

    private static UpdateCheckResult CreateResult(string current, string? tag, string? title, string? notes,
        string? url, DateTimeOffset? published)
    {
        string? latest = NormalizeVersion(tag ?? title);
        bool newer = !string.IsNullOrWhiteSpace(latest) && CompareVersions(latest, current) > 0;
        return new UpdateCheckResult
        {
            Success = true,
            HasRelease = true,
            UpdateAvailable = newer,
            CurrentVersion = current,
            LatestVersion = string.IsNullOrWhiteSpace(latest) ? tag ?? title : latest,
            ReleaseTitle = title,
            ReleaseNotes = notes,
            ReleaseUrl = url,
            PublishedAt = published,
        };
    }

    private static UpdateCheckResult CreateNoReleaseResult(string current) => new()
    {
        Success = true,
        HasRelease = false,
        UpdateAvailable = false,
        CurrentVersion = current,
        LatestVersion = null,
        ReleaseTitle = null,
        ReleaseNotes = null,
        ReleaseUrl = $"https://github.com/{AppEnvironment.GitHubOwner}/{AppEnvironment.GitHubRepo}/releases",
    };

    private static string? ExtractTag(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        int index = url.IndexOf("/releases/tag/", StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            // Atom ids look like "tag:github.com,2008:Repository/123456/v1.2.3".
            int slash = url.LastIndexOf('/');
            if (url.StartsWith("tag:", StringComparison.OrdinalIgnoreCase) && slash >= 0 && slash + 1 < url.Length)
                return Uri.UnescapeDataString(url[(slash + 1)..]);
            return null;
        }
        string tail = url[(index + "/releases/tag/".Length)..];
        int cut = tail.IndexOfAny(['?', '#', '/']);
        if (cut >= 0) tail = tail[..cut];
        return Uri.UnescapeDataString(tail);
    }

    private static string? NormalizeVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var match = Regex.Match(text, @"\d+(?:\.\d+){1,3}");
        return match.Success ? match.Value : text.Trim().TrimStart('v', 'V');
    }

    private static string HtmlToText(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return string.Empty;
        string text = Regex.Replace(html, "<br\\s*/?>|</p>|</li>|</h\\d>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "<[^>]+>", string.Empty);
        text = WebUtility.HtmlDecode(text);
        text = Regex.Replace(text, @"[ \t]+\n", "\n");
        return Regex.Replace(text, @"\n{3,}", "\n\n").Trim();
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
