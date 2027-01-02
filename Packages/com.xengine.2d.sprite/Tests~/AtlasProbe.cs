// Installed in the disposable test project's editor assembly by validate.py.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using XEngine.Editor.Build;
using XEngine.Editor.Importers;
using XEngine.Vector;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Settings;
using XEngine.Editor.TwoD.PsdImporter;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Runtime.Rendering;

namespace XEngine.Editor.TwoD.AtlasChecks;
using Sprite = global::XEngine.Runtime.Resources.Sprite;

[ExecuteAlways]
public sealed class AtlasProbe : MonoBehaviour
{
    public string Result = "new";
    public override void OnEnable()
    {
        if (Result != "new" || Application.IsPlaying) return;
        try
        {
            var db = EditorAssetBackend.Instance!;
            bool reload = db.PathToGuid("Hero.spriteatlas") != Guid.Empty;
            if (reload)
            {
                SliceChecks.CheckReload();
                PsdChecks.AfterRename();
            }
            else
            {
                Check(!Graphics.IsHeadless, "A graphics device is required for the Metal checks");
                BakeChecks.Run();
                SliceChecks.Run();
                PsdChecks.Run();
            }
            var lamp = db.PathToGuid("Lamp.png");
            var glow = db.PathToGuid("Lamp_Emission.png");
            if (!reload)
            {
                var settings = new SpriteImportSettings { Mode = SpriteMode.Single };
                Check(Inspector.TextureAssetEditor.FindMissingMaps(lamp, settings) == 1 &&
                    Inspector.TextureAssetEditor.FindMissingMaps(lamp, settings) == 0 &&
                    settings.SecondaryTextures["_EmissionMap"].AssetID == glow, "find emission sibling once");
                TextureSpriteMeta.Save(lamp, settings);
                db.CreateAsset(new SpriteAtlas { Packables = [lamp], Extrude = 1 }, "Lamp.spriteatlas");
                db.RefreshSpriteAtlases(true);
            }
            var lampAtlas = (SpriteAtlas)db.Get(db.PathToGuid("Lamp.spriteatlas"))!;
            var lampSprite = (Sprite)db.Get(db.GetSubAssets(lamp)[0].Guid)!;
            Check(lampSprite.SecondaryTextures["_EmissionMap"].AssetID == glow &&
                lampAtlas.Page.SecondaryPages.TryGetValue("_EmissionMap", out Guid packedGlow) && packedGlow != glow &&
                SpriteAtlas.GetRenderSprite(lampSprite)!.SecondaryTextures["_EmissionMap"].AssetID == packedGlow,
                "automatic emission page after import and reload");
            var source = db.PathToGuid("AtlasSlice.png");
            var hero = AssetEntry.DeriveSubAssetGuid(source, "hero_3");
            if (!reload)
            {
                db.CreateAsset(new SpriteAtlas { Packables = [source, hero], Extrude = 1 }, "Hero.spriteatlas");
                db.RefreshSpriteAtlases(true);
            }
            Guid id = db.PathToGuid("Hero.spriteatlas");
            var atlas = (SpriteAtlas)db.Get(id)!;
            Check(atlas.Page.Regions.Length == 2, $"expected two unique regions. {db.GetSpriteAtlasError(id)} / {atlas.ImportMessage} / {db.GetEntry(id)?.ImporterType}");
            var sprite = (Sprite)db.Get(hero)!;
            var packed = SpriteAtlas.GetRenderSprite(sprite)!;
            var page = atlas.Page.Texture;
            Check(packed != sprite && page != Guid.Empty && packed.Texture.AssetID == page && packed.Pivot == sprite.Pivot, "wrong page or pivot");
            Check(sprite.Texture.AssetID == source && packed.Rect.Width == sprite.Rect.Width, "changed source or tile dimensions");
            Check(db.Get(page) is Texture2D, "missing baked page");
            Check(db.Get(lampAtlas.Page.Texture) is Texture2D &&
                db.Get(lampAtlas.Page.SecondaryPages["_EmissionMap"]) is Texture2D, "missing aligned emission page");
            long expected = (long)atlas.Page.Width * atlas.Page.Height * 4 +
                (long)lampAtlas.Page.Width * lampAtlas.Page.Height * 8;
            Check(reload ? SpriteAtlas.ResidentBytes >= expected : SpriteAtlas.ResidentBytes == expected, "resident bytes");
            for (int i = 0; i < 128; ++i) SpriteAtlas.GetRenderSprite(sprite);
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10000; ++i) Check(ReferenceEquals(packed, SpriteAtlas.GetRenderSprite(sprite)), "not cached");
            Check(GC.GetAllocatedBytesForCurrentThread() == start, "binding allocated");
            if (!reload)
            {
                db.CreateAsset(new SpriteAtlas { Packables = [hero] }, "Conflict.spriteatlas");
                db.RefreshSpriteAtlases(true);
                Check(db.GetSpriteAtlasError(id) != null && ReferenceEquals(sprite, SpriteAtlas.GetRenderSprite(sprite)), "duplicate automatic ownership");
                bool rejected = false;
                try { new AtlasExportChecks().ValidateBuild(); }
                catch (InvalidDataException e) { rejected = e.Message.Contains("Duplicate Sprite"); }
                Check(rejected, "build should reject ambiguous page bindings");
                var conflict = db.GetEntry("Conflict.spriteatlas")!;
                using var disabled = new SpriteAtlas { IncludeInBuild = false, Packables = [hero] };
                Check(AnimationEditor.AnimationAssetEditorUtil.Save(disabled, conflict), "disable duplicate");
                db.RefreshSpriteAtlases(true);
                Check(db.GetSpriteAtlasError(id) == null, "conflict not cleared");
            }
            var export = new AtlasExportChecks();
            if (!reload) export.Prepare(db, page);
            else export.Run(db, page, sprite);
            Result = reload ? "reopened" : "created";
        }
        catch (Exception ex) { Result = ex.ToString(); }
    }

    internal static void Check(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }

}

[ExecuteAlways]
public sealed class AtlasBatchProbe : MonoBehaviour
{
    public string Result = "new";
    public override void OnEnable()
    {
        if (Result != "new" || Application.IsPlaying) return;
        try
        {
            var db = EditorAssetBackend.Instance!;
            var frames = new Sprite[16];
            for (int i = 0; i < frames.Length; ++i)
            {
                Guid texture = db.PathToGuid($"World/{i}.png");
                TextureSpriteMeta.Save(texture, new SpriteImportSettings { Mode = SpriteMode.Single });
                frames[i] = (Sprite)db.Get(db.GetSubAssets(texture)[0].Guid)!;
            }
            using var layer = new GameObject("Test map");
            using var camera = new GameObject("Test eye");
            var eye = camera.AddComponent<Camera>();
            var map = layer.AddComponent<Tilemap>();
            map.AnimationFrameRate = 0;
            using var tile = new Tile { Sprite = frames[0] };
            using var animation = new AnimatedTile { AnimatedSprites = [frames[1], frames[2]] };
            map.SetTile(0, 0, tile);
            map.SetTile(1, 0, animation);
            var batches = new List<IRenderable>();
            var lights = new List<IRenderableLight>();
            Mesh CheckMap(int count, Guid texture)
            {
                batches.Clear();
                map.OnRenderCollect(eye, batches, lights);
                AtlasProbe.Check(batches.Count == count, $"Tilemap expected {count} batches, got {batches.Count}");
                batches[0].GetRenderingData(default, out var properties, out var mesh, out _, out _);
                if (texture != Guid.Empty)
                    AtlasProbe.Check(properties.GetTexture("_MainTex")?.AssetID == texture, "Tilemap page mismatch");
                return mesh;
            }
            CheckMap(2, default);
            string before = Draw(frames, out var loose);
            Guid folder = db.PathToGuid("World");
            BatchChecks.Run(frames, () =>
            {
                db.CreateAsset(new SpriteAtlas { Packables = [folder], Extrude = 1 }, "World.spriteatlas");
                db.RefreshSpriteAtlases(true);
            });
            var atlas = (SpriteAtlas)db.Get(db.PathToGuid("World.spriteatlas"))!;
            AtlasProbe.Check(atlas.Page.Regions.Length == frames.Length, $"folder import {atlas.ImportMessage}");
            var mesh = CheckMap(1, atlas.Page.Texture);
            Float2 uv = mesh.UV[4];
            animation.StartFrame = 1;
            AtlasProbe.Check(ReferenceEquals(mesh, CheckMap(1, atlas.Page.Texture)) && mesh.UV[4] != uv &&
                map.GetSprite(1, 0) == frames[2], "animated tile must update UVs and keep its source");
            string after = Draw(frames, out var packed);
            int maxDelta = 0, colored = 0;
            for (int i = 0; i < packed.Length; ++i)
            {
                if (i % 4 == 0 && packed[i] != packed[0]) colored++;
                maxDelta = Math.Max(maxDelta, Math.Abs(loose[i] - packed[i]));
            }
            AtlasProbe.Check(colored > 500 && maxDelta <= 2,
                $"render mismatch: {colored} changed pixels, max delta {maxDelta} {frames[0].Texture.Res!.MinFilter} / {atlas.AtlasTexture!.MinFilter}");
            Debug.Log($"[Sprite Atlas] {before} -> {after}");
            AtlasProbe.Check(before.Contains("1000 encoded draws, 999 switches") && after.Contains("1 encoded draws, 0 switches"), $"Unexpected sprite command counts {before} -> {after}");
            string oldStamp = atlas.SourceStamp;
            var pageId = atlas.Page.Texture;
            Guid source = frames[1].Texture.AssetID;
            Guid id = frames[1].AssetID;
            var settings = TextureSpriteMeta.Load(source);
            settings.PixelsPerUnit = 53;
            TextureSpriteMeta.Save(source, settings);
            db.RefreshSpriteAtlases();
            var updated = (SpriteAtlas)db.Get(db.PathToGuid("World.spriteatlas"))!;
            var sprite = (Sprite)db.Get(id)!;
            AtlasProbe.Check(updated.SourceStamp != oldStamp && updated.Page.Texture == pageId &&
                SpriteAtlas.GetRenderSprite(sprite) is { PixelsPerUnit: 53 } view &&
                !ReferenceEquals(view, sprite), "source edit should invalidate the folder without disturbing IDs");
            Result = $"ok Metal {before} -> {after}, max pixel delta {maxDelta}." + BatchChecks.Metrics;
        }
        catch (Exception error) { Result = error.ToString(); }
    }

    private static string Draw(Sprite[] frames, out byte[] pixels)
    {
        using var scene = new Scene();
        using var target = new RenderTexture(128, 128, true, [TextureImageFormat.Color4bSrgb]);
        var eye = new GameObject("Camera");
        var camera = eye.AddComponent<Camera>();
        camera.ProjectionMode = Camera.ProjectionType.Orthographic;
        camera.OrthographicSize = 2;
        camera.ClearFlags = CameraClearFlags.SolidColor;
        camera.Target = target;
        scene.Add(eye);
        for (int i = 0; i < 1000; ++i)
        {
            var actor = new GameObject("Hero");
            actor.Transform.Position = eye.Transform.Forward * 5f + new Float3((i % 32 - 16) * .05f, (i / 32 - 16) * .05f, 0);
            var renderer = actor.AddComponent<SpriteRenderer>();
            renderer.Sprite = frames[i % 16];
            renderer.SortingOrder = i;
            renderer.FlipX = (i & 1) != 0;
            renderer.FlipY = (i & 2) != 0;
            scene.Add(actor);
        }
        scene.Enable();
        camera.UpdateRenderData();
        static void Frame(string name) => typeof(Graphics).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null);
        Frame("BeginFrame");
        try
        {
            camera.Render();
            RenderStats.BeginFrame();
            try { camera.Render(); }
            finally { RenderStats.EndFrame(); }
        }
        finally { Frame("EndFrameAndWait"); }
        pixels = new byte[128 * 128 * 4];
        target.MainTexture.GetData<byte>(pixels);
        var stats = RenderStats.Last;
        return $"{stats.RenderablesCollected} collected {stats.RenderablesCulled} culled {stats.RenderablesDrawn} drawn {stats.DrawCalls} all draws {stats.SpritesVisible} visible, {stats.SpriteBatches} batches, {stats.SpriteDraws} encoded draws, {stats.SpriteDrawTextureSwitches} switches";
    }
}
