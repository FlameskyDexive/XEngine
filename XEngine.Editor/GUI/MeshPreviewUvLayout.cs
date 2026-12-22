using System;
using System.IO;

using XEngine.Runtime;
using XEngine.Runtime.AssetImporting;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.GUI;

/// <summary>Bounded subject-owned UV lines; navigation only changes the projection uniform.</summary>
internal sealed class MeshPreviewUvLayout : IDisposable
{
    internal const int GridVertexCount = 52;
    internal readonly GameObject Object;
    internal readonly Material Material;
    internal readonly Shader Shader;
    internal Mesh Mesh { get; private set; }

    internal MeshPreviewUvLayout(GameObject owner, Mesh mesh)
    {
        Mesh = mesh;
        Shader = LoadShader();
        Material = new Material(Shader);
        Object = new GameObject("MeshPreviewUvLayout") { HideFlags = HideFlags.HideAndDontSave };
        var renderer = Object.AddComponent<MeshRenderer>();
        renderer.Mesh = mesh;
        renderer.Material = Material;
        Object.SetParent(owner, worldPositionStays: false);
    }

    internal void ReplaceMesh(Mesh mesh)
    {
        var previous = Mesh;
        Mesh = mesh;
        Object.GetComponent<MeshRenderer>()!.Mesh = mesh;
        previous.Dispose();
    }

    internal static Mesh? BuildMesh(Mesh source, Mesh edges, int channel, out string reason)
    {
        reason = "UV Layout requires a UV channel and complete surface edges.";
        if (source.IsDisposed || edges.IsDisposed) return null;
        if (channel != 0 && channel != 1) return null;
        if (source.VertexCount > MeshPreviewWireframe.MaxSourceVertices
            || source.IndexCount > MeshPreviewWireframe.MaxSourceIndices
            || edges.IndexCount > MeshPreviewWireframe.MaxEdges * 2)
        { reason = "Mesh exceeds the preview UV layout budget."; return null; }
        var uv = channel == 0 ? source.UVForEngine : source.UV2ForEngine;
        if (uv.Length == 0 || uv.Length != source.VertexCount || edges.IndexCount == 0) return null;
        for (int i = 0; i < uv.Length; i++)
            if (!float.IsFinite(uv[i].X) || !float.IsFinite(uv[i].Y))
            { reason = "UV Layout contains nonfinite coordinates."; return null; }
        var edgeIndices = edges.IndicesForEngine;
        for (int i = 0; i < edgeIndices.Length; i++)
            if (edgeIndices[i] >= uv.Length) return null;

        var positions = new Float3[uv.Length + GridVertexCount];
        var colors = new Color[positions.Length];
        var indices = new uint[edgeIndices.Length + GridVertexCount];
        int grid = 0;
        for (int tick = -16; tick <= 24; tick++)
        {
            float coordinate = tick / 8f;
            bool major = tick % 8 == 0;
            if (!major && (tick < 0 || tick > 8)) continue;
            float min = major ? -2f : 0f, max = major ? 3f : 1f;
            var color = new Color(.6f, .6f, .7f, major ? 1f : .5f);
            Point(new Float3(min, coordinate, 0f), color);
            Point(new Float3(max, coordinate, 0f), color);
            Point(new Float3(coordinate, min, 0f), color);
            Point(new Float3(coordinate, max, 0f), color);
        }
        for (int i = 0; i < uv.Length; i++)
        {
            positions[i + GridVertexCount] = new Float3(uv[i].X, uv[i].Y, 0f);
            colors[i + GridVertexCount] = new Color(1f, 1f, .75f, 1f);
        }
        for (int i = 0; i < edgeIndices.Length; i++)
            indices[i + GridVertexCount] = edgeIndices[i] + GridVertexCount;
        reason = "";
        return new Mesh
        {
            Name = "Preview UV layout", IndexFormat = IndexFormat.UInt32,
            Vertices = positions, Colors = colors, Indices = indices, MeshTopology = Topology.Lines,
            // Projection is applied by the private shader. Keep the source's culling bounds
            // under the same normalized owner and unchanged, framed 3D camera.
            bounds = source.bounds,
        };

        void Point(Float3 position, Color color)
        { positions[grid] = position; colors[grid] = color; indices[grid] = (uint)grid; grid++; }
    }

    internal static Shader LoadShader()
    {
        using var stream = typeof(MeshPreviewUvLayout).Assembly.GetManifestResourceStream(
            "XEngine.Editor.Resources.MeshPreviewUvLayout.shader")!;
        using var reader = new StreamReader(stream);
        if (!ShaderParser.ParseShader("MeshPreviewUvLayout.shader", reader.ReadToEnd(),
            static path => { try { return EmbeddedResources.ReadAllText(path); } catch { return null; } }, out var shader))
            throw new InvalidOperationException("Cannot load the Mesh UV layout shader.");
        return shader!;
    }

    public void Dispose()
    { Object.Dispose(); Mesh.Dispose(); Material.Dispose(); Shader.Dispose(); }
}
