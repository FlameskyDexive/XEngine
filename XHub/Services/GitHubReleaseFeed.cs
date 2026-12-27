using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Xml.Linq;

namespace XHub.Services;

public sealed record ReleaseTagInfo(string Tag, DateTime UpdatedUtc);

/// <summary>
/// Shared rate-limit-free GitHub Releases discovery helpers.
/// GitHub's public Atom feed (<c>releases.atom</c>), direct release downloads
/// (<c>releases/download/&lt;tag&gt;/&lt;asset&gt;</c>), and <c>expanded_assets/&lt;tag&gt;</c>
/// endpoints do not consume the 60 req/hr unauthenticated REST API quota.
/// </summary>
public static class GitHubReleaseFeed
{
    public const string RepoOwner = "FlameskyDexive";
    public const string RepoName = "XEngine";
    public const string ReleasesPageUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";
    public const string ReleasesAtomUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases.atom";
    public const string LatestAssetBaseUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases/latest/download";

    private static readonly XNamespace AtomNs = "http://www.w3.org/2005/Atom";

    public static string ManifestUrlForTag(string tag) =>
        $"https://github.com/{RepoOwner}/{RepoName}/releases/download/{Uri.EscapeDataString(tag)}/xengine-release.json";

    public static string LatestManifestUrl() => $"{LatestAssetBaseUrl}/xengine-release.json";

    public static string ExpandedAssetsUrlForTag(string tag) =>
        $"https://github.com/{RepoOwner}/{RepoName}/releases/expanded_assets/{Uri.EscapeDataString(tag)}";

    public static string AssetDownloadUrl(string tag, string assetName) =>
        $"https://github.com/{RepoOwner}/{RepoName}/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(assetName)}";

    public static string ReleasePageUrl(string tag) =>
        $"https://github.com/{RepoOwner}/{RepoName}/releases/tag/{Uri.EscapeDataString(tag)}";

    public static string LatestAssetUrl(string assetName) =>
        $"{LatestAssetBaseUrl}/{Uri.EscapeDataString(assetName)}";

    /// <summary>
    /// Parses GitHub's <c>releases.atom</c> XML into newest-first release tags.
    /// Returns an empty list for empty/malformed XML rather than throwing.
    /// </summary>
    public static IReadOnlyList<ReleaseTagInfo> ParseAtomFeed(string atomXml, int maxTags = 20)
    {
        var results = new List<ReleaseTagInfo>();
        if (string.IsNullOrWhiteSpace(atomXml) || maxTags <= 0)
            return results;

        try
        {
            XDocument doc = XDocument.Parse(atomXml);
            XElement? root = doc.Root;
            if (root == null) return results;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (XElement entry in root.Elements(AtomNs + "entry"))
            {
                string? tag = ExtractTag(entry);
                if (string.IsNullOrWhiteSpace(tag) || !seen.Add(tag))
                    continue;

                DateTime updatedUtc = DateTime.MinValue;
                string? updatedRaw = entry.Element(AtomNs + "updated")?.Value;
                if (!string.IsNullOrWhiteSpace(updatedRaw)
                    && DateTimeOffset.TryParse(updatedRaw, out DateTimeOffset dto))
                {
                    updatedUtc = dto.UtcDateTime;
                }

                results.Add(new ReleaseTagInfo(tag, updatedUtc));
                if (results.Count >= maxTags)
                    break;
            }
        }
        catch
        {
            return [];
        }

        return results;
    }

    private static string? ExtractTag(XElement entry)
    {
        string? id = entry.Element(AtomNs + "id")?.Value;
        if (!string.IsNullOrWhiteSpace(id))
        {
            int slash = id.LastIndexOf('/');
            if (slash >= 0 && slash + 1 < id.Length)
                return id[(slash + 1)..].Trim();
        }

        string? href = entry.Element(AtomNs + "link")?.Attribute("href")?.Value;
        if (!string.IsNullOrWhiteSpace(href))
        {
            int slash = href.LastIndexOf('/');
            if (slash >= 0 && slash + 1 < href.Length)
                return href[(slash + 1)..].Trim();
        }

        string? title = entry.Element(AtomNs + "title")?.Value?.Trim();
        return string.IsNullOrWhiteSpace(title) ? null : title;
    }

    public static HttpRequestMessage CreateGet(string url, string? accept = null, string? etag = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrWhiteSpace(accept))
            request.Headers.Accept.TryParseAdd(accept);
        if (!string.IsNullOrWhiteSpace(etag))
            request.Headers.TryAddWithoutValidation("If-None-Match", etag);
        return request;
    }
}
