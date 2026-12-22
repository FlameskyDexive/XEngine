// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Clay.Importer;
using XEngine.Clay.Internal.Intermediate;

namespace XEngine.Clay.PostProcess;

/// <summary>
/// Reorders vertices by their first index use in baked submesh order.
/// Every per-vertex stream is permuted with the same mapping; face indices are remapped.
/// </summary>
internal sealed class OptimizeVertexOrderStep : IPostProcess
{
    public PostProcessFlags Flag => PostProcessFlags.OptimizeVertexOrder;
    public string Name => "OptimizeVertexOrder";

    public void Execute(IntermediateScene scene, ImportContext context)
    {
        _ = context;
        foreach (var mesh in scene.Meshes)
            OptimizeOne(mesh);
    }

    private static void OptimizeOne(IntermediateMesh mesh)
    {
        int vertexCount = mesh.Positions.Count;

        var oldToNew = new int[vertexCount];
        Array.Fill(oldToNew, -1);
        var newToOld = new int[vertexCount];
        int next = 0;

        // SceneBaker emits triangles, lines, then points, grouping each topology
        // by effective material in first-appearance order. Follow that order so
        // interleaved materials do not undo the intended vertex-fetch layout.
        int firstCount = 0;
        int firstMaterial = 0;
        bool singleGroup = true;
        foreach (var face in mesh.Faces)
        {
            int count = face.Indices.Length;
            if (count is < 1 or > 3)
            {
                if (count != 0) singleGroup = false;
                continue;
            }
            int material = mesh.MaterialForFace(face);
            if (firstCount == 0) { firstCount = count; firstMaterial = material; }
            else if (count != firstCount || material != firstMaterial) { singleGroup = false; break; }
        }
        if (singleGroup)
        {
            foreach (var face in mesh.Faces) IndexFace(face);
        }
        else
        {
            var groups = new Dictionary<(int Count, int Material), List<IntermediateFace>>();
            var order = new List<(int Count, int Material)>();
            foreach (var face in mesh.Faces)
            {
                int count = face.Indices.Length;
                if (count is < 1 or > 3) continue;
                var key = (count, mesh.MaterialForFace(face));
                if (!groups.TryGetValue(key, out var faces))
                {
                    groups.Add(key, faces = new List<IntermediateFace>());
                    order.Add(key);
                }
                faces.Add(face);
            }
            for (int count = 3; count >= 1; count--)
                foreach (var key in order)
                    if (key.Count == count)
                        foreach (var face in groups[key]) IndexFace(face);
            // Preserve and validate any unsupported faces after the baked streams.
            foreach (var face in mesh.Faces)
                if (face.Indices.Length is < 1 or > 3) IndexFace(face);
        }

        void IndexFace(IntermediateFace face)
        {
            foreach (int oldIndex in face.Indices)
            {
                if ((uint)oldIndex >= (uint)vertexCount)
                    throw new InvalidDataException($"Face index {oldIndex} is outside vertex range [0, {vertexCount}).");
                if (oldToNew[oldIndex] >= 0) continue;
                oldToNew[oldIndex] = next;
                newToOld[next++] = oldIndex;
            }
        }

        // Keep unreferenced source vertices in a stable order after all referenced vertices.
        for (int oldIndex = 0; oldIndex < vertexCount; oldIndex++)
        {
            if (oldToNew[oldIndex] >= 0) continue;
            oldToNew[oldIndex] = next;
            newToOld[next++] = oldIndex;
        }

        ValidateStreams(mesh, vertexCount);
        if (IsIdentity(newToOld)) return;

        ReorderList(mesh.Positions, newToOld);
        ReorderList(mesh.Normals, newToOld);
        ReorderList(mesh.Tangents, newToOld);
        ReorderList(mesh.Colors0, newToOld);
        for (int i = 0; i < mesh.UVs.Length; i++)
            ReorderList(mesh.UVs[i], newToOld);

        mesh.VertexJoints = ReorderPacked(mesh.VertexJoints, vertexCount, mesh.MaxInfluencesPerVertex, newToOld);
        mesh.VertexWeights = ReorderPacked(mesh.VertexWeights, vertexCount, mesh.MaxInfluencesPerVertex, newToOld);
        mesh.SourceVertices = ReorderArray(mesh.SourceVertices, newToOld);
        mesh.SourceControlPoints = ReorderArray(mesh.SourceControlPoints, newToOld);

        foreach (var shape in mesh.BlendShapes)
        foreach (var frame in shape.Frames)
        {
            ReorderArrayInPlace(frame.DeltaPositions, newToOld);
            ReorderArrayInPlace(frame.DeltaNormals, newToOld);
            ReorderArrayInPlace(frame.DeltaTangents, newToOld);
            ReorderArrayInPlace(frame.NormalTargets, newToOld);
        }

        for (int faceIndex = 0; faceIndex < mesh.Faces.Count; faceIndex++)
        {
            var face = mesh.Faces[faceIndex];
            for (int i = 0; i < face.Indices.Length; i++)
                face.Indices[i] = oldToNew[face.Indices[i]];
        }
    }

    private static void ValidateStreams(IntermediateMesh mesh, int vertexCount)
    {
        ValidateCount(mesh.Normals, vertexCount, "Normals");
        ValidateCount(mesh.Tangents, vertexCount, "Tangents");
        ValidateCount(mesh.Colors0, vertexCount, "Colors0");
        for (int i = 0; i < mesh.UVs.Length; i++)
            ValidateCount(mesh.UVs[i], vertexCount, $"UV{i}");

        int stride = mesh.MaxInfluencesPerVertex;
        if (stride < 0 || (long)vertexCount * stride > int.MaxValue)
            throw new InvalidDataException($"Invalid bone influence stride {stride} for {vertexCount} vertices.");
        int packedCount = vertexCount * stride;
        ValidateLength(mesh.VertexJoints, packedCount, "VertexJoints");
        ValidateLength(mesh.VertexWeights, packedCount, "VertexWeights");
        ValidateLength(mesh.SourceVertices, vertexCount, "SourceVertices");
        ValidateLength(mesh.SourceControlPoints, vertexCount, "SourceControlPoints");

        foreach (var shape in mesh.BlendShapes)
        foreach (var frame in shape.Frames)
        {
            ValidateLength(frame.DeltaPositions, vertexCount, $"BlendShape {shape.Name} DeltaPositions");
            ValidateLength(frame.DeltaNormals, vertexCount, $"BlendShape {shape.Name} DeltaNormals");
            ValidateLength(frame.DeltaTangents, vertexCount, $"BlendShape {shape.Name} DeltaTangents");
            ValidateLength(frame.NormalTargets, vertexCount, $"BlendShape {shape.Name} NormalTargets");
        }
    }

    private static void ValidateCount<T>(List<T>? values, int expected, string name)
    {
        if (values is not null && values.Count != expected)
            throw new InvalidDataException($"{name} count {values.Count} does not match vertex count {expected}.");
    }

    private static void ValidateLength<T>(T[]? values, int expected, string name)
    {
        if (values is not null && values.Length != expected)
            throw new InvalidDataException($"{name} length {values.Length} does not match expected count {expected}.");
    }

    private static void ReorderList<T>(List<T>? values, int[] newToOld)
    {
        if (values is null) return;
        var reordered = new T[newToOld.Length];
        for (int i = 0; i < newToOld.Length; i++) reordered[i] = values[newToOld[i]];
        values.Clear();
        values.AddRange(reordered);
    }

    private static T[]? ReorderPacked<T>(T[]? values, int vertexCount, int stride, int[] newToOld)
    {
        if (values is null) return null;
        var reordered = new T[values.Length];
        for (int newVertex = 0; newVertex < vertexCount; newVertex++)
        {
            int oldStart = newToOld[newVertex] * stride;
            int newStart = newVertex * stride;
            Array.Copy(values, oldStart, reordered, newStart, stride);
        }
        return reordered;
    }

    private static T[]? ReorderArray<T>(T[]? values, int[] newToOld)
    {
        if (values is null) return null;
        var reordered = new T[newToOld.Length];
        for (int i = 0; i < newToOld.Length; i++) reordered[i] = values[newToOld[i]];
        return reordered;
    }

    private static void ReorderArrayInPlace<T>(T[]? values, int[] newToOld)
    {
        if (values is null) return;
        var reordered = ReorderArray(values, newToOld)!;
        Array.Copy(reordered, values, values.Length);
    }

    private static bool IsIdentity(int[] newToOld)
    {
        for (int i = 0; i < newToOld.Length; i++)
            if (newToOld[i] != i) return false;
        return true;
    }
}
