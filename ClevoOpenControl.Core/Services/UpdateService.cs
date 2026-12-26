// SPDX-FileCopyrightText: 1582130940
// SPDX-License-Identifier: GPL-3.0-or-later

using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Xml;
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
public sealed partial class UpdateService
{
    [GeneratedRegex("<br\\s*/?>|</p>|</li>|</h\\d>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockBreakRegex();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"[ \t]+\n")]
    private static partial Regex TrailingSpaceRegex();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLinesRegex();

    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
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
            Timeout = RequestTimeout,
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
            Timeout = RequestTimeout,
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
        var doc = ParseFeedXml(xml);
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
                ReleaseUrl = NormalizeWebUrl(link),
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
            return CreateResult(current, tag, tag, null, NormalizeWebUrl(absoluteUrl), null);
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
            ReleaseUrl = NormalizeWebUrlOrNull(url),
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

    private static string? ExtractTag(string? url) => UpdateRulesNative.ExtractTag(url);

    private static string? NormalizeVersion(string? text) => UpdateRulesNative.NormalizeVersion(text);

    private static string NormalizeWebUrl(string? url) =>
        AppEnvironment.TryGetWebUri(url, out var uri) ? uri.AbsoluteUri : AppEnvironment.ReleaseUrl;

    private static string? NormalizeWebUrlOrNull(string? url) =>
        AppEnvironment.TryGetWebUri(url, out var uri) ? uri.AbsoluteUri : null;

    private static XDocument ParseFeedXml(string xml)
    {
        using var text = new StringReader(xml);
        using var reader = XmlReader.Create(text, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            MaxCharactersInDocument = 4 * 1024 * 1024,
        });
        return XDocument.Load(reader);
    }

    private static string HtmlToText(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return string.Empty;
        if (html.Length > 512 * 1024) html = html[..(512 * 1024)];
        string text = BlockBreakRegex().Replace(html, "\n");
        text = TagRegex().Replace(text, string.Empty);
        text = WebUtility.HtmlDecode(text);
        text = TrailingSpaceRegex().Replace(text, "\n");
        text = BlankLinesRegex().Replace(text, "\n\n").Trim();
        return text.Length > 200_000 ? text[..200_000] : text;
    }

    public static int CompareVersions(string? a, string? b) => UpdateRulesNative.CompareVersions(a, b);
}
