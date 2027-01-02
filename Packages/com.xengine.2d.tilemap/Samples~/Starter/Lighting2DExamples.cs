// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Tilemaps;
using XEngine.Vector;

/// <summary>Attach to an orthographic camera in a project using Renderer2D. No external artwork.</summary>
[RequireComponent(typeof(Camera))]
[AddComponentMenu("Samples/Lighting 2D Examples")]
public sealed class Lighting2DExamples : MonoBehaviour
{
    public enum Level { Dungeon, Cavern }
    public Level Example;
    private Sprite _sprite = null!;
    private Texture2D _texture = null!;
    private TileSet? _set;
    private Tilemap? _map;
    private GameObject _hero = null!;
    private GameObject? _wheel;
    private Light2D _torch = null!;
    private float _time, _angle;
    private bool _open;

    public override void Start()
    {
        var camera = GetComponent<Camera>()!;
        camera.ProjectionMode = Camera.ProjectionType.Orthographic;
        camera.OrthographicSize = 10;
        Transform.Position = new(0, 0, -10);
        Transform.Forward = Float3.UnitZ;
        _texture = Texture2D.FromRgbaPixels([255, 255, 255, 255], 1, 1);
        _sprite = Sprite.CreateFullTexture(_texture, 1);
        Lamp("Moonlight", 0, 0, new Color(.14f, .18f, .3f), 1).LightType = Light2DType.Global;
        var floor = Block("Slate", 0, 0, 128, 128, new Color(.53f, .59f, .64f), -5);
        _hero = Block("Keeper", -2.5f, .5f, .5f, .65f, new Color(1f, .76f, .3f), 12);
        _torch = Lamp("Lantern", -2.5f, .5f, new Color(1f, .64f, .23f), 7);
        if (Example == Level.Dungeon) Dungeon();
        else
        {
            floor.GetComponent<SpriteRenderer>()!.RenderingLayers = RenderingLayerMask.FromIndex(1);
            Cavern();
        }
        var follow = GetComponent<CameraFollow2D>() ?? GameObject.AddComponent<CameraFollow2D>();
        follow.Follow = _hero;
        follow.UseLimits = false;
        follow.ResetSmoothing();
    }

    private GameObject Block(string name, float x, float y, float w, float h, Color color, int order)
    {
        var obj = new GameObject(name);
        obj.Transform.Position = new(x, y, 0);
        obj.Transform.LocalScale = new(w, h, 1);
        var renderer = obj.AddComponent<SpriteRenderer>();
        renderer.Color = color;
        renderer.SortingOrder = order;
        renderer.Sprite = _sprite;
        GameObject.Scene!.Add(obj);
        return obj;
    }

    private Light2D Lamp(string name, float x, float y, Color color, float radius)
    {
        var obj = new GameObject(name);
        obj.Transform.Position = new(x, y, 0);
        var light = obj.AddComponent<Light2D>();
        light.InnerRadius = radius * .25f;
        light.OuterRadius = radius;
        light.CastShadows = true;
        light.ShadowIntensity = 1;
        light.Color = color;
        GameObject.Scene!.Add(obj);
        return light;
    }

    private void Dungeon()
    {
        _set = new TileSet { Tiles = [new() { Index = 0, Occlusion = TileOcclusion.FullCell }] };
        var walls = new GameObject("128 x 128 dungeon");
        _map = walls.AddComponent<Tilemap>();
        _map.TileSet = _set;
        walls.AddComponent<TilemapRenderer>();
        walls.AddComponent<TilemapShadowCaster2D>();
        _map.FillRect(-64, -64, 63, -64, ~0);
        _map.FillRect(-64, 63, 63, 63, ~0);
        _map.FillRect(-64, -63, -64, 62, ~0);
        _map.FillRect(63, -63, 63, 62, ~0);
        for (int i = -4; i < 4; i++)
        {
            int x = i * 12;
            _map.FillRect(x, -5, x, 5, ~0);
            if (i != 0) _map.SetCell(x, 0, 0);
            for (int y = -3; y <= 3; y += 6)
            {
                Lamp("Sconce", x + 3.5f, y, new Color(.22f, .73f, .95f), 5);
                Block("Crystal", x + 3.5f, y, .3f, .4f, new Color(.6f, 1f, 1f), 2);
            }
        }
        GameObject.Scene!.Add(walls);
    }

    private void Cavern()
    {
        _torch.LightType = Light2DType.Spot;
        _torch.RenderingLayers = RenderingLayerMask.Default;
        _torch.OuterRadius = 12;
        _torch.InnerRadius = 5;
        var pixels = GetComponent<PixelPerfectCamera>() ?? GameObject.AddComponent<PixelPerfectCamera>();
        pixels.AssetsPPU = 18;
        pixels.RefResolutionX = 320;
        pixels.RefResolutionY = 180;
        pixels.CropFrame = true;
        for (int i = -4; i <= 4; i++)
        {
            Block("Stone", i * 4, 0, 3.96f, 6, new Color(.62f, .54f, .49f), -3);
            var ledge = Block("Slope", i * 4, -2.2f, 3, .75f, new Color(.35f, .3f, .28f), 4);
            ledge.Transform.Rotation = Quaternion.FromEuler(0, 0, (i & 1) == 0 ? 14 : -14);
            ledge.AddComponent<BoxCollider2D>();
            ledge.AddComponent<ShadowCaster2D>().Shape = ShadowShape2D.Collider;
        }
        _wheel = Block("Rotating shutter", 1, .5f, .38f, 3.2f, new Color(.2f, .35f, .42f), 5);
        _wheel.AddComponent<ShadowCaster2D>();
        Lamp("Blue crystal", 5, -1, new Color(.13f, .34f, .86f), 4);
    }

    public override void Update()
    {
        float dt = Math.Min(.05f, Time.DeltaTime);
        _time += dt;
        float dx = (Input.GetKey(KeyCode.D) ? 1 : 0) - (Input.GetKey(KeyCode.A) ? 1 : 0);
        float dy = (Input.GetKey(KeyCode.W) ? 1 : 0) - (Input.GetKey(KeyCode.S) ? 1 : 0);
        var p = _hero.Transform.Position;
        if (_map is not null)
        {
            if (Input.GetKeyDown(KeyCode.Space) && !(MathF.Floor(p.X) == 0 && MathF.Floor(p.Y) == 0))
            {
                _open = !_open;
                _map.SetCell(0, 0, _open ? 0 : ~0);
            }
            float x = p.X + dx * dt * 4, y = p.Y + dy * dt * 4;
            if (!_map.HasTile((int)MathF.Floor(x), (int)MathF.Floor(p.Y))) p.X = x;
            if (!_map.HasTile((int)MathF.Floor(p.X), (int)MathF.Floor(y))) p.Y = y;
        }
        else
        {
            p.X = Math.Clamp(p.X + dx * dt * 4, -15, 15);
            _angle = Math.Clamp(_angle + dy * dt * 90, -75, 75);
            _torch.Transform.Rotation = Quaternion.FromEuler(0, 0, _angle);
            _wheel!.Transform.Rotation = Quaternion.FromEuler(0, 0, _time * 57);
        }
        _hero.Transform.Position = _torch.Transform.Position = p;
    }

    public override void OnDispose()
    {
        _set?.Dispose();
        _sprite?.Dispose();
        _texture?.Dispose();
        base.OnDispose();
    }
}
