// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Runtime;
using XEngine.Runtime.ParticleSystem;
using XEngine.Runtime.ParticleSystem.Modules;
using XEngine.Runtime.Resources;
using XEngine.Vector;

/// <summary>Attach to a camera in an empty Renderer2D scene. Generates all art and motion at runtime.</summary>
[RequireComponent(typeof(Camera))]
[AddComponentMenu("Samples/Battle Effects 2D")]
public sealed class BattleEffects2D : MonoBehaviour
{
    private readonly List<IDisposable> _assets = new();
    private GameObject _root = null!;
    private Animator2D _animator = null!;
    private EffectRibbon2D _bolt = null!;

    public override void Start()
    {
        var camera = GetComponent<Camera>()!;
        camera.ProjectionMode = Camera.ProjectionType.Orthographic;
        camera.OrthographicSize = 6;
        camera.ClearFlags = CameraClearFlags.SolidColor;
        camera.ClearColor = new(.018f, .035f, .09f, 1);
        Transform.Position = new(0, 0, -10);
        Transform.Forward = Float3.UnitZ;

        _root = new GameObject("Arc sentinel");
        var city = Child(_root, "Night skyline", 0, 0).AddComponent<SpriteRenderer>();
        city.Sprite = PaintSkyline();
        city.Material = SpriteRenderer.DefaultSpriteMaterial;
        city.SortingOrder = -2;
        var sky = _root.AddComponent<Light2D>();
        sky.LightType = Light2DType.Global;
        sky.Color = new(.22f, .34f, .55f, 1);
        var ground = Child(_root, "Platform", 0, -2.1f);
        ground.AddComponent<BoxCollider2D>().Size = new(12, .4f);
        var line = ground.AddComponent<EffectRibbon2D>();
        line.Mode = RibbonMode2D.Path;
        line.Points = [new(-6, 0), new(6, 0)];
        line.Width = new(.4f, .4f);
        line.StartColor = line.EndColor = new(.06f, .18f, .29f, 1);
        line.SortingOrder = -1;

        var actor = Child(_root, "Sentinel", -1.35f, -.5f);
        actor.AddComponent<SpriteRenderer>().Sprite = PaintSentinel();
        var arm = Child(actor, "Wrist", .62f, .05f);
        var bone = arm.AddComponent<Bone2D>();
        bone.Length = 2.25f;
        var tip = Child(arm, "Plasma", bone.Length, 0);
        var lamp = tip.AddComponent<Light2D>();
        lamp.Color = new(.34f, .92f, 1, 1);
        lamp.Intensity = 1.8f;
        lamp.OuterRadius = 5;
        var blade = Child(arm, "Edge", 0, 0).AddComponent<EffectRibbon2D>();
        blade.Mode = RibbonMode2D.Path;
        blade.Points = [new(-.23f, 0), new(.18f, 0), new(bone.Length, 0)];
        blade.Width = new(.16f, .045f);
        blade.EndColor = new(.38f, 1, 1, 1);
        blade.SortingOrder = 3;
        var slash = arm.AddComponent<EffectRibbon2D>();
        slash.Mode = RibbonMode2D.Slash;
        slash.EndSocket = tip;
        slash.EndOffset = Float2.Zero;
        slash.Lifetime = .17f;
        slash.StartColor = new(.07f, .85f, 1, .72f);
        slash.EndColor = new(.14f, .32f, 1, 0);
        slash.SortingOrder = 2;
        var sparks = actor.AddComponent<ParticleSystemComponent>();
        sparks.EmissionBone = bone;
        sparks.BoneOffset = new(bone.Length, 0);
        sparks.SimulationSpace = SimulationSpace.World;
        sparks.RandomSeed = 123;
        sparks.MaxParticles = 128;
        sparks.Emission.RateOverDistance = new(6);
        sparks.Emission.Shape = EmissionShape.Circle;
        sparks.Emission.ShapeUsesZAxis = true;
        sparks.Emission.Radius = 0;
        sparks.Initial.GravityModifier = 1;
        sparks.Initial.StartSize = new(.19f);
        sparks.Initial.StartSpeed = new(2.5f);
        sparks.Initial.StartLifetime = new(1.25f);
        sparks.Collision.Enabled = true;
        sparks.Collision.Mode = CollisionMode.World2D;
        sparks.Collision.Bounce = .65f;
        sparks.Collision.Dampen = .25f;
        sparks.Collision.ParticleRadius = .045f;
        sparks.SortingOrder = 4;
        sparks.UV.Enabled = true;
        sparks.UV.Mode = UVAnimationMode.Sprites;
        sparks.UV.Sprites = SparkFrames();
        sparks.UV.Loop = false;
        sparks.UV.FramesPerSecond = 3;

        var swing = Keep(new AnimationClip { Name = "Sweep", Duration = 1.6f, Wrap = AnimationWrapMode.Loop });
        swing.Bones.Add(new()
        {
            BoneName = "Wrist",
            RotX = new([new(0, 0)]), RotY = new([new(0, 0)]),
            RotZ = new([new(0, .707107f), new(.35f, .866025f), new(.78f, -.258819f), new(1, -.258819f), new(1.6f, .707107f)]),
            RotW = new([new(0, .707107f), new(.35f, .5f), new(.78f, .965926f), new(1, .965926f), new(1.6f, .707107f)])
        });
        _animator = actor.AddComponent<Animator2D>();
        _animator.FollowMotion = false;
        _animator.Clips = [swing];
        var target = Child(_root, "Target", 2.7f, -.15f);
        var shield = target.AddComponent<EffectRibbon2D>();
        shield.Mode = RibbonMode2D.Path;
        shield.Points = [new(-.54f, 0), new(0, .72f), new(.54f, 0), new(0, -.72f), new(-.54f, 0)];
        shield.Width = new(.05f, .05f);
        shield.StartColor = shield.EndColor = new(1, .27f, .18f, 1);
        var core = Child(target, "Core", 0, 0).AddComponent<EffectRibbon2D>();
        core.Mode = RibbonMode2D.Path;
        core.Points = [new(-.18f, 0), new(0, .24f), new(.18f, 0), new(0, -.24f), new(-.18f, 0)];
        core.Width = new(.115f, .115f);
        core.StartColor = core.EndColor = new(1, .67f, .24f, 1);
        _bolt = tip.AddComponent<EffectRibbon2D>();
        _bolt.Mode = RibbonMode2D.Lightning;
        _bolt.EndSocket = target;
        _bolt.EndOffset = Float2.Zero;
        _bolt.Width = new(.045f, .018f);
        _bolt.EndColor = new(.48f, 1, 1, 1);
        _bolt.Jitter = .09f;
        _bolt.Samples = 15;
        _bolt.SortingOrder = 5;
        GameObject.Scene!.Add(_root);
    }

    public override void LateUpdate()
    {
        _bolt.Emitting = _animator.Position is >= .58f and < .8f;
    }

    private static GameObject Child(GameObject parent, string name, float x, float y)
    {
        var obj = new GameObject(name);
        obj.SetParent(parent, false);
        obj.Transform.LocalPosition = new(x, y, 0);
        return obj;
    }

    private T Keep<T>(T asset) where T : IDisposable
    {
        _assets.Add(asset);
        return asset;
    }

    private Sprite PaintSkyline()
    {
        const int w = 300, h = 150;
        var data = new byte[w * h * 4];
        for (int y = 0; y < h; ++y)
        for (int x = 0; x < w; ++x)
        {
            int i = (y * w + x) * 4;
            int hash = (x * 139 + y * 37 + x * y * 3) % 953;
            int rgb = 0x10162f + ((h - y) / 8) * 0x000103;
            int moon = (x - 206) * (x - 206) + (y - 113) * (y - 113);
            if (moon < 324) rgb = y % 4 == 0 && y < 110 ? 0x663859 : 0xff9c61 + (y - 95) * 0x0201;
            else if (hash < 5) rgb = 0x8295bb;
            int tower = x / 11;
            if (y < 40 + tower * 13 % 31)
                rgb = x % 11 < 8 && x % 3 == 0 && y % 4 < 2 ? 0x374675 : 0x242e53;
            if (y < 29 + (x / 17) * 23 % 22)
                rgb = x % 17 < 14 && x % 4 < 2 && y % 5 == 0 ? 0x28506c : 0x111d36;
            if (y < 18) rgb = y == 17 || y == 15 && x % 16 < 10 ? 0x358aae : 0x090f21;
            if (y == 28) rgb = 0x3fcfdd;
            data[i] = (byte)(rgb >> 16);
            data[i + 1] = (byte)(rgb >> 8);
            data[i + 2] = (byte)rgb;
            data[i + 3] = 255;
        }
        var tex = Keep(Texture2D.FromRgbaPixels(data, w, h, srgbSampling: true));
        tex.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
        var sprite = Keep(new Sprite { Texture = tex, Rect = new(0, 0, w, h), PixelsPerUnit = 25 });
        sprite.BuildQuadGeometry();
        return sprite;
    }

    private Sprite PaintSentinel()
    {
        const int n = 48;
        var albedo = new byte[n * n * 4];
        var normal = new byte[albedo.Length];
        var emission = new byte[albedo.Length];
        var mask = new byte[albedo.Length];
        for (int y = 0; y < n; ++y)
        for (int x = 0; x < n; ++x)
        {
            float u = (x - 23.5f) / 19, v = (y - 23.5f) / 22;
            float d = u * u + v * v;
            if (d > 1) continue;
            int i = (x + n * y) * 4;
            bool visor = x >= 17 && Math.Abs(y - 28) < 5;
            bool rim = d > .84f;
            albedo[i] = (byte)(visor ? 9 : rim ? 53 : 159);
            albedo[i + 1] = (byte)(visor ? 13 : rim ? 90 : 208);
            albedo[i + 2] = (byte)(visor ? 31 : rim ? 124 : 238);
            normal[i] = (byte)(128 + 127 * u);
            normal[i + 1] = (byte)(128 + 127 * v);
            normal[i + 2] = (byte)(128 + 127 * MathF.Sqrt(1 - d));
            if (visor && (x is 24 or 25 or 34 or 35) && Math.Abs(y - 28) <= 2)
            {
                emission[i] = 255;
                emission[i + 1] = 132;
                emission[i + 2] = 24;
            }
            mask[i] = mask[i + 2] = (byte)(visor ? 0 : 255);
            mask[i + 1] = (byte)(visor ? 255 : 0);
            albedo[i + 3] = normal[i + 3] = emission[i + 3] = mask[i + 3] = 255;
        }
        Texture2D Map(byte[] rgba, bool srgb = false)
        {
            var texture = Keep(Texture2D.FromRgbaPixels(rgba, n, n, srgbSampling: srgb));
            texture.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
            return texture;
        }
        var sprite = Keep(new Sprite { Texture = Map(albedo, true), Rect = new(0, 0, n, n), PixelsPerUnit = 20 });
        sprite.SecondaryTextures["_NormalMap"] = Map(normal);
        sprite.SecondaryTextures["_EmissionMap"] = Map(emission, true);
        sprite.SecondaryTextures["_MaskMap"] = Map(mask);
        sprite.BuildQuadGeometry();
        return sprite;
    }

    private AssetRef<Sprite>[] SparkFrames()
    {
        const int n = 9;
        var data = new byte[4 * n * n * 4];
        for (int f = 0; f < 4; ++f)
        for (int y = 0; y < n; ++y)
        for (int x = 0; x < n; ++x)
        {
            int dx = Math.Abs(x - 4), dy = Math.Abs(y - 4);
            if (dx + dy > 4 - f || dx * dy > 1) continue;
            int i = (x + n * (f + y * 4)) * 4;
            data[i] = 255;
            data[i + 1] = (byte)(244 - f * 48);
            data[i + 2] = (byte)(156 - f * 47);
            data[i + 3] = (byte)(255 - f * 58);
        }
        var texture = Keep(Texture2D.FromRgbaPixels(data, n * 4, n, srgbSampling: true));
        var sprites = new AssetRef<Sprite>[4];
        for (int i = 0; i < sprites.Length; ++i)
            sprites[i] = Keep(new Sprite { Texture = texture, Rect = new(i * n, 0, n, n) });
        return sprites;
    }

    public override void OnDispose()
    {
        if (_root is { IsDisposed: false }) Destroy(_root);
        for (int i = _assets.Count - 1; i >= 0; --i) _assets[i].Dispose();
        _assets.Clear();
        base.OnDispose();
    }
}
