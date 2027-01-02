// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.GAS;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>XY attack geometry. A swept segment connects both weapon sockets across adjacent poses.</summary>
public enum AttackShape2D { Blade, Circle, Box, Capsule, Polygon, Sector }

/// <summary>Combat queries independent of rendering. Drive Open, Sample and Close from logic ticks or AttackWindow2D.</summary>
[AddComponentMenu("2D/Combat/Hitbox")]
public sealed class Hitbox2D : MonoBehaviour
{
    /// <summary>Optional explicit owner. Defaults to the closest group above the hitbox.</summary>
    public HitGroup2D? Group;
    /// <summary>Weapon origin or shape transform.</summary>
    public GameObject? Hilt;
    /// <summary>Blade tip or capsule end. Falls back to local X by Size.X.</summary>
    public GameObject? Tip;
    /// <summary>Attack geometry in the hilt's coordinate frame.</summary>
    public AttackShape2D Shape;
    /// <summary>World radius of a circle, capsule or swept blade.</summary>
    public float Radius = .1f;
    /// <summary>Local box dimensions, default reach, or sector reach on X.</summary>
    public Float2 Size = new(1, .5f);
    /// <summary>Local convex polygon with 3–8 vertices.</summary>
    public Float2[] Points = [];
    /// <summary>Sector opening in degrees, approximated by six chords.</summary>
    public float Angle = 90;
    /// <summary>Layer, tag and maximum receiver settings shared with GAS.</summary>
    public TargetFilter Filter = new();
    /// <summary>Effect applied only on unguarded contacts.</summary>
    public AssetRef<GameplayEffectAsset> Effect;
    /// <summary>Optional weapon-specific response.</summary>
    public AssetRef<HitFeedbackProfile2D> Feedback;
    /// <summary>Impact impulse or initial controller velocity.</summary>
    public float Knockback = 3;
    /// <summary>Freeze both participants for this duration.</summary>
    public float HitStop = .05f;
    /// <summary>Stop sampling beyond this movement. Zero allows arbitrary translations.</summary>
    public float TeleportDistance;
    /// <summary>Bounded overlap buffer. Saturation is reported rather than silently counted as a miss.</summary>
    public bool Saturated { get; private set; }
    /// <summary>Unique actors contacted since the last Open.</summary>
    public int Hits => _accepted.Count;
    /// <summary>Total physics queries since the last Open.</summary>
    public int Queries { get; private set; }
    /// <summary>Number of ignored contacts in the current window.</summary>
    public int Rejected { get; private set; }
    /// <summary>Whether this window accepts contacts.</summary>
    public bool Active { get; private set; }
    /// <summary>Monotonically increasing per-emitter window identifier.</summary>
    public int AttackId { get; private set; }
    /// <summary>Last accepted contact. Cleared when a new window opens.</summary>
    public HitResult2D? LastHit { get; private set; }
    /// <summary>Called after receiving-side effects and hit stop.</summary>
    public event Action<HitResult2D>? Contact;
    private Collider2D[] _overlaps = new Collider2D[128];
    /// <summary>Set once before opening large attacks. The default is 128 colliders.</summary>
    public void Reserve(int capacity)
    {
        if (!_busy && capacity > _overlaps.Length) Array.Resize(ref _overlaps, Math.Min(capacity, 8192));
    }
    private readonly HashSet<HitGroup2D> _accepted = new(16);
    private Float2 _previousA, _previousB;
    private HitGroup2D? _source;
    private AbilitySystemComponent? _caster;
    private bool _sampled, _busy;
    private Transform Pivot => Hilt is { IsDisposed: false } ? Hilt.Transform : Transform;
    private Float2 End => Tip is { IsDisposed: false } ? Tip.Transform.Position.XY :
        Pivot.TransformPoint(new Float3(Size.X, 0, 0)).XY;

    /// <summary>Begin an independent damage pulse. Capture the initial pose before moving.</summary>
    public void Open()
    {
        _source = Group ?? GetComponentInParent<HitGroup2D>();
        _caster = _source?.GetComponent<AbilitySystemComponent>();
        Active = EnabledInHierarchy && _source is { EnabledInHierarchy: true, IsDisposed: false };
        _previousA = Pivot.Position.XY;
        _previousB = End;
        RepeatPulse();
    }

    internal void RepeatPulse()
    {
        _accepted.Clear();
        LastHit = null;
        Saturated = _sampled = false;
        Queries = Rejected = 0;
        ++AttackId;
    }

    /// <summary>Close without changing the latest telemetry.</summary>
    public void Close() => Active = false;

    public override void OnDisable()
    {
        Close();
        _accepted.Clear();
        LastHit = null;
        _caster = null;
        _source = null;
    }

    /// <summary>Sample once per authored frame. Reentrant callbacks cannot reuse the scratch buffer.</summary>
    [HotPath]
    public void Sample(int frame)
    {
        if (_busy || !Active || !EnabledInHierarchy || _source is not { IsDisposed: false, EnabledInHierarchy: true } ||
            GameObject.Scene is not { IsDisposed: false } scene) return;
        _busy = true;
        int id = AttackId;
        try
        {
            Span<Float2> vertices = stackalloc Float2[8];
            Float2 a = Pivot.Position.XY, b = End;
            float radius = MathF.Max(.001f, Radius);
            int count = 0;
            switch (Shape)
            {
                case AttackShape2D.Blade:
                    Sweep(scene.Physics2D, vertices, a, b, radius, id, frame);
                    break;
                case AttackShape2D.Circle:
                    vertices[count++] = a;
                    break;
                case AttackShape2D.Capsule:
                    vertices[count++] = a;
                    vertices[count++] = b;
                    break;
                default:
                    count = Outline(vertices);
                    radius = 0;
                    break;
            }
            if (count > 0) Query(scene.Physics2D, vertices[..count], radius, a, id, frame);
            if (id == AttackId)
            {
                _previousA = a;
                _previousB = b;
                _sampled = true;
            }
        }
        finally { _busy = false; }
    }

    private int Outline(Span<Float2> points)
    {
        Transform pivot = Pivot;
        if (Shape == AttackShape2D.Polygon)
        {
            if (Points.Length is < 3 or > 8) return 0;
            for (int i = 0; i < Points.Length; ++i)
                points[i] = pivot.TransformPoint(new Float3(Points[i].X, Points[i].Y, 0)).XY;
            return Points.Length;
        }
        if (Shape == AttackShape2D.Sector)
        {
            points[0] = pivot.Position.XY;
            float arc = Math.Clamp(Angle, .1f, 180) * Maths.Deg2Rad;
            for (int i = 0; i <= 6; i++)
            {
                var (sin, cos) = MathF.SinCos(arc * (i / 6f - .5f));
                points[i+1] = pivot.TransformPoint(new Float3(Size.X * cos, Size.X * sin, 0)).XY;
            }
            return 8;
        }
        for (int i = 0; i < 4; i++)
            points[i] = pivot.TransformPoint(new Float3(Size.X * (i is 0 or 3 ? -.5f : .5f),
                Size.Y * (i < 2 ? -.5f : .5f), 0)).XY;
        return 4;
    }

    private void Sweep(PhysicsWorld2D world, Span<Float2> p, Float2 a, Float2 b, float radius, int id, int frame)
    {
        Float2 u = _previousB - _previousA, v = b - a;
        float angle = MathF.Atan2(u.X*v.Y - u.Y*v.X, u.X*v.X + u.Y*v.Y);
        bool jump = TeleportDistance > 0 && (Float2.Distance(a, _previousA) > TeleportDistance ||
            Float2.Distance(b, _previousB) > TeleportDistance);
        if (jump || (_previousA == a && _previousB == b))
        {
            p[0] = a;
            p[1] = b;
            Query(world, p[..2], radius, a, id, frame);
            return;
        }
        // Each convex hull covers translation, including the interior of the sword. Bound
        // angular chord error by inflating each hull by the sagitta of its tip arc.
        int steps = Math.Clamp((int)MathF.Ceiling(MathF.Abs(angle) * 6 / MathF.PI), 1, 6);
        float len = Float2.Length(u), next = Float2.Length(v);
        float padding = MathF.Max(len, next) * (1 - MathF.Cos(angle / (2 * steps)));
        p[0] = _previousA;
        p[1] = _previousB;
        for (int i = 1; i <= steps && Active && id == AttackId; ++i)
        {
            float t = i / (float)steps;
            var (sin, cos) = MathF.SinCos(angle * t);
            p[2] = _previousA + (a - _previousA) * t;
            p[3] = i == steps || len < 1e-6f ? b : p[2] +
                new Float2(u.X*cos - u.Y*sin, u.Y*cos + u.X*sin) * (Maths.Lerp(len, next, t) / len);
            Query(world, p[..4], radius + padding, p[2], id, frame);
            p[0] = p[2];
            p[1] = p[3];
        }
    }

    private void Query(PhysicsWorld2D world, ReadOnlySpan<Float2> points, float radius, Float2 origin, int id, int frame)
    {
        if (Filter.MaxTargets > 0 && Hits >= Filter.MaxTargets) return;
        int n = world.OverlapConvex(points, radius, _overlaps, Filter.LayerMask, QueryTriggerInteraction.Collide);
        Saturated |= n == _overlaps.Length;
        ++Queries;
        try
        {
            if (Filter.SortByDistance && Filter.MaxTargets > 0)
            {
                for (int i = 1; i < n; i++)
                {
                    var item = _overlaps[i];
                    float d = Float2.DistanceSquared(item.Transform.Position.XY, origin);
                    int j = i;
                    while (j > 0 && Float2.DistanceSquared(_overlaps[j-1].Transform.Position.XY, origin) > d)
                    {
                        _overlaps[j] = _overlaps[j-1];
                        --j;
                    }
                    _overlaps[j] = item;
                }
            }
            for (int i = 0; i < n && Active && AttackId == id; ++i)
            {
                if (Filter.MaxTargets > 0 && Hits >= Filter.MaxTargets) break;
                var collider = _overlaps[i];
                if (collider.IsDisposed || !collider.EnabledInHierarchy || collider.GetComponent<Hurtbox2D>() is not { EnabledInHierarchy: true } zone ||
                    zone.Owner is not { IsDisposed: false, Enabled: true } target || !target.CanReceive(_source) ||
                    _accepted.Contains(target))
                { ++Rejected; continue; }
                var asc = target.GetComponent<AbilitySystemComponent>();
                if (!Filter.TargetTagRequirements.IsEmpty && (_caster is null || asc is null || !Filter.Matches(_caster, asc)))
                { ++Rejected; continue; }
                _accepted.Add(target);
                Float2 point = collider.ClosestPoint(origin);
                Float2 normal = origin - point;
                float length = Float2.Length(normal);
                normal = length > 1e-6f ? normal / length : new Float2(-1, 0);
                var result = new HitResult2D(_source!, target, point, normal, target.Guard, id, frame);
                LastHit = result;
                if (result.Guard == Guard2D.Open && _caster is not null && asc is not null && Effect.Res is { } effect)
                {
                    var ctx = _caster.MakeEffectContext(this, GameObject);
                    ctx.SetHitResult(new Float3(point.X, point.Y, 0), new Float3(normal.X, normal.Y, 0));
                    _caster.ApplyGameplayEffectToTarget(effect, asc, context: ctx);
                }
                target.Receive(in result, Knockback, HitStop, Feedback.Res);
                Contact?.Invoke(result);
                if (result.Guard == Guard2D.Parry && AttackId == id) Close();
            }
        }
        finally { Array.Clear(_overlaps, 0, n); }
    }

    public override void DrawGizmos()
    {
        var a = Pivot.Position;
        Float2 b = End;
        if (Shape is AttackShape2D.Blade or AttackShape2D.Capsule)
        {
            Debug.DrawWireCapsule(a, new Float3(b.X,b.Y,a.Z), Radius, Color.Red);
            if (Active && _sampled)
                Debug.DrawLine(new Float3(_previousB.X,_previousB.Y,a.Z), new Float3(b.X,b.Y,a.Z), Color.Yellow);
        }
        else if (Shape == AttackShape2D.Circle) Debug.DrawWireCircle(a, Float3.UnitZ, Radius, Color.Red);
        else
        {
            Span<Float2> p = stackalloc Float2[8];
            int count = Outline(p);
            for (int i = 0; i < count; i++)
            {
                var q = p[(i+1)%count];
                Debug.DrawLine(new Float3(p[i].X,p[i].Y,a.Z), new Float3(q.X,q.Y,a.Z), Color.Red);
            }
        }
        if (LastHit is { } hit)
        {
            Float3 point = new(hit.Point.X, hit.Point.Y, a.Z);
            Debug.DrawLine(point, point + new Float3(hit.Normal.X, hit.Normal.Y, 0) * .4f, Color.Yellow);
        }
    }
}
