// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Clay.Importer;
using XEngine.Clay.Internal.Intermediate;
using XEngine.Vector;

namespace XEngine.Clay.PostProcess;

/// <summary>Reference MikkTSpace, preserving authored tangents and splitting corner seams.</summary>
internal sealed class CalcTangentSpaceStep : IPostProcess
{
    public PostProcessFlags Flag => PostProcessFlags.CalcTangentSpace;
    public string Name => "CalcTangentSpace";

    public void Execute(IntermediateScene scene, ImportContext context)
    {
        foreach (var mesh in scene.Meshes)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (mesh.Tangents is { Count: > 0 } || mesh.Normals is null || mesh.UVs[0] is null ||
                (mesh.PrimitiveKinds & PrimitiveKind.Triangle) == 0) continue;
            Generate(mesh);
        }
    }

    private static void Generate(IntermediateMesh mesh)
    {
        int oldCount = mesh.Positions.Count;
        var triangles = new List<uint>();
        for (int i = 0; i < mesh.Faces.Count; i++)
        {
            var indices = mesh.Faces[i].Indices;
            for (int c = 0; c < indices.Length; c++)
                if ((uint)indices[c] >= oldCount) throw new ArgumentException("Mesh face index is outside the vertex stream.");
            if (indices.Length == 3)
                for (int c = 0; c < 3; c++) triangles.Add((uint)indices[c]);
        }
        if (triangles.Count == 0) return;
        var result = TangentSpaceGenerator.Generate(mesh.Positions, mesh.Normals!, mesh.UVs[0]!, triangles);
        T[] Remap<T>(IReadOnlyList<T> stream, int stride = 1) =>
            TangentSpaceGenerator.Remap(stream, result.SourceVertices, oldCount, stride);

        // Build and validate all streams/faces before publishing any part of the new mesh.
        var positions = Remap(mesh.Positions);
        var normals = new List<Float3>(Remap(mesh.Normals!));
        var colors = mesh.Colors0 is null ? null : new List<Color>(Remap(mesh.Colors0));
        var uv = new List<Float2>?[Mesh.MaxUVChannels];
        for (int i = 0; i < uv.Length; i++)
            if (mesh.UVs[i] is { } values) uv[i] = new(Remap(values));
        if ((mesh.VertexJoints is null) != (mesh.VertexWeights is null))
            throw new ArgumentException("Skin joints and weights must both be present.");
        int[]? joints = mesh.VertexJoints is null ? null : Remap(mesh.VertexJoints, mesh.MaxInfluencesPerVertex);
        float[]? weights = mesh.VertexWeights is null ? null : Remap(mesh.VertexWeights, mesh.MaxInfluencesPerVertex);
        var shapes = new List<IntermediateBlendShape>(mesh.BlendShapes.Count);
        for (int i = 0; i < mesh.BlendShapes.Count; i++)
        {
            var original = mesh.BlendShapes[i];
            var shape = new IntermediateBlendShape { Name = original.Name, DefaultWeight = original.DefaultWeight };
            for (int f = 0; f < original.Frames.Count; f++)
            {
                var frame = original.Frames[f];
                shape.Frames.Add(new()
                {
                    Weight = frame.Weight, DeltaPositions = Remap(frame.DeltaPositions),
                    DeltaNormals = frame.DeltaNormals is null ? null : Remap(frame.DeltaNormals),
                    DeltaTangents = frame.DeltaTangents is null ? null : Remap(frame.DeltaTangents),
                });
            }
            shapes.Add(shape);
        }
        var faces = new IntermediateFace[mesh.Faces.Count];
        int corner = 0;
        for (int i = 0; i < faces.Length; i++)
        {
            var face = mesh.Faces[i];
            if (face.Indices.Length != 3) { faces[i] = face; continue; }
            faces[i] = face.WithIndices([(int)result.Indices[corner], (int)result.Indices[corner+1], (int)result.Indices[corner+2]]);
            corner += 3;
        }
        var tangents = new List<Float4>(result.Tangents);
        mesh.Positions.Clear(); mesh.Positions.AddRange(positions);
        mesh.Normals = normals; mesh.Tangents = tangents; mesh.Colors0 = colors;
        for (int i = 0; i < uv.Length; i++) mesh.UVs[i] = uv[i];
        mesh.VertexJoints = joints; mesh.VertexWeights = weights;
        mesh.BlendShapes.Clear(); mesh.BlendShapes.AddRange(shapes);
        for (int i = 0; i < faces.Length; i++) mesh.Faces[i] = faces[i];
    }
}
