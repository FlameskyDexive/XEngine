// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Sample walkable spans once, then search jump arcs using the actor's actual motor settings.</summary>
[AddComponentMenu("2D/AI/Platform Graph")]
public sealed class PlatformGraph2D : MonoBehaviour
{
    public LayerMask Ground, OneWay;
    public Float2 Size = new(40, 20);
    public float Spacing = .5f, Radius = .25f, Height = .8f, MaxDrop = 6;
    public int Count => _spans.Count;
    public bool Saturated { get; private set; }
    private readonly RaycastHit2D[] _hits = new RaycastHit2D[32];
    private readonly List<Span> _spans = new();
    private readonly int[] _queue = new int[256], _parent = new int[256];
    private struct Span
    {
        public Collider2D Floor;
        public float Left, Right, Y;
        public readonly Float2 Point(float x, float radius)
        {
            var offset = Floor.Transform.Position.XY;
            radius = MathF.Min(radius, (Right - Left) * .5f);
            return new(Math.Clamp(x - offset.X, Left + radius, Right - radius) + offset.X, Y + offset.Y);
        }
    }

    public override void Start() => Bake();

    public void Bake()
    {
        _spans.Clear();
        Saturated = false;
        var origin = Transform.Position.XY + new Float2(-Size.X, Size.Y) * .5f;
        float step = MathF.Max(.1f, Spacing);
        int columns = Math.Clamp((int)(Size.X / step), 0, 4096);
        for (int c = 0; c <= columns; c++)
        {
            int count = GameObject.Scene!.Physics2D.Raycast(origin + Float2.UnitX * (step * c), -Float2.UnitY, Size.Y, _hits, Ground, QueryTriggerInteraction.Ignore);
            Saturated |= count == _hits.Length;
            for (int n = 0; n < count; n++)
            {
                var hit = _hits[n];
                if (hit.Collider is not { } floor || hit.Normal.Y < .75f) continue;
                var local = hit.Point - floor.Transform.Position.XY;
                int j = _spans.Count - 1;
                for (; j >= 0; j--)
                {
                    var span = _spans[j];
                    if (span.Floor != floor || MathF.Abs(span.Y - local.Y) > .15f || local.X - span.Right > step * 1.2f) continue;
                    span.Right = local.X;
                    _spans[j] = span;
                    break;
                }
                if (j >= 0) continue;
                if (Count == _parent.Length) { Saturated = true; return; }
                _spans.Add(new() { Floor = floor, Left = local.X, Right = local.X, Y = local.Y });
            }
        }
    }

    private int Nearest(Float2 point)
    {
        int index = -1;
        float best = 2;
        for (int n = 0; n < Count; n++)
        {
            var span = _spans[n];
            if (span.Floor is not { IsDisposed: false, EnabledInHierarchy: true }) continue;
            float d = Float2.Distance(point, span.Point(point.X, 0));
            if (d < best) { best = d; index = n; }
        }
        return index;
    }

    private bool Edge(int from, int to, CombatMotor2D motor, out Float2 takeoff, out Float2 land, out bool drop, out float time)
    {
        var a = _spans[from];
        var b = _spans[to];
        takeoff = a.Point(b.Point(float.MaxValue, Radius).X, Radius);
        land = b.Point(takeoff.X, Radius);
        var delta = land - takeoff;
        drop = delta.Y < -.15f && OneWay.HasLayer(a.Floor.GameObject.LayerIndex);
        float speed = drop ? 0 : motor.JumpSpeed;
        float gravity = MathF.Max(.01f, motor.Gravity);
        float disc = speed * speed - 2 * gravity * delta.Y;
        time = (speed + MathF.Sqrt(MathF.Max(0, disc))) / gravity;
        if (disc < 0 || -delta.Y > MaxDrop || MathF.Abs(delta.X) > motor.Speed * time || time < .01f) return false;
        var world = GameObject.Scene!.Physics2D;
        for (int i = 1; i < 12; i++)
        {
            float t = time * i / 12;
            var foot = takeoff + new Float2(delta.X * i / 12, speed * t - .5f * gravity * t * t);
            if (world.Raycast(foot + Float2.UnitY * .03f, Float2.UnitY, Height, out var hit, Ground, QueryTriggerInteraction.Ignore)
                && hit.Collider is { } shell && !OneWay.HasLayer(shell.GameObject.LayerIndex)) return false;
        }
        return true;
    }

    public bool Route(Float2 start, Float2 goal, CombatMotor2D motor, out Float2 launch, out Float2 landing, out bool drop, out float time)
    {
        launch = landing = goal;
        drop = false;
        time = 0;
        int source = Nearest(start), end = Nearest(goal);
        if (source < 0 || end < 0) return false;
        if (source == end) return true;
        Array.Fill(_parent, -1, 0, Count);
        _parent[source] = source;
        _queue[0] = source;
        int tail = 1;
        for (int i = 0; i < tail; i++)
        {
            int current = _queue[i];
            for (int n = 0; n < Count; n++)
            {
                if (_parent[n] >= 0 || _spans[n].Floor is not { IsDisposed: false, EnabledInHierarchy: true } ||
                    !Edge(current, n, motor, out _, out _, out _, out _)) continue;
                _parent[n] = current;
                if (n == end)
                {
                    while (_parent[n] != source) n = _parent[n];
                    return Edge(source, n, motor, out launch, out landing, out drop, out time);
                }
                _queue[tail++] = n;
            }
        }
        return false;
    }
}
