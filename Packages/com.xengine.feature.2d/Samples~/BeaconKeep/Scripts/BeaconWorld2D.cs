// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Tilemaps;
using XEngine.Vector;

namespace XEngine.Samples.BeaconKeep;

/// <summary>Explore the world and play the same Beacon Keep campaign without touching a save slot.</summary>
[RequireComponent(typeof(Camera)), AddComponentMenu("Samples/Beacon Keep/World Map")]
public sealed class BeaconWorld2D : MonoBehaviour
{
    public Tilemap Ground { get; private set; } = null!;
    public NavMeshAgent2D Traveler { get; private set; } = null!;
    public BeaconKeep2D? Dungeon { get; private set; }
    public bool Cleared { get; private set; }
    public bool Overview { get; private set; }

    private const int Width = 60, Height = 38;
    private const int Village = 0, Tower = 1, Shrine = 2, Gate = 3;
    private static readonly Int2[] Stops = [new(10, 12), new(28, 25), new(46, 12), new(49, 25)];
    private readonly List<IDisposable> _assets = new(16);
    private Camera _camera = null!;
    private CameraFollow2D _follow = null!;
    private GameObject _world = null!, _destination = null!, _locator = null!;
    private GameObject? _instance;
    private SpriteRenderer? _fox;
    private Sprite[]? _poses;
    private float _stride;
    private FontAsset? _font;
    private bool _chinese;
    private int _stop = -1;
    private bool _return, _onBridge;
    private readonly bool[] _visited = new bool[3];
    private static readonly string[] Signs = ["home-sign", "tower-sign", "altar-sign", "keep-sign"];
    private float _hintTime = 6;
    private enum Notice { Welcome, Travel, Blocked, Village, Tower, Shrine, Bridge, Return }
    private Notice _notice;
    private XEngine.Runtime.ParticleSystem.ParticleSystemComponent? _stars;
    private float _aspect;

    public override void Start()
    {
        _camera = GetComponent<Camera>()!;
        _camera.ProjectionMode = Camera.ProjectionType.Orthographic;
        _camera.ClearFlags = CameraClearFlags.SolidColor;
        _camera.ClearColor = new(.017f, .22f, .5f, 1);
        Transform.Position = new(10.5f, 13.5f, -10);
        Transform.Forward = Float3.UnitZ;
        _world = new GameObject("Beacon Valley");
        _world.AddComponent<Grid>();
        var light = _world.AddComponent<Light2D>();
        light.LightType = Light2DType.Global;
        light.Color = Color.White;
        PaintValley();
        Populate();
        _destination = Child("Destination", default);
        _destination.Enabled = false;
        if (!Graphics.IsHeadless)
        {
            var ring = _destination.AddComponent<EffectRibbon2D>();
            ring.Mode = RibbonMode2D.Path;
            ring.Points = [new(-.52f, 0), new(0, -.36f), new(.52f, 0), new(0, .36f), new(-.52f, 0)];
            ring.StartColor = ring.EndColor = new(1, .85f, .24f, 1);
            ring.Width = new(.1f);
            ring.SortingOrder = 4;
        }
        GameObject.Scene!.Add(_world);
        _follow = GameObject.AddComponent<CameraFollow2D>();
        _follow.UseTopDownPreset();
        _follow.Follow = Traveler.GameObject;
        _follow.BoundsSource = Ground.GameObject;
        _follow.Offset = new(0, 2.2f);
        SetView(false);
    }

    private GameObject Child(string name, Float3 position)
    {
        var child = new GameObject(name);
        child.SetParent(_world, false);
        child.Transform.LocalPosition = position;
        return child;
    }

    // Navigation reads the very same resolved brush tiles the player sees.
    private void PaintValley()
    {
        var land = Child("Terrain", default);
        Ground = land.AddComponent<Tilemap>();
        land.AddComponent<TilemapRenderer>().SortingOrder = -10;
        var tiles = new TileSet();
        _assets.Add(tiles);
        // StarterAtlas has 47 edge/corner masks per brush, in meadow, sand, water order.
        for (int i = 0; i < 141; i++)
            tiles.Tiles.Add(new TileData { Index = i, MoveCost = i < 47 ? 1.65f : i < 94 ? 1 : 0 });
        Ground.TileSet = tiles;
        var rocks = Child("Impassable", default);
        Ground.ObstacleTilemap = rocks.AddComponent<Tilemap>();
        rocks.AddComponent<TilemapRenderer>().Enabled = false;
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            float u = (x - 29.5f) / 29, v = (y - 18.5f) / 18;
            bool sea = u*u*u*u + v*v*v*v > .89f + .08f * MathF.Sin(x * .63f) + .075f * MathF.Cos(y * 1.43f);
            int river = (int)MathF.Round(2 * MathF.Sin((y - 12) * MathF.PI / 13));
            bool water = sea || Math.Abs(x - 20 - river) <= 1 || Math.Abs(x - 37 + river) <= 1 ||
                (x - 12) * (x - 12) + 2 * (y - 21) * (y - 21) < 13 ||
                (x - 48) * (x - 48) + (y - 19) * (y - 19) < 8;
            Ground.SetCell(x, y, water ? 3 : 1);
        }
        // Connected orthogonal segments keep the road walkable without corner cutting.
        void Road(params Int2[] points)
        {
            for (int i = 1; i < points.Length; i++)
                Ground.PaintLine(points[i-1].X, points[i-1].Y, points[i].X, points[i].Y, 2);
        }
        Road(new(10, 12), new(14, 12), new(14, 10), new(17, 10), new(17, 12), new(24, 12),
            new(24, 14), new(30, 14), new(30, 12), new(41, 12), new(41, 10), new(44, 10), new(44, 12), new(46, 12));
        Road(new(10, 12), new(7, 12), new(7, 17), new(6, 17), new(6, 23), new(9, 23), new(9, 25),
            new(16, 25), new(16, 27), new(18, 27), new(18, 25), new(28, 25));
        Road(new(28, 25), new(28, 22), new(31, 22), new(31, 18), new(29, 18), new(29, 14));
        Road(new(28, 25), new(33, 25), new(33, 24), new(35, 24), new(35, 25), new(42, 25),
            new(42, 23), new(45, 23), new(45, 25), new(49, 25));
        Road(new(46, 12), new(49, 12), new(49, 14), new(52, 14), new(52, 23), new(49, 23), new(49, 25));
        if (Graphics.IsHeadless) return;

        var planks = BeaconArt.Slice(BeaconArt.Sheet("BeaconKeep/Crossing"), _assets, 36, 58, 434, 230);
        for (int i = 0; i < 4; i++)
        {
            float x = (i & 1) == 0 ? 20.5f : 37.5f, y = i < 2 ? 12.5f : 25.5f;
            BeaconArt.Place(Child("Timber crossing", new(x, y, 0)), planks, 4.1f, 1.88f, -2);
        }
        _stars = BeaconArt.Sparks(Child("Arrival", default), new(1, .8f, .17f, 1), false);
    }

    private void Populate()
    {
        Sprite[] sprites = new Sprite[6];
        if (!Graphics.IsHeadless)
        {
            FontAsset.PrepareSystemCjkFallback();
            var sheet = GameResources.Load<Texture2D>("BeaconKeep/Landmarks");
            if (sheet is not { Width: 1536, Height: 1024 })
                throw new InvalidOperationException("Beacon Keep needs Resources/BeaconKeep/Landmarks.png.");
            for (int i = 0; i < sprites.Length; i++)
            {
                sprites[i] = Sprite.Create(sheet, new SpriteRect(i % 3 * 512, 512 - i / 3 * 512, 512, 512),
                    new Float2(.5f, i < 3 ? .085f : .14f), 128);
                _assets.Add(sprites[i]);
            }
        }
        void Place(string name, int icon, int x, int y, float size, int radius)
        {
            for (int c = x - radius; c <= x + radius; c++)
                if (Ground.GetCell(c, y) == 1) Ground.ObstacleTilemap!.SetCell(c, y, 1);
            if (Graphics.IsHeadless) return;
            var obj = Child(name, new(x + .5f, y + .1f, 0));
            obj.Transform.LocalScale = new(size / 4, size / 4, 1);
            var view = obj.AddComponent<SpriteRenderer>();
            view.Sprite = sprites[icon];
            view.SortingOrder = 40 - y;
        }
        Place("Hearth Village", 0, 10, 13, 4.7f, 1);
        Place("Lookout", 2, 28, 26, 4.6f, 1);
        Place("Moon Shrine", 5, 46, 13, 4.3f, 1);
        Place("Beacon Keep", 1, 49, 26, 5.5f, 2);

        // A fixed seed keeps the routes and landmark clearings identical across visits.
        var random = new Random(721);
        for (int y = 4; y <= 31; y += 3)
        for (int x = 4; x < Width - 3; x += 3)
        {
            int cx = x + random.Next(2), cy = y + random.Next(2);
            if (Ground.GetCell(cx, cy) != 1 || random.Next(5) == 0) continue;
            bool clear = false;
            foreach (var stop in Stops)
                if (Math.Abs(cx - stop.X) <= 3 && cy >= stop.Y - 2 && cy <= stop.Y + 4) clear = true;
            if (clear || Ground.GetCell(cx, cy + 1) != 1) continue;
            bool mountain = cy > 27 || cy > 15 && cy < 21 && cx > 23 && cx < 35;
            if (mountain && (Ground.GetCell(cx-1, cy) != 1 || Ground.GetCell(cx+1, cy) != 1 ||
                Ground.GetCell(cx, cy+2) != 1)) continue;
            if (mountain) Place("Summit", 4, cx, cy, 3.7f, 1);
            else Place("Pines", 3, cx, cy, 1.5f + random.NextSingle() * 1.3f, 0);
        }
        var pilot = Child("Traveler", Center(Stops[Village]));
        Traveler = pilot.AddComponent<NavMeshAgent2D>();
        Traveler.Grid = Ground;
        Traveler.AllowDiagonal = true;
        Traveler.Speed = 7;
        _locator = Child("Position", default);
        _locator.SetParent(pilot, false);
        if (Graphics.IsHeadless) return;
        var arrow = _locator.AddComponent<EffectRibbon2D>();
        arrow.Mode = RibbonMode2D.Path;
        arrow.Points = [new(-.58f, 2.25f), new(0, 1.75f), new(.58f, 2.25f)];
        arrow.Width = new(.34f);
        arrow.StartColor = arrow.EndColor = new(1, .82f, .08f, 1);
        arrow.SortingOrder = 70;
        var actors = GameResources.Load<Texture2D>("BeaconKeep/Actors")
            ?? throw new InvalidOperationException("Missing Resources/BeaconKeep/Actors.png.");
        _poses = TwinArenas2D.Slice(actors, _assets, walkingOnly: true);
        var shell = Child("White Fox", default);
        shell.SetParent(pilot, false);
        _fox = shell.AddComponent<SpriteRenderer>();
        _fox.Sprite = _poses[0];
        _fox.SortingOrder = 60;
    }

    private Float3 Center(Int2 cell) => Ground.GetCellCenterWorld(cell.X, cell.Y);

    private void SetView(bool overview)
    {
        Overview = overview;
        _locator.Enabled = overview;
        _follow.Enabled = !overview;
        if (!overview)
        {
            _camera.OrthographicSize = 13;
            _follow.ResetSmoothing();
        }
        else
        {
            _camera.OrthographicSize = MathF.Max(Height / .79f, (Width + 2) / _aspect);
            Transform.Position = new(Width / 2f, Height / 2f + .05f * _camera.OrthographicSize, -10);
        }
        Traveler.Transform.LocalScale = overview ? new(1.8f, 1.8f, 1) : Float3.One;
    }

    private void Go(Int2 cell, int stop)
    {
        if (!Ground.IsWalkable(cell.X, cell.Y) || !Traveler.SetDestination(Center(cell)))
        {
            Notify(Notice.Blocked);
            return;
        }
        Notify(Notice.Travel, 2);
        _stop = stop;
        _destination.Transform.Position = Center(cell);
        _destination.Enabled = true;
    }

    /// <summary>Walk to the same gate as the gold map button, following the terrain.</summary>
    public void TravelToDungeon()
    {
        if (Dungeon == null && Traveler is { EnabledInHierarchy: true }) Go(Stops[Gate], Gate);
    }

    private void ReadMap()
    {
        float w = _camera.Target?.Width ?? (_camera.PixelWidth > 0 ? (int)_camera.PixelWidth : Screen.Width);
        float h = _camera.Target?.Height ?? (_camera.PixelHeight > 0 ? (int)_camera.PixelHeight : Screen.Height);
        if (w <= 0 || h <= 0) return;
        if (_aspect != w / h)
        {
            _aspect = w / h;
            if (Overview) SetView(true);
        }
        if (Input.GetMouseButtonDown(1))
        {
            Traveler.ResetPath();
            _stop = -1;
            _destination.Enabled = false;
            _hintTime = 0;
            return;
        }
        if (!Input.GetMouseButtonDown(0)) return;
        var mouse = Input.MousePosition;
        if (mouse.X < 0 || mouse.X >= w || mouse.Y < 0 || mouse.Y >= h) return;
        var cursor = new Float2(mouse.X, mouse.Y);
        var bar = new Bar(w, h);
        if (bar.Panel.Contains(cursor))
        {
            if (bar.Button(Gate).Contains(cursor)) { TravelToDungeon(); return; }
            for (int i = 0; i < Gate; i++)
                if (bar.Button(i).Contains(cursor)) { Go(Stops[i], i); return; }
            if (bar.Button(4).Contains(cursor)) SetView(!Overview);
            return;
        }
        for (int i = 0; i < Stops.Length; i++)
            if (Sign(i, w, h, bar) is { } sign && sign.Contains(cursor))
            {
                Go(Stops[i], i);
                return;
            }
        var ray = _camera.ScreenPointToRay(cursor, new(w, h));
        var point = ray.Origin - ray.Direction * (ray.Origin.Z / ray.Direction.Z);
        for (int i = 0; i < Stops.Length; i++)
        {
            var delta = point - Center(Stops[i]);
            if (MathF.Abs(delta.X) < (i == Tower ? 1.2f : 2.1f) && delta.Y >= -.5f && delta.Y < (i == Gate ? 5 : 4))
            {
                Go(Stops[i], i);
                return;
            }
        }
        Go(Ground.WorldToCell(point), -1);
    }

    public override void Update()
    {
        if (Dungeon != null)
        {
            if (_return) LeaveDungeon();
            else if (Dungeon.Flow is { } flow && _instance == null)
            {
                var game = Dungeon.GetComponent<TwinArenas2D>()!;
                game.World = this;
                var player = game.Arena.Player!;
                if (_visited[Village])
                {
                    player.Maximum += 30;
                    player.Revive();
                }
                if (_visited[Shrine]) player.GetComponent<CombatMotor2D>()!.Speed += .8f;
                // The combat camera moves independently of the actors and room markers.
                // Put the local, runtime-created roots under a stationary owner for teardown.
                _instance = new GameObject("Dungeon");
                GameObject.Scene!.Add(_instance);
                Dungeon.GameObject.SetParent(_instance, true);
                game.Arena.GameObject.SetParent(_instance, true);
                foreach (var room in flow.Rooms) room.Local!.GameObject.SetParent(_instance, true);
            }
            return;
        }
        _hintTime -= Time.DeltaTime;
        ReadMap();
        var pos = Traveler.Transform.Position;
        bool span = (MathF.Abs(pos.X - 20.5f) < 2 || MathF.Abs(pos.X - 37.5f) < 2) &&
                    (MathF.Abs(pos.Y - 12.5f) < .5f || MathF.Abs(pos.Y - 25.5f) < .5f);
        if (span && !_onBridge && Traveler.HasPath) Notify(Notice.Bridge, 1.25f);
        _onBridge = span;
        Traveler.Speed = span ? 4 : _visited[Tower] ? 9 : 7;
        if (Traveler.HasPath) return;
        _destination.Enabled = false;
        if (_stop < 0 || Float3.Distance(pos, Center(Stops[_stop])) >= .15f) return;
        int stop = _stop;
        _stop = -1;
        if (stop == Gate) { EnterDungeon(); return; }
        _visited[stop] = true;
        Notify(stop == Village ? Notice.Village : stop == Tower ? Notice.Tower : Notice.Shrine);
        if (_stars != null)
        {
            _stars.Transform.Position = pos + new Float3(0, .75f, 0);
            _stars.Emit(24);
        }
    }

    private void Notify(Notice message, float seconds = 3)
    {
        _notice = message;
        _hintTime = seconds;
    }

    public override void LateUpdate()
    {
        if (Dungeon != null || _fox == null) return;
        var velocity = Traveler.Velocity;
        bool moving = Traveler.HasPath;
        _stride = moving ? (_stride + 12 * Time.DeltaTime) % 4 : 0;
        var frame = _poses![moving ? 1 + (int)_stride : 0];
        if (_fox.Sprite.ResWeak != frame) _fox.Sprite = frame;
        if (MathF.Abs(velocity.X) > .01f) _fox.FlipX = velocity.X < 0;
        float dx = _fox.FlipX ? (2 * frame.Pivot.X - 1) * frame.SizeInUnits.X : 0;
        _fox.Transform.LocalPosition = new(dx, _onBridge ? .52f : .38f, 0);
    }

    private void EnterDungeon()
    {
        _world.Enabled = _follow.Enabled = _camera.Enabled = false;
        var eye = new GameObject("Dungeon Camera");
        eye.Transform.Position = new(0, 0, -10);
        eye.AddComponent<Camera>().Target = _camera.Target;
        Dungeon = eye.AddComponent<BeaconKeep2D>();
        Dungeon.Preview = true;
        GameObject.Scene!.Add(eye);
    }

    internal void RequestReturn() => _return = true;

    private void LeaveDungeon()
    {
        Cleared |= Dungeon!.Flow?.State == LevelState2D.Completed;
        _return = false;
        _instance!.Enabled = false;
        Destroy(_instance);
        _instance = null;
        Dungeon = null;
        _stop = -1;
        Notify(Notice.Return);
        _world.Enabled = _camera.Enabled = true;
        SetView(false);
    }

    private readonly struct Bar(float width, float height)
    {
        internal readonly float Scale = MathF.Min(width / 520, height / 410);
        private Rect Box(float x, float y, float w, float h) => Rect.FromCenterAndSize(
            new(width * .5f + (x + w * .5f - 232) * Scale, (y + h * .5f) * Scale), new(w * Scale, h * Scale));
        internal Rect Panel => Box(0, 9, 464, 45);
        internal Rect Button(int i) => Box(8 + i * 91, 16, 84, 32);

    }

    private Rect? Sign(int i, float w, float h, Bar bar)
    {
        var center = Center(Stops[i]).XY;
        var anchor = BeaconArt.Project(_camera, center + new Float2(0, i == Gate ? 5.5f : 4.7f), w, h);
        float scale = Math.Min(bar.Scale, w / (Overview ? 516 : 330));
        float half = (Overview ? 49 : 64) * scale;
        if (anchor.X < 0 || anchor.X >= w || anchor.Y > h - 15 * scale || anchor.Y < 0) return null;
        anchor.X = Math.Clamp(anchor.X, half, w - half);
        anchor.Y = MathF.Max(anchor.Y - 13 * scale, bar.Panel.Max.Y + 17 * scale);
        return Rect.FromCenterAndSize(anchor, new(half * 2, 25 * scale));
    }

    private string SignText(int i) => i switch
    {
        Village => _visited[Village] ? _chinese ? "村庄 · 已补给" : "Supplied" : _chinese ? "村庄 · 补给" : "Supplies",
        Tower => _visited[Tower] ? _chinese ? "哨塔 · 已侦察" : "Scouted" : _chinese ? "哨塔 · 侦察" : "Scout",
        Shrine => _visited[Shrine] ? _chinese ? "遗迹 · 已祝福" : "Blessed" : _chinese ? "遗迹 · 祝福" : "Blessing",
        _ => Cleared ? _chinese ? "要塞 · 已攻克" : "Cleared" : _chinese ? "要塞 · 地牢" : "Dungeon"
    };

    private string Message() => _notice switch
    {
        Notice.Travel => _chinese ? "正在赶路    点击改道    右键停下" : "Click to redirect · Right click to stop",
        Notice.Blocked => _chinese ? "这里无法通行，试试道路或桥梁" : "Blocked terrain · Try a road or bridge",
        Notice.Bridge => _chinese ? "正在穿过木桥" : "Crossing the river",
        Notice.Village => _chinese ? "村庄补给    本次冒险中，地牢生命上限 +30" : "Supplied · +30 health in the dungeon",
        Notice.Tower => _chinese ? "侦察完成    大地图赶路速度提升" : "Scouted · Faster travel on the map",
        Notice.Shrine => _chinese ? "获得疾风祝福    地牢移动速度提升" : "Wind blessing · Run faster in the dungeon",
        Notice.Return => Cleared ? _chinese ? "要塞已攻克    可再次挑战" : "Keep cleared · Replay anytime" :
            _chinese ? "已返回城门    再次进入将从头开始" : "Back at the gate · Re-enter for a fresh run",
        _ => _chinese ? "左键点地面移动，点建筑或名称前往互动，右键停下" : "Click terrain to travel · Click a sign to visit · Right click to stop"
    };

    public override void OnGui(Paper paper)
    {
        if (Dungeon != null || _world == null || paper.Width <= 0 || paper.Height <= 0) return;
        if (_font is null)
        {
            _font = FontAsset.TryLoadSystemCjkFallback();
            _chinese = _font != null;
            _font ??= FontAsset.LoadDefault();
        }
        var bar = new Bar(paper.Width, paper.Height);
        var panel = bar.Panel;
        paper.Box("valley-panel").PositionType(PositionType.SelfDirected).Position(panel.Min.X, panel.Min.Y)
            .Size(panel.Size.X, panel.Size.Y).IsNotInteractable().Rounded(10 * bar.Scale).BackgroundColor(new(.025f, .05f, .1f, .95f));
        Label("village", Village, _chinese ? "村庄" : "Village");
        Label("tower", Tower, _chinese ? "哨塔" : "Tower");
        Label("shrine", Shrine, _chinese ? "遗迹" : "Shrine");
        Label("dungeon", Gate, Cleared ? _chinese ? "再战地牢" : "Replay" : _chinese ? "进入地牢" : "Dungeon");
        Label("view", 4, Overview ? _chinese ? "跟随" : "Follow" : _chinese ? "全图" : "Map");
        for (int i = 0; i < Stops.Length; i++)
        {
            if (Sign(i, paper.Width, paper.Height, bar) is not { } sign) continue;
            bool hover = sign.Contains(new Float2(Input.MousePosition.X, Input.MousePosition.Y));
            var tag = paper.Box(Signs[i]).PositionType(PositionType.SelfDirected).Position(sign.Min.X, sign.Min.Y)
                .Size(sign.Size.X, sign.Size.Y).IsNotInteractable().Rounded(6 * bar.Scale)
                .BackgroundColor(hover || i == _stop ? new(.05f, .36f, .48f, .98f) : new(.025f, .06f, .13f, .91f));
            tag.Text(SignText(i), _font.FontFile).FontSize(.51f * sign.Size.Y)
                .TextColor(i == Gate ? new(1, .79f, .32f, 1) : Color.White).Alignment(XEngine.PaperUI.TextAlignment.MiddleCenter);
        }
        BeaconArt.Hint(paper, _font, Message(), _hintTime);

        void Label(string key, int i, string title)
        {
            var r = bar.Button(i);
            bool hover = r.Contains(new Float2(Input.MousePosition.X, Input.MousePosition.Y));
            var box = paper.Box(key).PositionType(PositionType.SelfDirected).Position(r.Min.X, r.Min.Y)
                .Size(r.Size.X, r.Size.Y).IsNotInteractable().Rounded(6 * bar.Scale);
            box.BackgroundColor(i == Gate ? new(.98f, .7f, .29f, 1) : hover || i == _stop
                ? new(.12f, .48f, .62f, 1) : new(.09f, .22f, .34f, 1));
            box.Text(title, _font.FontFile).FontSize(16 * bar.Scale)
                .TextColor(i == Gate ? new(.05f, .07f, .11f, 1) : Color.White).Alignment(XEngine.PaperUI.TextAlignment.MiddleCenter);
        }
    }

    public override void OnDispose()
    {
        if (_instance is { IsDisposed: false }) Destroy(_instance);
        if (_world is { IsDisposed: false }) Destroy(_world);
        for (int i = _assets.Count - 1; i >= 0; i--) _assets[i].Dispose();
        base.OnDispose();
    }
}
