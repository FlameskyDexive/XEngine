// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using XEngine.Echo;
using XEngine.Editor.Importers;
using XEngine.Runtime;
using SpriteAsset = XEngine.Runtime.Resources.Sprite;

namespace XEngine.Editor.TwoD.Aseprite;

/// <summary>Editor checks for Hero.aseprite, Stand.ase and Long.aseprite from fixture.py.</summary>
public static class AsepriteChecks
{
    public static void Run()
    {
        var db = EditorAssetBackend.Instance ?? throw new InvalidOperationException("No editor database.");
        Guid hero = db.PathToGuid("Hero.aseprite");
        Guid stand = db.PathToGuid("Stand.ase");
        Require(db.Get(hero) is AsepriteAsset { Name: "Hero", FrameCount: 4 } source &&
                source.AnimationClips.Count == 3 && source.AnimationClips[0].AssetID == Id(hero, "clip:Idle") &&
                source.AnimationClips[1].AssetID == Id(hero, "clip:Run") &&
                source.AnimationClips[2].AssetID == Id(hero, "clip:Jump"),
            "Tagged Aseprite document");
        Require(db.Get(stand) is AsepriteAsset { Name: "Stand", FrameCount: 4 } single &&
                single.AnimationClips.Count == 1 && single.AnimationClips[0].AssetID == Id(stand, "clip:default"),
            "Untagged Aseprite document");
        Require(db.Get(Id(hero, "frame:1")) is AsepriteFrameAsset { DurationMs: 140 }, "Empty frame duration");
        Require(db.Get(Id(hero, "tag:Jump")) is AsepriteTagAsset
                { Direction: AsepriteTagDirection.PingPongReverse, Repeat: 2 } jump &&
                jump.Clip.AssetID == Id(hero, "clip:Jump"), "Tag metadata and clip reference");
        CheckClip(hero, "Idle", "Idle", true, 0, 1, 2, 1);
        CheckClip(hero, "Run", "Run", false, 3, 2, 1);
        CheckClip(hero, "Jump", "Jump", false, 3, 2, 1, 2, 3);
        CheckClip(stand, "default", "Stand", true, 0, 1, 2, 3);

        Require(db.TryGetSourcePath(hero, out string sourcePath), "Hero source path");
        byte[] heroBytes = File.ReadAllBytes(sourcePath);
        var pixels = AsepriteDocument.Read(heroBytes).FramePixels;
        Require(pixels[0].Rgba[3] == 255 && pixels[2].Rgba[3] == 255, "Visible cel pixels");
        for (int i = 3; i < pixels[1].Rgba.Length; i += 4)
            Require(pixels[1].Rgba[i] == 0, "Empty cel must stay transparent");
        CheckRemaps(sourcePath);
        CheckPacking(heroBytes);
        CheckLongAnimation(db);
    }

    private static void CheckPacking(byte[] bytes)
    {
        var frames = AsepriteDocument.Read(bytes).FramePixels;
        var strip = AsepriteSpriteSheet.Pack(frames, 8)!;
        Require(strip.Width == 8 && strip.Height == 2 && strip.Frames[3].Rect.X == 6, "Original strip at exact limit");
        var grid = AsepriteSpriteSheet.Pack(frames, 4)!;
        Require(grid.Width == 4 && grid.Height == 4 && grid.Frames[0].Rect.Y == 2 &&
                grid.Frames[2].Rect.X == 0 && grid.Frames[2].Rect.Y == 0 &&
                grid.Frames[1].DurationMs == 140 && grid.Frames[2].SpriteId == strip.Frames[2].SpriteId,
            "Exact two-row capacity, transparent cell and stable identity");

        // Too many frames for one page, oversized canvas, and RGBA byte-count overflow.
        ExpectLimit(bytes, 3, "3x3");
        ExpectLimit(bytes, 1, "2x2");
        // This fixture starts with a layer chunk. Hide that layer without modifying the project.
        bytes[128 + 16 + 6] = 0;
        var hidden = AsepriteSpriteSheet.Pack(AsepriteDocument.Read(bytes).FramePixels, 4)!;
        Require(!AsepriteSpriteSheet.HasOpaque(hidden) && hidden.Frames.Count == 4 &&
                hidden.Frames[0].DurationMs == 70, "Hidden layers must not reappear via fallback");
        bytes.AsSpan(8, 4).Fill(255); // Width and height are both 65,535.
        ExpectLimit(bytes, int.MaxValue, "RGBA");
    }

    private static void ExpectLimit(byte[] bytes, int limit, string detail)
    {
        try
        {
            AsepriteDocument.Read(bytes, limit);
        }
        catch (InvalidDataException error) when (error.Message.Contains(detail, StringComparison.Ordinal))
        {
            return;
        }
        throw new InvalidOperationException($"Missing preflight failure for {detail}.");
    }

    private static void CheckLongAnimation(EditorAssetBackend db)
    {
        Guid parent = db.PathToGuid("Long.aseprite");
        Require(db.TryGetSourcePath(parent, out string path), "Long source path");
        Guid sheetId = Id(parent, AsepriteImporter.TextureStableId);
        Guid clipId = Id(parent, "clip:Walk");
        Require(db.Get(parent) is AsepriteAsset { FrameCount: 150, Width: 128, Height: 128 } doc &&
                doc.Texture.AssetID == sheetId && doc.AnimationClips[0].AssetID == clipId, "Long document");
        var clip = db.Get(clipId) as AnimationClip ?? throw new InvalidOperationException("Walk clip");
        var keys = clip.SpriteTracks[0].Keys;
        Require(keys.Count == 150 && MathF.Abs(clip.Duration - 7.5f) < .0001f, "Walk timing");

        // Reimport in isolation to inspect the same bytes used for the first cache write, without GPU readback.
        var importer = new AsepriteImporter();
        var ctx = new ImportContext(parent, path, importer.DefaultSettings());
        try
        {
            Require(importer.Import(ctx), ctx.Error ?? "Long reimport");
            var document = (AsepriteAsset)ctx.MainAsset!;
            Require(document.AnimationClips[0].AssetID == clipId && document.Texture.AssetID == sheetId,
                "Stable Walk and sheet IDs after reimport");
            var texture = document.Texture.ResWeak ?? throw new InvalidOperationException("Long sheet missing");
            int w = (int)texture.Width, h = (int)texture.Height;
            Require(w <= Graphics.MaxTextureSize && h <= Graphics.MaxTextureSize && w % 128 == 0 && h % 128 == 0 &&
                    (Graphics.MaxTextureSize >= 19200 || h > 128), "Long sheet must respect texture limit");
            var rgba = texture.GetRawPixelDataCopy();
            Require(rgba.Length == w * h * 4, "Imported texture pixels");
            for (int i = 0; i < keys.Count; i++)
            {
                Guid spriteId = Id(parent, $"sprite:{i}");
                var sprite = db.Get(spriteId) as SpriteAsset ?? throw new InvalidOperationException($"Sprite {i}");
                var rect = sprite.Rect;
                Require(keys[i].Sprite.AssetID == spriteId && sprite.Texture.AssetID == sheetId &&
                        rect.Width == 128 && rect.Height == 128 &&
                        rect.X == i % (w / 128) * 128 && rect.Y == h - (i / (w / 128) + 1) * 128,
                    $"Sprite ID and bottom-left rect for frame {i}");
                int bottom = (rect.Y * w + rect.X) * 4;
                int top = bottom + 127 * w * 4;
                Require(i == 1
                    ? rgba[top + 3] == 0 && rgba[bottom + 3] == 0
                    : rgba[top] == i && rgba[top + 1] == 0 && rgba[top + 3] == 255 &&
                      rgba[bottom] == i && rgba[bottom + 1] == 127 && rgba[bottom + 3] == 255,
                    $"Uploaded pixels for frame {i}");
            }
        }
        finally
        {
            foreach (var asset in ctx.SubAssets) asset.Dispose();
            ctx.MainAsset?.Dispose();
        }
    }

    private static void CheckClip(Guid parent, string key, string name, bool looping, params int[] order)
    {
        var clip = EditorAssetBackend.Instance!.Get(Id(parent, "clip:" + key)) as AnimationClip
            ?? throw new InvalidOperationException("Missing clip " + key);
        Require(clip.Name == name && clip.LoopTime == looping && clip.SpriteTracks.Count == 1,
            name + " clip metadata");
        int[] durations = { 70, 140, 60, 210 };
        var track = clip.SpriteTracks[0];
        Require(track.Keys.Count == order.Length, name + " key count");
        int time = 0;
        for (int i = 0; i < order.Length; ++i)
        {
            var frame = track.Keys[i];
            Require(MathF.Abs(frame.Time - time / 1000f) < .00001f &&
                    frame.Sprite.AssetID == Id(parent, $"sprite:{order[i]}"), $"{name} frame {i}");
            time += durations[order[i]];
        }
        Require(MathF.Abs(clip.Duration - time / 1000f) < .00001f, name + " final frame duration");
    }

    private static void CheckRemaps(string sourcePath)
    {
        // Re-run the same importer with an isolated source ID. Never mutate the project's files.
        var importer = new AsepriteImporter();
        var settings = importer.DefaultSettings();
        var parent = Guid.NewGuid();
        Guid externalClip = Guid.NewGuid();
        Guid externalSprite = Guid.NewGuid();
        var remap = settings[ExtractGeneratedAssets.RemapKey] = EchoObject.NewCompound();
        remap[AsepriteImporter.TextureStableId] = new EchoObject(Guid.NewGuid().ToString("N"));
        remap["clip:Run"] = new EchoObject(externalClip.ToString("N"));
        remap["sprite:0"] = new EchoObject(externalSprite.ToString("N"));
        for (int pass = 0; pass < 3; ++pass)
        {
            // Disable clip import, then re-enable it and verify the same source IDs and remaps.
            settings["importAnimation"] = new EchoObject(pass != 1);
            var ctx = new ImportContext(parent, sourcePath, settings);
            try
            {
                Require(importer.Import(ctx), ctx.Error ?? "Reimport");
                var document = (AsepriteAsset)ctx.MainAsset!;
                Require(document.AnimationClips.Count == (pass == 1 ? 0 : 3), "Clip import setting");
                int generated = 0;
                AsepriteTagAsset? run = null;
                foreach (var sub in ctx.SubAssets)
                {
                    if (sub is AnimationClip) generated++;
                    else if (sub is AsepriteTagAsset tag)
                    {
                        if (tag.TagName == "Run") run = tag;
                    }
                    else Require(sub is SpriteAsset or AsepriteFrameAsset,
                        $"Unexpected sub-asset {sub.GetType().Name}");
                }
                Require(generated == (pass == 1 ? 0 : 2), "Only unextracted clips should be generated");
                Require(run is not null && (pass == 1 ? run.Clip.IsExplicitNull : run.Clip.AssetID == externalClip),
                    "Tag must follow the clip import setting and extraction remap");
                if (pass == 1) continue;
                Require(document.AnimationClips[0].AssetID == Id(parent, "clip:Idle") &&
                        document.AnimationClips[0].ResWeak?.SpriteTracks[0].Keys[0].Sprite.AssetID == externalSprite,
                    "Stable clip identity and extracted frame");
                Require(ctx.Dependencies.Contains(externalClip) && ctx.Dependencies.Contains(externalSprite) &&
                        document.AnimationClips[1].AssetID == externalClip, "Remapped dependencies");
            }
            finally
            {
                foreach (var asset in ctx.SubAssets) asset.Dispose();
                ctx.MainAsset?.Dispose();
            }
        }
    }

    private static Guid Id(Guid parent, string key) => AssetEntry.DeriveSubAssetGuid(parent, key);

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}
