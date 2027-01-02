// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Echo;
using XEngine.Editor.Projects;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Build.Profiles;

/// <summary>Player-only packing. Never edits importer caches, serialized Sprite references or page UVs.</summary>
internal sealed class BuildSpriteAtlasPayloads
{
    internal static SpriteAtlasPage[] Select(SpriteAtlasPage[] pages, AssetCollector.CollectionResult result, bool bundles)
    {
        if (pages.Length == 0) return [];
        var selected = new List<SpriteAtlasPage>();
        var db = EditorAssetBackend.Instance!;
        var importers = new Dictionary<string, bool>();
        foreach (var page in pages)
        {
            // A partial downloadable set must fall back as a unit: a main page with
            // source-space normal/mask UVs would sample unrelated artwork.
            if (bundles && !result.AllAssets.IsSupersetOf(page.SecondaryPages.Values))
            {
                Debug.LogWarning($"[Sprite Atlas] Auxiliary pages missing for {page.Texture}. Using originals.");
                continue;
            }
            if (result.AllAssets.Contains(page.Texture))
            {
                selected.Add(page);
                continue;
            }
            foreach (var region in page.Regions)
            {
                if (!result.AllAssets.Contains(region.SpriteId)) continue;
                if (bundles)
                {
                    Debug.LogWarning($"[Sprite Atlas] Page {page.Texture} is outside the selected bundles. Using original sprites.");
                    break;
                }
                var reason = result.RetentionReasons[region.SpriteId];
                // A texture pulls its sibling slices into the collector. An unreferenced sibling
                // must not force another entire atlas into a scene-only build.
                if (reason.Chain.Count > 0 && reason.Chain[^1].Role == "SubAsset" &&
                    reason.RootKind != "resources" && !db.Dependencies.GetDependents(region.SpriteId).Overlaps(result.AllAssets))
                    continue;
                if (!db.TryGetParentGuid(page.Texture, out var parent) || db.GetEntry(parent) is not { } entry ||
                    AssetCollector.IsEditorOnly(entry, importers))
                    throw new InvalidDataException($"[Sprite Atlas] Missing page {page.Texture} in the player. Check editor-only folders.");
                var chain = new List<AssetCollector.AssetRetentionEdge>(reason.Chain)
                    { new(region.SpriteId, page.Texture, "SpriteAtlas") };
                result.RetentionReasons.Add(page.Texture, new(reason.RootKind, reason.RootGuid, chain));
                result.AllAssets.Add(page.Texture);
                selected.Add(page);
                break;
            }
        }
        // Do not serialize bindings for unshipped artwork in a partially used folder.
        for (int i = 0; i < selected.Count; i++)
        {
            var page = selected[i];
            foreach (Guid map in page.SecondaryPages.Values)
            {
                if (!result.AllAssets.Add(map)) continue;
                var reason = result.RetentionReasons[page.Texture];
                var chain = new List<AssetCollector.AssetRetentionEdge>(reason.Chain)
                    { new(page.Texture, map, "SpriteAtlasMap") };
                result.RetentionReasons.Add(map, new(reason.RootKind, reason.RootGuid, chain));
            }
            var regions = Array.FindAll(page.Regions, r => result.AllAssets.Contains(r.SpriteId) || result.AllAssets.Contains(r.SourceTexture));
            if (regions.Length < page.Regions.Length)
                selected[i] = new() { Texture = page.Texture, SecondaryPages = page.SecondaryPages, Width = page.Width, Height = page.Height, Regions = regions };
        }
        return selected.ToArray();
    }

    private readonly Dictionary<Guid, List<(SpriteAtlasPage Page, SpriteAtlasRegion Region)>> _copies = [];
    private Guid _cachedPage;
    private byte[] _pixels = [];
    private int _shared;
    private long _saved;
    private int _incompatible;
    private int _smallerOriginals;

    internal BuildSpriteAtlasPayloads(SpriteAtlasPage[] pages, IReadOnlySet<Guid> assets,
        IReadOnlyDictionary<Guid, byte[]>? overrides, IReadOnlyDictionary<Guid, int>? bundles = null)
    {
        foreach (var page in pages)
        {
            if (!assets.Contains(page.Texture)) continue;
            foreach (var region in page.Regions)
            {
                Guid source = region.SourceTexture;
                if (!assets.Contains(source)) continue;
                // Never couple independently downloadable bundles, or rebuild a platform-specific
                // variant from a different pixel format/resolution.
                if (overrides?.ContainsKey(page.Texture) == true || overrides?.ContainsKey(source) == true ||
                    bundles != null && bundles[source] != bundles[page.Texture])
                {
                    _incompatible++;
                    continue;
                }
                if (!_copies.TryGetValue(source, out var copies)) _copies.Add(source, copies = []);
                copies.Add((page, region));
            }
        }
    }

    internal byte[] Transform(Guid id, byte[] payload)
    {
        if (!_copies.TryGetValue(id, out var copies)) return payload;
        using var reader = new BinaryReader(new MemoryStream(payload, writable: false));
        var source = EchoObject.ReadFromBinary(reader);
        if (!TryGetRgba(source, out int width, out int height, out byte[] pixels)) return payload;

        var table = new byte[checked(copies.Count * SpriteAtlasPixels.RecordSize)];
        int offset = 0;
        foreach (var (page, region) in copies)
        {
            if (_cachedPage != page.Texture)
            {
                string path = Path.Combine(Project.Current!.CachePath, $"{page.Texture}.asset");
                if (!TryGetRgba(EchoObject.ReadFromBinary(new FileInfo(path)), out int w, out int h, out _pixels) ||
                    w != page.Width || h != page.Height)
                    throw new InvalidDataException($"[Sprite Atlas] Invalid page {page.Texture}. Reimport the atlas.");
                _cachedPage = page.Texture;
            }
            var r = region.Rect;
            var s = region.SourceRect;
            // Verify each row before dropping anything, including transparent RGB.
            int x = s.X + region.TrimOffset.X;
            int y = s.Y + region.TrimOffset.Y;
            if (x < 0 || y < 0 || r.Width <= 0 || r.Height <= 0 || x > width - r.Width || y > height - r.Height ||
                r.X < 0 || r.Y < 0 || r.X > page.Width - r.Width || r.Y > page.Height - r.Height)
                throw new InvalidDataException($"[Sprite Atlas] Invalid rectangle for {id} on {page.Texture}.");
            for (int row = 0; row < r.Height; row++)
                if (!pixels.AsSpan(((y + row) * width + x) * 4, r.Width * 4)
                    .SequenceEqual(_pixels.AsSpan(((r.Y + row) * page.Width + r.X) * 4, r.Width * 4)))
                    throw new InvalidDataException($"[Sprite Atlas] Stale pixels for {id} on {page.Texture}. Reimport the atlas.");
            SpriteAtlasPixels.Write(table.AsSpan(offset), page.Texture, x, y, r);
            offset += SpriteAtlasPixels.RecordSize;
        }

        // Clear only after verifying every region, since source slices may overlap.
        foreach (var (_, region) in copies)
        {
            int x = region.SourceRect.X + region.TrimOffset.X;
            int y = region.SourceRect.Y + region.TrimOffset.Y;
            for (int row = 0; row < region.Rect.Height; row++)
                pixels.AsSpan(((y + row) * width + x) * 4, region.Rect.Width * 4).Clear();
        }
        source["Data"] = new EchoObject(pixels.AsSpan().ContainsAnyExcept((byte)0)
            ? BuildTexturePayloadCompressor.EncodeBrotli(pixels) : Array.Empty<byte>());
        source[SpriteAtlasPixels.Key] = new EchoObject(table);
        byte[] shared = BuildWorldPages.Write(source);
        byte[] original = BuildTexturePayloadCompressor.Transform(payload);
        if (shared.Length >= original.Length)
        {
            _smallerOriginals++;
            return original;
        }
        _shared++;
        _saved += original.Length - shared.Length;
        return shared;
    }

    private static bool TryGetRgba(EchoObject echo, out int width, out int height, out byte[] pixels)
    {
        width = checked((int)echo["Width"].UIntValue);
        height = checked((int)echo["Height"].UIntValue);
        pixels = echo["Data"].ByteArrayValue;
        return (TextureImageFormat)echo["ImageFormat"].IntValue is TextureImageFormat.Color4b or TextureImageFormat.Color4bSrgb &&
            !echo.TryGet("DataEncoding", out _) && width > 0 && height > 0 && (long)width * height * 4 == pixels.Length;
    }

    internal void Report()
    {
        if (_shared > 0 || _incompatible > 0 || _smallerOriginals > 0)
            Debug.Log($"[Sprite Atlas] Shared {_shared} source textures, saved {_saved:N0} payload bytes before container compression. " +
                $"Kept {_smallerOriginals} smaller originals and {_incompatible} regions with overrides or independent bundles.");
    }
}
