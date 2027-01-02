// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>2D CCD and FABRIK solvers. Bones point along local +X; chain is root-to-tip.</summary>
public static class IKSolver2D
{
    /// <summary>Analytic elbow solution in the root parent's XY plane. Unreachable targets clamp to the limb.</summary>
    public static bool SolveTwoBone(Bone2D root, Bone2D end, Float2 target, bool reverse = false)
    {
        if (root is not { IsDisposed: false } || end is not { IsDisposed: false } ||
            end.Transform.Parent != root.Transform || !float.IsFinite(target.X) || !float.IsFinite(target.Y)) return false;
        var parent = root.Transform.Parent;
        Float2 Local(Float2 p) => parent == null ? p : parent.InverseTransformPoint(new(p.X, p.Y, 0)).XY;
        var start = Local(root.Transform.Position.XY);
        var elbow = Local(end.Transform.Position.XY);
        var a = elbow - start;
        var b = Local(WorldTip(end).XY) - elbow;
        var delta = Local(target) - start;
        float upper = Float2.Length(a), lower = Float2.Length(b);
        if (upper < 1e-6f || lower < 1e-6f) return false;
        float d = Math.Clamp(Float2.Length(delta), MathF.Max(MathF.Abs(upper - lower), 1e-6f), upper + lower);
        float offset = MathF.Acos(Math.Clamp((upper * upper + d * d - lower * lower) / (2 * upper * d), -1f, 1f));
        float aim = MathF.Atan2(delta.Y, delta.X);
        float angle = aim + (reverse ? -offset : offset);
        Rotate(root.Transform, angle - MathF.Atan2(a.Y, a.X));
        var goal = start + d * new Float2(MathF.Cos(aim), MathF.Sin(aim));
        elbow = Local(end.Transform.Position.XY);
        Rotate(end.Transform, SignedAngle(Local(WorldTip(end).XY) - elbow, goal - elbow));
        return true;
    }

    private static void Rotate(Transform t, float delta)
    {
        var euler = t.LocalEulerAngles;
        euler.Z += delta * Maths.Rad2Deg;
        t.LocalEulerAngles = euler;
    }

    private static bool Valid(Bone2D[] chain, Float2 target)
    {
        if (chain == null || chain.Length == 0 || !float.IsFinite(target.X) || !float.IsFinite(target.Y)) return false;
        for (int i = 0; i < chain.Length; i++) if (chain[i] is not { IsDisposed: false }) return false;
        return true;
    }

    public static void SolveCCD(Bone2D[] chain, Float2 target, int iterations = 8)
    {
        if (!Valid(chain, target))
            return;

        int last = chain.Length - 1;
        iterations = Math.Max(iterations, 1);
        for (int iter = 0; iter < iterations; iter++)
        {
            for (int i = last; i >= 0; i--)
            {
                Bone2D? bone = chain[i];
                Transform? transform = bone?.Transform;
                if (bone == null || transform == null)
                    continue;

                Float2 origin = new(transform.Position.X, transform.Position.Y);
                Float3 tip3 = WorldTip(chain[last]);
                Float2 toTip = new(tip3.X - origin.X, tip3.Y - origin.Y);
                Float2 toTarget = new(target.X - origin.X, target.Y - origin.Y);
                float delta = SignedAngle(toTip, toTarget);
                if (Maths.Abs(delta) < 1e-6f)
                    continue;

                Rotate(transform, delta * Orientation(transform.Parent));
            }
        }
    }

    public static void SolveFABRIK(Bone2D[] chain, Float2 target, int iterations = 8)
    {
        if (!Valid(chain, target))
            return;

        int bones = chain.Length;
        int joints = bones + 1;
        // Bound stack use for script-provided chains.
        if (joints > 512) { SolveCCD(chain, target, iterations); return; }
        Span<Float2> pos = stackalloc Float2[joints];
        Span<float> lengths = stackalloc float[bones];
        Transform? rootTransform = chain[0].Transform;
        if (rootTransform == null)
            return;

        pos[0] = new Float2(rootTransform.Position.X, rootTransform.Position.Y);
        for (int i = 0; i < bones; i++)
        {
            Float3 tip = WorldTip(chain[i]);
            pos[i + 1] = new Float2(tip.X, tip.Y);
            lengths[i] = Float2.Length(pos[i + 1] - pos[i]);
        }

        Float2 root = pos[0];
        iterations = Math.Max(iterations, 1);
        for (int iter = 0; iter < iterations; iter++)
        {
            pos[bones] = target;
            for (int i = bones - 1; i >= 0; i--)
                pos[i] = Place(pos[i + 1], pos[i], lengths[i]);

            pos[0] = root;
            for (int i = 0; i < bones; i++)
                pos[i + 1] = Place(pos[i], pos[i + 1], lengths[i]);
        }

        for (int i = 0; i < bones; i++)
        {
            Transform? transform = chain[i].Transform;
            if (transform == null)
                continue;

            Float2 dir = pos[i + 1] - pos[i];
            Float2 current = WorldTip(chain[i]).XY - transform.Position.XY;
            Rotate(transform, SignedAngle(current, dir) * Orientation(transform.Parent));
        }
    }

    private static float Orientation(Transform? parent)
        => parent != null && Float4x4.Determinant(parent.LocalToWorldMatrix) < 0 ? -1 : 1;

    internal static Float3 WorldTip(Bone2D bone)
        => bone.Transform.TransformPoint(new Float3(bone.Length, 0f, 0f));

    private static Float2 Place(Float2 from, Float2 toward, float length)
    {
        Float2 delta = toward - from;
        float mag = Float2.Length(delta);
        if (mag < 1e-8f)
            return from + new Float2(length, 0f);
        return from + delta * (length / mag);
    }

    private static float SignedAngle(Float2 from, Float2 to)
    {
        float fromSq = from.X * from.X + from.Y * from.Y;
        float toSq = to.X * to.X + to.Y * to.Y;
        if (fromSq < 1e-12f || toSq < 1e-12f)
            return 0f;

        float cross = from.X * to.Y - from.Y * to.X;
        float dot = from.X * to.X + from.Y * to.Y;
        return MathF.Atan2(cross, dot);
    }
}
