// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Clay.PostProcess;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.AssetImporting;

/// <summary>Import-only tangent generation, after the model's effective normal policy.</summary>
internal static class ModelTangentSpace
{
    internal static void Generate(Mesh mesh)
    {
        int oldCount = mesh.VertexCount;
        void Validate<T>(T[] stream, bool optional = true)
        {
            if (stream.Length != oldCount && (!optional || stream.Length != 0))
                throw new ArgumentException("Vertex stream length does not match the mesh.");
        }
        Validate(mesh.Normals, false); Validate(mesh.UV, false); Validate(mesh.UV2); Validate(mesh.UV3); Validate(mesh.UV4);
        Validate(mesh.Colors); Validate(mesh.Colors32); Validate(mesh.BoneIndices); Validate(mesh.BoneWeights);
        if (mesh.HasBoneIndices != mesh.HasBoneWeights) throw new ArgumentException("Skin joints and weights must both be present.");
        for (int i = 0; i < mesh.BlendShapes.Length; i++)
            for (int f = 0; f < mesh.BlendShapes[i].Frames.Length; f++)
            {
                var frame = mesh.BlendShapes[i].Frames[f];
                Validate(frame.DeltaVertices, false);
                if (frame.DeltaNormals is not null) Validate(frame.DeltaNormals, false);
                if (frame.DeltaTangents is not null) Validate(frame.DeltaTangents, false);
            }
        var allIndices = mesh.Indices;
        var triangles = new List<uint>(allIndices.Length);
        var offsets = new List<int>(allIndices.Length);
        var covered = new bool[allIndices.Length];
        for (int s = 0; s < mesh.SubMeshCount; s++)
        {
            var sub = mesh.GetSubMesh(s);
            if (sub.IndexStart < 0 || sub.IndexCount < 0 || sub.IndexStart > allIndices.Length - sub.IndexCount)
                throw new ArgumentException("Submesh range exceeds the index buffer.");
            if (sub.Topology != Topology.Triangles) continue;
            if (sub.IndexCount % 3 != 0) throw new ArgumentException("Triangle submesh has incomplete triangles.");
            for (int i = sub.IndexStart; i < sub.IndexStart + sub.IndexCount; i++)
            {
                if (covered[i]) throw new ArgumentException("Triangle submesh ranges overlap.");
                covered[i] = true;
                offsets.Add(i); triangles.Add(allIndices[i]);
            }
        }
        if (triangles.Count == 0) return;
        for (int i = 0; i < allIndices.Length; i++)
            if (allIndices[i] >= oldCount) throw new ArgumentException("Mesh index exceeds the vertex stream.");

        var result = TangentSpaceGenerator.Generate(mesh.Vertices, mesh.Normals, mesh.UV, triangles);
        // XEngine reconstructs cross(T,N)*W; the reference uses cross(N,T)*W.
        for (int i = 0; i < result.Tangents.Length; i++)
        {
            var t = result.Tangents[i]; result.Tangents[i] = new(t.X, t.Y, t.Z, -t.W);
        }
        if (result.SourceVertices.Length == oldCount)
        {
            mesh.Tangents = result.Tangents;
            return;
        }
        T[] Remap<T>(T[] stream) => TangentSpaceGenerator.Remap(stream, result.SourceVertices, oldCount);
        T[]? Optional<T>(T[] stream) => stream.Length == 0 ? null : Remap(stream);
        var vertices = Remap(mesh.Vertices);
        var normals = Remap(mesh.Normals);
        var uv = Remap(mesh.UV); var uv2 = Optional(mesh.UV2); var uv3 = Optional(mesh.UV3); var uv4 = Optional(mesh.UV4);
        var colors = Optional(mesh.Colors); var colors32 = Optional(mesh.Colors32);
        var joints = Optional(mesh.BoneIndices); var weights = Optional(mesh.BoneWeights);
        if ((joints is null) != (weights is null)) throw new ArgumentException("Skin joints and weights must both be present.");
        var shapes = new BlendShape[mesh.BlendShapes.Length];
        for (int i = 0; i < shapes.Length; i++)
        {
            var src = mesh.BlendShapes[i];
            var frames = new BlendShapeFrame[src.Frames.Length];
            for (int f = 0; f < frames.Length; f++)
            {
                var frame = src.Frames[f];
                frames[f] = new()
                {
                    Weight = frame.Weight, DeltaVertices = Remap(frame.DeltaVertices),
                    DeltaNormals = frame.DeltaNormals is null ? null : Remap(frame.DeltaNormals),
                    DeltaTangents = frame.DeltaTangents is null ? null : Remap(frame.DeltaTangents),
                };
            }
            shapes[i] = new() { Name = src.Name, Frames = frames };
        }
        var indices = (uint[])allIndices.Clone();
        for (int i = 0; i < offsets.Count; i++) indices[offsets[i]] = result.Indices[i];
        // Vertex-count changes clear Mesh streams; preserve everything before the first setter.
        mesh.Vertices = vertices;
        mesh.Normals = normals; mesh.UV = uv;
        if (uv2 is not null) mesh.UV2 = uv2;
        if (uv3 is not null) mesh.UV3 = uv3;
        if (uv4 is not null) mesh.UV4 = uv4;
        if (colors is not null) mesh.Colors = colors;
        if (colors32 is not null) mesh.Colors32 = colors32;
        if (joints is not null) mesh.BoneIndices = joints;
        if (weights is not null) mesh.BoneWeights = weights;
        mesh.BlendShapes = shapes;
        mesh.Tangents = result.Tangents;
        if (vertices.Length > ushort.MaxValue + 1 && mesh.IndexFormat == IndexFormat.UInt16)
            mesh.IndexFormat = IndexFormat.UInt32;
        mesh.Indices = indices;
    }
}
