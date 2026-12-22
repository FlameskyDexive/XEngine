// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Clay.Importer;
using XEngine.Clay.Internal.Intermediate;

namespace XEngine.Clay.PostProcess;

/// <summary>
/// Reorders triangle indices for better post-transform vertex-cache reuse, using a port of
/// "Tipsify" (Sander, Nehab, Barczak 2007).
/// </summary>
/// <remarks>
/// Operates only on triangle faces; lines and points are left alone. Vertex order is not changed,
/// so this step is safe to run after <see cref="JoinIdenticalVerticesStep"/> without invalidating
/// references in other steps.
/// </remarks>
internal sealed class ImproveCacheLocalityStep : IPostProcess
{
    public PostProcessFlags Flag => PostProcessFlags.ImproveCacheLocality;
    public string Name => "ImproveCacheLocality";

    /// <summary>FIFO cache size used to score vertex reuse (typical GPU post-T&amp;L cache size).</summary>
    private const int CacheSize = 32;

    // Limit scoring work for high-valence vertices. The scan cursor below advances
    // past emitted triangles only once, so even a large fan stays bounded.
    private const int MaxCandidatesPerFan = 128;

    public void Execute(IntermediateScene scene, ImportContext context)
    {
        foreach (var mesh in scene.Meshes)
            OptimizeOne(mesh);
        _ = context;
    }

    private static void OptimizeOne(IntermediateMesh mesh)
    {
        // A material's first appearance determines the baked submesh slot.
        // Keep each effective material in its original face slots so existing
        // renderer material overrides continue to address the same geometry.
        var groups = new Dictionary<int, List<int>>();
        bool hasOptimizableGroup = false;
        for (int i = 0; i < mesh.Faces.Count; i++)
        {
            var face = mesh.Faces[i];
            if (face.Indices.Length != 3) continue;
            int material = mesh.MaterialForFace(face);
            if (!groups.TryGetValue(material, out var indices))
                groups.Add(material, indices = new List<int>());
            indices.Add(i);
            if (indices.Count == 2) hasOptimizableGroup = true;
        }
        if (mesh.SourcePolygons is { } polygons && polygons.Length != mesh.Faces.Count)
            throw new InvalidDataException("SourcePolygons must correspond to the face list.");
        if (!hasOptimizableGroup) return;
        // Multiple material groups can otherwise each allocate arrays sized to
        // the entire mesh. Map only the vertices used by each group in O(V + T).
        int[]? vertexMap = groups.Count > 1 ? new int[mesh.Positions.Count] : null;
        int[]? vertexStamp = vertexMap is null ? null : new int[mesh.Positions.Count];
        int groupStamp = 0;
        foreach (var indices in groups.Values)
            OptimizeGroup(mesh, indices, vertexMap, vertexStamp, ++groupStamp);
    }

    private static void OptimizeGroup(IntermediateMesh mesh, List<int> triIndex, int[]? vertexMap, int[]? vertexStamp, int groupStamp)
    {
        if (triIndex.Count <= 1) return;

        int vertexCount = vertexMap is null ? mesh.Positions.Count : 0;
        int triCount = triIndex.Count;

        int[] triVerts = new int[triCount * 3];
        var sourceFaces = new IntermediateFace[triCount];
        int[]? sourcePolygons = mesh.SourcePolygons is null ? null : new int[triCount];
        for (int i = 0; i < triCount; i++)
        {
            sourceFaces[i] = mesh.Faces[triIndex[i]];
            if (sourcePolygons is not null) sourcePolygons[i] = mesh.SourcePolygons![triIndex[i]];
            var face = sourceFaces[i].Indices;
            for (int j = 0; j < 3; j++)
            {
                int vertex = face[j];
                if ((uint)vertex >= (uint)mesh.Positions.Count)
                    throw new InvalidDataException($"Face index {vertex} is outside the vertex range.");
                if (vertexMap is not null)
                {
                    if (vertexStamp![vertex] != groupStamp)
                    {
                        vertexStamp[vertex] = groupStamp;
                        vertexMap[vertex] = vertexCount++;
                    }
                    vertex = vertexMap[vertex];
                }
                triVerts[i * 3 + j] = vertex;
            }
        }

        int[] outTriSource = ComputeTriangleOrder(triVerts, vertexCount);

        // Write only this material's slots; non-triangles and all other material
        // slots remain untouched. Keep per-face source IDs with their faces.
        for (int i = 0; i < triCount; i++)
        {
            int slot = triIndex[i];
            int source = outTriSource[i];
            mesh.Faces[slot] = sourceFaces[source];
            if (sourcePolygons is not null) mesh.SourcePolygons![slot] = sourcePolygons[source];
        }
    }

    /// <summary>Reorder a packed triangle range after downstream geometry processing.
    /// The caller owns and reuses the vertex maps across submeshes; groupStamp must be nonzero
    /// and unique for each call using that workspace. The input is unchanged on validation failure.</summary>
    internal static void ReorderTriangleRange(uint[] indices, int start, int count,
        int[] vertexMap, int[] vertexStamp, int groupStamp)
    {
        ArgumentNullException.ThrowIfNull(indices);
        ArgumentNullException.ThrowIfNull(vertexMap);
        ArgumentNullException.ThrowIfNull(vertexStamp);
        if (vertexMap.Length != vertexStamp.Length || groupStamp <= 0)
            throw new ArgumentException("Invalid vertex-map workspace or group stamp.");
        if (start < 0 || count < 0 || start > indices.Length - count || count % 3 != 0)
            throw new ArgumentOutOfRangeException(nameof(count), "Triangle range is outside the index buffer or incomplete.");
        // Validate even small ranges so malformed input never silently succeeds.
        for (int i = start; i < start + count; i++)
            if (indices[i] >= (uint)vertexMap.Length)
                throw new InvalidDataException($"Face index {indices[i]} is outside the vertex range.");
        if (count <= 3) return;

        int[] triVerts = new int[count];
        int vertexCount = 0;
        for (int i = 0; i < count; i++)
        {
            int vertex = (int)indices[start + i];
            if (vertexStamp[vertex] != groupStamp)
            {
                vertexStamp[vertex] = groupStamp;
                vertexMap[vertex] = vertexCount++;
            }
            triVerts[i] = vertexMap[vertex];
        }
        int[] order = ComputeTriangleOrder(triVerts, vertexCount);
        bool changed = false;
        for (int i = 0; i < order.Length; i++)
            if (order[i] != i) { changed = true; break; }
        if (!changed) return;
        var original = new uint[count];
        Array.Copy(indices, start, original, 0, count);
        for (int i = 0; i < order.Length; i++)
        {
            int src = order[i] * 3, dst = start + i * 3;
            indices[dst] = original[src]; indices[dst + 1] = original[src + 1]; indices[dst + 2] = original[src + 2];
        }
    }

    private static int[] ComputeTriangleOrder(int[] triVerts, int vertexCount)
    {
        int triCount = triVerts.Length / 3;
        // Build per-vertex triangle adjacency.
        int[] valence = new int[vertexCount];
        for (int t = 0; t < triCount * 3; t++)
            valence[triVerts[t]]++;

        int[] offsets = new int[vertexCount + 1];
        for (int v = 0; v < vertexCount; v++)
            offsets[v + 1] = offsets[v] + valence[v];

        int[] cursor = new int[vertexCount];
        int[] adjTri = new int[triCount * 3];
        for (int t = 0; t < triCount; t++)
        {
            int v0 = triVerts[t * 3 + 0];
            int v1 = triVerts[t * 3 + 1];
            int v2 = triVerts[t * 3 + 2];
            adjTri[offsets[v0] + cursor[v0]++] = t;
            adjTri[offsets[v1] + cursor[v1]++] = t;
            adjTri[offsets[v2] + cursor[v2]++] = t;
        }
        // Reuse the adjacency construction cursors as monotonic scan positions.
        Array.Clear(cursor);

        // Tipsify state.
        int[] liveTris = new int[vertexCount];
        Array.Copy(valence, liveTris, vertexCount);

        int[] cacheTime = new int[vertexCount];
        Array.Fill(cacheTime, -1);

        bool[] triEmitted = new bool[triCount];

        int[] outTriSource = new int[triCount];
        int emittedCount = 0;
        int timeStamp = CacheSize + 1;
        int next = 0;

        int fanningVertex = -1;
        int lastTri = -1;

        for (int writeTri = 0; writeTri < triCount; writeTri++)
        {
            if (fanningVertex < 0)
            {
                // Skip-back: find the next un-emitted triangle starting at `next`.
                while (next < triCount && triEmitted[next]) next++;
                if (next >= triCount) break;
                int t = next++;
                EmitTri(t, triVerts, emittedCount++, triEmitted, liveTris, cacheTime, ref timeStamp, outTriSource);
                lastTri = t;
                fanningVertex = NextFan(triVerts, t, liveTris, cacheTime, timeStamp);
            }
            else
            {
                int bestTri = -1;
                int bestPriority = int.MinValue;
                // For large fans, also look around the last triangle's other
                // vertices. That finds shared edges even when the fan's input
                // faces are shuffled and its bounded window misses them.
                bool largeFan = offsets[fanningVertex + 1] - offsets[fanningVertex] > MaxCandidatesPerFan;
                int scanVertices = largeFan ? 4 : 1;
                for (int candidateVertex = 0; candidateVertex < scanVertices; candidateVertex++)
                {
                    int vertex = candidateVertex == 0 ? fanningVertex : triVerts[lastTri * 3 + candidateVertex - 1];
                    if (candidateVertex > 0 && vertex == fanningVertex) continue;
                    int start = offsets[vertex] + cursor[vertex];
                    int end = offsets[vertex + 1];
                    while (start < end && triEmitted[adjTri[start]]) start++;
                    cursor[vertex] = start - offsets[vertex];
                    int scanEnd = start + Math.Min(end - start, MaxCandidatesPerFan);
                    for (int i = start; i < scanEnd; i++)
                    {
                        int t = adjTri[i];
                        if (triEmitted[t]) continue;
                        int priority = TriScore(t, triVerts, cacheTime, timeStamp, liveTris);
                        if (priority > bestPriority)
                        {
                            bestPriority = priority;
                            bestTri = t;
                        }
                    }
                }
                if (bestTri < 0)
                {
                    fanningVertex = -1;
                    writeTri--;
                    continue;
                }
                EmitTri(bestTri, triVerts, emittedCount++, triEmitted, liveTris, cacheTime, ref timeStamp, outTriSource);
                lastTri = bestTri;
                fanningVertex = NextFan(triVerts, bestTri, liveTris, cacheTime, timeStamp);
            }
        }

        return outTriSource;
    }

    private static void EmitTri(
        int t,
        int[] triVerts,
        int emittedIndex,
        bool[] triEmitted,
        int[] liveTris,
        int[] cacheTime,
        ref int timeStamp,
        int[] outTriSource)
    {
        triEmitted[t] = true;
        // The reorder is why this is recorded: emitted slot n is no longer source triangle n, so
        // anything carried per triangle (its material) needs the mapping back.
        outTriSource[emittedIndex] = t;
        for (int k = 0; k < 3; k++)
        {
            int v = triVerts[t * 3 + k];
            liveTris[v]--;
            if (timeStamp - cacheTime[v] > CacheSize)
                cacheTime[v] = timeStamp++;
        }
    }

    private static int TriScore(int t, int[] triVerts, int[] cacheTime, int timeStamp, int[] liveTris)
    {
        int sum = 0;
        for (int k = 0; k < 3; k++)
        {
            int v = triVerts[t * 3 + k];
            int age = timeStamp - cacheTime[v];
            int s = age < CacheSize ? 750 - 10 * age : 0;
            // Bonus for vertices that still have many triangles waiting to be emitted: prefer to
            // peel off frequently-shared vertices first.
            s += 200 - 10 * Math.Min(liveTris[v], 19);
            sum += s;
        }
        return sum;
    }

    private static int NextFan(int[] triVerts, int t, int[] liveTris, int[] cacheTime, int timeStamp)
    {
        // Choose the vertex of t with the most remaining live triangles and the freshest cache time
        // as the fan center for the next iteration.
        int best = -1;
        int bestScore = int.MinValue;
        for (int k = 0; k < 3; k++)
        {
            int v = triVerts[t * 3 + k];
            if (liveTris[v] <= 0) continue;
            int score = liveTris[v] * 100 - (timeStamp - cacheTime[v]);
            if (score > bestScore)
            {
                bestScore = score;
                best = v;
            }
        }
        return best;
    }
}
