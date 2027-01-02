// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Vector;
using XEngine.GAS;

namespace XEngine.Runtime;

/// <summary>Physics-backed faction sensing. Damage and noises update a bounded short-term memory.</summary>
[AddComponentMenu("2D/AI/Perception")]
[RequireComponent(typeof(HitGroup2D))]
public sealed class Perception2D : MonoBehaviour
{
    /// <summary>Detection radius.</summary>
    public float Sight = 9;
    public int Capacity = 128;
    public int ThreatCapacity = 8;
    public float Decay = 1;
    public float DistanceWeight = 1;
    public float SwitchBias = .25f;
    public float LockSeconds;
    public float SampleHeight;
    public float HitWeight = 4;
    public GameplayTag Hidden;
    public GameplayTag Untargetable;
    public int Saturations { get; private set; }
    private Collider2D? _tracked;
    private float _locked;
    private bool _fresh;
    public bool Observe() => _fresh ? Visible && Target is { } actor && Selectable(actor) : Scan();
    public bool Selectable(HitGroup2D actor) => _tracked is { EnabledInHierarchy: true, IsDisposed: false } collider
        && Actors.HasLayer(collider.GameObject.LayerIndex) && ReferenceEquals(Owner(collider), actor) && CanSee(actor);

    private static HitGroup2D? Owner(Collider2D collider)
    {
        var zone = collider.GetComponent<Hurtbox2D>();
        return zone is null ? collider.GetComponentInParent<HitGroup2D>() : zone.EnabledInHierarchy ? zone.Owner : null;
    }
    /// <summary>Full field of view, in degrees.</summary>
    public float ViewAngle = 240;
    /// <summary>Distance at which a unit hears an event with intensity one.</summary>
    public float Hearing = 6;
    /// <summary>Seconds for which the last known position is retained.</summary>
    public float Memory = 2;
    /// <summary>Actor colliders to search, including triggers.</summary>
    public LayerMask Actors = LayerMask.Everything;
    /// <summary>Solid scenery only. Keep actor layers out of this mask.</summary>
    public LayerMask Occluders = LayerMask.Nothing;
    /// <summary>Current attacker or most relevant visible candidate.</summary>
    public HitGroup2D? Target { get; private set; }
    /// <summary>World-space last known position. Hidden units are never tracked through walls.</summary>
    public Float2 LastKnown { get; private set; }
    /// <summary>Line of sight at last sample.</summary>
    public bool Visible { get; private set; }
    /// <summary>Retained memory left after losing sight.</summary>
    public float Remaining { get; private set; }
    /// <summary>Total scans for the current activation.</summary>
    public int Scans { get; private set; }
    /// <summary>Visible-target refreshes that avoided an area query.</summary>
    public int Tracked { get; private set; }
    /// <summary>Number of occlusion tests.</summary>
    public int Rays { get; private set; }
    /// <summary>Possible truncation of the candidate query.</summary>
    public bool Saturated { get; private set; }
    /// <summary>Facing set by a controller before the next scan.</summary>
    public Float2 Facing { get; set; } = Float2.UnitX;
    private HitGroup2D? _self;
    private Collider2D[] _candidates = new Collider2D[128];
    private (HitGroup2D? Actor, float Value)[] _threat = new (HitGroup2D?, float)[8];

    public override void OnEnable()
    {
        int capacity = Math.Clamp(Capacity, 1, 8192);
        if (_candidates.Length != capacity) _candidates = new Collider2D[capacity];
        int threats = Math.Clamp(ThreatCapacity, 1, 128);
        if (_threat.Length != threats) _threat = new (HitGroup2D?, float)[threats];
        Saturations = 0;
        _self = GetComponent<HitGroup2D>();
        if (_self is { IsDisposed: false }) _self.Hit += OnHit;
        Tracked = Scans = Rays = 0;
    }

    public override void OnDisable()
    {
        if (_self is { IsDisposed: false }) _self.Hit -= OnHit;
        Forget();
    }

    /// <summary>Drop target and threat history when leashing or recycling.</summary>
    public void Forget()
    {
        _tracked = null;
        _fresh = false;
        _locked = 0;
        Target = null;
        Visible = Saturated = false;
        LastKnown = default;
        Remaining = 0;
        Array.Clear(_threat);
    }

    private bool Hostile(HitGroup2D? actor) => actor is { EnabledInHierarchy: true, IsDisposed: false }
        && !ReferenceEquals(actor, _self) && ReferenceEquals(actor.GameObject.Scene, GameObject.Scene)
        && (actor.Team == 0 || actor.Team != _self?.Team) &&
        actor.GetComponent<CombatLife2D>() is not { Dying: true } &&
        (!(Hidden.IsValid || Untargetable.IsValid) || actor.GetComponent<AbilitySystemComponent>() is not { } asc ||
            (!(Hidden.IsValid && asc.HasTag(Hidden)) && !(Untargetable.IsValid && asc.HasTag(Untargetable))));

    /// <summary>Current threat score from incoming attacks or noises.</summary>
    public float Threat(HitGroup2D actor)
    {
        for (int i = 0; i < _threat.Length; i++)
            if (ReferenceEquals(actor, _threat[i].Actor)) return _threat[i].Value;
        return 0;
    }

    private void OnHit(HitResult2D hit) => Alert(hit.Source, hit.Source.Transform.Position.XY, HitWeight);

    /// <summary>Supply a footstep, alarm or attack noise, in world coordinates.</summary>
    public void Hear(HitGroup2D actor, Float2 position, float intensity = 1)
    {
        if (EnabledInHierarchy && intensity > 0 && Float2.Distance(Transform.Position.XY, position) <= Hearing * intensity)
            Alert(actor, position, intensity);
    }

    private void Alert(HitGroup2D actor, Float2 point, float amount)
    {
        if (!Hostile(actor)) return;
        int slot = 0;
        for (int i = 0; i < _threat.Length; i++)
        {
            if (ReferenceEquals(_threat[i].Actor, actor)) { slot = i; break; }
            if (_threat[i].Value < _threat[slot].Value) slot = i;
        }
        float threat = Threat(actor) + amount;
        _threat[slot] = (actor, threat);
        if (Target is not null && threat < Threat(Target)) return;
        if (!ReferenceEquals(actor, Target)) { Visible = false; _fresh = false; }
        Target = actor;
        LastKnown = point;
        Remaining = Memory;
    }

    /// <summary>Advance memory even between staggered vision queries.</summary>
    public void Advance(float dt)
    {
        for (int i = 0; i < _threat.Length; i++)
        {
            if (_threat[i].Actor is null) continue;
            _threat[i].Value -= dt * MathF.Max(0, Decay);
            if (_threat[i].Value <= 0 || !Hostile(_threat[i].Actor)) _threat[i] = default;
        }
        _locked -= dt;
        if (Target is null) return;
        if (!Visible) Remaining = MathF.Max(0, Remaining - dt);
        if (!Hostile(Target) || (!Visible && Remaining <= 0))
        {
            Target = null;
            _fresh = false;
            Visible = false;
            Remaining = 0;
        }
    }

    /// <summary>Test a target directly, including range, cone and occlusion.</summary>
    public bool CanSee(HitGroup2D actor)
    {
        if (!Hostile(actor)) return false;
        var origin = Transform.Position.XY;
        var delta = actor.Transform.Position.XY - origin;
        float distance = Float2.Length(delta);
        if (distance > Sight) return false;
        if (distance < 1e-5f) return true;
        var dir = delta / distance;
        if (ViewAngle < 360 && Float2.Dot(Facing, dir) < MathF.Cos(Math.Clamp(ViewAngle, 0, 360) * .5f * Maths.Deg2Rad)) return false;
        if (Occluders.Mask == 0) return true;
        Rays++;
        var world = GameObject.Scene!.Physics2D;
        if (!world.Raycast(origin, dir, distance, out _, Occluders, QueryTriggerInteraction.Ignore)) return true;
        if (SampleHeight <= 0) return false;
        for (int n = -1; n <= 1; n += 2)
        {
            var offset = delta + Float2.UnitY * (SampleHeight * n);
            float length = Float2.Length(offset);
            Rays++;
            if (length > .001f && !world.Raycast(origin, offset / length, length, out _, Occluders, QueryTriggerInteraction.Ignore)) return true;
        }
        return false;
    }

    /// <summary>Update a still-visible actor between full searches. Loss of sight forces a search.</summary>
    internal bool Track()
    {
        if (!EnabledInHierarchy || !Visible || Target is not { } target || !Selectable(target)) { Visible = false; return false; }
        Tracked++;
        LastKnown = target.Transform.Position.XY;
        Remaining = Memory;
        return true;
    }

    /// <summary>Search nearby actors. Prefer the current target on ties to avoid oscillation.</summary>
    [HotPath]
    public bool Scan()
    {
        if (!EnabledInHierarchy || GameObject.Scene is not { IsDisposed: false } scene) return false;
        _fresh = true;
        Scans++;
        Float2 origin = Transform.Position.XY;
        // Use the bounded convex query for the disc, including deduplication of compound shapes.
        Span<Float2> disc = stackalloc Float2[1] { origin };
        int count = scene.Physics2D.OverlapConvex(disc, MathF.Max(.001f, Sight), _candidates, Actors, QueryTriggerInteraction.Collide);
        Saturated = count == _candidates.Length;
        if (Saturated) Saturations++;
        HitGroup2D? best = null;
        _tracked = null;
        float score = float.NegativeInfinity;
        for (int i = 0; i < count; i++)
        {
            var collider = _candidates[i];
            _candidates[i] = null!;
            var actor = Owner(collider);
            if (actor is null || ReferenceEquals(best, actor) || !CanSee(actor)) continue;
            float value = Threat(actor) - DistanceWeight * Float2.Distance(origin, actor.Transform.Position.XY) + (ReferenceEquals(actor, Target) ? (_locked > 0 ? float.MaxValue : SwitchBias) : 0);
            if (value <= score) continue;
            _tracked = collider;
            best = actor;
            score = value;
        }
        Visible = best is not null;
        if (best is not null)
        {
            if (!ReferenceEquals(Target, best)) _locked = LockSeconds;
            Target = best;
            LastKnown = best.Transform.Position.XY;
            Remaining = Memory;
        }
        return Visible;
    }

    public override void DrawGizmosSelected()
    {
        var p = Transform.Position;
        Debug.DrawWireCircle(p, Float3.UnitZ, Sight, Color.Green);
        Debug.DrawWireCircle(p, Float3.UnitZ, Hearing, Color.Blue);
        float a = Math.Clamp(ViewAngle, 0, 360) * Maths.Deg2Rad * .5f;
        var (sin, cos) = MathF.SinCos(a);
        var front = new Float3(Facing.X, Facing.Y, 0) * Sight;
        var side = new Float3(-front.Y, front.X, 0);
        Debug.DrawLine(p, p + front * cos + side * sin, Color.Green);
        Debug.DrawLine(p, p + front * cos - side * sin, Color.Green);
        if (Target is not null) Debug.DrawLine(p, new(LastKnown.X, LastKnown.Y, p.Z), Visible ? Color.Red : Color.Yellow);
    }
}
