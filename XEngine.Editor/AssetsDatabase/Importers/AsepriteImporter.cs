// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Echo;
using XEngine.Editor.AnimationEditor;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.Importers;

/// <summary>
/// Claims <c>.aseprite</c>/<c>.ase</c> so they are not treated as unknown binaries.
/// Priority is above the default so a later texture importer cannot steal the extension.
/// Emits a packed sheet and optional AnimationClips, one per tag or one for an untagged file.
/// </summary>
[ImporterFor(".aseprite", ".ase", Priority = 100)]
public sealed class AsepriteImporter : AssetImporter
{
    public override int Version => 7;

    public const string TextureStableId = "texture:sheet";
    public const float DefaultPixelsPerUnit = 100f;

    public bool CanEditSettings => Projects.Project.Current?.TryGetEditableAssetPath(RelativeAssetPath, out _) == true;

    public bool ImportAnimation
    {
        get => GetBoolSetting("importAnimation", true);
        set => SetBoolSetting("importAnimation", value);
    }

    public override EchoObject DefaultSettings()
    {
        var settings = EchoObject.NewCompound();
        settings["importAnimation"] = new EchoObject(true);
        return settings;
    }

    public override bool Import(ImportContext ctx)
    {
        int limit = Graphics.MaxTextureSize;
        AsepriteDocument doc;
        AsepritePackedSheet sheet;
        try
        {
            doc = AsepriteDocument.Read(File.ReadAllBytes(ctx.AbsolutePath), limit);
            sheet = AsepriteSpriteSheet.Pack(doc.FramePixels, limit)
                ?? throw new InvalidDataException("The file contains no animation frames.");
        }
        catch (Exception error) when (error is InvalidDataException or IOException or OverflowException)
        {
            return ctx.Fail($"Aseprite '{ctx.AbsolutePath}': {error.Message}");
        }

        // A valid all-transparent timeline still needs its sprites, timings and stable identities.
        Texture2D? texture = null;
        if (!TryGetExtracted(ctx, TextureStableId, out Guid textureGuid))
        {
            try
            {
                // Retain source pixels for the first cache write, including on headless import workers.
                texture = Texture2D.FromRgbaPixels(sheet.RgbaTopLeft, (uint)sheet.Width, (uint)sheet.Height, flipY: true);
                texture.Name = "Sheet";
                texture.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
                texture.SetWrapModes(TextureWrap.ClampToEdge, TextureWrap.ClampToEdge);
            }
            catch (Exception error)
            {
                texture?.Dispose();
                return ctx.Fail($"Aseprite '{ctx.AbsolutePath}': could not create the {sheet.Width}x{sheet.Height} " +
                    $"sheet (device limit {limit}x{limit}). {error.Message}");
            }
        }

        var main = new AsepriteAsset
        {
            Name = Path.GetFileNameWithoutExtension(ctx.AbsolutePath),
            Width = doc.Width,
            Height = doc.Height,
            FrameCount = doc.FrameCount,
        };
        ctx.SetMainAsset(main);
        if (texture != null)
        {
            ctx.AddSubAsset(TextureStableId, "Sheet", texture);
            main.Texture = texture;
        }
        else main.Texture = new AssetRef<Texture2D>(textureGuid);

        AssetRef<Sprite>[] sprites = EmitSprites(ctx, sheet, main);
        var durations = new int[doc.FrameCount];
        foreach (var frame in doc.FramePixels)
            durations[frame.Index] = frame.DurationMs;
        for (int i = 0; i < doc.FrameCount; i++)
        {
            string frameId = $"frame:{i}";
            if (ExtractGeneratedAssets.TrySkipExtracted(ctx, frameId))
                continue;
            ctx.AddSubAsset(frameId, $"Frame {i}", new AsepriteFrameAsset
            {
                Name = $"Frame {i}",
                Index = i,
                DurationMs = durations[i],
                Sprite = sprites[i],
            });
        }

        bool importAnimation = ctx.Settings?.Get("importAnimation") is not { TagType: EchoType.Bool, BoolValue: false };
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (importAnimation && doc.Tags.Count == 0 && doc.FrameCount > 0)
        {
            var all = new AsepriteTag(main.Name, 0, doc.FrameCount - 1);
            main.AnimationClips.Add(EmitClip(ctx, "clip:default", all, sprites, durations));
        }

        for (int i = 0; i < doc.Tags.Count; i++)
        {
            AsepriteTag tag = doc.Tags[i];
            string name = Utils.UniqueNames.MakeUnique(string.IsNullOrWhiteSpace(tag.Name) ? "Animation" : tag.Name,
                names.Contains, stripExistingSuffix: false);
            names.Add(name);
            int from = Math.Max(0, tag.FromFrame);
            int to = Math.Min(doc.FrameCount - 1, tag.ToFrame);
            AssetRef<AnimationClip> clip = default;
            if (importAnimation && from <= to)
            {
                var range = new AsepriteTag(name, from, to, tag.Direction, tag.Repeat);
                clip = EmitClip(ctx, $"clip:{name}", range, sprites, durations);
                main.AnimationClips.Add(clip);
            }

            string tagId = $"tag:{name}";
            if (ExtractGeneratedAssets.TrySkipExtracted(ctx, tagId))
                continue;
            var tagSprites = new List<AssetRef<Sprite>>();
            for (int f = from; f <= to; f++)
                if (!sprites[f].IsExplicitNull)
                    tagSprites.Add(sprites[f]);

            string displayName = importAnimation ? $"{name} (Tag)" : name;
            ctx.AddSubAsset(tagId, displayName, new AsepriteTagAsset
            {
                Name = displayName,
                TagName = tag.Name,
                FromFrame = tag.FromFrame,
                ToFrame = tag.ToFrame,
                Direction = tag.Direction,
                Repeat = tag.Repeat,
                Clip = clip,
                Sprites = tagSprites,
            });
        }

        for (int i = 0; i < doc.Slices.Count; i++)
        {
            AsepriteSlice slice = doc.Slices[i];
            string sliceId = $"slice:{slice.Name}";
            if (ExtractGeneratedAssets.TrySkipExtracted(ctx, sliceId))
                continue;
            ctx.AddSubAsset(sliceId, slice.Name, new AsepriteSliceAsset
            {
                Name = slice.Name,
                SliceName = slice.Name,
                X = slice.X,
                Y = slice.Y,
                Width = slice.Width,
                Height = slice.Height,
            });
        }

        return true;
    }

    // Keep extracted assets as dependencies and in all generated references. Import runs on a
    // worker, so external references must stay unresolved until the asset is actually played.
    private static bool TryGetExtracted(ImportContext ctx, string id, out Guid mapped)
    {
        mapped = default;
        if (ctx.Settings == null || !ExtractGeneratedAssets.TryGetExternal(ctx.Settings, id, out mapped))
            return false;
        ctx.AddDependency(mapped);
        return true;
    }

    private static AssetRef<AnimationClip> EmitClip(ImportContext ctx, string id, AsepriteTag tag,
        AssetRef<Sprite>[] sprites, int[] durations)
    {
        if (TryGetExtracted(ctx, id, out Guid mapped))
            return new AssetRef<AnimationClip>(mapped);

        int count = tag.ToFrame - tag.FromFrame + 1;
        bool reverse = tag.Direction is AsepriteTagDirection.Reverse or AsepriteTagDirection.PingPongReverse;
        bool bounce = count > 1 && tag.Direction is (AsepriteTagDirection.PingPong or AsepriteTagDirection.PingPongReverse);
        // Aseprite counts each direction as a pass. The turnaround frame is held only once.
        // A looping ping-pong also omits the last frame, which starts the next cycle.
        bool loop = tag.Repeat == 0;
        int passes = loop ? (bounce ? 2 : 1) : tag.Repeat;
        long keyCount = count * (long)passes - (bounce ? passes - 1 : 0) - (loop && bounce ? 1 : 0);
        if (keyCount > 1_048_576)
            throw new InvalidDataException($"Tag '{tag.Name}' expands to {keyCount} frames. Reduce its repeat count or disable animation import.");
        var frames = new SpriteAnimationFrame[(int)keyCount];
        int cursor = 0;
        for (int pass = 0; pass < passes; pass++)
        {
            int start = bounce && pass > 0 ? 1 : 0;
            int end = loop && bounce && pass == 1 ? count - 1 : count;
            for (int i = start; i < end; i++)
            {
                int source = reverse ? tag.ToFrame - i : tag.FromFrame + i;
                frames[cursor++] = new SpriteAnimationFrame(sprites[source], Math.Max(1, durations[source]) / 1000f);
            }
            if (bounce) reverse = !reverse;
        }

        var clip = SpriteAnimationUtility.CreateClip(tag.Name, frames, 1f / frames[0].Duration, loop);
        ctx.AddSubAsset(id, tag.Name, clip);
        return clip;
    }

    private static AssetRef<Sprite>[] EmitSprites(ImportContext ctx, AsepritePackedSheet sheet, AsepriteAsset main)
    {
        var sprites = new AssetRef<Sprite>[main.FrameCount];
        foreach (AsepritePackedFrame frame in sheet.Frames)
        {
            if ((uint)frame.Index >= (uint)sprites.Length)
                continue;
            if (TryGetExtracted(ctx, frame.SpriteId, out Guid mapped))
            {
                sprites[frame.Index] = new AssetRef<Sprite>(mapped);
                continue;
            }

            var sprite = new Sprite
            {
                Name = frame.DisplayName,
                Rect = frame.Rect,
                Pivot = new Float2(0.5f, 0.5f),
                PixelsPerUnit = DefaultPixelsPerUnit,
                Texture = main.Texture,
            };

            sprite.BuildQuadGeometry(sheet.Width, sheet.Height);
            ctx.AddSubAsset(frame.SpriteId, frame.DisplayName, sprite);
            sprites[frame.Index] = sprite;
        }

        return sprites;
    }
}
