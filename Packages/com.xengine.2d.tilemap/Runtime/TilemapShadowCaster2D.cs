// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Numerics;
using XEngine.Runtime.Rendering;
using XEngine.Tilemaps;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Projects shared TileSet occlusion without creating per-cell components or physics bodies.</summary>
[ExecuteAlways, RequireComponent(typeof(Tilemap)), AddComponentMenu("2D/Tilemap Shadow Caster 2D")]
public sealed class TilemapShadowCaster2D : MonoBehaviour, IShadowSource2D
{
    public RenderingLayerMask ShadowLayers = RenderingLayerMask.Everything;
    [NonSerialized] private Tilemap? _map;
    [NonSerialized] private readonly List<ShadowGeometry2D> _preview = [];
    [field: NonSerialized] public int RebuiltChunks { get; internal set; }
    [field: NonSerialized] public int EdgeCount { get; internal set; }

    public override void OnEnable()
    {
        _map = GetComponent<Tilemap>();
        ShadowCaster2DSystem.Instance.RegisterSource(this);
    }

    public override void OnDisable()
    {
        ShadowCaster2DSystem.Instance.UnregisterSource(this);
        _map?.ReleaseShadows(this);
        _map = null;
        _preview.Clear();
    }

    public override void OnDispose()
    {
        OnDisable();
        base.OnDispose();
    }

    public void CollectShadows(List<ShadowGeometry2D> output)
    {
        RebuiltChunks = EdgeCount = 0;
        if (_map is { IsDisposed: false, Enabled: true } && GameObject.EnabledInHierarchy)
            _map.CollectShadowChunks(this, output);
    }

    public override void DrawGizmosSelected()
    {
        _preview.Clear();
        CollectShadows(_preview);
        float z = Transform.Position.Z;
        foreach (var chunk in _preview)
            for (int i = 0; i < chunk.Count; i++)
            {
                var edge = chunk[i];
                Debug.DrawLine(new(edge.A.X, edge.A.Y, z), new(edge.B.X, edge.B.Y, z), new Color(1f, .6f, .15f, 1f));
            }
        _preview.Clear();
    }
}

public partial class Tilemap
{
    [NonSerialized] private TilemapShadowCaster2D? _shadowSource;
    [NonSerialized] private TileSet? _shadowSet;
    [NonSerialized] private TilemapCollider2D? _shadowCollider;
    [NonSerialized] private uint _shadowSetVersion, _shadowBrushVersion, _shadowRuleVersion;
    [NonSerialized] private Float4x4 _shadowMatrix;
    [NonSerialized] private Float3 _shadowSize;
    [NonSerialized] private GridLayout _shadowLayout;
    [NonSerialized] private readonly List<TilemapCollider2D> _shadowColliders = [];

    internal void ReleaseShadows(TilemapShadowCaster2D source)
    {
        if (!ReferenceEquals(_shadowSource, source)) return;
        _shadowSource = null;
        _shadowSet = null;
        _shadowCollider = null;
        _shadowColliders.Clear();
        foreach (var chunk in _chunks.Values) chunk.Shadows = null;
    }

    internal void CollectShadowChunks(TilemapShadowCaster2D source, List<ShadowGeometry2D> output)
    {
        if (TileSet.Res is not { } set)
        {
            ReleaseShadows(source);
            return;
        }
        EnsureIndex();
        var grid = LayoutGrid;
        var world = Transform.LocalToWorldMatrix;
        var size = grid?.CellSize ?? new Float3(1, 1, 0);
        var layout = grid?.Layout ?? GridLayout.Rectangle;
        GameObject.GetComponents(_shadowColliders);
        var collider = _shadowColliders.Count == 0 ? null : _shadowColliders[0];
        bool rebuild = !ReferenceEquals(_shadowSource, source) || !ReferenceEquals(_shadowSet, set) ||
            _shadowSetVersion != set.Version || _shadowBrushVersion != BrushVersion ||
            !ReferenceEquals(_shadowCollider, collider) || _shadowRuleVersion != (collider?.RuleVersion ?? 0) ||
            _shadowSize != size || _shadowLayout != layout || !_shadowMatrix.Equals(world);
        _shadowSource = source;
        _shadowSet = set;
        _shadowSetVersion = set.Version;
        _shadowBrushVersion = BrushVersion;
        _shadowCollider = collider;
        _shadowRuleVersion = collider?.RuleVersion ?? 0;
        _shadowSize = size;
        _shadowLayout = layout;
        _shadowMatrix = world;
        foreach (var (key, chunk) in _chunks)
        {
            if (rebuild || chunk.ShadowsDirty)
            {
                BakeShadowChunk(key.Item1 << 5, key.Item2 << 5, chunk, grid, set, world);
                chunk.ShadowsDirty = false;
                source.RebuiltChunks++;
            }
            if (chunk.Shadows is not { Count: > 0 } geometry) continue;
            geometry.Layers = source.ShadowLayers.Mask;
            source.EdgeCount += geometry.Count;
            output.Add(geometry);
        }
    }

    private static TileCollisionRule? FindRule(List<TileCollisionRule>? rules, TileCollisionSource source, int id)
    {
        if (rules != null)
            for (int i = 0; i < rules.Count; i++)
                if (rules[i] is { } rule && rule.Source == source && rule.Id == id) return rule;
        return null;
    }

    private TileCollisionRule? CollisionOutline(TileSet set, TileCollisionSource source, int id) =>
        FindRule(_shadowCollider?.Rules, source, id) ?? FindRule(set.CollisionRules, source, id);

    // Store directed whole-cell sides as bit rows. A one-cell halo cancels shared
    // sides even across negative chunk coordinates. Partial polygon edges stay exact.
    private void BakeShadowChunk(int x0, int y0, Chunk chunk, Grid? grid, TileSet set, Float4x4 world)
    {
        var geometry = chunk.Shadows ??= new ShadowGeometry2D { IsChunk = true };
        geometry.Clear();
        Span<uint> sides = stackalloc uint[4 * 34];
        sides.Clear();
        Float3 origin = Float4x4.TransformPoint(Position(grid, x0, y0), world);
        Float3 dx = Float4x4.TransformPoint(Position(grid, x0 + 1, y0), world) - origin;
        Float3 dy = Float4x4.TransformPoint(Position(grid, x0, y0 + 1), world) - origin;
        bool flip = dx.X * dy.Y < dx.Y * dy.X;
        Float2 Project(Float2 p) => new(origin.X + dx.X * p.X + dy.X * p.Y, origin.Y + dx.Y * p.X + dy.Y * p.Y);
        void Add(Float2 a, Float2 b)
        {
            if (flip) geometry.AddEdge(Project(b), Project(a));
            else geometry.AddEdge(Project(a), Project(b));
        }
        for (int y = -1; y <= 32; y++)
        for (int x = -1; x <= 32; x++)
        {
            if ((long)x0 + x is < int.MinValue or > int.MaxValue || (long)y0 + y is < int.MinValue or > int.MaxValue) continue;
            int value = GetCell(x0 + x, y0 + y);
            if (value == 0) continue;
            int index = GetTileIndex(x0 + x, y0 + y);
            if (set.GetTileData(index) is not { Occlusion: not TileOcclusion.None } data) continue;
            TileCollisionRule? rule = null;
            if (data.Occlusion == TileOcclusion.FromCollision)
            {
                if (value > 0 ? _shadowCollider?.PassableTerrainIds.Contains(value) == true :
                    _shadowCollider?.PassableTiles.Contains(index) == true) continue;
                rule = CollisionOutline(set, TileCollisionSource.AtlasTile, index);
                if (rule == null && value > 0) rule = CollisionOutline(set, TileCollisionSource.Terrain, value);
                if (rule?.Shape == TileCollisionShape.Empty) continue;
            }
            if (data.Occlusion == TileOcclusion.CustomPolygon)
                Ring(data.OcclusionPoints, false, x, y, sides);
            else if (rule?.Shape == TileCollisionShape.Polygon)
            {
                for (int i = 0; i < rule.ContourCount; i++)
                    Ring(rule.GetContourPoints(i), i > 0 && rule.AdditionalContours[i - 1].IsHole, x, y, sides);
            }
            else if (rule?.Shape == TileCollisionShape.SlopeUpRight) Ring(RightSlope, false, x, y, sides);
            else if (rule?.Shape == TileCollisionShape.SlopeUpLeft) Ring(LeftSlope, false, x, y, sides);
            else
            {
                if ((uint)x < 32) { sides[y + 1] |= 1u << x; sides[34 + y + 1] |= 1u << x; }
                if ((uint)y < 32) { sides[68 + x + 1] |= 1u << y; sides[102 + x + 1] |= 1u << y; }
            }
        }
        for (int i = 1; i <= 32; i++)
        {
            Runs(sides[i] & ~sides[34 + i - 1], i - 1, false, false);
            Runs(sides[34 + i] & ~sides[i + 1], i, false, true);
            Runs(sides[68 + i] & ~sides[102 + i - 1], i - 1, true, true);
            Runs(sides[102 + i] & ~sides[68 + i + 1], i, true, false);
        }

        void Runs(uint bits, int line, bool vertical, bool reverse)
        {
            while (bits != 0)
            {
                int start = BitOperations.TrailingZeroCount(bits);
                int end = start + BitOperations.TrailingZeroCount(~(bits >> start));
                Float2 a = vertical ? new(line, start) : new(start, line);
                Float2 b = vertical ? new(line, end) : new(end, line);
                if (reverse) Add(b, a); else Add(a, b);
                bits = end == 32 ? 0 : bits & (uint.MaxValue << end);
            }
        }

        void Ring(Float2[]? path, bool hole, int x, int y, Span<uint> rows)
        {
            if (path is not { Length: >= 3 }) return;
            for (int j = 0; j < path.Length; j++)
                if (path[j].X is < 0 or > 1 || path[j].Y is < 0 or > 1) return;
            float area = TilePolygonDecomposer.SignedArea2(path);
            if (!float.IsFinite(area) || area == 0) return;
            Float2 offset = new(x, y);
            for (int j = 0; j < path.Length; j++)
            {
                Float2 a = path[j], b = path[(j + 1) % path.Length];
                if ((area < 0) != hole) (a, b) = (b, a);
                if (a.Y == b.Y && (a.Y == 0 || a.Y == 1) && MathF.Abs(a.X - b.X) == 1)
                {
                    if ((uint)x < 32) rows[(a.Y == 0 ? 0 : 34) + y + 1] |= 1u << x;
                }
                else if (a.X == b.X && (a.X == 0 || a.X == 1) && MathF.Abs(a.Y - b.Y) == 1)
                {
                    if ((uint)y < 32) rows[(a.X == 0 ? 68 : 102) + x + 1] |= 1u << y;
                }
                else if ((uint)x < 32 && (uint)y < 32) Add(a + offset, b + offset);
            }
        }
    }

    private static readonly Float2[] RightSlope = [new(0, 0), new(1, 0), new(1, 1)];
    private static readonly Float2[] LeftSlope = [new(0, 0), new(1, 0), new(0, 1)];
}
