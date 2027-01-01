// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine;
using XEngine.Vector;

namespace XEngine.GAS;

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
        Forward = NormalizePlanarOrDefault(forward);
        TravelledDistance = 0f;
        Level = level;
        DelayRemainingSeconds = definition.DelaySeconds > 0f ? definition.DelaySeconds : 0f;
        ElapsedSeconds = 0f;
        NextPulseSeconds = definition.DamageStartSeconds > 0f ? definition.DamageStartSeconds : 0f;
        PulseCount = 0;
        IsExpired = false;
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

        ElapsedSeconds += deltaTime;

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

        float totalLife = Definition.TotalLifetimeSeconds > 0f ? Definition.TotalLifetimeSeconds : 2.0f;
        float startSec = Definition.DamageStartSeconds > 0f ? Definition.DamageStartSeconds : 0f;
        float endSec = Definition.DamageEndSeconds > 0f ? Definition.DamageEndSeconds : startSec + 0.05f;
        float intervalSec = Definition.DamageIntervalSeconds > 0f
            ? Definition.DamageIntervalSeconds
            : MathF.Max(0.05f, endSec - startSec);

        bool firesNow = false;
        if (impactTriggered || (ElapsedSeconds >= NextPulseSeconds && NextPulseSeconds <= endSec + 0.0001f))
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
            Forward = NormalizePlanarOrDefault(rotGo.Transform.Forward);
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
    private readonly GasObjectPool<GasProjectileSpec> _pool = new(static () => new GasProjectileSpec(), maxCapacity: 128, prewarm: 16);
    private readonly List<GasProjectileSpec> _active = new(32);
    private readonly List<IAbilitySystemComponent> _targetScratch = new(64);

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
        if (count == 0 || deltaTime <= 0f)
            return;

        for (int i = count - 1; i >= 0; i--)
        {
            if (i >= _active.Count)
                continue;
            GasProjectileSpec spec = _active[i];
            bool firesNow = spec.Step(deltaTime);
            if (firesNow)
                ResolvePulse(spec);

            if (spec.IsExpired && i < _active.Count && ReferenceEquals(_active[i], spec))
            {
                _active.RemoveAt(i);
                _pool.Return(spec);
            }
        }
    }

    public int CancelOwnedBy(IAbilitySystemComponent owner)
    {
        if (owner == null) return 0;
        int cancelled = 0;
        for (int i = _active.Count - 1; i >= 0; i--)
        {
            GasProjectileSpec spec = _active[i];
            if (ReferenceEquals(spec.Owner, owner))
            {
                _active.RemoveAt(i);
                _pool.Return(spec);
                cancelled++;
            }
        }
        return cancelled;
    }

    public void Clear()
    {
        for (int i = _active.Count - 1; i >= 0; i--)
            _pool.Return(_active[i]);
        _active.Clear();
        _targetScratch.Clear();
    }

    private void ResolvePulse(GasProjectileSpec spec)
    {
        IAbilitySystemComponent? owner = spec.Owner;
        GasProjectileDef? def = spec.Definition;
        if (owner == null || def == null)
            return;

        _targetScratch.Clear();
        def.TargetCatcher.CatchTargetsFromPose(owner, spec.Origin, spec.Forward, null, _targetScratch);

        int hits = 0;
        int targetCount = _targetScratch.Count;
        for (int t = 0; t < targetCount; t++)
        {
            IAbilitySystemComponent target = _targetScratch[t];
            if (spec.HasHitThisPulse(target))
                continue;
            spec.MarkHitThisPulse(target);

            bool appliedAny = false;
            int effectCount = def.Effects.Count;
            for (int e = 0; e < effectCount; e++)
            {
                GameplayEffect effect = def.Effects[e];
                if (effect == null) continue;

                GameplayEffectContext ctx = owner.MakeEffectContext(def.SourceAbility ?? def, owner.OwnerGameObject);
                ctx.CustomData = def.CustomData;
                if (GasWorld.Current.TargetQueryProvider is { } provider)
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
                appliedAny = true;
            }

            if (appliedAny)
            {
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
                        Normal = spec.Forward,
                        HasLocation = true,
                        AbilityLevel = spec.Level,
                        StackCount = spec.PulseCount,
                    };
                    GameplayCueManager.Current.HandleCueTag(target, def.HitCueTag, GameplayCueTriggerPhase.OnExecute, in cueParams);
                }
            }
        }

        _targetScratch.Clear();

        if (def.OnPulseEvaluated != null)
        {
            var report = new GasProjectilePulseReport(owner, def, spec.Origin, spec.Forward, spec.PulseCount, hits);
            def.OnPulseEvaluated.Invoke(report);
        }

        if (hits > 0)
        {
            IAbilitySystemComponent? firstTarget = spec.HomingTarget;
            def.OnImpact?.Invoke(spec, firstTarget);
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
