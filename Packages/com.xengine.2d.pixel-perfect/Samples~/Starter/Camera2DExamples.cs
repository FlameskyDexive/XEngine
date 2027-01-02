// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

/// <summary>Attach to the camera in an empty scene with the 2D Feature installed.</summary>
[AddComponentMenu("Samples/Camera 2D Examples")]
[RequireComponent(typeof(Camera))]
public sealed class Camera2DExamples : MonoBehaviour
{
    public enum Level { Platformer, TopDown }
    public Level Example;
    private Camera _camera = null!;
    private CameraFollow2D _follow = null!;
    private GameObject _hero = null!, _platform = null!;
    private Sprite _sprite = null!;
    private Texture2D _texture = null!;
    private NavMeshAgent2D? _agent;
    private GameObject? _room;
    private float _time, _jump, _walk;

    public override void Start()
    {
        _camera = GetComponent<Camera>()!;
        _camera.ProjectionMode = Camera.ProjectionType.Orthographic;
        _camera.OrthographicSize = 10;
        Transform.Position = new(0, 0, -10);
        Transform.Forward = Float3.UnitZ;
        _texture = Texture2D.FromRgbaPixels([255, 255, 255, 255], 1, 1);
        _sprite = Sprite.Create(_texture, new SpriteRect(0, 0, 1, 1), new Float2(.5f, 0), 1);
        _hero = Block("Player", .5f, .5f, .7f, 1.25f, new Color(1f, .65f, .12f));
        _follow = GetComponent<CameraFollow2D>() ?? GameObject.AddComponent<CameraFollow2D>();
        _follow.Follow = _hero;
        _follow.BoundsSource = null;
        _follow.UseLimits = false;
        if (Example == Level.Platformer) Platformer();
        else TopDown();
        _follow.ResetSmoothing();
    }

    private GameObject Block(string name, float x, float y, float w, float h, Color color, int order = 0, GameObject? parent = null)
    {
        var go = new GameObject(name);
        go.Transform.Position = new(x, y, 0);
        go.Transform.LocalScale = new(w, h, 1);
        var renderer = go.AddComponent<SpriteRenderer>();
        renderer.Sprite = _sprite;
        renderer.Color = color;
        renderer.SortingOrder = order;
        if (parent is not null) go.SetParent(parent, false);
        else GameObject.Scene!.Add(go);
        return go;
    }

    private void Platformer()
    {
        _follow.UsePlatformerPreset();
        _follow.UseLimits = true;
        _follow.LimitMin = new(-24, -4);
        _follow.LimitMax = new(24, 6);
        var pixel = GetComponent<PixelPerfectCamera>() ?? GameObject.AddComponent<PixelPerfectCamera>();
        pixel.AssetsPPU = 18;
        pixel.RefResolutionX = 320;
        pixel.RefResolutionY = 180;
        pixel.CropFrame = true;
        _platform = Block("Ferry", 0, -.5f, 4, .5f, new Color(.16f, .73f, .68f), -1);
        Block("Lake", 0, -4, 48, 2, new Color(.06f, .25f, .47f), -3);
        Block("Sky", 0, -4, 48, 10, new Color(.56f, .84f, .91f), -6);
        var skyline = new GameObject("Distant shore");
        var parallax = skyline.AddComponent<Parallax2D>();
        parallax.Camera = GameObject;
        parallax.ScrollScale = new(.35f, 0);
        parallax.RepeatSize = new(6, 0);
        for (int i = -3; i <= 3; i++)
        {
            Block("Tower", i * 6, -3, 2, 5, new Color(.22f, .52f, .57f), -5, skyline);
            Block("House", i * 6 + 2, -3, 2, 3, new Color(.29f, .61f, .65f), -4, skyline);
        }
        GameObject.Scene!.Add(skyline);
        _hero.Transform.Position = default;
    }

    private void TopDown()
    {
        _follow.UseTopDownPreset();
        _camera.TransparencySort = Camera.TransparencySortMode.CustomAxis;
        _camera.TransparencySortAxis = Float3.UnitY;
        _room = new GameObject("Forest floor");
        var map = _room.AddComponent<Tilemap>();
        // Navigation and camera bounds only. The single floor sprite supplies the ground.
        map.Enabled = false;
        for (int y = -12; y < 12; y++)
        for (int x = -18; x < 18; x++)
        {
            if ((x == 3 || x == -6) && y % 4 == 1)
                Block("Tree", x + .5f, y + .5f, 2.2f, 3, new Color(.05f, .32f, .22f));
            else map.SetCell(x, y, 1);
        }
        GameObject.Scene!.Add(_room);
        Block("Grass", 0, -12, 36, 24, new Color(.46f, .71f, .44f), -2);
        Block("Small room", 0, -3, 8, 6, new Color(.58f, .78f, .52f), -1);
        _agent = _hero.AddComponent<NavMeshAgent2D>();
        _agent.Grid = map;
        _agent.Speed = 7;
        _agent.AllowDiagonal = true;
        _follow.BoundsSource = _room;
        _follow.LimitMin = new(-4, -3);
        _follow.LimitMax = new(4, 3);
    }

    public override void Update()
    {
        if (_agent is not null)
        {
            if (Input.GetKeyDown(KeyCode.R))
            {
                _follow.UseLimits = !_follow.UseLimits;
                _follow.BoundsSource = _follow.UseLimits ? null : _room;
                _agent.ResetPath();
                _hero.Transform.Position = new(.5f, .5f, 0);
                _follow.ResetSmoothing();
            }
            if (Input.GetMouseButtonDown(0))
            {
                var mouse = Input.MousePosition;
                var ray = _camera.ScreenPointToRay(new(mouse.X, mouse.Y), new(Screen.Width, Screen.Height));
                Float3 hit = ray.Origin - ray.Direction * (ray.Origin.Z / ray.Direction.Z);
                if (!_follow.UseLimits || (MathF.Abs(hit.X) < 4 && MathF.Abs(hit.Y) < 3))
                    _agent.SetDestination(hit);
            }
            return;
        }

        float dt = Time.DeltaTime;
        if (Input.GetKeyDown(KeyCode.Space)) _jump = .4f;
        _jump = MathF.Max(0, _jump - dt);
        if (!Input.GetKey(KeyCode.S)) _time += dt;
        bool cut = Input.GetKeyDown(KeyCode.T);
        if (cut) _walk = _walk > 0 ? -13 : 13;
        float direction = (Input.GetKey(KeyCode.D) ? 1 : 0) - (Input.GetKey(KeyCode.A) ? 1 : 0);
        _walk = Math.Clamp(_walk + direction * dt * (Input.GetKey(KeyCode.S) ? .1f : 5), -14, 14);
        float x = _walk + 6 * MathF.Sin(_time * .65f);
        _platform.Transform.Position = new(x, -.5f, 0);
        _hero.Transform.Position = new(x, .9f * MathF.Sin(_jump * MathF.PI / .4f), 0);
        if (cut) _follow.ResetSmoothing();
    }

    public override void OnDispose()
    {
        _sprite?.Dispose();
        _texture?.Dispose();
        base.OnDispose();
    }
}
