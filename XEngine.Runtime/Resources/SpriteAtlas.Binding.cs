// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Echo;
using XEngine.Vector;

namespace XEngine.Runtime.Resources;

/// <summary>Imported regions are identified by source sub-asset GUID, independent of pack order.</summary>
public struct SpriteAtlasRegion
{
    public Guid SpriteId;
    public Guid SourceTexture;
    /// <summary>Original auxiliary texture IDs. Only mapped regions bind the corresponding pages.</summary>
    public Dictionary<string, Guid>? SecondarySources;
    public SpriteRect SourceRect;
    public Int2 TrimOffset;
    public SpriteRect Rect;
    public Float2 Pivot;
    public Float2 SourcePivot;
}

public sealed class SpriteAtlasPage
{
    public Guid Texture;
    /// <summary>Aligned auxiliary page IDs, by shader slot.</summary>
    public Dictionary<string, Guid> SecondaryPages = [];
    public int Width;
    public int Height;
    public SpriteAtlasRegion[] Regions = [];
}

/// <summary>Only the small index is loaded eagerly. Page textures use regular asset streaming and idle eviction.</summary>
internal sealed class SpriteAtlasCatalog
{
    public SpriteAtlasPage[] Pages = [];
}

public sealed partial class SpriteAtlas
{
    /// <summary>Sprites, source textures and folders selected in the Project window.</summary>
    public Guid[] Packables = [];
    public bool IncludeInBuild = true;

    // Import products. The inspector writes only a fresh copy of the authoring settings.
    public SpriteAtlasPage Page = new();
    public bool PackingFailed;
    public string ImportMessage = "";
    public string SourceStamp = "";

    private sealed class Binding(SpriteAtlasPage page, SpriteAtlasRegion region)
    {
        internal readonly SpriteAtlasPage Page = page;
        internal readonly SpriteAtlasRegion Region = region;
        internal Sprite? View;
    }

    // Workers only read the immutable region/page pair for speculative dependency loading.
    private static volatile Dictionary<Guid, Binding> s_bindings = new();

    internal static Guid ResolvePrefetch(Guid owner, Guid texture)
    {
        if (!s_bindings.TryGetValue(owner, out var binding)) return texture;
        if (binding.Region.SourceTexture == texture) return binding.Page.Texture;
        if (binding.Region.SecondarySources is { } maps)
            foreach (var pair in maps)
                if (pair.Value == texture && binding.Page.SecondaryPages.TryGetValue(pair.Key, out Guid id))
                    return id;
        return texture;
    }

    private static SpriteAtlasPage[] s_pages = [];
    public static uint BindingVersion { get; private set; }

    /// <summary>Estimated base-level RGBA8 bytes of the loaded automatic pages. Never touches idle timers.</summary>
    public static long ResidentBytes
    {
        get
        {
            long size = 0;
            if (AssetDatabase.Current is { } db)
                for (int i = 0; i < s_pages.Length; ++i)
                {
                    var page = s_pages[i];
                    long bytes = (long)page.Width * page.Height * 4;
                    if (db.IsResident(page.Texture)) size += bytes;
                    foreach (Guid id in page.SecondaryPages.Values)
                        if (db.IsResident(id)) size += bytes;
                }
            return size;
        }
    }

    internal static void LoadCatalog(EchoObject? data)
    {
        try
        {
            var catalog = data == null ? null : Serializer.Deserialize(data, typeof(SpriteAtlasCatalog)) as SpriteAtlasCatalog;
            SetPages(catalog?.Pages ?? []);
        }
        catch (Exception error)
        {
            SetPages([]);
            Debug.LogWarning($"[Sprite Atlas] Cannot read the page index. Using original sprites. {error.Message}");
        }
    }

    // Replaced only between frames on the main thread. The asset backend owns the textures.
    internal static void SetPages(SpriteAtlasPage[] pages)
    {
        // Rechecking the catalog after an unrelated import must not invalidate every Tilemap chunk.
        if (pages.AsSpan().SequenceEqual(s_pages)) return;
        var next = new Dictionary<Guid, Binding>();
        foreach (var page in pages)
        {
            if (page.Texture == Guid.Empty || page.Width <= 0 || page.Height <= 0) continue;
            foreach (var region in page.Regions)
                next.Add(region.SpriteId, new Binding(page, region));
        }
        foreach (var item in s_bindings.Values) item.View?.Dispose();
        s_bindings = next;
        s_pages = pages;
        ++BindingVersion;
    }

    /// <summary>Resolve for drawing only. Keep the original Sprite reference for editing, physics and serialization.
    /// Fixed-size quads (including tiles) must preserve the whole original rectangle.</summary>
    public static Sprite? GetRenderSprite(Sprite? source, bool allowTrim = false)
    {
        if (source == null || s_bindings.Count == 0 ||
            !s_bindings.TryGetValue(source.AssetID, out var binding)) return source;
        ref readonly var region = ref binding.Region;
        var src = source.Rect;
        var rect = region.Rect;
        if (source.Texture.AssetID != region.SourceTexture || !MapsMatch(source, binding) ||
            !IsFullRect(source) ||
            src.X != region.SourceRect.X || src.Y != region.SourceRect.Y ||
            src.Width != region.SourceRect.Width || src.Height != region.SourceRect.Height ||
            source.Pivot != region.SourcePivot ||
            (!allowTrim && (src.Width != rect.Width || src.Height != rect.Height))) return source;
        var view = binding.View;
        if (view == null || view.IsDisposed || view.PixelsPerUnit != source.PixelsPerUnit)
            view = CreateView(binding, source);
        return view;
    }

    // Both tight meshes and ordinary quads can have a physics outline and four vertices.
    internal static bool IsFullRect(Sprite sprite)
    {
        var v = sprite.Vertices;
        if (v.Length == 0) return true;
        if (v.Length != 4 || sprite.PixelsPerUnit <= 0) return false;
        float width = sprite.Rect.Width / sprite.PixelsPerUnit, height = sprite.Rect.Height / sprite.PixelsPerUnit;
        float x = -sprite.Pivot.X * width, y = -sprite.Pivot.Y * height;
        return v[0] == new Float2(x, y) && v[1] == new Float2(x + width, y)
            && v[2] == new Float2(x + width, y + height) && v[3] == new Float2(x, y + height);
    }

    private static bool MapsMatch(Sprite source, Binding binding)
    {
        var maps = binding.Region.SecondarySources;
        if (maps == null) return source.SecondaryTextures.Count == 0;
        if (maps.Count != source.SecondaryTextures.Count) return false;
        foreach (var pair in maps)
            if (!source.SecondaryTextures.TryGetValue(pair.Key, out var texture) || texture.AssetID != pair.Value ||
                !binding.Page.SecondaryPages.TryGetValue(pair.Key, out Guid page) || page == Guid.Empty) return false;
        return true;
    }

    private static Sprite CreateView(Binding binding, Sprite source)
    {
        binding.View?.Dispose();
        var view = new Sprite
        {
            Name = source.Name,
            Texture = new AssetRef<Texture2D>(binding.Page.Texture),
            Rect = binding.Region.Rect,
            Pivot = binding.Region.Pivot,
            PixelsPerUnit = source.PixelsPerUnit,
            Border = source.Border
        };
        if (binding.Region.SecondarySources is { } maps)
            foreach (string slot in maps.Keys)
                view.SecondaryTextures.Add(slot, new AssetRef<Texture2D>(binding.Page.SecondaryPages[slot]));
        view.BuildQuadGeometry(binding.Page.Width, binding.Page.Height);
        return binding.View = view;
    }
}
