// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

internal static class SkinChecks
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    public static void Run(Action<string, Action> measure)
    {
        using var library = new SpriteLibrary();
        Guid spriteId = Guid.NewGuid();
        library.Add("Hat", "Blue", new AssetRef<Sprite>(spriteId));
        library.Add("Hat", "Old", "old-identifier");
        var context = new DependencySerializationContext();
        var data = Serializer.Serialize(typeof(SpriteLibrary), library, context);
        using var copy = Serializer.Deserialize<SpriteLibrary>(data)!;
        Check(context.GuidsOnly.Contains(spriteId) && copy.TryResolve("Hat", "Blue", out var costume) &&
              costume.AssetID == spriteId && copy.Get("Hat", "Old") == "old-identifier", "library dependencies");
        Scene.Unload();
        var scene = new Scene();
        Scene.Load(scene);
        var actor = new GameObject("Rig");
        var upper = new GameObject("Arm");
        var tip = new GameObject("Hand");
        upper.SetParent(actor, false);
        tip.SetParent(upper, false);
        tip.Transform.LocalPosition = new(1, 0, 0);
        var a = upper.AddComponent<Bone2D>();
        var b = tip.AddComponent<Bone2D>();
        var renderer = actor.AddComponent<SpriteRenderer>();
        using var sprite = new Sprite { Rect = new(0, 0, 200, 50), Pivot = new(0, .5f) };
        renderer.Sprite = sprite;
        var skin = actor.AddComponent<SpriteSkin>();
        skin.Bones = [a, b];
        var animator = actor.AddComponent<Animator2D>();
        scene.Add(actor);
        actor.Transform.Position = new(7, -4, 0);
        actor.Transform.LocalEulerAngles = new(0, 0, 45);
        actor.Transform.LocalScale = new(-2, 3, 1);
        Check(skin.GenerateMesh(16, 8) && skin.BindAutomatic(), "generate and bind");
        Check(skin.Vertices.Length == 153 && skin.Triangles.Length == 768, "grid");
        var result = new Float3[153];
        skin.Deform(result);
        for (int i = 0; i < result.Length; ++i)
        {
            Check(Float3.Length(result[i] - skin.Vertices[i]) < .0001f, "relative bind position");
            Check(MathF.Abs(skin.GetWeight(i, 0) + skin.GetWeight(i, 1) - 1) < .0001f, "normalized");
        }
        const int end = 84;
        Check(skin.GetWeight(end, 1) > .9f && skin.SetWeight(end, 1, 1), "closest segment");
        b.Transform.LocalEulerAngles = new(0, 0, 90);
        skin.Deform(result);
        Check(Float3.Length(result[end] - new Float3(1, 1, 0)) < .001f, $"rotate endpoint: {result[end]}");
        Check(skin.SetWeight(end, 0, .25f) && MathF.Abs(skin.GetWeight(end, 1) - .75f) < .0001f, "brush");
        Check(skin.RestoreBindPose(), "restore pose");
        actor.Transform.LocalPosition = Float3.Zero;
        actor.Transform.LocalEulerAngles = Float3.Zero;
        actor.Transform.LocalScale = Float3.One;
        var ik = actor.AddComponent<BoneIK2D>();
        ik.Chain = [a, b];
        foreach (var mode in new[] { BoneIKMethod2D.TwoBone, BoneIKMethod2D.CCD, BoneIKMethod2D.FABRIK })
        {
            skin.RestoreBindPose();
            ik.Method = mode;
            ik.Solve(new(1, 1));
            var point = b.Transform.TransformPoint(new(1, 0, 0));
            Check(Float3.Length(point - new Float3(1, 1, 0)) < .01f, $"{mode}: {point}");
        }
        skin.RestoreBindPose();
        using var clip = new AnimationClip { Name = "Lift", Duration = 1, Wrap = AnimationWrapMode.Loop };
        clip.Bones.Add(new() { BoneName = "Arm/Hand", PosY = new XEngine.Runtime.AnimationCurve([new(0, 0), new(1, 1)]) });
        Check(animator.Play(clip), "bone-only clip");
        animator.Advance(.5f);
        Check(MathF.Abs(tip.Transform.LocalPosition.Y - .5f) < .001f && tip.Transform.LocalPosition.X == 1, "continuous sample and untouched axis");
        animator.SeekSeconds(.9f);
        Check(tip.Transform.LocalPosition.Y > .8f, "seek");
        measure("Animator2D bone + 153-vertex skin + bounds", () =>
        {
            animator.Advance(1f / 60);
            _ = renderer.WorldBounds;
        });
        animator.Stop();
        using var other = new Sprite { Rect = new(300, 50, 200, 50), Pivot = new(0, .5f) };
        using var mixed = new AnimationClip { Name = "Mixed", Duration = 1 };
        mixed.Bones.Add(clip.Bones[0]);
        mixed.SpriteTracks.Add(new() { Keys = [new(0, sprite), new(.5f, other)] });
        Check(animator.Play(mixed), "mixed clip");
        animator.Advance(.25f);
        Check(tip.Transform.LocalPosition.Y > 0 && ReferenceEquals(renderer.Sprite.ResWeak, sprite), "continuous inside frame");
        animator.Advance(.25f);
        Check(MathF.Abs(tip.Transform.LocalPosition.Y - .5f) < .001f && ReferenceEquals(renderer.Sprite.ResWeak, other), "mixed switch");
        animator.Stop();
        renderer.Sprite = default;
        var id = skin.Identifier;
        var boneId = b.Identifier;
        var snapshot = Serializer.Serialize(scene);
        Scene.Unload();
        var restored = Serializer.Deserialize<Scene>(snapshot)!;
        Scene.Load(restored);
        var loaded = restored.FindObjectByIdentifier<SpriteSkin>(id)!;
        Check(ReferenceEquals(loaded.Bones[1], restored.FindObjectByIdentifier<Bone2D>(boneId)) && loaded.RestoreBindPose(), "bone references after load");
        Check(loaded.Triangles.Length == 768 && loaded.GetWeight(end, 1) == .75f, "loaded mesh and weights");
        loaded.Deform(result);
        Check(Float3.Length(result[end] - new Float3(2, 0, 0)) < .001f, "restored bind matrix");
        var imported = new Sprite { Rect = new(120, 80, 12, 24), Pivot = new(.25f, .75f) };
        imported.BuildQuadGeometry(256, 256);
        loaded.GetComponent<SpriteRenderer>()!.Sprite = imported;
        Check(loaded.GenerateMesh(0, 0) && loaded.UV.Length == 4 && Float2.Length(loaded.UV[2] - Float2.One) < .001f, "imported subrect");
        var extra = new Bone2D[5];
        for (int i = 0; i < extra.Length; ++i)
        {
            var node = new GameObject($"Joint {i}");
            node.SetParent(loaded.GameObject, false);
            node.Transform.LocalPosition = new(0, i, 0);
            extra[i] = node.AddComponent<Bone2D>();
        }
        loaded.Bones = extra;
        Check(loaded.BindAutomatic() && loaded.GetWeight(0, 4) == 0 && loaded.SetWeight(0, 4, .3f), "four strongest influences");
        float sum = 0;
        for (int i = 0; i < 5; i++) sum += loaded.GetWeight(0, i);
        Check(MathF.Abs(sum - 1f) < .001f && loaded.GetWeight(0, 3) == 0, "brush replaces weakest and normalizes");
        imported.Dispose();
        Console.WriteLine("PASS library, mixed clip, imported mesh, grid, normalized weights, bind, three IK methods, animation, scene roundtrip");
    }
}
