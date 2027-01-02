// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.GAS;

/// <summary>Helper locating an <see cref="IAbilitySystemComponent"/> from any scene <see cref="GameObject"/>.</summary>
public static class GasComponentLookup
{
    public static IAbilitySystemComponent? FindAsc(GameObject? go, bool searchParents = true)
    {
        GameObject? cursor = go;
        while (cursor is not null && !cursor.IsDisposed)
        {
            var components = cursor.GetComponentView();
            for (int i = 0; i < components.Count; i++)
            {
                var comp = components[i];
                if (comp is IAbilitySystemComponent direct) return direct;
                if (comp is IAbilitySystemOwner { AbilitySystem: { } owner }) return owner;
            }
            if (!searchParents)
                break;
            cursor = cursor.Parent;
        }
        return null;
    }
}

/// <summary>Shared target filtering rules applied by all <see cref="TargetCatcherBase"/> implementations.</summary>
[InlineProperty]
public sealed class TargetFilter
{
    public bool ExcludeSelf = true;
    public LayerMask LayerMask = LayerMask.Everything;
    public GameplayTagRequirements TargetTagRequirements;
    [Min(0f)]
    public int MaxTargets;
    public bool SortByDistance = true;

    public bool Matches(IAbilitySystemComponent owner, IAbilitySystemComponent candidate)
    {
        if (candidate == null)
            return false;
        if (ExcludeSelf && ReferenceEquals(owner, candidate))
            return false;
        if (!TargetTagRequirements.IsEmpty && !TargetTagRequirements.RequirementsMet(candidate.Tags))
            return false;
        return true;
    }
}

/// <summary>
/// Polymorphic target acquisition strategy used by <see cref="TimelineAbility"/> ReleaseEffect tracks
/// and custom gameplay abilities. Supports 3D physics, 2D physics, and fallback registry queries
/// (works identically in headless tests without a loaded physics world).
/// </summary>
public abstract class TargetCatcherBase
{
    public TargetFilter Filter = new();

    // Shared reusable physics scratch buffers (main-thread gameplay queries).
    protected static readonly List<ShapeCastHit> SharedHits3D = new(32);
    protected static readonly List<RaycastHit> SharedRaycastHits3D = new(16);
    protected static readonly Collider2D[] SharedColliders2D = new Collider2D[64];
    protected static readonly RaycastHit2D[] SharedRaycastHits2D = new RaycastHit2D[16];

    public abstract void CatchTargets(
        IAbilitySystemComponent owner,
        IAbilitySystemComponent? mainTarget,
        List<IAbilitySystemComponent> results);

    /// <summary>
    /// Evaluates target acquisition around an arbitrary world pose (<paramref name="origin"/>,
    /// <paramref name="forward"/>), enabling detached projectiles and headless unit tests without
    /// requiring the caster's Transform to match the hitbox center.
    /// </summary>
    public virtual void CatchTargetsFromPose(
        IAbilitySystemComponent owner,
        Float3 origin,
        Float3 forward,
        IAbilitySystemComponent? mainTarget,
        List<IAbilitySystemComponent> results)
    {
        CatchTargets(owner, mainTarget, results);
    }

    protected static Float3 ResolvePlanarForward(Float3 raw)
    {
        float lenSq = raw.X * raw.X + raw.Z * raw.Z;
        if (lenSq > 1e-6f)
        {
            float inv = 1f / MathF.Sqrt(lenSq);
            return new Float3(raw.X * inv, 0f, raw.Z * inv);
        }
        return new Float3(0f, 0f, 1f);
    }

    /// <summary>Offsets <paramref name="origin"/> in the planar basis (right = up x forward, forward = +Z).</summary>
    protected static Float3 ResolveOffsetOrigin(Float3 origin, Float3 forward, Float3 localOffset)
    {
        if (MathF.Abs(localOffset.X) < 1e-5f && MathF.Abs(localOffset.Y) < 1e-5f && MathF.Abs(localOffset.Z) < 1e-5f)
            return origin;
        Float3 along = ResolvePlanarForward(forward);
        Float3 right = new(along.Z, 0f, -along.X);
        return origin + (right * localOffset.X) + new Float3(0f, localOffset.Y, 0f) + (along * localOffset.Z);
    }

    protected static Float3 GetActorWorldPosition(IAbilitySystemComponent actor)
    {
        if (GasWorld.Current.TargetQueryProvider is { } provider)
            return provider.GetActorPosition(actor);
        GameObject? go = actor.OwnerGameObject;
        return go is not null && !go.IsDisposed ? go.Transform.Position : default;
    }

    protected void QuerySpatialFallback(
        IAbilitySystemComponent owner,
        Float3 center,
        float radius,
        List<IAbilitySystemComponent> results)
    {
        if (GasWorld.Current.TargetQueryProvider is { } provider)
        {
            provider.QueryInRadius(center, radius, owner, results);
            for (int i = results.Count - 1; i >= 0; i--)
            {
                if (!Filter.Matches(owner, results[i]))
                    results.RemoveAt(i);
            }
            return;
        }

        IReadOnlyList<IGasTickable> all = GasWorld.Current.RegisteredComponents;
        float radiusSq = radius * radius;
        for (int i = 0; i < all.Count; i++)
        {
            if (all[i] is IAbilitySystemComponent asc && asc.OwnerGameObject is { IsDisposed: false } go)
            {
                if (Float3.LengthSquared(go.Transform.Position - center) <= radiusSq)
                    TryAddCandidate(owner, asc, results);
            }
        }
    }

    protected void TryAddCandidate(
        IAbilitySystemComponent owner,
        IAbilitySystemComponent? candidate,
        List<IAbilitySystemComponent> results)
    {
        if (candidate == null || !Filter.Matches(owner, candidate))
            return;

        for (int i = 0; i < results.Count; i++)
        {
            if (ReferenceEquals(results[i], candidate))
                return;
        }
        results.Add(candidate);
    }

    protected void FinalizeResults(IAbilitySystemComponent owner, List<IAbilitySystemComponent> results,
        Float3? pose = null)
    {
        if (results.Count <= 1)
            return;

        if (Filter.SortByDistance && owner.OwnerGameObject is { IsDisposed: false } ownerGo)
        {
            Float3 origin = pose ?? ownerGo.Transform.Position;
            // Simple insertion sort: small target counts, zero closure/LINQ allocations.
            for (int i = 1; i < results.Count; i++)
            {
                IAbilitySystemComponent key = results[i];
                float keyDist = DistanceSq(origin, key);
                int j = i - 1;
                while (j >= 0 && DistanceSq(origin, results[j]) > keyDist)
                {
                    results[j + 1] = results[j];
                    j--;
                }
                results[j + 1] = key;
            }
        }

        if (Filter.MaxTargets > 0 && results.Count > Filter.MaxTargets)
            results.RemoveRange(Filter.MaxTargets, results.Count - Filter.MaxTargets);
    }

    /// <summary>Transform a local XY offset using the caller's planar X axis.</summary>
    protected static Float3 RotateXY(Float3 forward, Float2 offset)
    {
        float length = MathF.Sqrt(forward.X * forward.X + forward.Y * forward.Y);
        return length > 1e-6f ? new Float3((forward.X * offset.X - forward.Y * offset.Y) / length,
            (forward.Y * offset.X + forward.X * offset.Y) / length, 0) : new Float3(offset.X, offset.Y, 0);
    }

    protected static Float3 GetWorldPoint(IAbilitySystemComponent owner, Float3 localOffset)
    {
        GameObject? go = owner.OwnerGameObject;
        if (go is null || go.IsDisposed)
            return localOffset;
        return go.Transform.TransformPoint(localOffset);
    }

    protected static Quaternion GetWorldRotation(IAbilitySystemComponent owner)
    {
        GameObject? go = owner.OwnerGameObject;
        return go is not null && !go.IsDisposed ? go.Transform.Rotation : Quaternion.Identity;
    }

    protected static Float3 GetWorldForward(IAbilitySystemComponent owner)
    {
        GameObject? go = owner.OwnerGameObject;
        return go is not null && !go.IsDisposed ? go.Transform.Forward : new Float3(0f, 0f, 1f);
    }

    private static float DistanceSq(Float3 origin, IAbilitySystemComponent asc)
    {
        if (GasWorld.Current.TargetQueryProvider is { } provider)
            return Float3.LengthSquared(provider.GetActorPosition(asc) - origin);
        GameObject? go = asc.OwnerGameObject;
        if (go is null || go.IsDisposed)
            return float.MaxValue;
        return Float3.LengthSquared(go.Transform.Position - origin);
    }
}

/// <summary>Captures the owning ASC itself.</summary>
public sealed class CatchSelf : TargetCatcherBase
{
    public CatchSelf()
    {
        Filter.ExcludeSelf = false;
    }

    public override void CatchTargets(IAbilitySystemComponent owner, IAbilitySystemComponent? mainTarget, List<IAbilitySystemComponent> results)
    {
        results.Clear();
        TryAddCandidate(owner, owner, results);
    }
}

/// <summary>Captures the explicit pointed <paramref name="mainTarget"/> passed at ability activation.</summary>
public sealed class CatchMainTarget : TargetCatcherBase
{
    public override void CatchTargets(IAbilitySystemComponent owner, IAbilitySystemComponent? mainTarget, List<IAbilitySystemComponent> results)
    {
        results.Clear();
        if (mainTarget != null)
            TryAddCandidate(owner, mainTarget, results);
    }
}

/// <summary>Captures all targets within a 3D sphere using <see cref="Physics.OverlapSphere"/> (or GasWorld spatial fallback when no physics scene is active).</summary>
public sealed class CatchSphere3D : TargetCatcherBase
{
    public Float3 LocalOffset;
    [Min(0.05f)]
    public float Radius = 3f;
    public bool UsePhysicsWhenAvailable = true;

    public override void CatchTargets(IAbilitySystemComponent owner, IAbilitySystemComponent? mainTarget, List<IAbilitySystemComponent> results)
    {
        CatchTargetsFromPose(owner, GetActorWorldPosition(owner), GetWorldForward(owner), mainTarget, results);
    }

    public override void CatchTargetsFromPose(
        IAbilitySystemComponent owner,
        Float3 origin,
        Float3 forward,
        IAbilitySystemComponent? mainTarget,
        List<IAbilitySystemComponent> results)
    {
        results.Clear();
        Float3 center = ResolveOffsetOrigin(origin, forward, LocalOffset);

        if (UsePhysicsWhenAvailable && owner.OwnerGameObject?.Scene is { IsDisposed: false } scene)
        {
            SharedHits3D.Clear();
            int hitCount = scene.Physics.OverlapSphere(center, Radius, SharedHits3D, Filter.LayerMask);
            for (int i = 0; i < hitCount; i++)
            {
                GameObject? hitGo = SharedHits3D[i].Collider?.GameObject ?? SharedHits3D[i].Transform?.GameObject;
                TryAddCandidate(owner, GasComponentLookup.FindAsc(hitGo), results);
            }
            SharedHits3D.Clear();
        }

        // Fall back to custom spatial provider or GasWorld registry when physics yielded no collider hits.
        if (results.Count == 0)
            QuerySpatialFallback(owner, center, Radius, results);

        FinalizeResults(owner, results);
    }
}

/// <summary>Captures targets inside an oriented 3D box using <see cref="Physics.OverlapBox"/> (with planar fallback).</summary>
public sealed class CatchBox3D : TargetCatcherBase
{
    public Float3 LocalOffset = new(0f, 0f, 1.5f);
    public Float3 BoxSize = new(2f, 2f, 3f);
    public bool UsePhysicsWhenAvailable = true;

    public override void CatchTargets(IAbilitySystemComponent owner, IAbilitySystemComponent? mainTarget, List<IAbilitySystemComponent> results)
    {
        CatchTargetsFromPose(owner, GetActorWorldPosition(owner), GetWorldForward(owner), mainTarget, results);
    }

    public override void CatchTargetsFromPose(
        IAbilitySystemComponent owner,
        Float3 origin,
        Float3 forward,
        IAbilitySystemComponent? mainTarget,
        List<IAbilitySystemComponent> results)
    {
        results.Clear();
        Float3 center = ResolveOffsetOrigin(origin, forward, LocalOffset);
        Float3 along = ResolvePlanarForward(forward);
        Quaternion rot = Quaternion.LookRotation(along, Float3.UnitY);

        if (UsePhysicsWhenAvailable && owner.OwnerGameObject?.Scene is { IsDisposed: false } scene)
        {
            SharedHits3D.Clear();
            int hitCount = scene.Physics.OverlapBox(center, BoxSize, rot, SharedHits3D, Filter.LayerMask);
            for (int i = 0; i < hitCount; i++)
            {
                GameObject? hitGo = SharedHits3D[i].Collider?.GameObject ?? SharedHits3D[i].Transform?.GameObject;
                TryAddCandidate(owner, GasComponentLookup.FindAsc(hitGo), results);
            }
            SharedHits3D.Clear();
        }

        if (results.Count == 0)
        {
            Float3 right = new(along.Z, 0f, -along.X);
            float halfW = MathF.Max(0.05f, BoxSize.X * 0.5f);
            float halfL = MathF.Max(0.05f, BoxSize.Z * 0.5f);
            float broadR = MathF.Sqrt(halfW * halfW + halfL * halfL);
            QuerySpatialFallback(owner, center, broadR, results);
            for (int i = results.Count - 1; i >= 0; i--)
            {
                Float3 delta = GetActorWorldPosition(results[i]) - center;
                float projR = MathF.Abs(delta.X * right.X + delta.Z * right.Z);
                float projF = MathF.Abs(delta.X * along.X + delta.Z * along.Z);
                if (projR > halfW || projF > halfL)
                    results.RemoveAt(i);
            }
        }

        FinalizeResults(owner, results);
    }
}

/// <summary>
/// Oriented planar XZ rectangle catcher centered at <see cref="LocalOffset"/> (<c>X</c>=right, <c>Z</c>=forward)
/// with full <see cref="Width"/> perpendicular to forward and full <see cref="Length"/> along forward.
/// Matches ARPG melee sweep / slam boxes cleanly with or without physics colliders.
/// </summary>
public sealed class CatchCenteredBox3D : TargetCatcherBase
{
    public Float3 LocalOffset;
    [Min(0.1f)]
    public float Width = 2f;
    [Min(0.1f)]
    public float Length = 4f;
    [Min(0.1f)]
    public float Height = 3f;
    public bool UsePhysicsWhenAvailable = true;

    public override void CatchTargets(IAbilitySystemComponent owner, IAbilitySystemComponent? mainTarget, List<IAbilitySystemComponent> results)
    {
        CatchTargetsFromPose(owner, GetActorWorldPosition(owner), GetWorldForward(owner), mainTarget, results);
    }

    public override void CatchTargetsFromPose(
        IAbilitySystemComponent owner,
        Float3 origin,
        Float3 forward,
        IAbilitySystemComponent? mainTarget,
        List<IAbilitySystemComponent> results)
    {
        results.Clear();
        Float3 along = ResolvePlanarForward(forward);
        Float3 right = new(along.Z, 0f, -along.X);
        Float3 center = ResolveOffsetOrigin(origin, along, LocalOffset);
        float halfW = MathF.Max(0.1f, Width * 0.5f);
        float halfL = MathF.Max(0.1f, Length * 0.5f);
        float broadR = MathF.Sqrt(halfW * halfW + halfL * halfL);

        if (UsePhysicsWhenAvailable && owner.OwnerGameObject?.Scene is { IsDisposed: false } scene)
        {
            Quaternion rot = Quaternion.LookRotation(along, Float3.UnitY);
            SharedHits3D.Clear();
            int hitCount = scene.Physics.OverlapBox(center, new Float3(Width, Height, Length), rot, SharedHits3D, Filter.LayerMask);
            for (int i = 0; i < hitCount; i++)
            {
                GameObject? hitGo = SharedHits3D[i].Collider?.GameObject ?? SharedHits3D[i].Transform?.GameObject;
                TryAddCandidate(owner, GasComponentLookup.FindAsc(hitGo), results);
            }
            SharedHits3D.Clear();
        }

        if (results.Count == 0)
        {
            QuerySpatialFallback(owner, center, broadR, results);
            for (int i = results.Count - 1; i >= 0; i--)
            {
                Float3 delta = GetActorWorldPosition(results[i]) - center;
                float projR = MathF.Abs(delta.X * right.X + delta.Z * right.Z);
                float projF = MathF.Abs(delta.X * along.X + delta.Z * along.Z);
                if (projR > halfW || projF > halfL)
                    results.RemoveAt(i);
            }
        }

        FinalizeResults(owner, results);
    }
}

/// <summary>Captures targets inside a 3D capsule volume.</summary>
public sealed class CatchCapsule3D : TargetCatcherBase
{
    public Float3 LocalPoint1 = new(0f, 0f, 0.5f);
    public Float3 LocalPoint2 = new(0f, 0f, 3.0f);
    [Min(0.05f)]
    public float Radius = 1f;

    public override void CatchTargets(IAbilitySystemComponent owner, IAbilitySystemComponent? mainTarget, List<IAbilitySystemComponent> results)
    {
        results.Clear();
        if (owner.OwnerGameObject?.Scene is { IsDisposed: false } scene)
        {
            Float3 p1 = GetWorldPoint(owner, LocalPoint1);
            Float3 p2 = GetWorldPoint(owner, LocalPoint2);
            SharedHits3D.Clear();
            int hitCount = scene.Physics.OverlapCapsule(p1, p2, Radius, SharedHits3D, Filter.LayerMask);
            for (int i = 0; i < hitCount; i++)
            {
                GameObject? hitGo = SharedHits3D[i].Collider?.GameObject ?? SharedHits3D[i].Transform?.GameObject;
                TryAddCandidate(owner, GasComponentLookup.FindAsc(hitGo), results);
            }
            SharedHits3D.Clear();
        }
        FinalizeResults(owner, results);
    }
}

/// <summary>
/// 3D melee sector / cone target catcher: performs sphere broadphase + horizontal cone angle check.
/// Works seamlessly with both 3D Physics colliders and GasWorld spatial actors.
/// </summary>
public sealed class CatchCone3D : TargetCatcherBase
{
    public Float3 LocalOriginOffset;
    [Min(0.1f)]
    public float Range = 3.5f;
    [Range(5f, 360f)]
    public float AngleDegrees = 110f;
    public bool PlanarXZ = true;
    public bool UsePhysicsWhenAvailable = true;

    public override void CatchTargets(IAbilitySystemComponent owner, IAbilitySystemComponent? mainTarget, List<IAbilitySystemComponent> results)
    {
        CatchTargetsFromPose(owner, GetActorWorldPosition(owner), GetWorldForward(owner), mainTarget, results);
    }

    public override void CatchTargetsFromPose(
        IAbilitySystemComponent owner,
        Float3 origin,
        Float3 forward,
        IAbilitySystemComponent? mainTarget,
        List<IAbilitySystemComponent> results)
    {
        results.Clear();
        Float3 coneOrigin = ResolveOffsetOrigin(origin, forward, LocalOriginOffset);
        if (PlanarXZ) forward = ResolvePlanarForward(forward);
        else
        {
            float fwdLenSq = Float3.LengthSquared(forward);
            forward = fwdLenSq > 1e-6f ? forward / MathF.Sqrt(fwdLenSq) : new Float3(0f, 0f, 1f);
        }

        float cosHalfAngle = MathF.Cos(Maths.Deg2Rad * (AngleDegrees * 0.5f));
        float rangeSq = Range * Range;

        if (UsePhysicsWhenAvailable && owner.OwnerGameObject?.Scene is { IsDisposed: false } scene)
        {
            SharedHits3D.Clear();
            int hitCount = scene.Physics.OverlapSphere(coneOrigin, Range, SharedHits3D, Filter.LayerMask);
            for (int i = 0; i < hitCount; i++)
            {
                GameObject? hitGo = SharedHits3D[i].Collider?.GameObject ?? SharedHits3D[i].Transform?.GameObject;
                IAbilitySystemComponent? asc = GasComponentLookup.FindAsc(hitGo);
                if (asc != null && IsInsideCone(coneOrigin, forward, cosHalfAngle, rangeSq, asc))
                    TryAddCandidate(owner, asc, results);
            }
            SharedHits3D.Clear();
        }

        // Fallback to custom spatial query provider or GasWorld registry when physics returned no collider hits.
        if (results.Count == 0)
        {
            QuerySpatialFallback(owner, coneOrigin, Range, results);
            for (int i = results.Count - 1; i >= 0; i--)
            {
                if (!IsInsideCone(coneOrigin, forward, cosHalfAngle, rangeSq, results[i]))
                    results.RemoveAt(i);
            }
        }

        FinalizeResults(owner, results);
    }

    private bool IsInsideCone(Float3 origin, Float3 forward, float cosHalfAngle, float rangeSq, IAbilitySystemComponent candidate)
    {
        Float3 pos = GetActorWorldPosition(candidate);
        if (GasWorld.Current.TargetQueryProvider == null && (candidate.OwnerGameObject is null || candidate.OwnerGameObject.IsDisposed))
            return false;

        Float3 delta = pos - origin;
        if (PlanarXZ) delta = new Float3(delta.X, 0f, delta.Z);
        float distSq = Float3.LengthSquared(delta);
        if (distSq > rangeSq)
            return false;
        if (distSq <= 1e-6f)
            return true;

        float dot = Float3.Dot(delta / MathF.Sqrt(distSq), forward);
        return dot >= cosHalfAngle;
    }
}

/// <summary>3D raycast target catcher along owner's forward vector.</summary>
public sealed class CatchRaycast3D : TargetCatcherBase
{
    public Float3 LocalOriginOffset = new(0f, 1f, 0f);
    [Min(0.1f)]
    public float MaxDistance = 20f;
    public bool Piercing;

    public override void CatchTargets(IAbilitySystemComponent owner, IAbilitySystemComponent? mainTarget, List<IAbilitySystemComponent> results)
    {
        results.Clear();
        if (owner.OwnerGameObject?.Scene is not { IsDisposed: false } scene)
            return;

        Float3 origin = GetWorldPoint(owner, LocalOriginOffset);
        Float3 dir = GetWorldForward(owner);
        SharedRaycastHits3D.Clear();
        int count = scene.Physics.RaycastAll(origin, dir, MaxDistance, SharedRaycastHits3D, Filter.LayerMask);
        for (int i = 0; i < count; i++)
        {
            GameObject? hitGo = SharedRaycastHits3D[i].Collider?.GameObject ?? SharedRaycastHits3D[i].Transform?.GameObject;
            TryAddCandidate(owner, GasComponentLookup.FindAsc(hitGo), results);
        }
        SharedRaycastHits3D.Clear();
        FinalizeResults(owner, results);

        if (!Piercing && results.Count > 1)
            results.RemoveRange(1, results.Count - 1);
    }
}

/// <summary>2D circular area target catcher using <see cref="PhysicsWorld2D.OverlapCircle"/>.</summary>
public sealed class CatchCircle2D : TargetCatcherBase
{
    public Float2 LocalOffset;
    [Min(0.05f)]
    public float Radius = 2f;

    internal bool Sweep(IAbilitySystemComponent owner, Float3 start, Float3 end, Float3 forward,
        List<IAbilitySystemComponent> results, List<RaycastHit2D> contacts,
        Collider2D[] overlaps, RaycastHit2D[] casts)
    {
        if (owner.OwnerGameObject?.Scene is not { IsDisposed: false } scene) return false;
        Float2 origin = start.XY + RotateXY(forward, LocalOffset).XY;
        Float2 delta = (end - start).XY;
        float distance = Float2.Length(delta);
        int count = scene.Physics2D.OverlapCircle(origin, Radius, overlaps,
            Filter.LayerMask, QueryTriggerInteraction.Collide);
        bool full = count == overlaps.Length;
        for (int i = 0; i < count; i++)
        {
            var collider = overlaps[i];
            overlaps[i] = null!;
            TryAddCandidate(owner, GasComponentLookup.FindAsc(collider?.GameObject), results);
            if (contacts.Count < results.Count)
                contacts.Add(new RaycastHit2D { Point = collider!.ClosestPoint(origin), Normal = -forward.XY });
        }
        if (distance > 1e-6f)
        {
            count = scene.Physics2D.CircleCast(origin, Radius, delta / distance, distance,
                casts, Filter.LayerMask, QueryTriggerInteraction.Collide);
            full |= count == casts.Length;
            for (int i = 0; i < count; ++i)
            {
                var contact = casts[i];
                casts[i] = default;
                TryAddCandidate(owner, GasComponentLookup.FindAsc(contact.Collider?.GameObject), results);
                if (contacts.Count < results.Count) contacts.Add(contact);
            }
        }
        return full;
    }

    public override void CatchTargets(IAbilitySystemComponent owner, IAbilitySystemComponent? mainTarget, List<IAbilitySystemComponent> results)
    {
        Query(owner, null, default, results);
    }

    public override void CatchTargetsFromPose(IAbilitySystemComponent owner, Float3 origin, Float3 forward,
        IAbilitySystemComponent? mainTarget, List<IAbilitySystemComponent> results) =>
        Query(owner, origin, forward, results);

    private void Query(IAbilitySystemComponent owner, Float3? pose, Float3 forward, List<IAbilitySystemComponent> results)
    {
        results.Clear();
        if (owner.OwnerGameObject?.Scene is not { IsDisposed: false } scene)
            return;

        Float3 world = pose.HasValue ? pose.Value + RotateXY(forward, LocalOffset)
            : GetWorldPoint(owner, new Float3(LocalOffset.X, LocalOffset.Y, 0f));
        int count = scene.Physics2D.OverlapCircle(
            new Float2(world.X, world.Y), Radius, SharedColliders2D, Filter.LayerMask);
        for (int i = 0; i < count; i++)
        {
            TryAddCandidate(owner, GasComponentLookup.FindAsc(SharedColliders2D[i]?.GameObject), results);
            SharedColliders2D[i] = null!;
        }
        FinalizeResults(owner, results, pose);
    }
}

/// <summary>2D box area target catcher using <see cref="PhysicsWorld2D.OverlapBox"/>.</summary>
public sealed class CatchBox2D : TargetCatcherBase
{
    public Float2 LocalOffset;
    public Float2 Size = new(2f, 2f);
    public float AngleOffsetDegrees;

    public override void CatchTargets(IAbilitySystemComponent owner, IAbilitySystemComponent? mainTarget, List<IAbilitySystemComponent> results)
    {
        Query(owner, null, default, results);
    }

    public override void CatchTargetsFromPose(IAbilitySystemComponent owner, Float3 origin, Float3 forward,
        IAbilitySystemComponent? mainTarget, List<IAbilitySystemComponent> results) =>
        Query(owner, origin, forward, results);

    private void Query(IAbilitySystemComponent owner, Float3? pose, Float3 forward, List<IAbilitySystemComponent> results)
    {
        results.Clear();
        if (owner.OwnerGameObject?.Scene is not { IsDisposed: false } scene)
            return;

        Float3 world = pose.HasValue ? pose.Value + RotateXY(forward, LocalOffset)
            : GetWorldPoint(owner, new Float3(LocalOffset.X, LocalOffset.Y, 0f));
        float angle = (pose.HasValue ? MathF.Atan2(forward.Y, forward.X) * Maths.Rad2Deg
            : owner.OwnerGameObject.Transform.EulerAngles.Z) + AngleOffsetDegrees;
        int count = scene.Physics2D.OverlapBox(
            new Float2(world.X, world.Y), Size, angle, SharedColliders2D, Filter.LayerMask);
        for (int i = 0; i < count; i++)
        {
            TryAddCandidate(owner, GasComponentLookup.FindAsc(SharedColliders2D[i]?.GameObject), results);
            SharedColliders2D[i] = null!;
        }
        FinalizeResults(owner, results, pose);
    }
}

/// <summary>2D raycast target catcher along owner's right/X axis.</summary>
public sealed class CatchRaycast2D : TargetCatcherBase
{
    public Float2 LocalOffset;
    public Float2 LocalDirection = new(1f, 0f);
    [Min(0.1f)]
    public float MaxDistance = 15f;

    public override void CatchTargets(IAbilitySystemComponent owner, IAbilitySystemComponent? mainTarget, List<IAbilitySystemComponent> results)
    {
        Query(owner, null, default, results);
    }

    public override void CatchTargetsFromPose(IAbilitySystemComponent owner, Float3 origin, Float3 forward,
        IAbilitySystemComponent? mainTarget, List<IAbilitySystemComponent> results) =>
        Query(owner, origin, forward, results);

    private void Query(IAbilitySystemComponent owner, Float3? pose, Float3 forward, List<IAbilitySystemComponent> results)
    {
        results.Clear();
        if (owner.OwnerGameObject?.Scene is not { IsDisposed: false } scene)
            return;

        Float3 worldOrigin = pose.HasValue ? pose.Value + RotateXY(forward, LocalOffset)
            : GetWorldPoint(owner, new Float3(LocalOffset.X, LocalOffset.Y, 0f));
        Float3 worldDir = pose.HasValue ? RotateXY(forward, LocalDirection) : owner.OwnerGameObject.Transform.TransformDirection(new Float3(LocalDirection.X, LocalDirection.Y, 0f));
        int count = scene.Physics2D.Raycast(
            new Float2(worldOrigin.X, worldOrigin.Y),
            new Float2(worldDir.X, worldDir.Y),
            MaxDistance,
            SharedRaycastHits2D,
            Filter.LayerMask);
        for (int i = 0; i < count; i++)
        {
            TryAddCandidate(owner, GasComponentLookup.FindAsc(SharedRaycastHits2D[i].Collider?.GameObject), results);
            SharedRaycastHits2D[i] = default;
        }
        FinalizeResults(owner, results, pose);
    }
}
