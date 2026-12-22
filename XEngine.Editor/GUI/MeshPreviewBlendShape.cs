using System;

using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.GUI;

/// <summary>Bounded CPU rest-pose bake for a single independent-Mesh preview at 100%.</summary>
internal static class MeshPreviewBlendShape
{
    internal const int MaxShapes = 4096;
    internal const int MaxFrames = 256;

    internal static Mesh? Bake(Mesh source, int shapeIndex, out string reason)
    {
        reason = "Blendshapes requires mesh data and a valid shape.";
        if (source.IsDisposed) return null;
        int count = source.VertexCount;
        if (count > MeshPreviewWireframe.MaxSourceVertices || source.IndexCount > MeshPreviewWireframe.MaxSourceIndices
            || source.BlendShapeCount > MaxShapes || source.SubMeshCount > 4096)
        { reason = "Mesh exceeds the preview blendshape budget."; return null; }
        if (count == 0 || source.IndexCount == 0 || shapeIndex < 0 || shapeIndex >= source.BlendShapeCount) return null;
        var shape = source.BlendShapesForEngine[shapeIndex];
        var frames = shape?.Frames;
        if (frames == null || frames.Length == 0) return null;
        if (frames.Length > MaxFrames) { reason = "Shape exceeds the preview frame budget."; return null; }
        for (int i = 0; i < frames.Length; i++)
        {
            var frame = frames[i];
            if (frame == null || !float.IsFinite(frame.Weight) || (i > 0 && frame.Weight < frames[i - 1].Weight)
                || frame.DeltaVertices == null || frame.DeltaVertices.Length != count
                || !OptionalStream(frame.DeltaNormals, count) || !OptionalStream(frame.DeltaTangents, count))
            { reason = "Shape has invalid frames, weights or delta stream lengths."; return null; }
        }
        var sourceIndices = source.IndicesForEngine;
        for (int i = 0; i < sourceIndices.Length; i++)
            if (sourceIndices[i] >= count) { reason = "Mesh has an invalid vertex index."; return null; }
        long visited = 0;
        for (int i = 0; i < source.SubMeshCount; i++)
        {
            var sub = source.GetSubMesh(i);
            visited += sub.IndexCount;
            if (sub.IndexStart < 0 || sub.IndexCount < 0 || (long)sub.IndexStart + sub.IndexCount > sourceIndices.Length
                || visited > MeshPreviewWireframe.MaxSourceIndices
                || (sub.Topology == Topology.Triangles && sub.IndexCount % 3 != 0)
                || (sub.Topology == Topology.Quads && sub.IndexCount % 4 != 0)
                || (sub.Topology == Topology.Lines && sub.IndexCount % 2 != 0))
            { reason = "Mesh has an invalid submesh range or primitive count."; return null; }
        }
        if (!OptionalStream(source.NormalsForEngine, count) || !OptionalStream(source.TangentsForEngine, count)
            || !OptionalStream(source.UVForEngine, count) || !OptionalStream(source.UV2ForEngine, count)
            || !OptionalStream(source.ColorsForEngine, count) || !OptionalStream(source.Colors32ForEngine, count)) return null;

        // Same frame-resolution contract as runtime MorphLayout.ResolveLayers, for weight=100.
        ResolveFrames(frames, out int first, out float firstWeight, out int second, out float secondWeight);
        var a = frames[first]; var b = second >= 0 ? frames[second] : null;
        var positions = new Float3[count];
        var normals = source.HasNormals ? new Float3[count] : Array.Empty<Float3>();
        var tangents = source.HasTangents ? new Float4[count] : Array.Empty<Float4>();
        var sourcePositions = source.VerticesForEngine; var sourceNormals = source.NormalsForEngine; var sourceTangents = source.TangentsForEngine;
        Float3 min = new(float.MaxValue), max = new(float.MinValue);
        for (int i = 0; i < count; i++)
        {
            var position = sourcePositions[i] + Delta(a.DeltaVertices, i, firstWeight) + Delta(b?.DeltaVertices, i, secondWeight);
            positions[i] = position;
            if (!Finite(position)) { reason = "Shape produces nonfinite positions."; return null; }
            min = new Float3(MathF.Min(min.X, position.X), MathF.Min(min.Y, position.Y), MathF.Min(min.Z, position.Z));
            max = new Float3(MathF.Max(max.X, position.X), MathF.Max(max.Y, position.Y), MathF.Max(max.Z, position.Z));
            if (normals.Length != 0)
            {
                var normal = sourceNormals[i] + Delta(a.DeltaNormals, i, firstWeight) + Delta(b?.DeltaNormals, i, secondWeight);
                if (!Finite(normal)) { reason = "Shape produces nonfinite normals."; return null; }
                normals[i] = normal;
            }
            if (tangents.Length != 0)
            {
                var original = sourceTangents[i];
                var tangent = new Float3(original.X, original.Y, original.Z)
                    + Delta(a.DeltaTangents, i, firstWeight) + Delta(b?.DeltaTangents, i, secondWeight);
                if (!Finite(tangent) || !float.IsFinite(original.W)) { reason = "Shape produces nonfinite tangents."; return null; }
                tangents[i] = new Float4(tangent.X, tangent.Y, tangent.Z, original.W);
            }
        }
        var mesh = new Mesh
        {
            Name = "Preview blendshape", IndexFormat = source.IndexFormat,
            Vertices = positions,
            Indices = sourceIndices, MeshTopology = source.MeshTopology, bounds = new AABB(min, max),
        };
        // Empty optional streams mean absent attributes; Mesh setters require a full vertex stream.
        if (normals.Length != 0) mesh.Normals = normals;
        if (tangents.Length != 0) mesh.Tangents = tangents;
        if (source.HasUV) mesh.UV = source.UVForEngine;
        if (source.HasUV2) mesh.UV2 = source.UV2ForEngine;
        if (source.HasColors) mesh.Colors = source.ColorsForEngine;
        if (source.HasColors32) mesh.Colors32 = source.Colors32ForEngine;
        mesh.SetSubMeshCount(source.SubMeshCount);
        for (int i = 0; i < source.SubMeshCount; i++) mesh.SetSubMesh(i, source.GetSubMesh(i));
        reason = "";
        return mesh;
    }

    private static bool OptionalStream<T>(T[]? values, int count) => values == null || values.Length == 0 || values.Length == count;
    private static bool Finite(Float3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    private static Float3 Delta(Float3[]? values, int index, float weight) =>
        weight == 0f || values == null || values.Length == 0 ? Float3.Zero : values[index] * weight;

    private static void ResolveFrames(BlendShapeFrame[] frames, out int first, out float firstWeight, out int second, out float secondWeight)
    {
        first = 0; firstWeight = 0f; second = -1; secondWeight = 0f;
        if (frames.Length == 1 || 100f <= frames[0].Weight)
        { firstWeight = frames[0].Weight == 0f ? 0f : 100f / frames[0].Weight; return; }
        if (100f >= frames[frames.Length - 1].Weight)
        { first = frames.Length - 1; firstWeight = 1f; return; }
        while (first < frames.Length - 1 && frames[first + 1].Weight <= 100f) first++;
        second = first + 1;
        secondWeight = (100f - frames[first].Weight) / (frames[second].Weight - frames[first].Weight);
        firstWeight = 1f - secondWeight;
    }
}
