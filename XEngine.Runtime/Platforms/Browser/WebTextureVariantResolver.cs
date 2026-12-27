// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Text.Json;

using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.RHI;

namespace XEngine.Runtime.Platforms.Browser;

/// <summary>Compressed texture delivery tier negotiated at runtime against WebGL2 GPU extensions.</summary>
public enum WebTextureVariantTier
{
    Fallback = 0,
    Etc2 = 1,
    Astc = 2,
}

/// <summary>Candidate CDN / package paths for one texture asset across ASTC, ETC2, and Fallback tiers.</summary>
public readonly record struct WebTextureVariantEntry(string? AstcPath, string? Etc2Path, string? FallbackPath);

/// <summary>
/// Negotiates the optimal WebGL2 texture payload tier (<c>ASTC &gt; ETC2 &gt; Fallback</c>) based on
/// <see cref="GraphicsDeviceCapabilities"/> and resolves ordered candidate paths from
/// <c>texture-variants.json</c>.
/// </summary>
public sealed class WebTextureVariantResolver
{
    public const string ManifestFileName = "texture-variants.json";

    private readonly Dictionary<string, WebTextureVariantEntry> _entries = new(StringComparer.Ordinal);

    public int Count => _entries.Count;

    public string AstcBlockSize { get; private set; } = "6x6";

    public static WebTextureVariantTier ResolvePreferredTier(bool supportsAstc, bool supportsEtc2)
    {
        if (supportsAstc)
            return WebTextureVariantTier.Astc;
        if (supportsEtc2)
            return WebTextureVariantTier.Etc2;
        return WebTextureVariantTier.Fallback;
    }

    public static WebTextureVariantTier ResolvePreferredTier(GraphicsDeviceCapabilities? capabilities)
    {
        if (capabilities == null)
            return WebTextureVariantTier.Fallback;
        return ResolvePreferredTier(capabilities.SupportsAstc, capabilities.SupportsEtc2);
    }

    public bool TryLoadManifestJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return false;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.TryGetProperty("astcBlock", out JsonElement blkEl) && blkEl.ValueKind == JsonValueKind.String)
                AstcBlockSize = blkEl.GetString() ?? "6x6";

            if (!root.TryGetProperty("entries", out JsonElement entriesEl) || entriesEl.ValueKind != JsonValueKind.Object)
                return false;

            _entries.Clear();
            foreach (JsonProperty prop in entriesEl.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.Object)
                    continue;
                string? astc = prop.Value.TryGetProperty("astc", out JsonElement aEl) ? NormalizeOptional(aEl.GetString()) : null;
                string? etc2 = prop.Value.TryGetProperty("etc2", out JsonElement eEl) ? NormalizeOptional(eEl.GetString()) : null;
                string? fallback = prop.Value.TryGetProperty("fallback", out JsonElement fEl) ? NormalizeOptional(fEl.GetString()) : null;
                if (astc != null || etc2 != null || fallback != null)
                    _entries[AssetStreamPath.Normalize(prop.Name)] = new WebTextureVariantEntry(astc, etc2, fallback);
            }
            return _entries.Count > 0;
        }
        catch
        {
            return false;
        }
    }

    public void Register(string logicalPath, WebTextureVariantEntry entry)
    {
        string normalized = AssetStreamPath.Normalize(logicalPath);
        _entries[normalized] = entry;
    }

    /// <summary>
    /// Resolves ordered candidate paths to attempt for <paramref name="logicalPath"/>, starting with
    /// the highest GPU-supported compressed tier and degrading cleanly to fallback.
    /// </summary>
    public bool TryGetCandidatePaths(
        string logicalPath,
        WebTextureVariantTier preferredTier,
        List<string> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        candidates.Clear();

        string normalized = AssetStreamPath.Normalize(logicalPath);
        if (!_entries.TryGetValue(normalized, out WebTextureVariantEntry entry))
            return false;

        if (preferredTier == WebTextureVariantTier.Astc)
        {
            AddIfUnique(candidates, entry.AstcPath);
            AddIfUnique(candidates, entry.Etc2Path);
            AddIfUnique(candidates, entry.FallbackPath);
        }
        else if (preferredTier == WebTextureVariantTier.Etc2)
        {
            AddIfUnique(candidates, entry.Etc2Path);
            AddIfUnique(candidates, entry.FallbackPath);
        }
        else
        {
            AddIfUnique(candidates, entry.FallbackPath);
        }

        AddIfUnique(candidates, normalized);
        return candidates.Count > 0;
    }

    private static string? NormalizeOptional(string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : AssetStreamPath.Normalize(path);

    private static void AddIfUnique(List<string> list, string? path)
    {
        if (string.IsNullOrEmpty(path))
            return;
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i], path, StringComparison.Ordinal))
                return;
        }
        list.Add(path);
    }
}
