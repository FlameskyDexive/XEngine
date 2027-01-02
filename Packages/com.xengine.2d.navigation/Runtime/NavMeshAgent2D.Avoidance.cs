// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Vector;

namespace XEngine.Runtime;

public sealed partial class NavMeshAgent2D
{
    /// <summary>World-space footprint. A positive value overrides automatic sizing.</summary>
    public float Radius;
    /// <summary>Use the size of active non-trigger colliders on this object when Radius is zero.</summary>
    public bool AutoDetectSize = true;
    /// <summary>Register with nearby agents on this layer and steer around them.</summary>
    public bool AvoidanceEnabled;
    /// <summary>Lower numbers have right of way. Both agents still respect physical separation.</summary>
    public int AvoidancePriority = 50;
    /// <summary>Search distance in world units (maximum 32).</summary>
    public float NeighborDistance = 3;
    /// <summary>Maximum number of nearest agents to consider, up to 32.</summary>
    public int MaxNeighbors = 8;
    /// <summary>Seconds of motion used to anticipate collisions.</summary>
    public float TimeHorizon = .6f;
    /// <summary>Waiting for the next automatic search slot on this grid.</summary>
    public bool PathPending => _repathFrame != 0;
    private long _repathFrame;

    private readonly List<Collider2D> _colliders = new(1);
    private Int2 _min, _max;
    private float _pathRadius;
    internal NavigationSpace2D? Space;
    internal NavMeshAgent2D? PrevAgent, NextAgent;
    internal int BinX, BinY;
    internal Float2 AgentPosition;
    internal float BodyRadius;
    internal bool Steering;

    /// <summary>Actual radius used by both planning and avoidance. Point agents retain zero cost by default.</summary>
    public float EffectiveRadius
    {
        get
        {
            if (Radius > 0 && float.IsFinite(Radius)) return Radius;
            float result = 0;
            if (AutoDetectSize)
            {
                Controller();
                if (_colliders.Count > 0)
                {
                    var scale = Transform.LossyScale;
                    float x = Math.Abs(scale.X), y = Math.Abs(scale.Y);
                    foreach (var shape in _colliders)
                    {
                        if (shape.IsDisposed || !shape.EnabledInHierarchy || shape.IsTrigger) continue;
                        float size = shape switch
                        {
                            CircleCollider2D circle => circle.Radius * Math.Max(x, y),
                            BoxCollider2D box => Math.Max(x * box.Size.X, y * box.Size.Y) * .5f,
                            CapsuleCollider2D capsule => Math.Max(capsule.Radius * Math.Max(x, y),
                                capsule.Height * .5f * (capsule.Direction == CapsuleDirection2D.Vertical ? y : x)),
                            _ => 0
                        };
                        var offset = shape.Offset;
                        result = Math.Max(result, size + Float2.Length(new Float2(offset.X * x, offset.Y * y)));
                    }
                }
            }
            if (result > 0 && UseCharacterController && _controller is { EnabledInHierarchy: true } controller)
                result += Math.Max(0, controller.SkinWidth);
            return result == 0 && AvoidanceEnabled ? .25f : result;
        }
    }

    private static bool ValidTarget(GridLayer2D layer, Float3 point, float radius)
    {
        var space = NavigationSpace2D.Find(layer);
        if (radius == 0 && space is not { Obstacles.Count: > 0 }) return true;
        var query = new NavigationQuery2D(layer, radius);
        var cell = layer.WorldToCell(point);
        var target = NavigationQuery2D.XY(point);
        return query.Fits(target, cell) && (space == null || space.CanPass(query.Center(cell), target, radius, true));
    }

    private void CacheRouteBounds(GridLayer2D map)
    {
        var min = _path[0];
        var max = min;
        for (int i = 1; i < _path.Count; i++)
        {
            var p = _path[i];
            min = new(Math.Min(min.X, p.X), Math.Min(min.Y, p.Y));
            max = new(Math.Max(max.X, p.X), Math.Max(max.Y, p.Y));
        }
        int margin = new NavigationQuery2D(map, _pathRadius).Margin + 1;
        _min = new(Math.Max(int.MinValue + margin, min.X) - margin, Math.Max(int.MinValue + margin, min.Y) - margin);
        _max = new(Math.Min(int.MaxValue - margin, max.X) + margin, Math.Min(int.MaxValue - margin, max.Y) + margin);
    }

    private void SyncAvoidance()
    {
        if (!AvoidanceEnabled || Grid is not { IsDisposed: false } map || !EnabledInHierarchy)
        {
            Space?.Remove(this);
            return;
        }
        BodyRadius = EffectiveRadius;
        NavigationSpace2D.Get(map).Track(this, NavigationQuery2D.XY(Transform.Position));
    }

    public override void OnEnable()
    {
        Grid ??= GameObject.GetComponentInParent<GridLayer2D>();
        SyncAvoidance();
    }
    public override void OnDisable() => Space?.Remove(this);

    // A sidestep may pass the center of a straight segment. Avoid turning back into the obstacle.
    private void SkipPassedWaypoint(Float3 position)
    {
        if (_next == 0 || _next + 1 >= _path.Count) return;
        var cell = _path[_next];
        if (cell - _path[_next - 1] != _path[_next + 1] - cell) return;
        var point = Waypoint(_next, position.Z);
        var next = Waypoint(_next + 1, position.Z);
        var heading = next - point;
        if (Float3.Dot(point - position, heading) > Float3.LengthSquared(heading) * .65f) return;
        _tailLength = Math.Max(0, _tailLength - Float3.Length(heading));
        _next++;
    }

    public override void DrawGizmosSelected()
    {
        var previous = Transform.Position;
        Debug.DrawWireCircle(previous, Float3.UnitZ, EffectiveRadius, Color.Cyan);
        if (_map is not { IsDisposed: false }) return;
        for (int i = _next; i < _path.Count; i++)
        {
            var point = Waypoint(i, previous.Z);
            Debug.DrawLine(previous, point, Color.Green);
            previous = point;
        }
    }
}
