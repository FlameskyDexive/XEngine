// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Layer-scoped broad phase. Intrusive buckets allow crossing bucket boundaries without allocating.</summary>
internal sealed class NavigationSpace2D
{
    private static readonly ConditionalWeakTable<GridLayer2D, NavigationSpace2D> Spaces = new();
    internal static NavigationSpace2D Get(GridLayer2D grid) => Spaces.GetValue(grid, static _ => new());
    internal static NavigationSpace2D? Find(GridLayer2D grid) => Spaces.TryGetValue(grid, out var space) ? space : null;
    internal readonly List<NavMeshObstacle2D> Obstacles = [];
    private const int BucketCount = 4096;
    private NavMeshAgent2D?[]? _buckets;
    private NavMeshObstacle2D?[]? _obstacleBuckets;
    private float _largest;
    private const int SearchesPerFrame = 32;
    private long _frame = -1, _bookingFrame = -1;
    private int _searches, _booked;

    // Book slots in request order. A continuously moving blocker must not let the
    // first 32 agents monopolize every frame. No queue retaining disabled agents.
    internal bool TryRepath(ref long due)
    {
        long frame = Time.FrameCount;
        if (frame == 0) return true;
        if (frame < due) return false;
        if (_frame != frame) { _frame = frame; _searches = 0; }
        if (_bookingFrame < frame) { _bookingFrame = frame; _booked = 0; }
        if (due == 0 || _searches >= SearchesPerFrame)
        {
            if (_searches >= SearchesPerFrame && _bookingFrame == frame)
            {
                _bookingFrame++;
                _booked = 0;
            }
            due = _bookingFrame;
            if (++_booked >= SearchesPerFrame) { _bookingFrame++; _booked = 0; }
            if (due > frame) return false;
        }
        _searches++;
        due = 0;
        return true;
    }

    internal void Add(NavMeshObstacle2D obstacle, in NavMeshObstacle2D.Geometry shape)
    {
        Obstacles.Add(obstacle);
        _obstacleBuckets ??= new NavMeshObstacle2D?[BucketCount];
        Insert(obstacle, shape);
    }

    internal void Move(NavMeshObstacle2D obstacle, in NavMeshObstacle2D.Geometry shape)
    {
        if (Index(shape.Position.X) == obstacle.BinX && Index(shape.Position.Y) == obstacle.BinY)
        {
            _largest = Math.Max(_largest, shape.Extent);
            return;
        }
        Unlink(obstacle);
        Insert(obstacle, shape);
    }

    private void Insert(NavMeshObstacle2D obstacle, in NavMeshObstacle2D.Geometry shape)
    {
        _largest = Math.Max(_largest, shape.Extent);
        obstacle.BinX = Index(shape.Position.X);
        obstacle.BinY = Index(shape.Position.Y);
        int bucket = Hash(obstacle.BinX, obstacle.BinY);
        obstacle.NextInBucket = _obstacleBuckets![bucket];
        _obstacleBuckets[bucket] = obstacle;
    }

    private void Unlink(NavMeshObstacle2D obstacle)
    {
        int bucket = Hash(obstacle.BinX, obstacle.BinY);
        ref var link = ref _obstacleBuckets![bucket];
        while (link is not null && !ReferenceEquals(link, obstacle)) link = ref link.NextInBucket;
        if (link is not null) link = obstacle.NextInBucket;
        obstacle.NextInBucket = null;
    }

    internal void Remove(NavMeshObstacle2D obstacle)
    {
        Unlink(obstacle);
        Obstacles.Remove(obstacle);
        if (Obstacles.Count == 0) _largest = 0;
    }

    internal bool CanPass(Float2 from, Float2 to, float radius, bool carvingOnly)
    {
        if (Obstacles.Count > 8)
        {
            float margin = radius + _largest;
            int x0 = Index(Math.Min(from.X, to.X) - margin), x1 = Index(Math.Max(from.X, to.X) + margin);
            int y0 = Index(Math.Min(from.Y, to.Y) - margin), y1 = Index(Math.Max(from.Y, to.Y) + margin);
            // A very large obstacle or segment can make scanning cheaper than a bucket lookup.
            if (x1 >= x0 && y1 >= y0 && ((double)x1 - x0 + 1) * ((double)y1 - y0 + 1) < Obstacles.Count)
            {
                for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                for (var item = _obstacleBuckets![Hash(x, y)]; item is not null; item = item.NextInBucket)
                {
                    if (item.BinX != x || item.BinY != y) continue;
                    var shape = item.Bounds;
                    if ((!carvingOnly || shape.Carve) && shape.Intersects(from, to, radius)) return false;
                }
                return true;
            }
        }
        for (int i = 0; i < Obstacles.Count; i++)
        {
            var shape = Obstacles[i].Bounds;
            if ((!carvingOnly || shape.Carve) && shape.Intersects(from, to, radius)) return false;
        }
        return true;
    }

    private static int Hash(int x, int y) => unchecked(x * 73856093 ^ y * 19349663) & (BucketCount - 1);
    private static int Index(float x) => (int)MathF.Floor(x * .5f);

    internal void Remove(NavMeshAgent2D agent)
    {
        if (agent.Space != this) return;
        int bucket = Hash(agent.BinX, agent.BinY);
        if (agent.PrevAgent is { } prev) prev.NextAgent = agent.NextAgent;
        else _buckets![bucket] = agent.NextAgent;
        if (agent.NextAgent is { } next) next.PrevAgent = agent.PrevAgent;
        agent.NextAgent = agent.PrevAgent = null;
        agent.Space = null;
    }

    internal void Track(NavMeshAgent2D agent, Float2 position)
    {
        int x = Index(position.X), y = Index(position.Y);
        agent.AgentPosition = position;
        if (agent.Space == this && agent.BinX == x && agent.BinY == y) return;
        agent.Space?.Remove(agent);
        _buckets ??= new NavMeshAgent2D?[BucketCount];
        agent.Space = this;
        agent.BinX = x;
        agent.BinY = y;
        int bucket = Hash(x, y);
        if (_buckets[bucket] is { } head) head.PrevAgent = agent;
        agent.NextAgent = _buckets[bucket];
        _buckets[bucket] = agent;
    }

    private readonly record struct Neighbor(Float2 Offset, Float2 Velocity, float Radius, float Distance, int Priority);

    private int Gather(NavMeshAgent2D agent, Float2 position, Span<Neighbor> found)
    {
        if (found.IsEmpty || _buckets == null) return 0;
        float reach = Math.Clamp(agent.NeighborDistance, 0, 32);
        int x0 = Index(position.X - reach), x1 = Index(position.X + reach);
        int y0 = Index(position.Y - reach), y1 = Index(position.Y + reach);
        int count = 0;
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
        for (var other = _buckets[Hash(x, y)]; other is not null; other = other.NextAgent)
        {
            if (ReferenceEquals(agent, other) || other.BinX != x || other.BinY != y) continue;
            var offset = other.AgentPosition - position;
            float distance = Float2.LengthSquared(offset);
            if (distance > reach * reach || count == found.Length && distance >= found[^1].Distance) continue;
            int i = Math.Min(count, found.Length - 1);
            while (i > 0 && found[i - 1].Distance > distance) i--;
            if (count < found.Length) count++;
            found.Slice(i, count - i - 1).CopyTo(found[(i + 1)..]);
            found[i] = new(offset, NavigationQuery2D.XY(other.Velocity), agent.BodyRadius + other.BodyRadius,
                distance, other.AvoidancePriority);
        }
        return count;
    }

    // Test short arcs in increasing order of steering angle. Right first breaks head-on symmetry.
    private static readonly Float2[] Turns =
    [
        new(1, 0), new(.966f, .259f), new(.866f, .5f), new(.7071f, .7071f),
        new(.5f, .866f), new(.259f, .966f), new(0, 1), new(-.5f, .866f)
    ];

    internal Float2 Steer(NavMeshAgent2D agent, GridLayer2D map, Float3 origin, Float2 step, float dt)
    {
        float length = Float2.Length(step);
        if (length < 1e-6f) return step;
        Float2 start = NavigationQuery2D.XY(origin);
        Span<Neighbor> neighbors = stackalloc Neighbor[Math.Clamp(agent.MaxNeighbors, 0, 32)];
        int count = agent.AvoidanceEnabled ? Gather(agent, start, neighbors) : 0;
        if (count == 0 && Obstacles.Count == 0 && !agent.Steering) return step;
        float radius = agent.BodyRadius;
        float horizon = Math.Max(dt, Math.Min(2, agent.TimeHorizon));
        float ahead = Math.Max(length, Math.Min(agent.RemainingDistance, horizon * agent.Speed));
        var right = new Float2(step.Y, -step.X);
        var query = new NavigationQuery2D(map, radius);
        // First try a predictive step, then shorten the prediction to pass tight corners.
        for (int pass = 0; pass < 2; pass++)
        {
            float look = pass == 0 ? ahead : length;
            for (int i = 0; i < Turns.Length * 2 - 1; i++)
            {
                var turn = Turns[(i + 1) >> 1];
                var candidate = step * turn.X + right * ((i & 1) == 1 ? turn.Y : -turn.Y);
                if (Obstacles.Count > 0 && !CanPass(start, start + candidate * (look / length), radius, false)) continue;
                if (!Safe(agent.AvoidancePriority, candidate, dt, look / length, neighbors[..count])) continue;
                if ((i != 0 || agent.Steering) && !query.CanSteer(map, origin, candidate)) continue;
                return candidate;
            }
        }
        return default;
    }

    private static bool Safe(int priority, Float2 step, float dt, float look, ReadOnlySpan<Neighbor> neighbors)
    {
        foreach (ref readonly var other in neighbors)
        {
            // Physical separation is mandatory, including when a low-priority agent fails to yield.
            if (!Clear(other, step)) return false;
            float scale = other.Priority > priority ? Math.Max(1, look * .4f) : look;
            if (!Clear(other, (step - other.Velocity * dt) * scale)) return false;
        }
        return true;
    }

    private static bool Clear(in Neighbor other, Float2 step)
    {
        float dot = Float2.Dot(other.Offset, step);
        if (dot <= 0) return true;
        float t = Math.Min(1, dot / Math.Max(1e-10f, Float2.LengthSquared(step)));
        return Float2.LengthSquared(other.Offset - step * t) >= other.Radius * other.Radius;
    }
}
