// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

/// <summary>Attach to a camera in an empty scene. Space swaps the pattern, hold I for an IK-driven tail.</summary>
[RequireComponent(typeof(Camera))]
[AddComponentMenu("Samples/Ribbon Fish 2D")]
public sealed class RibbonFish2D : MonoBehaviour
{
    private const int Width = 144, Height = 40;
    private Texture2D _atlas = null!;
    private Sprite _lagoon = null!, _ember = null!;
    private SpriteLibrary _library = null!;
    private AnimationClip _swim = null!;
    private SpriteResolver _look = null!;
    private BoneIK2D _tail = null!;
    private GameObject _fish = null!;
    private float _time;

    public override void Start()
    {
        var camera = GetComponent<Camera>()!;
        camera.ProjectionMode = Camera.ProjectionType.Orthographic;
        camera.OrthographicSize = 8;
        camera.ClearFlags = CameraClearFlags.SolidColor;
        camera.ClearColor = new Color(.012f, .025f, .07f, 1f);
        Transform.Position = new(0, 0, -10);
        Transform.Forward = Float3.UnitZ;
        _atlas = PaintAtlas();
        _lagoon = Region(0);
        _ember = Region(Width);
        _library = new SpriteLibrary();
        _library.Add("Scales", "Lagoon", _lagoon);
        _library.Add("Scales", "Ember", _ember);
        _fish = new GameObject("Ribbon Fish");
        var renderer = _fish.AddComponent<SpriteRenderer>();
        // The starter scene intentionally has no lighting setup.
        renderer.Material = SpriteRenderer.DefaultSpriteMaterial;
        renderer.Sprite = _lagoon;
        _look = _fish.AddComponent<SpriteResolver>();
        _look.Library = _library;
        _look.Category = "Scales";
        _look.Label = "Lagoon";
        var head = Joint(_fish, "Head", -3);
        var middle = Joint(head.GameObject, "Middle", 2);
        var fin = Joint(middle.GameObject, "Fin", 2);
        var skin = _fish.AddComponent<SpriteSkin>();
        skin.Bones = [head, middle, fin];
        if (!skin.GenerateMesh(36, 10) || !skin.BindAutomatic())
            throw new InvalidOperationException("Could not bind the fish mesh.");
        _swim = new AnimationClip { Name = "Swim", Duration = 1.6f, Wrap = AnimationWrapMode.Loop };
        _swim.Bones.Add(Bend("Head/Middle", 18));
        _swim.Bones.Add(Bend("Head/Middle/Fin", -40));
        var player = _fish.AddComponent<Animator2D>();
        player.FollowMotion = false;
        player.Clips = [_swim];
        _tail = _fish.AddComponent<BoneIK2D>();
        _tail.Chain = [middle, fin];
        GameObject.Scene!.Add(_fish);
    }

    private static Bone2D Joint(GameObject parent, string name, float x)
    {
        var obj = new GameObject(name);
        obj.SetParent(parent, false);
        obj.Transform.LocalPosition = new(x, 0, 0);
        var bone = obj.AddComponent<Bone2D>();
        bone.Length = 2;
        return bone;
    }

    private static AnimationClip.AnimBone Bend(string path, float degrees)
    {
        float half = degrees * MathF.PI / 360;
        float s = MathF.Sin(half), c = MathF.Cos(half);
        return new()
        {
            BoneName = path,
            RotX = new([new(0, 0)]), RotY = new([new(0, 0)]),
            RotZ = new([new(0, 0), new(.4f, s), new(.8f, 0), new(1.2f, -s), new(1.6f, 0)]),
            RotW = new([new(0, 1), new(.4f, c), new(.8f, 1), new(1.2f, c), new(1.6f, 1)])
        };
    }

    private Sprite Region(int x)
    {
        var sprite = new Sprite { Texture = _atlas, Rect = new(x, 0, Width, Height), PixelsPerUnit = 24 };
        sprite.BuildQuadGeometry();
        return sprite;
    }

    private static Texture2D PaintAtlas()
    {
        var data = new byte[2 * Width * Height * 4];
        for (int y = 0; y < Height; ++y)
        for (int x = 0; x < Width; ++x)
        {
            float dy = y - 19.5f;
            float half = x < 108 ? 17 * MathF.Sqrt(MathF.Max(0, 1 - MathF.Pow((x - 54) / 53f, 2)))
                                 : 4 + .46f * (x - 108);
            if (MathF.Abs(dy) > MathF.Max(x > 96 ? 4 : 0, half) || x + 1 > Width - 15 + MathF.Abs(dy)) continue;
            bool eye = (x - 23) * (x - 23) + (y - 24) * (y - 24) <= 16;
            bool stripe = (x + (int)MathF.Abs(dy * .6f)) % 21 < 4 && x > 32;
            bool bright = stripe || dy > half - 2 || (x == 22 && y == 25);
            for (int i = 0; i < 2; ++i)
            {
                int index = (y * 2 * Width + x + i * Width) * 4;
                int rgb = bright ? 0xfff2bc : eye ? 0x081329 : i == 0 ? 0x14cbb5 : 0xfe6245;
                data[index] = (byte)(rgb >> 16);
                data[index + 1] = (byte)(rgb >> 8);
                data[index + 2] = (byte)rgb;
                data[index + 3] = 255;
            }
        }
        return Texture2D.FromRgbaPixels(data, Width * 2, Height, srgbSampling: true);
    }

    public void Swap() => _look.Label = _look.Label == "Lagoon" ? "Ember" : "Lagoon";

    public override void Update()
    {
        _time += Time.DeltaTime;
        if (Input.GetKeyDown(KeyCode.Space)) Swap();
    }

    public override void LateUpdate()
    {
        if (Input.GetKey(KeyCode.I)) _tail.Solve(new Float2(2.4f, 1.25f * MathF.Sin(3 * _time)));
    }

    public override void OnDispose()
    {
        if (_fish is { IsDisposed: false }) Destroy(_fish);
        _swim?.Dispose();
        _library?.Dispose();
        _lagoon?.Dispose();
        _ember?.Dispose();
        _atlas?.Dispose();
        base.OnDispose();
    }
}
