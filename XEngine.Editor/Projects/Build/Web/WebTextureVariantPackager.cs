// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

using XEngine.Editor.AssetBundles.PlatformVariants;
using XEngine.Editor.Build.Android;
using XEngine.Editor.Build.Profiles;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Build;
using XEngine.Editor.Projects.Settings;
using XEngine.Runtime.Platforms.Browser;

namespace XEngine.Editor.Build.Web;

internal sealed record WebTextureVariantPackagingSummary(
    WebTextureVariantMode Mode,
    string AstcBlockSize,
    bool AstcEncoderAvailable,
    bool Etc2EncoderAvailable,
    int AstcEncodedCount,
    int Etc2EncodedCount,
    int FallbackCount,
    string? ManifestPath);

/// <summary>
/// Orchestrates Web / MiniGame compressed texture encoding (reusing <c>astcenc</c> with 4x4/6x6/8x8
/// block footprints and <c>etc2comp</c>) and emits multi-variant CDN layouts plus
/// <c>texture-variants.json</c> for runtime GPU negotiation (<c>ASTC &gt; ETC2 &gt; Fallback</c>).
/// </summary>
internal static class WebTextureVariantPackager
{
    internal static string ResolveAstcBlockString(WebAstcBlockSize blockSize) => blockSize switch
    {
        WebAstcBlockSize.Block4x4 => "4x4",
        WebAstcBlockSize.Block8x8 => "8x8",
        _ => "6x6",
    };

    /// <summary>
    /// Creates single-format texture overrides for Web builds: when an explicit compressed format
    /// (ASTC/ETC2) is requested and the corresponding offline encoder is installed, encodes using
    /// <paramref name="astcBlockSize"/>; otherwise falls back cleanly to resized uncompressed payloads.
    /// </summary>
    internal static Dictionary<Guid, byte[]> CreateSingleFormatOverrides(
        Project project,
        IReadOnlyCollection<Guid> collectedAssets,
        TexturePlatformSettings textureSettings,
        WebAstcBlockSize astcBlockSize,
        PlatformCache.PlatformArtifactStore? cacheStore,
        PlatformCache.PlatformCacheTargetSpec? cacheSpec)
    {
        Dictionary<Guid, byte[]> overrides = BuildTexturePayloadDowngrader.CreateOverrides(
            project,
            collectedAssets,
            textureSettings,
            cacheStore,
            cacheSpec);

        if (textureSettings.Format is not (TextureVariantFormat.ASTC or TextureVariantFormat.ASTC_Mobile or TextureVariantFormat.ETC2_RGB or TextureVariantFormat.ETC2_RGBA))
            return overrides;

        AndroidTextureEncoderDescriptor? astc = AndroidTexturePayloadEncoder.DiscoverEncoder();
        AndroidTextureEncoderDescriptor? etc2 = AndroidTexturePayloadEncoder.DiscoverEtc2Encoder();
        bool needAstc = textureSettings.Format is TextureVariantFormat.ASTC or TextureVariantFormat.ASTC_Mobile;
        if ((needAstc && astc == null) || (!needAstc && etc2 == null))
            return overrides;

        EditorAssetBackend? db = EditorAssetBackend.Instance;
        if (db == null)
            return overrides;

        string block = ResolveAstcBlockString(astcBlockSize);
        foreach (Guid guid in collectedAssets)
        {
            AssetEntry? entry = db.GetEntry(guid);
            if (entry == null || !IsTextureEntry(entry))
                continue;
            string cachePath = Path.Combine(project.CachePath, $"{guid}.asset");
            if (!File.Exists(cachePath))
                continue;

            byte[] source = File.ReadAllBytes(cachePath);
            if (AndroidTexturePayloadEncoder.TryEncodeSingleForCache(
                    project,
                    entry,
                    source,
                    textureSettings,
                    astc,
                    etc2,
                    out byte[] encoded,
                    out _,
                    astcBlockSize: block))
            {
                overrides[guid] = encoded;
            }
        }

        return overrides;
    }

    /// <summary>
    /// Generates multi-variant compressed texture payloads (<c>variants/astc/...</c>,
    /// <c>variants/etc2/...</c>) and writes <c>texture-variants.json</c> inside
    /// <paramref name="manifestOutputDirectory"/> so <see cref="WebTextureVariantResolver"/>
    /// negotiates the best GPU-supported format at runtime.
    /// </summary>
    internal static WebTextureVariantPackagingSummary EmitMultiVariantManifest(
        string stagedContentRoot,
        string variantOutputRoot,
        string manifestOutputDirectory,
        WebAstcBlockSize astcBlockSize,
        Func<string, byte[], byte[]?>? astcEncoderOverride = null,
        Func<string, byte[], byte[]?>? etc2EncoderOverride = null,
        Project? project = null,
        TexturePlatformSettings? baseSettings = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stagedContentRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(variantOutputRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestOutputDirectory);

        string block = ResolveAstcBlockString(astcBlockSize);
        AndroidTextureEncoderDescriptor? cliAstc = astcEncoderOverride == null ? AndroidTexturePayloadEncoder.DiscoverEncoder() : null;
        AndroidTextureEncoderDescriptor? cliEtc2 = etc2EncoderOverride == null ? AndroidTexturePayloadEncoder.DiscoverEtc2Encoder() : null;
        bool hasAstc = astcEncoderOverride != null || cliAstc != null;
        bool hasEtc2 = etc2EncoderOverride != null || cliEtc2 != null;

        var entries = new Dictionary<string, object>(StringComparer.Ordinal);
        int astcCount = 0;
        int etc2Count = 0;
        int fallbackCount = 0;

        if (Directory.Exists(stagedContentRoot))
        {
            string[] files = Directory.GetFiles(stagedContentRoot, "*", SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.Ordinal);
            EditorAssetBackend? db = EditorAssetBackend.Instance;

            for (int i = 0; i < files.Length; i++)
            {
                string file = files[i];
                string ext = Path.GetExtension(file);
                if (!ext.Equals(".asset", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".png", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string relFromStaged = Path.GetRelativePath(stagedContentRoot, file).Replace('\\', '/');
                AssetEntry? assetEntry = null;
                if (ext.Equals(".asset", StringComparison.OrdinalIgnoreCase) && db != null)
                {
                    string stem = Path.GetFileNameWithoutExtension(file);
                    if (Guid.TryParse(stem, out Guid guid))
                        assetEntry = db.GetEntry(guid);
                    if (assetEntry != null && !IsTextureEntry(assetEntry))
                        continue;
                }

                byte[] sourceBytes = File.ReadAllBytes(file);
                string? astcRel = null;
                string? etc2Rel = null;

                byte[]? astcBytes = null;
                if (astcEncoderOverride != null)
                {
                    astcBytes = astcEncoderOverride(relFromStaged, sourceBytes);
                }
                else if (cliAstc != null && project != null && assetEntry != null && baseSettings != null)
                {
                    TexturePlatformSettings astcSettings = CloneWithFormat(baseSettings, TextureVariantFormat.ASTC);
                    if (AndroidTexturePayloadEncoder.TryEncodeSingleForCache(
                            project, assetEntry, sourceBytes, astcSettings, cliAstc, null, out byte[] enc, out _, astcBlockSize: block))
                    {
                        astcBytes = enc;
                    }
                }

                if (astcBytes is { Length: > 0 })
                {
                    astcRel = "variants/astc/" + relFromStaged;
                    string dest = Path.Combine(variantOutputRoot, astcRel.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.WriteAllBytes(dest, astcBytes);
                    astcCount++;
                }

                byte[]? etc2Bytes = null;
                if (etc2EncoderOverride != null)
                {
                    etc2Bytes = etc2EncoderOverride(relFromStaged, sourceBytes);
                }
                else if (cliEtc2 != null && project != null && assetEntry != null && baseSettings != null)
                {
                    TexturePlatformSettings etc2Settings = CloneWithFormat(baseSettings, TextureVariantFormat.ETC2_RGBA);
                    if (AndroidTexturePayloadEncoder.TryEncodeSingleForCache(
                            project, assetEntry, sourceBytes, etc2Settings, null, cliEtc2, out byte[] enc, out _))
                    {
                        etc2Bytes = enc;
                    }
                }

                if (etc2Bytes is { Length: > 0 })
                {
                    etc2Rel = "variants/etc2/" + relFromStaged;
                    string dest = Path.Combine(variantOutputRoot, etc2Rel.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.WriteAllBytes(dest, etc2Bytes);
                    etc2Count++;
                }

                if (astcRel != null || etc2Rel != null)
                {
                    fallbackCount++;
                    entries[relFromStaged] = new
                    {
                        astc = astcRel,
                        etc2 = etc2Rel,
                        fallback = relFromStaged,
                    };
                }
            }
        }

        Directory.CreateDirectory(manifestOutputDirectory);
        string manifestPath = Path.Combine(manifestOutputDirectory, WebTextureVariantResolver.ManifestFileName);
        File.WriteAllText(
            manifestPath,
            JsonSerializer.Serialize(
                new
                {
                    schemaVersion = 1,
                    mode = WebTextureVariantMode.MultiVariantCdn.ToString(),
                    astcBlock = block,
                    astcAvailable = hasAstc,
                    etc2Available = hasEtc2,
                    tiers = new[] { "astc", "etc2", "fallback" },
                    entries,
                },
                new JsonSerializerOptions { WriteIndented = true }),
            new UTF8Encoding(false));

        return new WebTextureVariantPackagingSummary(
            WebTextureVariantMode.MultiVariantCdn,
            block,
            hasAstc,
            hasEtc2,
            astcCount,
            etc2Count,
            fallbackCount,
            manifestPath);
    }

    private static bool IsTextureEntry(AssetEntry entry) =>
        string.Equals(entry.MainAssetTypeName, "Texture2D", StringComparison.Ordinal) ||
        string.Equals(entry.MainAssetTypeName, "XEngine.Runtime.Resources.Texture2D", StringComparison.Ordinal) ||
        string.Equals(entry.ImporterType, "TextureImporter", StringComparison.Ordinal);

    private static TexturePlatformSettings CloneWithFormat(TexturePlatformSettings source, TextureVariantFormat format) => new()
    {
        Platform = source.Platform,
        Override = source.Override,
        MaxTextureSize = source.MaxTextureSize,
        Format = format,
        CompressionQuality = source.CompressionQuality,
    };
}
