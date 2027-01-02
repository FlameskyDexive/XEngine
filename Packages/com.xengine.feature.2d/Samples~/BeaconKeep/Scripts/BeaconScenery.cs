// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.ParticleSystem;
using XEngine.Runtime.ParticleSystem.Modules;
using XEngine.Runtime.Resources;
using XEngine.Tilemaps;
using XEngine.Vector;

namespace XEngine.Samples.BeaconKeep;

// The two cameras are axis-aligned and OrthographicSize is the full view height.
// Project the same anchor for drawing and clicking, including render textures.
internal static class BeaconArt
{
    internal static Float2 Project(Camera camera, Float2 world, float w, float h)
    {
        var delta = (world - camera.Transform.Position.XY) * (h / camera.OrthographicSize);
        return new(w * .5f + delta.X, h * .5f - delta.Y);
    }

    internal static Texture2D Sheet(string key) =>
        GameResources.Load<Texture2D>(key) is { Width: 1536, Height: 1024 } texture
            ? texture : throw new InvalidOperationException("Missing full-size texture " + key);

    internal static Sprite Slice(Texture2D texture, List<IDisposable> assets, int x, int y, int w, int h)
    {
        var sprite = Sprite.Create(texture, new SpriteRect(x, (int)texture.Height - y - h, w, h), new(.5f, .5f), 128);
        assets.Add(sprite);
        return sprite;
    }

    internal static SpriteRenderer Place(GameObject piece, Sprite sprite, float w, float h, int order)
    {
        var view = piece.AddComponent<SpriteRenderer>();
        view.Sprite = sprite;
        view.SortingOrder = order;
        var size = sprite.SizeInUnits;
        piece.Transform.LocalScale = new(w / size.X, h / size.Y, 1);
        return view;
    }

    internal static ParticleSystemComponent Sparks(GameObject obj, Color color, bool bounce)
    {
        var sparks = obj.AddComponent<ParticleSystemComponent>();
        sparks.MaxParticles = 32;
        sparks.SortingOrder = 65;
        sparks.SimulationSpace = SimulationSpace.World;
        sparks.Emission.Shape = EmissionShape.Circle;
        sparks.Emission.ShapeUsesZAxis = true;
        sparks.Emission.Radius = .12f;
        sparks.Initial.StartColor = new(color);
        sparks.Initial.StartSize = new(.085f);
        sparks.Initial.StartSpeed = new(2.1f);
        sparks.Initial.GravityModifier = bounce ? .65f : -.18f;
        sparks.Initial.StartLifetime = new(.65f);
        sparks.Collision.Enabled = bounce;
        sparks.Collision.Mode = CollisionMode.World2D;
        sparks.Collision.Bounce = .45f;
        sparks.Collision.ParticleRadius = .04f;
        return sparks;
    }

    // No input processing or acknowledgement. A new event replaces the previous hint.
    internal static void Hint(Paper paper, FontAsset font, string text, float remaining)
    {
        if (remaining <= 0 || text.Length == 0) return;
        float scale = MathF.Min(paper.Width / 475f, paper.Height / 420f);
        float alpha = Math.Min(1, remaining * 3);
        var box = paper.Box("beacon-tip").PositionType(PositionType.SelfDirected)
            .Position(paper.Width * .5f - 207 * scale, paper.Height - 46 * scale)
            .Size(414 * scale, 31 * scale).Rounded(8 * scale).IsNotInteractable()
            .BackgroundColor(new(.025f, .055f, .105f, .91f * alpha));
        box.Text(text, font.FontFile).FontSize(14 * scale).TextColor(new(1, .94f, .76f, alpha))
            .Alignment(XEngine.PaperUI.TextAlignment.MiddleCenter);
    }
}

public sealed partial class TwinArenas2D
{
    private SpriteRenderer? _chest, _door;
    private GameObject? _flame;
    private Sprite? _treasure, _openDoor, _closedDoor, _closedChest;
    private Light2D? _fire;
    private ParticleSystemComponent? _embers;
    private GameObject _barrier = null!;
    private bool _lit, _opened, _looted;
    private const float BridgeLeft = -24, BridgeRight = -18, AltarX = -13.05f;

    private void BuildPass()
    {
        // Both physics and render batches read the same cell IDs. The headless player
        // gets identical support planes without loading either of the two textures.
        var set = new TileSet();
        _assets.Add(set);
        Tilemap Layer(string name, float height)
        {
            var obj = Child(_room, name, new(-30, -3));
            obj.LayerIndex = 5;
            obj.AddComponent<Grid>().CellSize = new(2, height, 0);
            var map = obj.AddComponent<Tilemap>();
            map.TileSet = set;
            obj.AddComponent<TilemapRenderer>().SortingOrder = -3;
            obj.AddComponent<TilemapCollider2D>();
            return map;
        }
        set.CollisionRules.Add(new TileCollisionRule { Source = TileCollisionSource.AtlasTile, Id = 4, OneWay = true });
        var ground = Layer("Causeway", 1.5f);
        for (int col = 0; col < 20; col++)
            ground.SetTile(col, -1, col is >= 3 and <= 5 ? col - 2 : 0);
        var steps = Layer("Climbable ruins", .5f);
        steps.SetTile(0, 2, 4);
        steps.SetTile(8, 2, 4);
        steps.SetTile(9, 2, 4);
        steps.SetTile(13, 3, 4);
        steps.SetTile(17, 3, 4);
        steps.SetTile(19, 5, 4);
        void Block(string name, float x, float width)
        {
            var obj = Child(_room, name, new(x, 0));
            obj.LayerIndex = 5;
            obj.AddComponent<BoxCollider2D>().Size = new(width, 8);
        }
        Block("West wall", -30.25f, .5f);
        Block("East wall", 10.25f, .5f);
        _barrier = Child(_room, "Portcullis", new(-7.4f, 0));
        _barrier.LayerIndex = 5;
        _barrier.AddComponent<BoxCollider2D>().Size = new(.22f, 8);
        if (Graphics.IsHeadless) return;

        var sheet = BeaconArt.Sheet("BeaconKeep/Crossing");
        Sprite Cut(int x, int y, int w, int h) => BeaconArt.Slice(sheet, _assets, x, y, w, h);
        void TileAt(int id, Sprite sprite, string material)
        {
            var tile = new Tile { Sprite = sprite, AtlasIndex = id };
            _assets.Add(tile);
            set.Tiles.Add(new TileData { Index = id, Tile = tile, Tag = material });
        }
        TileAt(0, Cut(1080, 92, 400, 172), "masonry");
        for (int i = 0; i < 3; i++) TileAt(1 + i, Cut(540 + i * 152, 162, 152, 114), "timber");
        TileAt(4, Cut(1060, 802, 440, 128), "moss");
        set.Refresh();

        var vista = BeaconArt.Sheet("BeaconKeep/Twilight");
        var sky = Child(_room, "Distant keep", new(-2, -.25f));
        BeaconArt.Place(sky, BeaconArt.Slice(vista, _assets, 0, 0, 1536, 1024), 25, 10, -20);
        var scroll = sky.AddComponent<Parallax2D>();
        scroll.Camera = GameObject;
        scroll.ScrollScale = new(.19f, .12f);

        BeaconArt.Place(Child(_room, "Suspension ropes", new(-21, -2.66f)),
            Cut(540, 110, 456, 52), 6, .68f, -4);
        _chest = BeaconArt.Place(Child(_room, "Sun chest", new(-26, -2.55f)),
            Cut(116, 402, 290, 238), 1.15f, .98f, -1);
        _closedChest = _chest.Sprite.ResWeak;
        _treasure = Cut(615, 358, 308, 288);
        _door = BeaconArt.Place(Child(_room, "Keep arch", new(-7.25f, -1.6f)),
            Cut(60, 690, 391, 310), 3.55f, 2.88f, -2);
        _closedDoor = _door.Sprite.ResWeak;
        _openDoor = Cut(572, 690, 391, 310);
        BeaconArt.Place(Child(_room, "Sun altar", new(AltarX, -.855f)),
            Cut(1188, 432, 184, 232), 1.04f, 1.33f, -1);
        _flame = Child(_room, "Beacon fire", new(AltarX, .13f));
        BeaconArt.Place(_flame, Cut(1188, 320, 184, 112), 1.04f, .64f, -1);
        _fire = _flame.AddComponent<Light2D>();
        _fire.Color = new(1, .53f, .09f, 1);
        _fire.OuterRadius = 3.2f;
        _flame.Enabled = false;
        _embers = BeaconArt.Sparks(Child(_room, "Sun sparks", default), new(1, .72f, .14f, 1), true);
    }

    private void RewardBurst(float x, float y)
    {
        if (_embers == null) return;
        _embers.Transform.Position = new(x, y, 0);
        _embers.Emit(20);
    }

    private void ResetPass()
    {
        if (!SideScroll) return;
        _looted = _lit = _opened = false;
        _barrier.Enabled = true;
        if (_chest != null) _chest.Sprite = _closedChest;
        if (_door != null) _door.Sprite = _closedDoor;
        if (_flame != null) _flame.Enabled = false;
    }

    private void UpdatePass(LevelFlow2D flow)
    {
        if (!_looted && flow.Data.Flags.Contains("object/hall/Sun chest"))
        {
            _looted = true;
            if (_chest != null) _chest.Sprite = _treasure;
            RewardBurst(-26, -2.1f);
        }
        if (!_lit && flow.Data.Checkpoint == "Light beacon")
        {
            _lit = true;
            if (_flame != null) _flame.Enabled = true;
            RewardBurst(AltarX, .09f);
        }
        if (_lit && _fire != null)
            _fire.Intensity = 1.15f + .12f * MathF.Sin(Time.TimeSinceStartup * 12);
        if (!_opened && flow.Data.Flags.Contains("unlocked"))
        {
            _opened = true;
            _barrier.Enabled = false;
            RewardBurst(-7.25f, -1.35f);
        }
        if (_opened && _door != null)
        {
            var face = Arena.State == EncounterState2D.Fighting ? _closedDoor : _openDoor;
            if (_door.Sprite.ResWeak != face) _door.Sprite = face;
        }
    }
}
