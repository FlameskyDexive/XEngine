using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Runtime;
using XEngine.Runtime.AssetImporting;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.GUI;

/// <summary>Subject-owned, portable line overlay for the independent Mesh preview.</summary>
internal sealed class MeshPreviewWireframe : IDisposable
{
    internal const int MaxSourceIndices = 600_000;
    internal const int MaxSourceVertices = 600_000;
    internal const int MaxEdges = 262_144;
    internal readonly GameObject Object;
    internal readonly Mesh Mesh;
    internal readonly Material Material;
    internal readonly Shader Shader;

    private MeshPreviewWireframe(GameObject owner, Mesh edges, Shader shader)
    {
        Mesh = edges;
        Shader = shader;
        Material = new Material(shader);
        Object = new GameObject("MeshPreviewWireframe") { HideFlags = HideFlags.HideAndDontSave };
        var renderer = Object.AddComponent<MeshRenderer>();
        renderer.Mesh = edges;
        renderer.Material = Material;
        Object.SetParent(owner, worldPositionStays: false);
    }

    internal static MeshPreviewWireframe? Create(Mesh source, GameObject owner, out string reason)
    {
        var edges = BuildEdges(source, out reason);
        if (edges == null) return null;
        Shader? shader = null;
        try { shader = LoadShader(); return new MeshPreviewWireframe(owner, edges, shader); }
        catch { shader?.Dispose(); edges.Dispose(); throw; }
    }

    internal static Mesh? BuildEdges(Mesh source, out string reason)
    {
        reason = "Wireframe requires triangle surfaces.";
        if (source.IndexCount > MaxSourceIndices || source.VertexCount > MaxSourceVertices)
        { reason = "Mesh exceeds the preview wireframe budget."; return null; }
        var vertices = source.VerticesForEngine;
        var indices = source.IndicesForEngine;
        if (vertices.Length == 0 || indices.Length == 0) return null;

        var seen = new HashSet<(uint A, uint B)>();
        var edges = new List<uint>(Math.Min(indices.Length, MaxEdges * 2));
        string failureReason = "";
        long visitedIndices = 0;
        for (int s = 0; s < source.SubMeshCount; s++)
        {
            var sub = source.GetSubMesh(s);
            if (sub.IndexStart < 0 || sub.IndexCount < 0 || (long)sub.IndexStart + sub.IndexCount > indices.Length)
            { reason = "Mesh contains an invalid submesh range."; return null; }
            int start = sub.IndexStart, end = start + sub.IndexCount;
            visitedIndices += sub.IndexCount;
            if (visitedIndices > MaxSourceIndices)
            { reason = "Mesh exceeds the preview wireframe budget."; return null; }
            switch (sub.Topology)
            {
                case Topology.Triangles:
                    if (sub.IndexCount % 3 != 0) { reason = "Mesh contains incomplete triangles."; return null; }
                    for (int i = start; i < end; i += 3)
                        if (!Triangle(indices[i], indices[i + 1], indices[i + 2])) { reason = failureReason; return null; }
                    break;
                case Topology.TriangleStrip:
                    for (int i = start; i + 2 < end; i++)
                        if (!Triangle(indices[i], indices[i + 1], indices[i + 2])) { reason = failureReason; return null; }
                    break;
                case Topology.TriangleFan:
                    for (int i = start + 1; i + 1 < end; i++)
                        if (!Triangle(indices[start], indices[i], indices[i + 1])) { reason = failureReason; return null; }
                    break;
                case Topology.Quads:
                    if (sub.IndexCount % 4 != 0) { reason = "Mesh contains incomplete quads."; return null; }
                    for (int i = start; i < end; i += 4)
                        if (!Edge(indices[i], indices[i + 1]) || !Edge(indices[i + 1], indices[i + 2])
                            || !Edge(indices[i + 2], indices[i + 3]) || !Edge(indices[i + 3], indices[i])) { reason = failureReason; return null; }
                    break;
                // Already linear/point primitives need no triangle overlay.
                case Topology.Lines: case Topology.LineStrip: case Topology.LineLoop: case Topology.Points:
                    break;
                default: reason = "Mesh topology has no wireframe preview."; return null;
            }
        }
        if (edges.Count == 0) return null;
        reason = "";
        return new Mesh
        {
            Name = "Preview triangle edges", IndexFormat = IndexFormat.UInt32,
            Vertices = vertices, Indices = edges.ToArray(), MeshTopology = Topology.Lines, bounds = source.bounds,
        };

        bool Triangle(uint a, uint b, uint c)
        {
            if (a >= vertices.Length || b >= vertices.Length || c >= vertices.Length)
            { failureReason = "Mesh contains an invalid vertex index."; return false; }
            // Degenerate strip restart triangles do not have visible edges.
            if (a == b || b == c || c == a) return true;
            return Edge(a, b) && Edge(b, c) && Edge(c, a);
        }
        bool Edge(uint a, uint b)
        {
            if (a >= vertices.Length || b >= vertices.Length)
            { failureReason = "Mesh contains an invalid vertex index."; return false; }
            if (a == b) return true;
            // Mixing both indices avoids the XOR collisions of packed ulong keys
            // on sequential triangle edges; equality remains the exact vertex pair.
            var key = a < b ? (a, b) : (b, a);
            if (seen.Contains(key)) return true;
            if (seen.Count >= MaxEdges)
            { failureReason = "Mesh exceeds the preview wireframe budget."; return false; }
            seen.Add(key); edges.Add(a); edges.Add(b); return true;
        }
    }

    internal static Shader LoadShader()
    {
        using var stream = typeof(MeshPreviewWireframe).Assembly.GetManifestResourceStream(
            "XEngine.Editor.Resources.MeshPreviewWireframe.shader")!;
        using var reader = new StreamReader(stream);
        if (!ShaderParser.ParseShader("MeshPreviewWireframe.shader", reader.ReadToEnd(),
            static path => { try { return EmbeddedResources.ReadAllText(path); } catch { return null; } }, out var shader))
            throw new InvalidOperationException("Cannot load the Mesh preview wireframe shader.");
        return shader!;
    }

    public void Dispose()
    {
        Object.Dispose();
        Material.Dispose();
        Mesh.Dispose();
        Shader.Dispose();
    }
}
