// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

// Run only in the disposable stage-six project with a 4x4 AtlasSlice.png and Tilemap installed.
using System;
using XEngine.Echo;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Importers;
using XEngine.Editor.Projects.Scripting;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.TwoD.AtlasChecks;

using Sprite = global::XEngine.Runtime.Resources.Sprite;

public static class SliceChecks
{
    private const string Png = "AtlasSlice.png", Clip = "SliceClip.anim", Prefab = "SlicePrefab.prefab", Tile = "SliceTile.tile";
    private const string OldName = "hero_3";

    public static void Run()
    {
        var db = EditorAssetBackend.Instance!;
        Guid texture = db.PathToGuid(Png);
        if (!db.TryGetSourcePath(texture, out string source)) throw new InvalidOperationException("Missing AtlasSlice.png");
        Check(db.PathToGuid(Clip) == Guid.Empty && db.PathToGuid(Prefab) == Guid.Empty &&
            db.PathToGuid(Tile) == Guid.Empty, "Slice fixtures already exist");
        // Build a pre-migration .meta without any new ID fields.
        var settings = new SpriteImportSettings
        {
            Mode = SpriteMode.Multiple,
            SlicingTool = SpriteSlicingTool.GridByCount,
            GridCellCount = new Int2(2, 2),
            KeepEmptyRects = true,
            Slices =
            [
                new() { Name = OldName, Rect = new SpriteRect(0, 2, 2, 2), Alignment = SpriteAlignment.Custom,
                    CustomPivot = new Float2(.25f, .75f), Border = new Float4(1, 0, 0, 0) },
                new() { Name = "other", Rect = new SpriteRect(2, 2, 2, 2) },
            ],
        };
        string path = MetaFile.GetMetaPath(source);
        var meta = MetaFile.Read(path);
        meta.Settings ??= EchoObject.NewCompound();
        var old = Serializer.Serialize(typeof(SpriteImportSettings), settings);
        StripIds(old);
        meta.Settings["sprite"] = old;
        meta.Settings["textureType"] = new EchoObject((int)TextureImportType.Sprite);
        MetaFile.Write(path, meta);
        db.Reimport(texture);
        Guid expected = AssetEntry.DeriveSubAssetGuid(texture, OldName);
        Check(db.Get(expected) is Sprite { Name: OldName }, "Original legacy GUID");
        var reference = new AssetRef<Sprite>(expected);
        var actor = new GameObject("SliceActor");
        actor.AddComponent<SpriteRenderer>().Sprite = reference;
        Scene.Current!.Add(actor);
        var sourceObject = new GameObject("SlicePrefab");
        sourceObject.AddComponent<SpriteRenderer>().Sprite = reference;
        db.CreateAsset(sourceObject, Prefab);
        sourceObject.Dispose();
        db.CreateAsset(SpriteAnimationUtility.CreateClip("SliceClip", [new(reference, .1f)]), Clip);
        Type tileType = TileType();
        var tile = (EngineObject)Activator.CreateInstance(tileType)!;
        tileType.GetField("Sprite")!.SetValue(tile, reference);
        db.CreateAsset(tile, Tile);

        settings = TextureSpriteMeta.Load(texture);
        var hero = settings.Slices[0];
        Check(hero.SpriteId == OldName, "Use the exact original key before the first rename");
        hero.Name = "attack_1";
        hero.Rect = new SpriteRect(0, 0, 2, 2);
        var duplicate = hero.Duplicate(OldName);
        duplicate.Rect = new SpriteRect(2, 0, 2, 2);
        settings.Slices.Insert(0, duplicate);
        TextureSpriteMeta.Save(texture, settings);
        Check(db.Get(expected) is Sprite { Name: "attack_1", Rect.Y: 0 }, "Moved and renamed sprite");
        Guid duplicateGuid = AssetEntry.DeriveSubAssetGuid(texture, duplicate.SpriteId);
        Check(expected != duplicateGuid && db.Get(duplicateGuid) is Sprite { Name: OldName }, "Copy has its own ID");

        settings = TextureSpriteMeta.Load(texture);
        settings.Slices.RemoveAt(0);
        var fresh = settings.Slices[0].Duplicate(OldName);
        Check(duplicate.SpriteId != fresh.SpriteId, "Deleted IDs cannot be recycled by name");
        var exact = SpriteSlicer.Slice(settings, 4, 4, null, "atlas");
        Check(exact.Count == 4 && exact[2].SpriteId == OldName && exact[2].Name == "attack_1" &&
            exact[2].CustomPivot.X == .25f && exact[2].Border.X == 1, "Unique exact reslice preserves authoring data");
        var reused = new SpriteReslicePlan(settings.Slices, exact);
        Check(reused.TryReplace(0, SpriteReslicePlan.Keep) && reused.Resolve()[2].SpriteId != OldName,
            "Releasing a previous match cannot create duplicate IDs");
        Check(reused.TryReplace(0, SpriteReslicePlan.Remove) && reused.RemovedCount == 1 &&
            reused.TryReplace(0, 2) && reused.RemovedCount == 0 && reused.Resolve()[2].SpriteId == OldName,
            "Restore removed mapping");
        var sameRect = settings.Slices[0].Duplicate("Ambiguous");
        var ambiguous = new SpriteReslicePlan([settings.Slices[0], sameRect], [sameRect.Duplicate("New")]);
        Check(ambiguous.AutomaticMatches == 0 && ambiguous.Resolve().Count == 3, "Ambiguous rectangles stay separate");
        var newSlices = SpriteSlicer.Slice(new SpriteImportSettings { SlicingTool = SpriteSlicingTool.GridByCount,
            GridCellCount = new Int2(2, 1), KeepEmptyRects = true }, 4, 4, null, "atlas");
        var plan = new SpriteReslicePlan(settings.Slices, newSlices);
        var paths = plan.References(texture, 0);
        Check(Array.IndexOf(paths, Clip) >= 0 && Array.IndexOf(paths, Prefab) >= 0 && Array.IndexOf(paths, Tile) >= 0,
            "Reference preview incomplete: " + string.Join(", ", paths));
        Check(plan.AutomaticMatches == 0 && plan.TryReplace(0, 1) && !plan.TryReplace(1, 1) && plan.TryReplace(1, 0),
            "Manual remapping is one-to-one");
        var replacement = plan.Resolve();
        Check(replacement[1].SpriteId == OldName && replacement[1].Rect.X == 2 && replacement[1].Rect.Height == 4,
            "Map original ID to chosen rectangle");
        Check(settings.Slices[0].Rect.X == 0 && settings.Slices[0].Rect.Height == 2, "Preview does not edit originals");
        var previous = settings.Slices;
        settings.Slices = replacement;
        TextureSpriteMeta.Save(texture, settings);
        settings.Slices = previous;
        TextureSpriteMeta.Save(texture, settings);
        Check(db.Get(expected) is Sprite { Rect.X: 0, Rect.Height: 2 }, "Restore old draft by ID");
        settings.Slices = replacement;
        TextureSpriteMeta.Save(texture, settings);
        CheckReload();
    }

    public static void CheckReload()
    {
        var db = EditorAssetBackend.Instance!;
        Guid texture = db.PathToGuid(Png);
        Guid expected = AssetEntry.DeriveSubAssetGuid(texture, OldName);
        if (db.Get(expected) is not Sprite { Name: "attack_1", Rect.X: 2, Rect.Height: 4 } sprite)
            throw new InvalidOperationException("Reloaded replacement");
        bool PointsToReplacement(AssetRef<Sprite> reference)
            => reference.AssetID == expected && ReferenceEquals(reference.Res, sprite);
        var saved = TextureSpriteMeta.Load(texture);
        Check(saved.Slices.Count == 2 && saved.Slices[1].SpriteId == OldName, "Saved legacy identity");
        Check(Array.Exists(db.GetSubAssets(texture), entry => entry.Guid == expected && entry.StableSourceId == OldName &&
            entry.Name == "attack_1"), "Stable key and display name in asset index");
        var clip = (AnimationClip)db.Get(db.PathToGuid(Clip))!;
        Check(PointsToReplacement(clip.SpriteTracks[0].Keys[0].Sprite), "AnimationClip reference");
        var prefab = (PrefabAsset)db.Get(db.PathToGuid(Prefab))!;
        var instance = prefab.Instantiate()!;
        Check(PointsToReplacement(instance.GetComponent<SpriteRenderer>()!.Sprite), "Prefab reference");
        instance.Dispose();
        var tile = db.Get(db.PathToGuid(Tile))!;
        Check(PointsToReplacement((AssetRef<Sprite>)TileType().GetField("Sprite")!.GetValue(tile)!), "Tile reference");
        foreach (var root in Scene.Current!.RootObjects)
            if (root.Name == "SliceActor" && PointsToReplacement(root.GetComponent<SpriteRenderer>()!.Sprite)) return;
        throw new InvalidOperationException("Lost SliceActor or its sprite reference");
    }

    private static Type TileType()
    {
        foreach (var assembly in ScriptAssemblyManager.GetScriptAssemblies())
            if (assembly.GetType("XEngine.Runtime.Tile") is Type type) return type;
        throw new InvalidOperationException("Install Tilemap for the slice checks");
    }

    private static void StripIds(EchoObject value)
    {
        if (value.TagType == EchoType.Compound)
        {
            value.Remove("SpriteId");
            value.Remove("SingleSpriteId");
            foreach (var child in value.GetAllTags()) StripIds(child);
        }
        else if (value.TagType == EchoType.List)
            foreach (var child in value.List) StripIds(child);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
