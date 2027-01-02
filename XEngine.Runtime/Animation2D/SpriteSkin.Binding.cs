// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime.Rendering;
using XEngine.Vector;

namespace XEngine.Runtime;

public sealed partial class SpriteSkin
{
    /// <summary>Generate a subdivided quad. Pass zero for both dimensions to copy an imported tight mesh.</summary>
    public bool GenerateMesh(int columns = 12, int rows = 12)
    {
        var renderer = GetComponent<SpriteRenderer>();
        if (renderer is not { DrawMode: SpriteDrawMode.Simple } || renderer.DisplayedSprite is not { IsDisposed: false } sprite ||
            sprite.Rect.Width <= 0 || sprite.Rect.Height <= 0) return false;
        var size = renderer.GetDrawSize(sprite);
        if (columns == 0 && rows == 0)
        {
            if (sprite.Vertices.Length < 3 || sprite.Indices.Length < 3 || sprite.Indices.Length % 3 != 0) return false;
            foreach (var index in sprite.Indices) if (index >= sprite.Vertices.Length) return false;
            UV = new Float2[sprite.Vertices.Length];
            for (int i = 0; i < UV.Length; ++i)
            {
                Float2 px = sprite.Vertices[i] * sprite.PixelsPerUnit;
                UV[i] = sprite.Pivot + new Float2(px.X / sprite.Rect.Width, px.Y / sprite.Rect.Height);
            }
            Triangles = Array.ConvertAll(sprite.Indices, static index => (uint)index);
        }
        else
        {
            if (columns is < 1 or > 128 || rows is < 1 or > 128) return false;
            int stride = columns + 1;
            UV = new Float2[stride * (rows + 1)];
            Triangles = new uint[columns * rows * 6];
            int t = 0;
            for (int y = 0; y <= rows; ++y)
            for (int x = 0; x <= columns; ++x)
            {
                int v = y * stride + x;
                UV[v] = new((float)x / columns, (float)y / rows);
                if (y == rows || x == columns) continue;
                Triangles[t++] = (uint)v;
                Triangles[t++] = (uint)(v + 1);
                Triangles[t++] = (uint)(v + stride + 1);
                Triangles[t++] = (uint)(v + stride + 1);
                Triangles[t++] = (uint)(v + stride);
                Triangles[t++] = (uint)v;
            }
        }
        Vertices = new Float3[UV.Length];
        for (int i = 0; i < UV.Length; ++i)
            Vertices[i] = new((UV[i].X - sprite.Pivot.X) * size.X, (UV[i].Y - sprite.Pivot.Y) * size.Y, 0);
        Weights = []; BoneIndices = [];
        MarkDirty();
        return true;
    }

    /// <summary>Capture the current pose and solve up to four influences by distance to finite bone segments.</summary>
    public bool BindAutomatic()
    {
        if (!HasBones() || Vertices.Length == 0 || !Float4x4.Invert(Transform.LocalToWorldMatrix, out var inverse)) return false;
        var starts = new Float2[Bones.Length];
        var segments = new Float2[Bones.Length];
        float length = 0;
        for (int b = 0; b < Bones.Length; ++b)
        {
            var bone = Bones[b];
            if (!Float4x4.Invert(bone.Transform.LocalToWorldMatrix, out _)) return false;
            starts[b] = Float4x4.TransformPoint(bone.Transform.Position, inverse).XY;
            segments[b] = Float4x4.TransformPoint(IKSolver2D.WorldTip(bone), inverse).XY - starts[b];
            length += Float2.Length(segments[b]);
        }
        CaptureBindPoses();
        float softness = MathF.Max(1e-5f, .12f * length / Bones.Length);
        Weights = new Float4[Vertices.Length];
        BoneIndices = new UInt4[Vertices.Length];
        for (int v = 0; v < Vertices.Length; ++v)
        {
            var ids = UInt4.Zero;
            var weights = Float4.Zero;
            for (int b = 0; b < Bones.Length; ++b)
            {
                Float2 p = Vertices[v].XY - starts[b], s = segments[b];
                float t = Math.Clamp(Float2.Dot(p, s) / MathF.Max(Float2.Dot(s, s), 1e-12f), 0f, 1f);
                Float2 delta = p - t * s;
                float w = 1f / (Float2.Dot(delta, delta) + softness * softness);
                if (w <= weights.W) continue;
                int j = 3;
                while (j > 0 && w > weights[j - 1])
                {
                    weights[j] = weights[j - 1]; ids[j] = ids[j - 1]; --j;
                }
                weights[j] = w; ids[j] = (uint)b;
            }
            BoneIndices[v] = ids;
            Weights[v] = weights / (weights.X + weights.Y + weights.Z + weights.W);
        }
        return true;
    }

    public float GetWeight(int vertex, int bone)
    {
        if ((uint)vertex >= Weights.Length || (uint)vertex >= BoneIndices.Length) return 0;
        float total = 0;
        for (int i = 0; i < 4; i++) if (BoneIndices[vertex][i] == bone) total += Weights[vertex][i];
        return total;
    }

    /// <summary>Set one influence; redistribute its complement across the other slots, keeping the strongest.</summary>
    public bool SetWeight(int vertex, int bone, float value)
    {
        if ((uint)vertex >= Weights.Length || (uint)vertex >= BoneIndices.Length ||
            (uint)bone >= Bones.Length || !float.IsFinite(value)) return false;
        value = Bones.Length == 1 ? 1 : Math.Clamp(value, 0, 1);
        var w = Weights[vertex]; var ids = BoneIndices[vertex];
        int slot = 0;
        for (int i = 0; i < 4; ++i)
        {
            if (ids[i] == bone && w[i] > 0) { slot = i; break; }
            if (w[i] < w[slot]) slot = i;
        }
        if (value == 0 && ids[slot] != bone) return false;
        ids[slot] = (uint)bone;
        for (int i = 0; i < 4; ++i) if (ids[i] == bone) w[i] = 0;
        float rest = w.X + w.Y + w.Z + w.W;
        if (rest > 0) w *= (1 - value) / rest;
        else if (value < 1)
        {
            int other = (slot + 1) % 4;
            ids[other] = bone == 0 ? 1u : 0u;
            w[other] = 1 - value;
        }
        w[slot] = value;
        Weights[vertex] = w; BoneIndices[vertex] = ids;
        MarkDirty();
        return true;
    }
}
