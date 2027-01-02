// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Filter target layers, sensors, world Z and surface normals (degrees from +X).</summary>
[Serializable]
public struct ContactFilter2D
{
    public bool UseTriggers;
    public bool UseLayerMask;
    public LayerMask LayerMask;
    public bool UseDepth;
    public float MinDepth, MaxDepth;
    public bool UseNormalAngle;
    public float MinNormalAngle, MaxNormalAngle;

    public static ContactFilter2D NoFilter => new() { UseTriggers = true };
    public void SetLayerMask(LayerMask mask) { LayerMask = mask; UseLayerMask = true; }
    public void SetDepth(float min, float max) { MinDepth = min; MaxDepth = max; UseDepth = true; }
    public void SetNormalAngle(float min, float max) { MinNormalAngle = min; MaxNormalAngle = max; UseNormalAngle = true; }

    internal readonly bool Accepts(Collider2D other)
    {
        if (!UseTriggers && other.IsTrigger) return false;
        if (UseLayerMask && !LayerMask.HasLayer(other.GameObject.LayerIndex)) return false;
        if (!UseDepth) return true;
        float z = other.Transform.Position.Z;
        return z >= MinDepth && z <= MaxDepth;
    }

    internal readonly bool AcceptsNormal(Float2 normal)
    {
        if (!UseNormalAngle) return true;
        float a = MathF.Atan2(normal.Y, normal.X) * Maths.Rad2Deg;
        if (a < 0) a += 360;
        return MinNormalAngle <= MaxNormalAngle ? a >= MinNormalAngle && a <= MaxNormalAngle
            : a >= MinNormalAngle || a <= MaxNormalAngle;
    }
}

/// <summary>Signed separation. Normal points from B towards A. Negative distances indicate penetration.</summary>
public struct ColliderDistance2D
{
    public bool IsValid;
    public Float2 PointA, PointB, Normal;
    public float Distance;
    public readonly bool IsOverlapped => IsValid && Distance < 0;
}

public static partial class Physics2D
{
    public static int Raycast(Float2 origin, Float2 direction, ContactFilter2D filter,
        Span<RaycastHit2D> results, float distance = 100_000f)
        => World.Raycast(origin, direction, distance, results, filter);

    public static int Linecast(Float2 start, Float2 end, ContactFilter2D filter, Span<RaycastHit2D> results)
    {
        Float2 d = end - start;
        return World.Raycast(start, d, MathF.Sqrt(d.X * d.X + d.Y * d.Y), results, filter);
    }

    public static int BoxCast(Float2 origin, Float2 size, float angleDegrees, Float2 direction,
        ContactFilter2D filter, Span<RaycastHit2D> results, float distance = 100_000f)
        => World.BoxCast(origin, size, angleDegrees, direction, distance, results, filter);

    public static int CircleCast(Float2 origin, float radius, Float2 direction,
        ContactFilter2D filter, Span<RaycastHit2D> results, float distance = 100_000f)
        => World.CircleCast(origin, radius, direction, distance, results, filter);

    public static RaycastHit2D CapsuleCast(Float2 origin, Float2 size, CapsuleDirection2D capsuleDirection,
        float angleDegrees, Float2 direction, float distance = 100_000f)
        => CapsuleCast(origin, size, capsuleDirection, angleDegrees, direction, distance, LayerMask.Everything);

    public static RaycastHit2D CapsuleCast(Float2 origin, Float2 size, CapsuleDirection2D capsuleDirection,
        float angleDegrees, Float2 direction, float distance, LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        RaycastHit2D result = default;
        World.CapsuleCast(origin, size, capsuleDirection, angleDegrees, direction, distance,
            new Span<RaycastHit2D>(ref result), layerMask, triggerInteraction);
        return result;
    }

    public static int CapsuleCastNonAlloc(Float2 origin, Float2 size, CapsuleDirection2D capsuleDirection,
        float angleDegrees, Float2 direction, Span<RaycastHit2D> results, float distance = 100_000f)
        => World.CapsuleCast(origin, size, capsuleDirection, angleDegrees, direction, distance, results, LayerMask.Everything);

    public static int CapsuleCastNonAlloc(Float2 origin, Float2 size, CapsuleDirection2D capsuleDirection,
        float angleDegrees, Float2 direction, Span<RaycastHit2D> results, float distance, LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
        => World.CapsuleCast(origin, size, capsuleDirection, angleDegrees, direction, distance, results, layerMask, triggerInteraction);

    public static int CapsuleCast(Float2 origin, Float2 size, CapsuleDirection2D capsuleDirection,
        float angleDegrees, Float2 direction, ContactFilter2D filter, Span<RaycastHit2D> results, float distance = 100_000f)
        => World.CapsuleCast(origin, size, capsuleDirection, angleDegrees, direction, distance, results, filter);

    public static ColliderDistance2D Distance(Collider2D a, Collider2D b)
        => a.GameObject?.Scene?.Physics2D.Distance(a, b) ?? default;

    public static Float2 ClosestPoint(Float2 point, Collider2D collider) => collider.ClosestPoint(point);
    public static bool IsTouching(Collider2D a, Collider2D b) => a.IsTouching(b);
    public static bool IsTouchingLayers(Collider2D collider, LayerMask mask) => collider.IsTouchingLayers(mask);
    public static int GetContacts(Collider2D collider, Span<ContactPoint2D> results) => collider.GetContacts(results);
    public static int GetContacts(Collider2D collider, ContactFilter2D filter, Span<ContactPoint2D> results)
        => collider.GetContacts(filter, results);
    public static int GetContacts(Collider2D a, Collider2D b, Span<ContactPoint2D> results)
        => GetContacts(a, b, default, results);
    public static int GetContacts(Collider2D a, Collider2D b, ContactFilter2D filter, Span<ContactPoint2D> results)
        => a.GameObject?.Scene?.Physics2D.Contacts(a, null, b, filter, results, false) ?? 0;
    public static int GetContacts(Rigidbody2D body, Span<ContactPoint2D> results) => body.GetContacts(results);
    public static int GetContacts(Rigidbody2D body, ContactFilter2D filter, Span<ContactPoint2D> results)
        => body.GetContacts(filter, results);
}

public abstract partial class Collider2D
{
    public Rigidbody2D? AttachedRigidbody => AttachedBody;

    /// <summary>Override for compound colliders that include both solid and one-way shapes.</summary>
    protected internal virtual bool IsOneWayShape(int shapeIndex) =>
        PlatformEffector is { Enabled: true, IsDisposed: false, UseOneWay: true };

    public int Cast(Float2 direction, Span<RaycastHit2D> results, float distance = 100_000f, bool ignoreSiblingColliders = true)
        => GameObject?.Scene?.Physics2D.Cast(ActiveBodyId, this, direction, distance, results, null, ignoreSiblingColliders) ?? 0;

    public int Cast(Float2 direction, ContactFilter2D filter, Span<RaycastHit2D> results, float distance = 100_000f,
        bool ignoreSiblingColliders = true)
        => GameObject?.Scene?.Physics2D.Cast(ActiveBodyId, this, direction, distance, results, filter, ignoreSiblingColliders) ?? 0;

    public Float2 ClosestPoint(Float2 position) => GameObject?.Scene?.Physics2D.ClosestPoint(this, position) ?? position;
    public ColliderDistance2D Distance(Collider2D other) => Physics2D.Distance(this, other);
    public int GetContacts(Span<ContactPoint2D> results) => GetContacts(default, results);
    public int GetContacts(ContactFilter2D filter, Span<ContactPoint2D> results)
        => GameObject?.Scene?.Physics2D.Contacts(this, null, null, filter, results, false) ?? 0;
    public bool IsTouching(Collider2D other) => IsTouching(other, ContactFilter2D.NoFilter);
    public bool IsTouching(Collider2D other, ContactFilter2D filter)
        => other != null && GameObject?.Scene?.Physics2D.Contacts(this, null, other, filter, default, true) > 0;
    public bool IsTouching(ContactFilter2D filter)
        => GameObject?.Scene?.Physics2D.Contacts(this, null, null, filter, default, true) > 0;
    public bool IsTouchingLayers() => IsTouching(ContactFilter2D.NoFilter);
    public bool IsTouchingLayers(LayerMask mask)
    {
        var filter = ContactFilter2D.NoFilter;
        filter.SetLayerMask(mask);
        return IsTouching(filter);
    }
}

public sealed partial class Rigidbody2D
{
    public int Cast(Float2 direction, Span<RaycastHit2D> results, float distance = 100_000f)
        => GameObject?.Scene?.Physics2D.Cast(BodyId, null, direction, distance, results, null, true) ?? 0;
    public int Cast(Float2 direction, ContactFilter2D filter, Span<RaycastHit2D> results, float distance = 100_000f)
        => GameObject?.Scene?.Physics2D.Cast(BodyId, null, direction, distance, results, filter, true) ?? 0;
    public int GetContacts(Span<ContactPoint2D> results) => GetContacts(default, results);
    public int GetContacts(ContactFilter2D filter, Span<ContactPoint2D> results)
        => GameObject?.Scene?.Physics2D.Contacts(null, this, null, filter, results, false) ?? 0;
    public bool IsTouching(Collider2D other) => IsTouching(other, ContactFilter2D.NoFilter);
    public bool IsTouching(Collider2D other, ContactFilter2D filter)
        => other != null && GameObject?.Scene?.Physics2D.Contacts(null, this, other, filter, default, true) > 0;
    public bool IsTouching(ContactFilter2D filter)
        => GameObject?.Scene?.Physics2D.Contacts(null, this, null, filter, default, true) > 0;
    public bool IsTouchingLayers() => IsTouching(ContactFilter2D.NoFilter);
    public bool IsTouchingLayers(LayerMask mask)
    {
        var filter = ContactFilter2D.NoFilter;
        filter.SetLayerMask(mask);
        return IsTouching(filter);
    }
}
