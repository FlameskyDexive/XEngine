// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine;
using XEngine.Vector;
using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>Optional actor-side gate for XY projectile effects. A block consumes contact but suppresses damage.</summary>
public interface IProjectileReceiver2D
{
    /// <summary>Return false to let a projectile pass. Set blocked for parry and shield contacts.</summary>
    bool AcceptProjectile(IAbilitySystemComponent source, out bool blocked);
}

/// <summary>Movement attachment policy for a <see cref="GasProjectileSpec"/>.</summary>
public enum GasProjectileMoveMode : byte
{
    /// <summary>Remains at spawn origin or moves linearly along spawn forward at <see cref="GasProjectileDef.MoveSpeed"/>.</summary>
    StaticOrLinear = 0,

    /// <summary>Tracks owner's position AND facing every tick while active.</summary>
    BindToCaster = 1,

    /// <summary>Moves linearly along spawn forward (parabola/ballistic compatible hook).</summary>
    Linear = 2,

    /// <summary>Tracks owner's position while preserving original spawn forward.</summary>
    BindWithoutRotate = 3,

    /// <summary>Tracks owner's position while rotating around spawn forward.</summary>
    BindAndAroundRotate = 4,

    /// <summary>Steers smoothly toward <see cref="GasProjectileSpec.HomingTarget"/> up to <see cref="GasProjectileDef.TurnRateDegPerSec"/>.</summary>
    Homing = 5,
}

/// <summary>Initial spawn placement policy for a <see cref="GasProjectileSpec"/>.</summary>
public enum GasProjectileSpawnMode : byte
{
    SpawnAtOwner = 0,
    SpawnAtTarget = 1,
}

/// <summary>Telemetry snapshot emitted whenever a projectile evaluates a damage pulse.</summary>
public readonly struct GasProjectilePulseReport
{
    public readonly IAbilitySystemComponent Owner;
    public readonly GasProjectileDef Definition;
    public readonly Float3 Origin;
    public readonly Float3 Forward;
    public readonly int PulseIndex;
    public readonly int HitCount;

    public GasProjectilePulseReport(
        IAbilitySystemComponent owner,
        GasProjectileDef definition,
        Float3 origin,
        Float3 forward,
        int pulseIndex,
        int hitCount)
    {
        Owner = owner;
        Definition = definition;
        Origin = origin;
        Forward = forward;
        PulseIndex = pulseIndex;
        HitCount = hitCount;
    }
}

/// <summary>Optional tag-value pair applied via <c>SetByCaller</c> to outgoing projectile effect specs.</summary>
public readonly struct GasSetByCallerValue
{
    public readonly GameplayTag Tag;
    public readonly float Value;

    public GasSetByCallerValue(GameplayTag tag, float value)
    {
        Tag = tag;
        Value = value;
    }
}

/// <summary>
/// Immutable definition of a delayed, moving, multi-pulse ARPG combat hitbox / projectile.
/// Unlike single-frame <see cref="ReleaseEffectMark"/>, spawned specs outlive ability cancellation
/// and evaluate <see cref="TargetCatcherBase.CatchTargetsFromPose"/> around their own live pose.
/// </summary>
public sealed class GasProjectileDef
{
    public string Name = "Projectile";
    public float DelaySeconds;
    public float TotalLifetimeSeconds = 2.0f;
    public float DamageStartSeconds;
    public float DamageEndSeconds = 0.05f;
    public float DamageIntervalSeconds = 0.05f;
    public GasProjectileMoveMode MoveMode = GasProjectileMoveMode.StaticOrLinear;
    public GasProjectileSpawnMode SpawnMode = GasProjectileSpawnMode.SpawnAtOwner;
    public float MoveSpeed;
    /// <summary>XY motion with +X facing. Existing definitions use XZ by default.</summary>
    public bool UseXY;
    /// <summary>Optional XY acceleration along the vertical axis in units per second squared.</summary>
    public float GravityY;
    /// <summary>Start returning to the owner after this delay. Zero disables return.</summary>
    public float ReturnAfter;
    /// <summary>Static scenery layers blocking the projectile. Empty by default.</summary>
    public LayerMask Walls2D = LayerMask.Nothing;
    /// <summary>Maximum wall reflections before expiry.</summary>
    public int Bounces2D;
    /// <summary>Sweep a circle each active movement step. Targets are hit once for this flight.</summary>
    public bool Continuous2D;
    /// <summary>Called once per accepted contact, including blocked impacts. Effects are skipped for blocks.</summary>
    public Action<GasProjectileSpec, IAbilitySystemComponent>? OnTarget2D;
    /// <summary>Maximum horizontal travel distance before despawning (0 = unlimited).</summary>
    public float MaxRange;
    /// <summary>Maximum steering turn rate in degrees/sec for <see cref="GasProjectileMoveMode.Homing"/>.</summary>
    public float TurnRateDegPerSec = 180f;
    /// <summary>Straight free-flight duration before homing steering engages.</summary>
    public float FreeFlyDelaySeconds;
    /// <summary>Distance to target that immediately triggers a pulse/impact (0 = cadence-only).</summary>
    public float ImpactRadius;
    /// <summary>If true, despawns immediately after a pulse lands at least one hit (non-piercing projectile).</summary>
    public bool DestroyOnImpact;
    /// <summary>Optional child projectiles spawned at the impact pose when a hit lands.</summary>
    public List<GasProjectileDef>? ImpactChildProjectiles;
    public TargetCatcherBase TargetCatcher = new CatchSphere3D();
    public List<GameplayEffect> Effects = new();
    public List<GasSetByCallerValue> SetByCallerValues = new();
    public GameplayTag HitCueTag;
    public object? SourceAbility;
    public object? CustomData;
    public Action<GasProjectilePulseReport>? OnPulseEvaluated;
    public Action<GasProjectileSpec, IAbilitySystemComponent?>? OnImpact;
}

/// <summary>
/// Pooled runtime instance managed by <see cref="GasProjectileRunner"/>.
/// Supports spawn delay, caster-bound or linear movement, exact multi-pulse cadence,
/// per-pulse target deduplication, and owner-scoped HitStop freezing.
/// </summary>
public sealed class GasProjectileSpec : IGasPoolable
{
    private readonly HashSet<IAbilitySystemComponent> _hitThisPulse = new(16);

    public IAbilitySystemComponent? Owner { get; private set; }
    public IAbilitySystemComponent? HomingTarget { get; set; }
    public GasProjectileDef? Definition { get; private set; }
    public Float3 Origin { get; private set; }
    public Float3 Forward { get; private set; }
    public float TravelledDistance { get; private set; }
    public int Level { get; private set; }
    public float DelayRemainingSeconds { get; private set; }
    public float ElapsedSeconds { get; private set; }
    public float NextPulseSeconds { get; private set; }
    public int PulseCount { get; private set; }
    public bool IsExpired { get; private set; }

    internal Float3 PreviousOrigin, SweepEnd, Incoming;
    internal bool Removed;
    private float _travelSeconds;
    /// <summary>Surface normal of the current target during an XY impact callback.</summary>
    public Float3 ImpactNormal { get; internal set; }

    internal void SetPose(Float3 point, Float3 direction)
    {
        Origin = point;
        Forward = direction;
    }
    private Float3 _velocityXY;
    private int _bounces;

    internal void Initialize(
        IAbilitySystemComponent owner,
        GasProjectileDef definition,
        Float3 origin,
        Float3 forward,
        int level,
        IAbilitySystemComponent? target = null)
    {
        Owner = owner;
        HomingTarget = target;
        Definition = definition;
        Origin = definition.SpawnMode == GasProjectileSpawnMode.SpawnAtTarget && target != null
            ? ResolveTargetPosition(target, origin)
            : origin;
        Forward = definition.UseXY ? UnitXY(forward) : NormalizePlanarOrDefault(forward);
        PreviousOrigin = Origin;
        _velocityXY = Forward * definition.MoveSpeed;
        _bounces = 0;
        TravelledDistance = 0f;
        Level = level;
        DelayRemainingSeconds = definition.DelaySeconds > 0f ? definition.DelaySeconds : 0f;
        ElapsedSeconds = 0f;
        NextPulseSeconds = definition.DamageStartSeconds > 0f ? definition.DamageStartSeconds : 0f;
        PulseCount = 0;
        ImpactNormal = default;
        Removed = IsExpired = false;
        _hitThisPulse.Clear();
    }

    private static Float3 ResolveTargetPosition(IAbilitySystemComponent target, Float3 fallback)
    {
        if (GasWorld.Current.TargetQueryProvider is { } provider)
            return provider.GetActorPosition(target);
        if (target.OwnerGameObject is { IsDisposed: false } go)
            return go.Transform.Position;
        return fallback;
    }

    public void Cancel() => IsExpired = true;

    internal bool HasHitThisPulse(IAbilitySystemComponent target) => _hitThisPulse.Contains(target);
    internal void MarkHitThisPulse(IAbilitySystemComponent target) => _hitThisPulse.Add(target);

    [HotPath]
    internal bool Step(float deltaTime)
    {
        if (IsExpired || Owner == null || Definition == null)
        {
            IsExpired = true;
            return false;
        }

        // Owner-scoped HitStop freezes delayed countdown, movement, and pulse timers seamlessly.
        if (Owner.HitStopRemaining > 0f)
            return false;

        if (DelayRemainingSeconds > 0f)
        {
            DelayRemainingSeconds -= deltaTime;
            if (DelayRemainingSeconds > 0f)
            {
                SyncAttachedPose(followRotation: Definition.MoveMode == GasProjectileMoveMode.BindToCaster);
                return false;
            }
            deltaTime = -DelayRemainingSeconds;
            DelayRemainingSeconds = 0f;
            SyncAttachedPose(followRotation: true);
        }

        PreviousOrigin = Origin;
        float totalLife = Definition.TotalLifetimeSeconds > 0f ? Definition.TotalLifetimeSeconds : 2.0f;
        if (Definition.UseXY)
            deltaTime = Math.Clamp(totalLife - ElapsedSeconds, 0, deltaTime);
        ElapsedSeconds += deltaTime;

        _travelSeconds = deltaTime;
        Incoming = Forward;
        GasProjectileMoveMode moveMode = Definition.MoveMode;
        bool impactTriggered = false;
        if (moveMode == GasProjectileMoveMode.BindToCaster)
        {
            SyncAttachedPose(followRotation: true);
        }
        else if (moveMode is GasProjectileMoveMode.BindWithoutRotate or GasProjectileMoveMode.BindAndAroundRotate)
        {
            SyncAttachedPose(followRotation: false);
        }
        else if (Definition.UseXY)
            impactTriggered = MoveXY(Definition, Owner, deltaTime);
        else if (moveMode == GasProjectileMoveMode.Homing)
        {
            if (HomingTarget != null && ElapsedSeconds >= Definition.FreeFlyDelaySeconds)
            {
                Float3 tgtPos = ResolveTargetPosition(HomingTarget, Origin + Forward * 5f);
                Float3 toTgt = new(tgtPos.X - Origin.X, 0f, tgtPos.Z - Origin.Z);
                float distSq = toTgt.X * toTgt.X + toTgt.Z * toTgt.Z;
                if (distSq > 1e-6f)
                {
                    Float3 desired = toTgt / MathF.Sqrt(distSq);
                    float maxRad = MathF.Max(0f, Definition.TurnRateDegPerSec) * (MathF.PI / 180f) * deltaTime;
                    Forward = SteerPlanar(Forward, desired, maxRad);
                }
                if (Definition.ImpactRadius > 0f && distSq <= Definition.ImpactRadius * Definition.ImpactRadius)
                    impactTriggered = true;
            }
            if (Definition.MoveSpeed > 0.01f)
            {
                float step = Definition.MoveSpeed * deltaTime;
                Origin += Forward * step;
                TravelledDistance += step;
            }
        }
        else if (Definition.MoveSpeed > 0.01f)
        {
            float step = Definition.MoveSpeed * deltaTime;
            Origin += Forward * step;
            TravelledDistance += step;
        }

        if (Definition.MaxRange > 0f && TravelledDistance >= Definition.MaxRange)
            IsExpired = true;

        float startSec = Definition.DamageStartSeconds > 0f ? Definition.DamageStartSeconds : 0f;
        float endSec = Definition.DamageEndSeconds > 0f ? Definition.DamageEndSeconds : startSec + 0.05f;
        float intervalSec = Definition.DamageIntervalSeconds > 0f
            ? Definition.DamageIntervalSeconds
            : MathF.Max(0.05f, endSec - startSec);

        bool firesNow = false;
        bool sweep = Definition.UseXY && Definition.Continuous2D && Definition.TargetCatcher is CatchCircle2D;
        if (sweep)
        {
            float from = ElapsedSeconds - deltaTime;
            firesNow = endSec > startSec && from + _travelSeconds >= startSec && from < endSec;
            if (firesNow)
            {
                float portion = _travelSeconds > 0 ? Math.Clamp((startSec - from) / _travelSeconds, 0, 1) : 0;
                float until = _travelSeconds > 0 ? Math.Clamp((endSec - from) / _travelSeconds, 0, 1) : 1;
                SweepEnd = PreviousOrigin + (Origin - PreviousOrigin) * until;
                PreviousOrigin += (Origin - PreviousOrigin) * portion;
                PulseCount++;
            }
        }
        else if ((!Definition.UseXY || (ElapsedSeconds >= startSec && ElapsedSeconds < endSec))
            && (impactTriggered || (ElapsedSeconds >= NextPulseSeconds && NextPulseSeconds <= endSec + 0.0001f)))
        {
            _hitThisPulse.Clear();
            PulseCount++;
            firesNow = true;

            if (impactTriggered && Definition.DestroyOnImpact)
                NextPulseSeconds = float.PositiveInfinity;
            else if (endSec - startSec <= intervalSec + 0.0001f)
                NextPulseSeconds = float.PositiveInfinity;
            else
                NextPulseSeconds += intervalSec;
        }

        bool doneDamaging = NextPulseSeconds > endSec + 0.0001f || ElapsedSeconds > endSec;
        if (ElapsedSeconds >= totalLife || (doneDamaging && Definition.MoveSpeed <= 0.01f && !firesNow))
            IsExpired = true;

        return firesNow;
    }

    private static Float3 UnitXY(Float3 value)
    {
        float len = MathF.Sqrt(value.X * value.X + value.Y * value.Y);
        return len > 1e-6f ? new Float3(value.X / len, value.Y / len, 0) : Float3.UnitX;
    }

    private bool MoveXY(GasProjectileDef def, IAbilitySystemComponent owner, float dt)
    {
        bool returning = def.ReturnAfter > 0 && ElapsedSeconds - dt + 1e-6f >= def.ReturnAfter;
        bool impact = false;
        if (returning || (def.MoveMode == GasProjectileMoveMode.Homing && HomingTarget != null &&
            ElapsedSeconds >= def.FreeFlyDelaySeconds))
        {
            var target = ResolveTargetPosition(returning ? owner : HomingTarget!, Origin);
            var offset = new Float3(target.X - Origin.X, target.Y - Origin.Y, 0);
            float distance = Float3.Length(offset);
            float travel = MathF.Max(0, def.MoveSpeed * dt);
            impact = returning ? distance <= MathF.Max(def.ImpactRadius, travel)
                : def.ImpactRadius > 0 && distance <= def.ImpactRadius;
            if (returning && travel > distance && travel > 0) _travelSeconds *= distance / travel;
            if (returning && impact) IsExpired = true;
            if (distance > 1e-6f)
            {
                Float3 desired = offset / distance;
                float turn = MathF.Atan2(Forward.X * desired.Y - Forward.Y * desired.X,
                    Forward.X * desired.X + Forward.Y * desired.Y);
                float limit = returning ? MathF.PI : MathF.Max(0, def.TurnRateDegPerSec) * Maths.Deg2Rad * dt;
                var (sin, cos) = MathF.SinCos(Math.Clamp(turn, -limit, limit));
                Forward = UnitXY(new Float3(Forward.X * cos - Forward.Y * sin, Forward.X * sin + Forward.Y * cos, 0));
            }
            _velocityXY = Forward * (returning && dt > 0 ? MathF.Min(def.MoveSpeed, distance / dt) : def.MoveSpeed);
        }
        Float3 gravity = Float3.UnitY * def.GravityY;
        Float3 move = (_velocityXY + gravity * (.5f * dt)) * dt;
        _velocityXY += gravity * dt;
        float length = Float3.Length(move);
        if (length <= 1e-6f) return impact;
        float requested = length;
        Float3 dir = Incoming = move / length;
        Forward = UnitXY(_velocityXY);
        if (def.MaxRange > 0) length = MathF.Min(length, MathF.Max(0, def.MaxRange - TravelledDistance));
        float radius = def.TargetCatcher is CatchCircle2D circle ? MathF.Max(.001f, circle.Radius) : .001f;
        if (def.Walls2D.Mask != 0 && owner.OwnerGameObject?.Scene is { IsDisposed: false } scene &&
            scene.Physics2D.CircleCast(Origin.XY, radius, dir.XY, length, out var hit, def.Walls2D, QueryTriggerInteraction.Ignore))
        {
            length = MathF.Max(0, hit.Distance - .001f);
            if (_bounces++ >= def.Bounces2D) IsExpired = true;
            else
            {
                var normal = new Float3(hit.Normal.X, hit.Normal.Y, 0);
                _velocityXY -= normal * (2 * Float3.Dot(_velocityXY, normal));
                Forward = UnitXY(_velocityXY);
            }
        }
        _travelSeconds *= length / requested;
        Origin += dir * length;
        TravelledDistance += length;
        return impact;
    }

    private static Float3 SteerPlanar(Float3 current, Float3 desired, float maxAngleRad)
    {
        float dot = Math.Clamp(current.X * desired.X + current.Z * desired.Z, -1f, 1f);
        float angle = MathF.Acos(dot);
        if (angle <= maxAngleRad || angle < 1e-4f)
            return desired;
        float cross = current.Z * desired.X - current.X * desired.Z;
        float sign = cross >= 0f ? 1f : -1f;
        float cos = MathF.Cos(maxAngleRad);
        float sin = MathF.Sin(maxAngleRad) * sign;
        return NormalizePlanarOrDefault(new Float3(
            current.X * cos + current.Z * sin,
            0f,
            -current.X * sin + current.Z * cos));
    }

    private void SyncAttachedPose(bool followRotation)
    {
        if (Owner == null || Definition == null)
            return;

        if (Definition.MoveMode is not (GasProjectileMoveMode.BindToCaster
            or GasProjectileMoveMode.BindWithoutRotate
            or GasProjectileMoveMode.BindAndAroundRotate))
        {
            return;
        }

        if (GasWorld.Current.TargetQueryProvider is { } provider)
        {
            Origin = provider.GetActorPosition(Owner);
        }
        else if (Owner.OwnerGameObject is { IsDisposed: false } go)
        {
            Origin = go.Transform.Position;
        }

        if (followRotation && Owner.OwnerGameObject is { IsDisposed: false } rotGo)
            Forward = Definition.UseXY ? UnitXY(rotGo.Transform.TransformDirection(Float3.UnitX))
                : NormalizePlanarOrDefault(rotGo.Transform.Forward);
    }

    private static Float3 NormalizePlanarOrDefault(Float3 v)
    {
        float lenSq = v.X * v.X + v.Z * v.Z;
        if (lenSq > 1e-6f)
        {
            float inv = 1f / MathF.Sqrt(lenSq);
            return new Float3(v.X * inv, 0f, v.Z * inv);
        }
        float len3Sq = Float3.LengthSquared(v);
        if (len3Sq > 1e-6f)
            return v / MathF.Sqrt(len3Sq);
        return new Float3(0f, 0f, 1f);
    }

    public void ResetForPool()
    {
        Owner = null;
        HomingTarget = null;
        Definition = null;
        Origin = default;
        Forward = new Float3(0f, 0f, 1f);
        TravelledDistance = 0f;
        Level = 1;
        DelayRemainingSeconds = 0f;
        ElapsedSeconds = 0f;
        NextPulseSeconds = 0f;
        PulseCount = 0;
        IsExpired = true;
        _hitThisPulse.Clear();
    }
}

/// <summary>
/// Pooled scheduler for delayed, moving, and multi-pulse <see cref="GasProjectileSpec"/> instances.
/// Hosted by <see cref="GasWorld.Projectiles"/> so active projectiles work uniformly in headless
/// unit tests, single-hero sandboxes, and full battle arenas.
/// </summary>
public sealed class GasProjectileRunner
{
    private readonly GasObjectPool<GasProjectileSpec> _pool;

    /// <summary>Retain up to 128 specs by default.</summary>
    public GasProjectileRunner() : this(128) { }

    /// <summary>Choose a retention limit for arenas with larger simultaneous volleys.</summary>
    public GasProjectileRunner(int poolCapacity)
    {
        _pool = new(static () => new GasProjectileSpec(), maxCapacity: poolCapacity, prewarm: 16);
    }

    private readonly List<GasProjectileSpec> _active = new(32);
    private readonly List<IAbilitySystemComponent> _targetScratch = new(64);

    private readonly List<RaycastHit2D> _contacts = new(80);
    private Collider2D[] _overlaps = new Collider2D[64];
    private RaycastHit2D[] _casts = new RaycastHit2D[16];
    private bool _ticking;
    /// <summary>Number of continuous steps which filled a candidate buffer.</summary>
    public int SaturatedSteps { get; private set; }

    /// <summary>Preallocate larger continuous query buffers between ticks.</summary>
    public void Reserve(int capacity)
    {
        if (_ticking) return;
        capacity = Math.Clamp(capacity, 1, 8192);
        if (capacity > _overlaps.Length) Array.Resize(ref _overlaps, capacity);
        if (capacity > _casts.Length) Array.Resize(ref _casts, capacity);
        _contacts.EnsureCapacity(capacity);
        _targetScratch.EnsureCapacity(capacity);
    }

    public int ActiveCount => _active.Count;
    public IReadOnlyList<GasProjectileSpec> ActiveProjectiles => _active;

    public GasProjectileSpec Spawn(
        IAbilitySystemComponent owner,
        GasProjectileDef definition,
        Float3 origin,
        Float3 forward,
        int level = -1,
        IAbilitySystemComponent? target = null)
    {
        if (owner == null) throw new ArgumentNullException(nameof(owner));
        if (definition == null) throw new ArgumentNullException(nameof(definition));

        GasProjectileSpec spec = _pool.Rent();
        spec.Initialize(owner, definition, origin, forward, level > 0 ? level : owner.Level, target);
        _active.Add(spec);
        return spec;
    }

    [HotPath]
    public void Tick(float deltaTime)
    {
        int count = _active.Count;
        if (count == 0 || deltaTime <= 0f || _ticking) return;
        _ticking = true;
        try
        {
            // Callbacks may cancel, clear or spawn. No instance can return to the pool
            // while the current dispatch still holds it. New shots start on the next tick.
            for (int i = count - 1; i >= 0; i--)
            {
                var spec = _active[i];
                if (spec.Removed || !spec.Step(deltaTime)) continue;
                var position = spec.Origin;
                var direction = spec.Forward;
                try { ResolvePulse(spec); }
                finally
                {
                    if (!spec.IsExpired) spec.SetPose(position, direction);
                    _contacts.Clear();
                    _targetScratch.Clear();
                }
            }
        }
        finally
        {
            _ticking = false;
            Compact();
        }
    }

    private void Compact()
    {
        int write = 0;
        for (int i = 0; i < _active.Count; i++)
        {
            var spec = _active[i];
            if (spec.IsExpired || spec.Removed) _pool.Return(spec);
            else _active[write++] = spec;
        }
        _active.RemoveRange(write, _active.Count - write);
    }

    public int CancelOwnedBy(IAbilitySystemComponent owner)
    {
        int cancelled = 0;
        for (int i = 0; i < _active.Count; i++)
        {
            var spec = _active[i];
            if (!spec.Removed && ReferenceEquals(spec.Owner, owner))
            {
                spec.Removed = true;
                cancelled++;
            }
        }
        if (!_ticking && cancelled != 0) Compact();
        return cancelled;
    }

    public void Clear()
    {
        for (int i = 0; i < _active.Count; i++) _active[i].Removed = true;
        if (!_ticking) Compact();
    }

    private void ResolvePulse(GasProjectileSpec spec)
    {
        IAbilitySystemComponent? owner = spec.Owner;
        GasProjectileDef? def = spec.Definition;
        if (owner == null || def == null)
            return;

        _targetScratch.Clear();
        if (def.UseXY && def.Continuous2D && def.TargetCatcher is CatchCircle2D circle)
        {
            if (circle.Sweep(owner, spec.PreviousOrigin, spec.SweepEnd, spec.Incoming, _targetScratch, _contacts, _overlaps, _casts))
                SaturatedSteps++;
        }
        else
            def.TargetCatcher.CatchTargetsFromPose(owner, spec.Origin, spec.Forward, null, _targetScratch);
        IAbilitySystemComponent? firstHit = null;

        Float3 firstPoint = spec.Origin, firstNormal = default;
        int hits = 0;
        int targetCount = _targetScratch.Count;
        int maxContacts = def.UseXY && def.Continuous2D && def.TargetCatcher is CatchCircle2D
            ? def.TargetCatcher.Filter.MaxTargets : 0;
        for (int t = 0; t < targetCount && (maxContacts <= 0 || hits < maxContacts); t++)
        {
            IAbilitySystemComponent target = _targetScratch[t];
            if (spec.HasHitThisPulse(target))
                continue;
            bool blocked = false;
            if (def.UseXY && target.OwnerGameObject?.GetComponent(typeof(IProjectileReceiver2D)) is IProjectileReceiver2D gate &&
                !gate.AcceptProjectile(owner, out blocked)) continue;
            spec.MarkHitThisPulse(target);
            if (_contacts.Count > t)
            {
                var hit = _contacts[t];
                spec.SetPose(new Float3(hit.Point.X, hit.Point.Y, spec.Origin.Z), spec.Incoming);
                spec.ImpactNormal = new Float3(hit.Normal.X, hit.Normal.Y, 0);
                if (hits == 0) { firstPoint = spec.Origin; firstNormal = spec.ImpactNormal; }
            }

            bool appliedAny = def.UseXY && (blocked || def.OnImpact != null || def.DestroyOnImpact);
            int effectCount = blocked ? 0 : def.Effects.Count;
            for (int e = 0; e < effectCount; e++)
            {
                GameplayEffect effect = def.Effects[e];
                if (effect == null) continue;

                GameplayEffectContext ctx = owner.MakeEffectContext(def.SourceAbility ?? def, owner.OwnerGameObject);
                ctx.CustomData = def.CustomData;
                if (_contacts.Count > t) ctx.SetHitResult(spec.Origin, spec.ImpactNormal);
                else if (GasWorld.Current.TargetQueryProvider is { } provider)
                    ctx.SetHitResult(provider.GetActorPosition(target), new Float3(0f, 1f, 0f));
                else if (target.OwnerGameObject is { IsDisposed: false } targetGo)
                    ctx.SetHitResult(targetGo.Transform.Position, new Float3(0f, 1f, 0f));

                GameplayEffectSpec geSpec = owner.MakeOutgoingSpec(effect, spec.Level, ctx);
                int sbcCount = def.SetByCallerValues.Count;
                for (int s = 0; s < sbcCount; s++)
                {
                    GasSetByCallerValue kv = def.SetByCallerValues[s];
                    geSpec.SetByCaller(kv.Tag, kv.Value);
                }

                owner.ApplyGameplayEffectSpecToTarget(geSpec, target);
                if (spec.Removed) return;
                appliedAny = true;
            }

            if (def.UseXY && def.OnTarget2D != null)
            {
                def.OnTarget2D(spec, target);
                if (spec.Removed) return;
                appliedAny = true;
            }
            if (appliedAny)
            {
                firstHit ??= target;
                hits++;
                if (def.HitCueTag.IsValid)
                {
                    var cueParams = new GameplayCueParameters
                    {
                        MatchedTag = def.HitCueTag,
                        OriginalTag = def.HitCueTag,
                        Instigator = owner,
                        EffectCauser = owner.OwnerGameObject,
                        Location = spec.Origin,
                        Normal = _contacts.Count > t ? spec.ImpactNormal : spec.Forward,
                        HasLocation = true,
                        AbilityLevel = spec.Level,
                        StackCount = spec.PulseCount,
                    };
                    GameplayCueManager.Current.HandleCueTag(target, def.HitCueTag, GameplayCueTriggerPhase.OnExecute, in cueParams);
                }
                if (spec.Removed) return;
                if (def.UseXY && def.DestroyOnImpact) break;
            }
        }

        _targetScratch.Clear();

        if (_contacts.Count > 0 && hits > 0)
        {
            spec.SetPose(firstPoint, spec.Incoming);
            spec.ImpactNormal = firstNormal;
        }
        if (def.OnPulseEvaluated != null)
        {
            var report = new GasProjectilePulseReport(owner, def, spec.Origin, spec.Forward, spec.PulseCount, hits);
            def.OnPulseEvaluated.Invoke(report);
            if (spec.Removed) return;
        }

        if (hits > 0)
        {
            IAbilitySystemComponent? firstTarget = def.UseXY ? firstHit : spec.HomingTarget;
            def.OnImpact?.Invoke(spec, firstTarget);
            if (spec.Removed) return;
            if (def.ImpactChildProjectiles != null)
            {
                for (int c = 0; c < def.ImpactChildProjectiles.Count; c++)
                {
                    GasProjectileDef child = def.ImpactChildProjectiles[c];
                    if (child != null)
                        Spawn(owner, child, spec.Origin, spec.Forward, spec.Level, firstTarget);
                }
            }
            if (def.DestroyOnImpact)
                spec.Cancel();
        }
    }
}
