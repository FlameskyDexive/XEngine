// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

using XEngine.Echo;
using XEngine.Editor.Projects;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.Importers;

[ImporterFor(".spriteatlas", Priority = 100)]
public sealed class SpriteAtlasImporter : AssetImporter
{
    public override int Version => 4;
    // Resolves sub-assets from the published index. Never access a half-imported family on a worker.
    public override bool RequiresMainThread => true;

    public override bool Import(ImportContext ctx)
    {
        if (!new ScriptableObjectImporter().Import(ctx) || ctx.MainAsset is not SpriteAtlas atlas)
            return ctx.Fail("Expected a Sprite Atlas asset.");
        atlas.PackingFailed = false;
        atlas.Page = new();
        atlas.ImportMessage = "";
        atlas.SourceStamp = "";
        if (EditorAssetBackend.Instance is not { } db || db.IsInitializing || db.HasPendingBackgroundImports)
            return true; // Refreshed once the source textures have been published.
        try
        {
            var inputs = new Inputs(db, atlas);
            foreach (var id in inputs.Parents) ctx.AddDependency(id);
            atlas.SourceStamp = inputs.Stamp;
            if (inputs.Bake(db, atlas, out var page) is { } texture)
            {
                var maps = new Dictionary<string, Texture2D>();
                try
                {
                    inputs.BakeMaps(page, atlas.Extrude, maps);
                }
                catch
                {
                    texture.Dispose();
                    foreach (var map in maps.Values) map.Dispose();
                    throw;
                }
                foreach (var (slot, map) in maps)
                {
                    ctx.AddSubAsset("page:0:" + slot, "Page 0 " + slot, map);
                    page.SecondaryPages.Add(slot, map.AssetID);
                }
                ctx.AddSubAsset("page:0", "Page 0", texture);
                page.Texture = texture.AssetID;
                atlas.Page = page;
            }
            atlas.ImportMessage = inputs.Message;
        }
        catch (Exception error)
        {
            // Keep the authoring asset editable even when a page won't fit. A build checks this error.
            atlas.ImportMessage = error.Message;
            atlas.PackingFailed = true;
            Debug.LogWarning($"[Sprite Atlas] {ctx.AbsolutePath}: {error.Message}");
        }
        return true;
    }

    internal sealed class Inputs
    {
        private readonly Dictionary<Guid, Guid> _sources = [];
        private readonly List<Guid> _ids = [];
        private readonly StringBuilder _warnings = new();
        internal readonly HashSet<Guid> Parents = [];
        internal readonly string Stamp;
        internal string Message => _warnings.ToString();

        internal Inputs(EditorAssetBackend db, SpriteAtlas atlas)
        {
            var stamp = new StringBuilder("v2");
            foreach (Guid id in atlas.Packables)
            {
                var entry = db.GetEntry(id);
                if (entry is { IsFolder: true })
                {
                    string prefix = entry.Path.TrimEnd('/') + "/";
                    foreach (var child in db.GetAllEntries())
                        if (!child.IsFolder && child.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                            && child.ImporterType == nameof(TextureImporter)) Add(child, Guid.Empty, true);
                }
                else if (entry != null) Add(entry, Guid.Empty, false);
                else if (db.TryGetParentGuid(id, out var parent) && db.GetEntry(parent) is { } owner)
                    Add(owner, id, false);
                else Warn($"Missing source {id}. Remove it or restore the asset.");
            }
            _ids.Sort();
            // TextureImporter records secondary inputs as dependencies. Include their
            // revisions even when no pixels or metadata on the main sheet changed.
            foreach (var source in new List<Guid>(Parents))
                foreach (var id in db.Dependencies.GetDependencies(source))
                    if (db.GetEntry(id)?.ImporterType == nameof(TextureImporter)) Parents.Add(id);
            var parents = new List<Guid>(Parents);
            parents.Sort();
            foreach (var parent in parents)
            {
                var entry = db.GetEntry(parent)!;
                stamp.Append('|').Append(parent).Append(':').Append(entry.LastModifiedTicks)
                    .Append(':').Append(entry.MetaFingerprint).Append(':').Append(entry.PostprocessorHash)
                    .Append(':').Append(entry.ImporterVersion);
            }
            foreach (var id in _ids) stamp.Append('|').Append(id);
            stamp.Append(_warnings);
            Stamp = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(stamp.ToString())));
        }

        private void Warn(string message)
        {
            if (_warnings.Length < 1500) _warnings.AppendLine(message);
        }

        private void Add(AssetEntry entry, Guid selected, bool folder)
        {
            if (entry.ImporterType != nameof(TextureImporter))
            {
                Warn($"{entry.Path} — select ordinary Sprite textures. PSD and Aseprite have their own sheets.");
                return;
            }
            bool found = false;
            foreach (var sub in entry.SubAssets)
            {
                if (selected != Guid.Empty && sub.Guid != selected || sub.Type != typeof(Sprite)) continue;
                found = true;
                if (_sources.TryAdd(sub.Guid, entry.Guid)) _ids.Add(sub.Guid);
            }
            if (found || !folder) Parents.Add(entry.Guid);
            if (!found && !folder) Warn($"{entry.Path} — set Texture Type to Sprite and apply slicing first.");
        }

        private readonly Dictionary<Guid, Int2> _sheetSizes = [];
        private readonly record struct Sampling(bool Srgb, bool Decode, TextureMin Min, TextureMag Mag);

        // Hash only to find candidates. Compare the actual RGBA bytes before sharing a slot.
        // Placement belongs to the source Sprite, including when two trimmed images coincide.
        private readonly struct Image(int width, Color32[] pixels) : IEquatable<Image>
        {
            private readonly int _width = width;
            private readonly Color32[] _pixels = pixels;

            public bool Equals(Image other) => _width == other._width &&
                MemoryMarshal.AsBytes(_pixels.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(other._pixels.AsSpan()));
            public override bool Equals(object? obj) => obj is Image other && Equals(other);
            public override int GetHashCode()
            {
                var hash = new HashCode();
                hash.Add(_width);
                hash.AddBytes(MemoryMarshal.AsBytes(_pixels.AsSpan()));
                return hash.ToHashCode();
            }
        }

        internal Texture2D? Bake(EditorAssetBackend db, SpriteAtlas atlas, out SpriteAtlasPage page)
        {
            page = new();
            if (_ids.Count == 0) return null;
            var sources = new List<SpriteAtlasBakeSource>(_ids.Count);
            var records = new List<SpriteAtlasRegion>(_ids.Count);
            var slots = new Dictionary<Image, int>(_ids.Count);
            var indices = new List<int>(_ids.Count);
            // Keep one imported texture in memory while extracting all of its requested slices.
            _ids.Sort((a, b) =>
            {
                int diff = _sources[a].CompareTo(_sources[b]);
                return diff == 0 ? a.CompareTo(b) : diff;
            });
            Guid current = default;
            int width = 0, height = 0;
            byte[] pixels = [];
            Sampling? sampling = null;
            long area = 0;
            foreach (Guid id in _ids)
            {
                var parent = _sources[id];
                var entry = db.GetEntry(parent)!;
                if (db.Get(id) is not Sprite sprite || sprite.Texture.AssetID != parent)
                    throw new InvalidDataException($"Reimport {entry.Path} and check the Sprite references.");
                if (!SpriteAtlas.IsFullRect(sprite))
                {
                    Warn($"{entry.Path} / {sprite.Name} — tight mesh, using original.");
                    continue;
                }
                Dictionary<string, Guid>? maps = null;
                foreach (var (slot, map) in sprite.SecondaryTextures)
                {
                    if (slot is not ("_NormalMap" or "_MaskMap" or "_EmissionMap") || map.AssetID == Guid.Empty)
                        break;
                    (maps ??= []).Add(slot, map.AssetID);
                }
                if ((maps?.Count ?? 0) != sprite.SecondaryTextures.Count)
                {
                    Warn($"{entry.Path} / {sprite.Name} — custom or missing secondary map, using original.");
                    continue;
                }
                if (parent != current)
                {
                    // CPU cache is already converted by the importer, bottom row first. No render-thread readback.
                    var file = new FileInfo(Path.Combine(Project.Current!.CachePath, $"{parent}.asset"));
                    var echo = EchoObject.ReadFromBinary(file);
                    var format = (TextureImageFormat)echo["ImageFormat"].IntValue;
                    if (format is not (TextureImageFormat.Color4b or TextureImageFormat.Color4bSrgb))
                        throw new InvalidDataException($"{entry.Path} requires RGBA8.");
                    if (echo["IsMipMapped"].BoolValue || (TextureWrap)echo["Wrap"].IntValue != TextureWrap.ClampToEdge)
                        Warn($"{entry.Path} — atlas uses Clamp and no mipmaps. Use the Sprite import preset for matching edges.");
                    var settings = new Sampling(echo["Srgb"].BoolValue, format == TextureImageFormat.Color4bSrgb,
                        (TextureMin)echo["MinFilter"].IntValue, (TextureMag)echo["MagFilter"].IntValue);
                    if (sampling != null && sampling != settings)
                        throw new InvalidDataException($"Different filtering or color space on {entry.Path}. Use a separate atlas.");
                    sampling = settings;
                    width = checked((int)echo["Width"].UIntValue);
                    height = checked((int)echo["Height"].UIntValue);
                    pixels = echo["Data"].ByteArrayValue;
                    if (width <= 0 || height <= 0 || pixels.Length != checked(width * height * 4))
                        throw new InvalidDataException($"Invalid pixels for {entry.Path}.");
                    _sheetSizes[parent] = new Int2(width, height);
                    current = parent;
                }
                var rect = sprite.Rect;
                if (rect.Width <= 0 || rect.Height <= 0 || rect.X < 0 || rect.Y < 0 ||
                    rect.X > width - rect.Width || rect.Y > height - rect.Height)
                    throw new InvalidDataException($"{entry.Path} / {sprite.Name} is outside the image.");
                var rgba = MemoryMarshal.Cast<byte, Color32>(pixels).Slice(rect.Y * width + rect.X);
                var trim = atlas.Trim && !sprite.HasBorder
                    ? SpriteAtlas.ComputeTrimRect(rgba, rect.Width, rect.Height, width)
                    : new SpriteRect(0, 0, rect.Width, rect.Height);
                long margin = atlas.Padding + 2L * atlas.Extrude;
                if (Math.Max(trim.Width, trim.Height) + margin > atlas.MaxSize)
                    throw new InvalidDataException($"{entry.Path} / {sprite.Name} needs {trim.Width + margin} × {trim.Height + margin} with margins. Increase Max Size or reduce margins.");
                var slice = new Color32[checked(trim.Width * trim.Height)];
                for (int y = 0; y < trim.Height; y++)
                    rgba.Slice((y + trim.Y) * width + trim.X, trim.Width).CopyTo(slice.AsSpan(y * trim.Width));
                var image = new Image(trim.Width, slice);
                var pivot = SpriteAtlas.TrimPivot(sprite.Pivot, rect.Width, rect.Height, trim);
                // Equal albedo does not imply equal lighting data. Keep mapped slots independent.
                if (maps != null || !slots.TryGetValue(image, out int slotIndex))
                {
                    area += (trim.Width + margin) * (trim.Height + margin);
                    if (area > (long)atlas.MaxSize * atlas.MaxSize)
                        throw new InvalidDataException($"{entry.Path} / {sprite.Name} exceeds {atlas.MaxSize}². Split the atlas or increase Max Size.");
                    slotIndex = sources.Count;
                    if (maps == null) slots.Add(image, slotIndex);
                    sources.Add(new(id.ToString("N"), trim.Width, trim.Height, slice, pivot, sprite.PixelsPerUnit, sprite.Border));
                }
                indices.Add(slotIndex);
                records.Add(new() { SpriteId = id, SourceTexture = parent, SourceRect = rect, SecondarySources = maps,
                    TrimOffset = new Int2(trim.X, trim.Y), SourcePivot = sprite.Pivot, Pivot = pivot });
            }
            if (sampling is not { } sampler) return null;
            using var bake = new SpriteAtlas { Padding = atlas.Padding, Extrude = atlas.Extrude, MaxSize = atlas.MaxSize };
            bake.Bake(CollectionsMarshal.AsSpan(sources), uploadTextures: false);
            page.Width = bake.PackedWidth;
            page.Height = bake.PackedHeight;
            page.Regions = records.ToArray();
            for (int i = 0; i < page.Regions.Length; ++i)
                page.Regions[i].Rect = bake.GetSprite(sources[indices[i]].SourceId)!.Rect;
            var texture = Texture2D.FromRgbaPixels(MemoryMarshal.AsBytes(bake.PackedPixels).ToArray(),
                (uint)page.Width, (uint)page.Height, srgbSampling: sampler.Decode);
            Configure(texture, sampler, "Page 0");
            return texture;
        }

        internal void BakeMaps(SpriteAtlasPage page, int extrude, Dictionary<string, Texture2D> maps) =>
            BakeMaps(page, extrude, maps, Project.Current!.CachePath, _sheetSizes);

        internal static void BakeMaps(SpriteAtlasPage page, int extrude, Dictionary<string, Texture2D> maps,
            string cachePath, IReadOnlyDictionary<Guid, Int2> sheetSizes)
        {
            var slots = new SortedSet<string>(StringComparer.Ordinal);
            foreach (ref readonly var region in page.Regions.AsSpan())
                if (region.SecondarySources is { } sources) slots.UnionWith(sources.Keys);
            foreach (var slot in slots)
            {
                var packed = new Color32[checked(page.Width * page.Height)];
                Sampling? sampling = null;
                Guid loaded = default;
                byte[] data = [];
                Int2 size = default;
                foreach (ref readonly var region in page.Regions.AsSpan())
                {
                    if (region.SecondarySources == null || !region.SecondarySources.TryGetValue(slot, out var id)) continue;
                    if (loaded != id)
                    {
                        var file = new FileInfo(Path.Combine(cachePath, $"{id}.asset"));
                        var echo = EchoObject.ReadFromBinary(file);
                        var format = (TextureImageFormat)echo["ImageFormat"].IntValue;
                        if (format is not (TextureImageFormat.Color4b or TextureImageFormat.Color4bSrgb))
                            throw new InvalidDataException($"{slot} {id} requires RGBA8.");
                        var settings = new Sampling(echo["Srgb"].BoolValue, format == TextureImageFormat.Color4bSrgb,
                            (TextureMin)echo["MinFilter"].IntValue, (TextureMag)echo["MagFilter"].IntValue);
                        if (slot != "_EmissionMap" && (settings.Srgb || settings.Decode))
                            throw new InvalidDataException($"Disable sRGB on {slot} {id}.");
                        if (sampling != null && sampling != settings)
                            throw new InvalidDataException($"Incompatible filtering or color space on {slot} {id}.");
                        sampling = settings;
                        size = new(checked((int)echo["Width"].UIntValue), checked((int)echo["Height"].UIntValue));
                        data = echo["Data"].ByteArrayValue;
                        loaded = id;
                    }
                    if (size != sheetSizes[region.SourceTexture] || data.Length != checked(size.X * size.Y * 4))
                        throw new InvalidDataException($"{slot} {id} must match the full source sheet {region.SourceTexture}.");
                    CopyMap(region, data, size.X, packed, page.Width, extrude);
                }
                if (sampling is not { } sampler) continue;
                var map = Texture2D.FromRgbaPixels(MemoryMarshal.AsBytes(packed.AsSpan()).ToArray(),
                    (uint)page.Width, (uint)page.Height, srgbSampling: sampler.Decode);
                maps.Add(slot, map);
                Configure(map, sampler, "Page 0 " + slot);
            }
        }

        private static void CopyMap(in SpriteAtlasRegion region, ReadOnlySpan<byte> data, int width,
            Color32[] packed, int stride, int extrude)
        {
            var src = region.SourceRect;
            var r = region.Rect;
            var trim = new SpriteRect(src.X + region.TrimOffset.X, src.Y + region.TrimOffset.Y, r.Width, r.Height);
            SpriteAtlas.Blit(MemoryMarshal.Cast<byte, Color32>(data), width, trim, packed, stride,
                new SpriteAtlasPackedRect { X = r.X, Y = r.Y, Width = r.Width, Height = r.Height }, extrude);
        }

        private static void Configure(Texture2D texture, Sampling sampler, string name)
        {
            texture.Name = name;
            texture.Srgb = sampler.Srgb;
            texture.SetTextureFilters(sampler.Min is TextureMin.Nearest or TextureMin.NearestMipmapLinear or TextureMin.NearestMipmapNearest
                ? TextureMin.Nearest : TextureMin.Linear, sampler.Mag);
            texture.SetWrapModes(TextureWrap.ClampToEdge, TextureWrap.ClampToEdge);
        }
    }
}
