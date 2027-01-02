// This file is part of the XEngine Game Engine (com.xengine.tile3d package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Tile3D;

/// <summary>Configuration for procedural 3D extruded tile mesh generation.</summary>
public struct TileMeshBuildOptions
{
    public float CellSize;
    public float WallHeight;
    public float BaseY;
    public float UvScale;
    public bool GenerateWalls;
    public bool MergeCoplanarRuns;
    public bool GenerateBottomCap;
    public bool SkipTopCap;

    public static TileMeshBuildOptions Default => new()
    {
        CellSize = 1f,
        WallHeight = 1.25f,
        BaseY = 0f,
        UvScale = 1f,
        GenerateWalls = true,
        MergeCoplanarRuns = true,
        GenerateBottomCap = false,
    };
}

/// <summary>Raw mesh payload produced per chunk before uploading to an engine <see cref="Mesh"/>.</summary>
public sealed class TileChunkMeshData
{
    public int ChunkX { get; }
    public int ChunkY { get; }
    public Float3[] Vertices { get; }
    public Float3[] Normals { get; }
    public Float2[] UVs { get; }
    public uint[] Indices { get; }
    public int TriangleCount => Indices.Length / 3;
    public bool IsEmpty => Indices.Length == 0;

    public TileChunkMeshData(int chunkX, int chunkY, Float3[] vertices, Float3[] normals, Float2[] uvs, uint[] indices)
    {
        ChunkX = chunkX;
        ChunkY = chunkY;
        Vertices = vertices;
        Normals = normals;
        UVs = uvs;
        Indices = indices;
    }

    public Mesh ToEngineMesh(string name)
    {
        Mesh mesh = new()
        {
            Name = name,
            Vertices = Vertices,
            Normals = Normals,
            UV = UVs,
            Indices = Indices,
        };
        mesh.RecalculateBounds();
        return mesh;
    }
}

/// <summary>
/// Generates extruded 3D tile geometry directly from a <see cref="TileGrid2D"/> without requiring
/// external mesh assets. Supports chunked partitioning, exposed skirt walls, world-space tiled UVs,
/// and horizontal strip merging for lower triangle counts.
/// </summary>
public static class TileMeshBuilder
{
    public static TileChunkMeshData BuildChunk(
        TileGrid2D grid,
        int startX,
        int startY,
        int endX,
        int endY,
        int chunkX,
        int chunkY,
        in TileMeshBuildOptions options)
    {
        if (grid == null) throw new ArgumentNullException(nameof(grid));
        startX = Math.Clamp(startX, 0, grid.Width);
        startY = Math.Clamp(startY, 0, grid.Height);
        endX = Math.Clamp(endX, startX, grid.Width);
        endY = Math.Clamp(endY, startY, grid.Height);

        List<Float3> verts = new();
        List<Float3> normals = new();
        List<Float2> uvs = new();
        List<uint> indices = new();

        float cell = MathF.Max(0.01f, options.CellSize);
        float baseY = options.BaseY;
        float topY = baseY + MathF.Max(0f, options.WallHeight);
        float uvScale = options.UvScale > 0f ? options.UvScale : 1f;

        // Top (and optional bottom) faces: optionally merge horizontal occupied runs per row.
        if (!options.SkipTopCap || options.GenerateBottomCap)
        for (int y = startY; y < endY; y++)
        {
            int x = startX;
            while (x < endX)
            {
                if (!grid.Get(x, y))
                {
                    x++;
                    continue;
                }

                int runEnd = x + 1;
                if (options.MergeCoplanarRuns)
                {
                    while (runEnd < endX && grid.Get(runEnd, y)) runEnd++;
                }

                float x0 = x * cell;
                float x1 = runEnd * cell;
                float z0 = y * cell;
                float z1 = (y + 1) * cell;

                if (!options.SkipTopCap)
                {
                    AddQuad(
                        verts, normals, uvs, indices,
                        new Float3(x0, topY, z0),
                        new Float3(x0, topY, z1),
                        new Float3(x1, topY, z1),
                        new Float3(x1, topY, z0),
                        new Float3(0f, 1f, 0f),
                        new Float2(x0 * uvScale, z0 * uvScale),
                        new Float2(x0 * uvScale, z1 * uvScale),
                        new Float2(x1 * uvScale, z1 * uvScale),
                        new Float2(x1 * uvScale, z0 * uvScale));
                }

                if (options.GenerateBottomCap)
                {
                    AddQuad(
                        verts, normals, uvs, indices,
                        new Float3(x0, baseY, z1),
                        new Float3(x0, baseY, z0),
                        new Float3(x1, baseY, z0),
                        new Float3(x1, baseY, z1),
                        new Float3(0f, -1f, 0f),
                        new Float2(x0 * uvScale, z1 * uvScale),
                        new Float2(x0 * uvScale, z0 * uvScale),
                        new Float2(x1 * uvScale, z0 * uvScale),
                        new Float2(x1 * uvScale, z1 * uvScale));
                }

                x = runEnd;
            }
        }

        // Exposed skirt walls on boundaries between occupied and empty cells.
        if (options.GenerateWalls && topY > baseY + 1e-4f)
        {
            for (int y = startY; y < endY; y++)
            {
                for (int x = startX; x < endX; x++)
                {
                    if (!grid.Get(x, y)) continue;
                    float x0 = x * cell;
                    float x1 = (x + 1) * cell;
                    float z0 = y * cell;
                    float z1 = (y + 1) * cell;

                    if (!grid.Get(x, y - 1)) // South (-Z)
                    {
                        AddQuad(
                            verts, normals, uvs, indices,
                            new Float3(x0, baseY, z0),
                            new Float3(x0, topY, z0),
                            new Float3(x1, topY, z0),
                            new Float3(x1, baseY, z0),
                            new Float3(0f, 0f, -1f),
                            new Float2(x0 * uvScale, baseY * uvScale),
                            new Float2(x0 * uvScale, topY * uvScale),
                            new Float2(x1 * uvScale, topY * uvScale),
                            new Float2(x1 * uvScale, baseY * uvScale));
                    }

                    if (!grid.Get(x, y + 1)) // North (+Z)
                    {
                        AddQuad(
                            verts, normals, uvs, indices,
                            new Float3(x1, baseY, z1),
                            new Float3(x1, topY, z1),
                            new Float3(x0, topY, z1),
                            new Float3(x0, baseY, z1),
                            new Float3(0f, 0f, 1f),
                            new Float2(x1 * uvScale, baseY * uvScale),
                            new Float2(x1 * uvScale, topY * uvScale),
                            new Float2(x0 * uvScale, topY * uvScale),
                            new Float2(x0 * uvScale, baseY * uvScale));
                    }

                    if (!grid.Get(x - 1, y)) // West (-X)
                    {
                        AddQuad(
                            verts, normals, uvs, indices,
                            new Float3(x0, baseY, z1),
                            new Float3(x0, topY, z1),
                            new Float3(x0, topY, z0),
                            new Float3(x0, baseY, z0),
                            new Float3(-1f, 0f, 0f),
                            new Float2(z1 * uvScale, baseY * uvScale),
                            new Float2(z1 * uvScale, topY * uvScale),
                            new Float2(z0 * uvScale, topY * uvScale),
                            new Float2(z0 * uvScale, baseY * uvScale));
                    }

                    if (!grid.Get(x + 1, y)) // East (+X)
                    {
                        AddQuad(
                            verts, normals, uvs, indices,
                            new Float3(x1, baseY, z0),
                            new Float3(x1, topY, z0),
                            new Float3(x1, topY, z1),
                            new Float3(x1, baseY, z1),
                            new Float3(1f, 0f, 0f),
                            new Float2(z0 * uvScale, baseY * uvScale),
                            new Float2(z0 * uvScale, topY * uvScale),
                            new Float2(z1 * uvScale, topY * uvScale),
                            new Float2(z1 * uvScale, baseY * uvScale));
                    }
                }
            }
        }

        return new TileChunkMeshData(chunkX, chunkY, verts.ToArray(), normals.ToArray(), uvs.ToArray(), indices.ToArray());
    }

    public static List<TileChunkMeshData> BuildAllChunks(
        TileGrid2D grid,
        int chunkSize,
        in TileMeshBuildOptions options)
    {
        if (grid == null) throw new ArgumentNullException(nameof(grid));
        int size = Math.Max(1, chunkSize);
        int chunksX = (grid.Width + size - 1) / size;
        int chunksY = (grid.Height + size - 1) / size;
        List<TileChunkMeshData> result = new(chunksX * chunksY);

        for (int cy = 0; cy < chunksY; cy++)
        {
            for (int cx = 0; cx < chunksX; cx++)
            {
                int sx = cx * size;
                int sy = cy * size;
                result.Add(BuildChunk(grid, sx, sy, sx + size, sy + size, cx, cy, in options));
            }
        }
        return result;
    }

    private static void AddQuad(
        List<Float3> verts,
        List<Float3> normals,
        List<Float2> uvs,
        List<uint> indices,
        Float3 v0,
        Float3 v1,
        Float3 v2,
        Float3 v3,
        Float3 normal,
        Float2 uv0,
        Float2 uv1,
        Float2 uv2,
        Float2 uv3)
    {
        uint start = (uint)verts.Count;
        verts.Add(v0);
        verts.Add(v1);
        verts.Add(v2);
        verts.Add(v3);
        normals.Add(normal);
        normals.Add(normal);
        normals.Add(normal);
        normals.Add(normal);
        uvs.Add(uv0);
        uvs.Add(uv1);
        uvs.Add(uv2);
        uvs.Add(uv3);
        indices.Add(start);
        indices.Add(start + 1);
        indices.Add(start + 2);
        indices.Add(start);
        indices.Add(start + 2);
        indices.Add(start + 3);
    }
}
