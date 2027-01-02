using System;
using System.Collections.Generic;
using System.IO;
using XEngine.Editor.Importers;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor;

public partial class EditorAssetBackend
{
    private bool _atlasesDirty;
    private bool _refreshingAtlases;
    private SpriteAtlasPage[] _activeAtlasPages = [];
    private readonly HashSet<Guid> _previewAtlasPages = [];
    internal bool IsPreviewAtlasPage(Guid id) => _previewAtlasPages.Contains(id);
    private readonly Dictionary<Guid, string> _atlasErrors = [];

    private bool MissingPage(SpriteAtlasPage page)
    {
        if (page.Texture != Guid.Empty && !File.Exists(GetCachePath(page.Texture))) return true;
        foreach (Guid id in page.SecondaryPages.Values)
            if (!File.Exists(GetCachePath(id))) return true;
        return false;
    }

    private void StartSpriteAtlases()
    {
        OnAssetsImported += InvalidateAtlases;
        OnAssetsDeleted += InvalidateAtlases;
        OnAssetMoved += (_, _) => _atlasesDirty = true;
        _atlasesDirty = true;
        RefreshSpriteAtlases();
    }

    private void InvalidateAtlases(string[] paths)
    {
        if (_atlasesDirty || _refreshingAtlases) return;
        foreach (var path in paths)
        {
            if (path.EndsWith(".spriteatlas", StringComparison.OrdinalIgnoreCase) ||
                _hasSpriteAtlases &&
                (GetEntry(path) is not { } entry || entry.IsFolder || entry.ImporterType == nameof(TextureImporter)))
            {
                _atlasesDirty = true;
                return;
            }
        }
    }

    private bool _hasSpriteAtlases;
    public string? GetSpriteAtlasError(Guid guid) => _atlasErrors.GetValueOrDefault(guid);

    /// <summary>Also called on demand by headless tools after editing a group of sources.</summary>
    public void RefreshSpriteAtlases(bool force = false)
    {
        if (_refreshingAtlases || !force && !_atlasesDirty || IsInitializing || HasPendingBackgroundImports) return;
        _refreshingAtlases = true;
        try
        {
            _atlasErrors.Clear();
            _previewAtlasPages.Clear();
            var atlases = new List<AssetEntry>();
            foreach (var entry in GetAllEntries())
                if (!entry.IsFolder && entry.Path.EndsWith(".spriteatlas", StringComparison.OrdinalIgnoreCase))
                    atlases.Add(entry);
            atlases.Sort(static (a, b) => a.Guid.CompareTo(b.Guid));
            _hasSpriteAtlases = atlases.Count != 0;
            var pages = new List<SpriteAtlasPage>();
            var owners = new Dictionary<Guid, AssetEntry>();
            var conflicts = new HashSet<Guid>();
            foreach (var entry in atlases)
            {
                try
                {
                    if (Get(entry.Guid) is not SpriteAtlas atlas) throw new InvalidDataException("Cannot load Sprite Atlas.");
                    var inputs = new SpriteAtlasImporter.Inputs(this, atlas);
                    if (atlas.SourceStamp != inputs.Stamp ||
                        MissingPage(atlas.Page))
                    {
                        var result = ReimportWithResult(entry.Guid);
                        if (!result.TargetSucceeded || Get(entry.Guid) is not SpriteAtlas updated)
                            throw new InvalidDataException(result.Error ?? "Atlas reimport failed.");
                        atlas = updated;
                    }
                    // Preview-only atlases are still repacked, but never participate in automatic binding.
                    if (!atlas.IncludeInBuild)
                    {
                        if (atlas.Page.Texture != Guid.Empty) _previewAtlasPages.Add(atlas.Page.Texture);
                        foreach (Guid id in atlas.Page.SecondaryPages.Values) _previewAtlasPages.Add(id);
                        continue;
                    }
                    if (atlas.PackingFailed) throw new InvalidDataException(atlas.ImportMessage);
                    if (atlas.SourceStamp.Length == 0) throw new InvalidDataException("Reimport this Sprite Atlas after importing its sources.");
                    if (atlas.Page.Regions.Length == 0) continue;
                    pages.Add(atlas.Page);
                    foreach (var region in atlas.Page.Regions)
                    {
                        if (owners.TryAdd(region.SpriteId, entry)) continue;
                        var previous = owners[region.SpriteId];
                        string message = $"Duplicate Sprite {GuidToPathIncludingSubAssets(region.SpriteId)} in {previous.Path} and {entry.Path}.";
                        _atlasErrors[entry.Guid] = _atlasErrors[previous.Guid] = message;
                        conflicts.Add(region.SpriteId);
                    }
                }
                catch (Exception error)
                {
                    _atlasErrors[entry.Guid] = error.Message;
                }
            }
            // Never silently choose a winner. Preview unaffected regions; conflicted sprites use original art.
            if (conflicts.Count > 0)
                for (int i = 0; i < pages.Count; i++)
                {
                    var page = pages[i];
                    var valid = new List<SpriteAtlasRegion>();
                    foreach (var region in page.Regions)
                        if (!conflicts.Contains(region.SpriteId)) valid.Add(region);
                    pages[i] = new() { Texture = page.Texture, SecondaryPages = page.SecondaryPages, Width = page.Width, Height = page.Height, Regions = valid.ToArray() };
                }
            _activeAtlasPages = pages.ToArray();
            SpriteAtlas.SetPages(_activeAtlasPages);
            _atlasesDirty = false;
        }
        finally { _refreshingAtlases = false; }
    }

    internal SpriteAtlasPage[] GetBuildAtlasPages()
    {
        FlushBackgroundImports(60_000);
        if (HasPendingBackgroundImports || IsInitializing)
            throw new InvalidOperationException("Wait for sprite imports to finish before building.");
        RefreshSpriteAtlases(force: true);
        foreach (var error in _atlasErrors)
            throw new InvalidDataException($"[Sprite Atlas] {GuidToPath(error.Key)} — {error.Value}");
        return _activeAtlasPages;
    }
}
