// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using XEngine.Clay.PostProcess;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.AssetImporting;

/// <summary>Import-only ordering after normal, tangent and lightmap UV generation. Every
/// vertex stream, including skin and morph data, follows the same permutation.</summary>
internal static class ModelMeshOrderOptimizer
{
    internal static void Optimize(Mesh mesh, ModelMeshOptimizationOptions options)
    {
        if (mesh == null) throw new ArgumentNullException(nameof(mesh));
        bool polygons = options == ModelMeshOptimizationOptions.Everything || (options & ModelMeshOptimizationOptions.PolygonOrder) != 0;
        bool vertices = options == ModelMeshOptimizationOptions.Everything || (options & ModelMeshOptimizationOptions.VertexOrder) != 0;
        if (options != ModelMeshOptimizationOptions.Everything && ((int)options & ~3) != 0)
            throw new ArgumentOutOfRangeException(nameof(options));
        if (!polygons && !vertices) return;

        int vertexCount = mesh.VertexCount;
        var positions = mesh.Vertices;
        var normals = mesh.Normals; var tangents = mesh.Tangents;
        var colors = mesh.Colors; var colors32 = mesh.Colors32;
        var uv = mesh.UV; var uv2 = mesh.UV2; var uv3 = mesh.UV3; var uv4 = mesh.UV4;
        var joints = mesh.BoneIndices; var weights = mesh.BoneWeights;
        var shapes = mesh.BlendShapes;
        var originalIndices = mesh.Indices;
        void Validate<T>(T[] stream, bool optional = true)
        {
            if (stream == null || (stream.Length != vertexCount && (!optional || stream.Length != 0)))
                throw new InvalidDataException("Vertex stream length does not match the mesh.");
        }
        Validate(positions, false); Validate(normals); Validate(tangents); Validate(colors); Validate(colors32);
        Validate(uv); Validate(uv2); Validate(uv3); Validate(uv4); Validate(joints); Validate(weights);
        if ((joints.Length == 0) != (weights.Length == 0))
            throw new InvalidDataException("Skin joints and weights must both be present.");
        foreach (var shape in shapes)
        {
            if (shape == null || shape.Frames == null) throw new InvalidDataException("Invalid blend shape.");
            foreach (var frame in shape.Frames)
            {
                if (frame == null) throw new InvalidDataException("Invalid blend shape frame.");
                Validate(frame.DeltaVertices, false);
                if (frame.DeltaNormals != null) Validate(frame.DeltaNormals, false);
                if (frame.DeltaTangents != null) Validate(frame.DeltaTangents, false);
            }
        }
        for (int i = 0; i < originalIndices.Length; i++)
            if (originalIndices[i] >= (uint)vertexCount || (mesh.IndexFormat == IndexFormat.UInt16 && originalIndices[i] > ushort.MaxValue))
                throw new InvalidDataException("Index is outside the mesh vertex range or its index format.");

        var submeshes = new SubMeshDescriptor[mesh.SubMeshCount];
        var covered = polygons ? new bool[originalIndices.Length] : null;
        for (int s = 0; s < submeshes.Length; s++)
        {
            var sub = mesh.GetSubMesh(s); submeshes[s] = sub;
            if (sub.IndexStart < 0 || sub.IndexCount < 0 || sub.IndexStart > originalIndices.Length - sub.IndexCount)
                throw new InvalidDataException("Submesh range exceeds the index buffer.");
            if (sub.Topology == Topology.Triangles && sub.IndexCount % 3 != 0)
                throw new InvalidDataException("Triangle submesh has incomplete triangles.");
            if (covered == null) continue;
            for (int i = sub.IndexStart; i < sub.IndexStart + sub.IndexCount; i++)
            {
                if (covered[i]) throw new InvalidDataException("Overlapping submesh ranges cannot be reordered independently.");
                covered[i] = true;
            }
        }

        var indices = (uint[])originalIndices.Clone();
        if (polygons)
        {
            var map = new int[vertexCount]; var stamps = new int[vertexCount];
            for (int s = 0; s < submeshes.Length; s++)
            {
                var sub = submeshes[s];
                if (sub.Topology == Topology.Triangles)
                    ImproveCacheLocalityStep.ReorderTriangleRange(indices, sub.IndexStart, sub.IndexCount, map, stamps, s + 1);
            }
        }
        bool reorderedVertices = false;
        int[]? newToOld = null;
        if (vertices)
        {
            var oldToNew = new int[vertexCount]; Array.Fill(oldToNew, -1);
            newToOld = new int[vertexCount]; int next = 0;
            void Visit(uint index)
            {
                int old = (int)index;
                if (oldToNew[old] >= 0) return;
                oldToNew[old] = next; newToOld[next++] = old;
            }
            // Follow actual draw order, then cover gap indices and unreferenced vertices.
            foreach (var sub in submeshes)
                for (int i = sub.IndexStart; i < sub.IndexStart + sub.IndexCount; i++) Visit(indices[i]);
            foreach (uint index in indices) Visit(index);
            for (int old = 0; old < vertexCount; old++) if (oldToNew[old] < 0) Visit((uint)old);
            for (int i = 0; i < vertexCount; i++) if (newToOld[i] != i) { reorderedVertices = true; break; }
            if (reorderedVertices)
                for (int i = 0; i < indices.Length; i++) indices[i] = (uint)oldToNew[(int)indices[i]];
        }

        bool reorderedIndices = false;
        for (int i = 0; i < indices.Length; i++)
            if (indices[i] != originalIndices[i]) { reorderedIndices = true; break; }
        if (!reorderedVertices && !reorderedIndices) return;
        if (reorderedVertices)
        {
            var order = newToOld!;
            T[] Reorder<T>(T[] source)
            {
                if (source.Length == 0) return Array.Empty<T>();
                var dest = new T[vertexCount];
                for (int i = 0; i < dest.Length; i++) dest[i] = source[order[i]];
                return dest;
            }
            // Construct all dependent streams before publishing any mutation.
            var nextPositions = Reorder(positions); var nextNormals = Reorder(normals); var nextTangents = Reorder(tangents);
            var nextColors = Reorder(colors); var nextColors32 = Reorder(colors32);
            var nextUv = Reorder(uv); var nextUv2 = Reorder(uv2); var nextUv3 = Reorder(uv3); var nextUv4 = Reorder(uv4);
            var nextJoints = Reorder(joints); var nextWeights = Reorder(weights);
            var nextShapes = new BlendShape[shapes.Length];
            for (int i = 0; i < shapes.Length; i++)
            {
                var src = shapes[i]; var frames = new BlendShapeFrame[src.Frames.Length];
                for (int f = 0; f < frames.Length; f++)
                {
                    var frame = src.Frames[f];
                    frames[f] = new BlendShapeFrame
                    {
                        Weight = frame.Weight, DeltaVertices = Reorder(frame.DeltaVertices),
                        DeltaNormals = frame.DeltaNormals == null ? null : Reorder(frame.DeltaNormals),
                        DeltaTangents = frame.DeltaTangents == null ? null : Reorder(frame.DeltaTangents),
                    };
                }
                nextShapes[i] = new BlendShape { Name = src.Name, Frames = frames };
            }
            mesh.Vertices = nextPositions;
            if (nextNormals.Length != 0) mesh.Normals = nextNormals;
            if (nextTangents.Length != 0) mesh.Tangents = nextTangents;
            if (nextColors.Length != 0) mesh.Colors = nextColors;
            if (nextColors32.Length != 0) mesh.Colors32 = nextColors32;
            if (nextUv.Length != 0) mesh.UV = nextUv;
            if (nextUv2.Length != 0) mesh.UV2 = nextUv2;
            if (nextUv3.Length != 0) mesh.UV3 = nextUv3;
            if (nextUv4.Length != 0) mesh.UV4 = nextUv4;
            if (nextJoints.Length != 0) mesh.BoneIndices = nextJoints;
            if (nextWeights.Length != 0) mesh.BoneWeights = nextWeights;
            if (nextShapes.Length != 0) mesh.BlendShapes = nextShapes;
        }
        mesh.Indices = indices;
    }
}
