// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.
using System;
using System.Collections.Generic;

using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.GUI;

/// <summary>The shapes Unity's material preview cycles through (MaterialEditor.s_Meshes).</summary>
public enum MaterialPreviewShape { Sphere = 0, Cube = 1, Cylinder = 2, Torus = 3, Quad = 4 }

public partial class PreviewRenderer
{
    private static MaterialPreviewShape s_materialPreviewShape = (MaterialPreviewShape)MaterialPreviewPreferences.Shape;
    private static int s_materialPreviewLightMode = MaterialPreviewDefaultLightMode;
    private static readonly Mesh?[] s_materialPreviewMeshes = new Mesh?[(int)MaterialPreviewShape.Quad + 1];

    /// <summary>Unity's MaterialEditor.m_LightMode starts at 1: the key light plus the tinted fill.</summary>
    private const int MaterialPreviewDefaultLightMode = 1;
    // Light mode 0 leaves the single key light, pointed from Unity's Euler(30, 30, 0).
    private static readonly Quaternion MaterialKeyOnlyOffset = Quaternion.FromEuler(30f, 30f, 0f);
    private const int PreviewSegments = 32;
    private Quaternion _materialKeyOffset = MaterialKeyOffset;
    private MaterialPreviewShape _materialShape;

    /// <summary>The shape material previews open on. Unity remembers the cycled choice in
    /// EditorPrefs ("DefaultMaterialPreviewMesh"), so it carries across materials and restarts.</summary>
    public static MaterialPreviewShape MaterialPreviewShape
    {
        get => s_materialPreviewShape;
        set
        {
            if (value == s_materialPreviewShape) return;
            s_materialPreviewShape = value;
            MaterialPreviewPreferences.Shape = (int)value;
        }
    }

    /// <summary>0 keeps only the key light, 1 adds the tinted fill. Unity's default is 1 and, as
    /// there, the choice lasts for the editor session rather than being saved.</summary>
    public static int MaterialPreviewLightMode
    {
        get => s_materialPreviewLightMode;
        set => s_materialPreviewLightMode = value == 0 ? 0 : 1;
    }

    /// <summary>The shape this preview currently shows its material on.</summary>
    public MaterialPreviewShape MaterialShape => _materialShape;

    internal static void ResetMaterialPreviewForTests()
    {
        s_materialPreviewShape = MaterialPreviewShape.Sphere;
        s_materialPreviewLightMode = MaterialPreviewDefaultLightMode;
    }

    /// <summary>Show the material on another of Unity's preview shapes without changing the
    /// remembered one.</summary>
    public void SetMaterialPreviewShape(MaterialPreviewShape shape)
    {
        if (!_materialPreview || shape == _materialShape) return;
        _materialShape = shape;
        Mesh mesh = MaterialPreviewMesh(shape);
        _subjectGo!.GetComponent<MeshRenderer>()!.Mesh = mesh;
        _frameBounds = mesh.bounds;
        _previewDirty = true;
    }

    /// <summary>Re-light the material preview after <see cref="MaterialPreviewLightMode"/> changed.</summary>
    public void RefreshMaterialPreviewLighting()
    {
        if (!_materialPreview) return;
        ConfigureMaterialLighting();
        UpdateCameraPosition();
    }

    /// <summary>Unity's preview shapes come from Previews/PreviewMaterials.fbx (sphere, cube,
    /// cylinder, torus) and the builtin quad, each sized to take the sphere's place at the
    /// unchanged camera distance.</summary>
    internal static Mesh MaterialPreviewMesh(MaterialPreviewShape shape)
    {
        ref Mesh? slot = ref s_materialPreviewMeshes[(int)shape];
        if (slot != null) return slot;
        return slot = shape switch
        {
            MaterialPreviewShape.Cube => BuildPreviewMesh(CreatePreviewCube()),
            MaterialPreviewShape.Cylinder => BuildPreviewMesh(CreatePreviewCylinder()),
            MaterialPreviewShape.Torus => BuildPreviewMesh(CreatePreviewTorus()),
            MaterialPreviewShape.Quad => BuildPreviewMesh(CreatePreviewQuad()),
            _ => PreviewSphere(),
        };
    }

    private static Mesh BuildPreviewMesh((Float3[] Positions, Float3[] Normals, Float2[] Uv, uint[] Indices) data)
    {
        // Vertices first: changing the vertex count resets the other vertex streams.
        var mesh = new Mesh { Vertices = data.Positions, Normals = data.Normals, UV = data.Uv, Indices = data.Indices };
        mesh.RecalculateBounds();
        mesh.RecalculateTangents();
        return mesh;
    }

    // Each face's texture runs upright from that side of the cube. Front faces wind so that
    // cross(right, up) opposes the normal, like Unity's builtin quad.
    private static (Float3 Centre, Float3 Normal, Float3 Right, Float3 Up)[] PreviewCubeFaces()
    {
        const float Half = 0.353472f;
        var x = new Float3(Half, 0, 0);
        var y = new Float3(0, Half, 0);
        var z = new Float3(0, 0, Half);
        return
        [
            (new Float3(0, 0, -Half), new Float3(0, 0, -1), x, y),
            (new Float3(0, 0, Half), new Float3(0, 0, 1), -x, y),
            (new Float3(Half, 0, 0), Float3.UnitX, z, y),
            (new Float3(-Half, 0, 0), new Float3(-1, 0, 0), -z, y),
            (new Float3(0, Half, 0), Float3.UnitY, x, z),
            (new Float3(0, -Half, 0), new Float3(0, -1, 0), -x, z),
        ];
    }

    private static (Float3[] Positions, Float3[] Normals, Float2[] Uv, uint[] Indices) CreatePreviewCube()
    {
        var positions = new List<Float3>(24);
        var normals = new List<Float3>(24);
        var uvs = new List<Float2>(24);
        var indices = new List<uint>(36);
        foreach (var face in PreviewCubeFaces())
            AddPreviewQuad(positions, normals, uvs, indices, face.Centre, face.Normal, face.Right, face.Up);
        return (positions.ToArray(), normals.ToArray(), uvs.ToArray(), indices.ToArray());
    }

    private static (Float3[] Positions, Float3[] Normals, Float2[] Uv, uint[] Indices) CreatePreviewQuad()
    {
        // Unity's builtin Quad is one unit in the XY plane, facing -Z.
        var positions = new List<Float3>(4);
        var normals = new List<Float3>(4);
        var uvs = new List<Float2>(4);
        var indices = new List<uint>(6);
        AddPreviewQuad(positions, normals, uvs, indices, Float3.Zero, new Float3(0, 0, -1),
            new Float3(.5f, 0, 0), new Float3(0, .5f, 0));
        return (positions.ToArray(), normals.ToArray(), uvs.ToArray(), indices.ToArray());
    }

    /// <summary>Add a quad centred on <paramref name="centre"/>; <paramref name="right"/> and
    /// <paramref name="up"/> are its half edges and span the whole texture.</summary>
    private static void AddPreviewQuad(List<Float3> positions, List<Float3> normals, List<Float2> uvs,
        List<uint> indices, Float3 centre, Float3 normal, Float3 right, Float3 up)
    {
        uint a = (uint)positions.Count;
        positions.Add(centre - right - up); normals.Add(normal); uvs.Add(new Float2(0, 0));
        positions.Add(centre + right - up); normals.Add(normal); uvs.Add(new Float2(1, 0));
        positions.Add(centre - right + up); normals.Add(normal); uvs.Add(new Float2(0, 1));
        positions.Add(centre + right + up); normals.Add(normal); uvs.Add(new Float2(1, 1));
        // Front faces have cross(first edge, second edge) pointing along the normal.
        if (Float3.Dot(Float3.Cross(right, up), normal) < 0)
        {
            indices.Add(a); indices.Add(a + 3); indices.Add(a + 1);
            indices.Add(a); indices.Add(a + 2); indices.Add(a + 3);
        }
        else
        {
            indices.Add(a); indices.Add(a + 1); indices.Add(a + 3);
            indices.Add(a); indices.Add(a + 3); indices.Add(a + 2);
        }
    }

    private static (Float3[] Positions, Float3[] Normals, Float2[] Uv, uint[] Indices) CreatePreviewCylinder()
    {
        // Unity's cylinder is as wide as it is tall: radius and half-height 0.3536, 32 sides.
        const float Radius = 0.353614f;
        var positions = new List<Float3>(PreviewSegments * 4 + 4);
        var normals = new List<Float3>(positions.Capacity);
        var uvs = new List<Float2>(positions.Capacity);
        var indices = new List<uint>(PreviewSegments * 12);
        int stride = PreviewSegments + 1;
        for (int ring = 0; ring <= 1; ring++)
        {
            float y = ring == 0 ? -Radius : Radius;
            for (int column = 0; column <= PreviewSegments; column++)
            {
                var direction = PreviewRingDirection(column);
                positions.Add(new Float3(direction.X * Radius, y, direction.Z * Radius));
                normals.Add(direction);
                uvs.Add(new Float2(column / (float)PreviewSegments, ring));
            }
        }
        // Same winding as Mesh.CreateSphere: the lower ring comes first, columns turn +X → +Z.
        for (int column = 0; column < PreviewSegments; column++)
        {
            uint a = (uint)column, b = (uint)(column + stride);
            indices.Add(a); indices.Add(b); indices.Add(a + 1);
            indices.Add(b); indices.Add(b + 1); indices.Add(a + 1);
        }
        AddPreviewCap(positions, normals, uvs, indices, Radius);
        AddPreviewCap(positions, normals, uvs, indices, -Radius);
        return (positions.ToArray(), normals.ToArray(), uvs.ToArray(), indices.ToArray());
    }

    /// <summary>A flat cap at <paramref name="y"/>, mapped into one quadrant of the texture.</summary>
    private static void AddPreviewCap(List<Float3> positions, List<Float3> normals, List<Float2> uvs,
        List<uint> indices, float y)
    {
        const float Radius = 0.353614f;
        float side = MathF.Sign(y);
        var normal = new Float3(0, side, 0);
        float u0 = side > 0 ? 0f : .5f;
        uint centre = (uint)positions.Count;
        positions.Add(new Float3(0, y, 0)); normals.Add(normal); uvs.Add(new Float2(u0 + .25f, .75f));
        uint first = centre + 1;
        for (int column = 0; column <= PreviewSegments; column++)
        {
            var direction = PreviewRingDirection(column);
            positions.Add(new Float3(direction.X * Radius, y, direction.Z * Radius));
            normals.Add(normal);
            uvs.Add(new Float2(u0 + .25f + direction.X * .25f, .75f + direction.Z * .25f));
        }
        for (int column = 0; column < PreviewSegments; column++)
        {
            uint current = first + (uint)column, next = current + 1;
            // Columns turn +X → +Z, which is clockwise seen from above.
            if (side > 0) { indices.Add(centre); indices.Add(next); indices.Add(current); }
            else { indices.Add(centre); indices.Add(current); indices.Add(next); }
        }
    }

    private static (Float3[] Positions, Float3[] Normals, Float2[] Uv, uint[] Indices) CreatePreviewTorus()
    {
        // Unity's torus lies flat: a 0.1725 tube swept 0.4026 around the Y axis, 32 × 16 segments.
        const float Ring = 0.402555f, Tube = 0.172523f;
        const int TubeSegments = 16;
        int stride = PreviewSegments + 1;
        var positions = new List<Float3>((TubeSegments + 1) * stride);
        var normals = new List<Float3>(positions.Capacity);
        var uvs = new List<Float2>(positions.Capacity);
        var indices = new List<uint>(TubeSegments * PreviewSegments * 6);
        for (int row = 0; row <= TubeSegments; row++)
        {
            // Rows run from the bottom of the tube over its top, like the sphere's rings run north.
            float tubeAngle = (row / (float)TubeSegments - .25f) * 2f * MathF.PI;
            float cos = MathF.Cos(tubeAngle), sin = MathF.Sin(tubeAngle);
            for (int column = 0; column <= PreviewSegments; column++)
            {
                var axis = PreviewRingDirection(column);
                normals.Add(axis * cos + Float3.UnitY * sin);
                positions.Add(axis * (Ring + Tube * cos) + Float3.UnitY * (Tube * sin));
                uvs.Add(new Float2(column / (float)PreviewSegments, row / (float)TubeSegments));
            }
        }
        for (int row = 0; row < TubeSegments; row++)
            for (int column = 0; column < PreviewSegments; column++)
            {
                uint a = (uint)(row * stride + column), b = a + (uint)stride;
                indices.Add(a); indices.Add(b); indices.Add(a + 1);
                indices.Add(b); indices.Add(b + 1); indices.Add(a + 1);
            }
        return (positions.ToArray(), normals.ToArray(), uvs.ToArray(), indices.ToArray());
    }

    private static Float3 PreviewRingDirection(int column)
    {
        float angle = column / (float)PreviewSegments * 2f * MathF.PI;
        return new Float3(MathF.Cos(angle), 0, MathF.Sin(angle));
    }
}
