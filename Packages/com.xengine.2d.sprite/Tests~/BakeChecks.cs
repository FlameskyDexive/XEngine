// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.TwoD.AtlasChecks;

/// <summary>Run inside the editor to exercise both page upload and build-only bakes.</summary>
public static class BakeChecks
{
    public static void Run()
    {
        using var atlas = new SpriteAtlas { MaxSize = 16, Trim = true, Padding = 1, Extrude = 2 };
        var bottomLeft = new Color32(1, 2, 3, 255);
        var bottomRight = new Color32(4, 5, 6, 255);
        var topLeft = new Color32(7, 8, 9, 255);
        var topRight = new Color32(10, 11, 12, 255);
        var pixels = new Color32[5 * 4];
        pixels[7] = bottomLeft;
        pixels[8] = bottomRight;
        pixels[12] = topLeft;
        pixels[13] = topRight;
        var normals = new Color32[pixels.Length];
        normals[7] = topRight;
        normals[13] = bottomLeft;
        var pivot = new Float2(.2f, .75f);
        var source = new SpriteAtlasBakeSource("hero", 5, 4, pixels, pivot, 2, default, normals, "Normal");
        var empty = new SpriteAtlasBakeSource("empty", 5, 4, new Color32[20], pivot, 2, default);
        atlas.Bake([source, empty]);
        var hero = atlas.GetSprite("hero") ?? throw new InvalidOperationException("Missing hero");
        var removed = atlas.GetSprite("empty") ?? throw new InvalidOperationException("Missing empty sprite");
        var rect = atlas.FindPackedRect("hero");
        Require(hero.AssetID == SpriteAtlas.DeriveSpriteGuid(atlas.AssetID, "hero"), "Source GUID");
        Require(removed.Rect.Width == 1 && removed.Rect.Height == 1, "Transparent cell");
        Require(rect.Width == 2 && rect.Height == 2 && hero.Pivot.X == -.5f && hero.Pivot.Y == 1f &&
                hero.Vertices[0].X == .5f && hero.Vertices[0].Y == -1f, "Trim preserves world placement");
        Require(hero.UV[0].X == rect.X / (float)atlas.PackedWidth &&
                hero.UV[0].Y == rect.Y / (float)atlas.PackedHeight, "Bottom-left UV");
        Require(atlas.SamplePacked(rect.X - 2, rect.Y - 2) == bottomLeft &&
                atlas.SamplePacked(rect.X + 3, rect.Y - 2) == bottomRight &&
                atlas.SamplePacked(rect.X - 2, rect.Y + 3) == topLeft &&
                atlas.SamplePacked(rect.X + 3, rect.Y + 3) == topRight &&
                atlas.SamplePacked(rect.X + 4, rect.Y).A == 0, "Extrusion corners and clear padding");
        Require(atlas.PackedSecondaryPixels.Length == atlas.PackedPixels.Length &&
                atlas.SamplePackedSecondary(rect.X - 2, rect.Y - 2) == topRight &&
                atlas.SamplePackedSecondary(rect.X + 3, rect.Y + 3) == bottomLeft, "Aligned secondary extrusion");

        var page = atlas.AtlasTexture;
        var secondary = atlas.SecondaryAtlasTexture;
        if (!Graphics.IsHeadless)
            Require(page != null && secondary != null && ReferenceEquals(hero.Texture.ResWeak, page) &&
                    ReferenceEquals(hero.SecondaryTextures["Normal"].ResWeak, secondary), "Uploaded pages");

        Reject(() => atlas.Bake([source, source]), "Duplicate");
        Reject(() => atlas.Bake([new SpriteAtlasBakeSource("bad", 1, 1, pixels, pivot, 2, default)]), "RGBA");
        Reject(() => atlas.Bake([new SpriteAtlasBakeSource("bad", 5, 4, pixels, pivot, 2, default,
            new Color32[1], "Normal")]), "Secondary");
        Reject(() => Pack(" ", 1, 1, 16), "source ID");
        Reject(() => Pack("huge", int.MaxValue, 1, 16), "MaxSize");
        Reject(() => Pack("bad", 1, 1, int.MaxValue), "MaxSize");
        Reject(() => SpriteAtlasPacker.Pack([new("a", 1, 1)], new() { MaxSize = 16, Extrude = int.MaxValue }), "MaxSize");
        Reject(() => SpriteAtlasPacker.Pack([new("a", 5, 5), new("b", 5, 5)], new() { MaxSize = 6 }), "one");
        atlas.MaxSize = 4;
        Reject(() => atlas.Bake([source]), "MaxSize");
        Require(ReferenceEquals(page, atlas.AtlasTexture) && page?.IsDisposed != true &&
                ReferenceEquals(hero, atlas.GetSprite("hero")) && !removed.IsDisposed &&
                atlas.SamplePacked(rect.X, rect.Y) == bottomLeft, "Failed re-bake preserves last good page");

        atlas.MaxSize = 16;
        var sliced = new SpriteAtlasBakeSource("hero", 5, 4, pixels, pivot, 2, new Float4(1, 0, 0, 1));
        atlas.Bake([sliced]);
        Require(ReferenceEquals(hero, atlas.GetSprite("hero")) && hero.Rect.Width == 5 && hero.Rect.Height == 4 &&
                hero.Pivot.X == pivot.X && hero.Border.X == 1, "Reuse sprite and retain nine-slice margins");
        Require(removed.IsDisposed && atlas.GetSprite("empty") == null && hero.SecondaryTextures.Count == 0 &&
                atlas.PackedSecondaryPixels.IsEmpty && atlas.SecondaryAtlasTexture == null &&
                page?.IsDisposed != false && secondary?.IsDisposed != false, "Drop stale sprites and pages");

        var secondPage = atlas.AtlasTexture;
        atlas.Bake([source], uploadTextures: false);
        rect = atlas.FindPackedRect("hero");
        Require(secondPage?.IsDisposed != false && atlas.AtlasTexture == null && atlas.SecondaryAtlasTexture == null &&
                hero.Texture.IsExplicitNull && atlas.PackedPixels[rect.Y * atlas.PackedWidth + rect.X] == bottomLeft,
            "CPU-only bake");
        atlas.Bake([]);
        Require(hero.IsDisposed && atlas.PackedWidth == 0 && atlas.PackedHeight == 0 &&
                atlas.PackedPixels.IsEmpty && atlas.GetSprite("hero") == null, "Empty bake releases pages");
        Reject(() => atlas.FindPackedRect("hero"), "not packed");
        atlas.Bake([source]);
        var lastPage = atlas.AtlasTexture;
        atlas.ClearBake();
        Require(lastPage?.IsDisposed != false && atlas.PackedPixels.IsEmpty, "Explicit release");
        atlas.ClearBake();
    }

    private static void Pack(string id, int w, int h, int max)
        => SpriteAtlasPacker.Pack([new(id, w, h)], new() { MaxSize = max });

    private static void Reject(Action action, string message)
    {
        try { action(); }
        catch (InvalidOperationException ex) when (ex.Message.Contains(message, StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException($"Expected packing error containing '{message}'.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
