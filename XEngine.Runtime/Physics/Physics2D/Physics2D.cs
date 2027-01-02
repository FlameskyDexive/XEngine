// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>
/// Static facade over the current scene's <see cref="PhysicsWorld2D"/>.
/// Mirrors <see cref="Physics"/> for 2D gameplay scripts.
/// </summary>
public static partial class Physics2D
{
    /// <summary>The 2D physics world of <see cref="XEngine.Runtime.Resources.Scene.Current"/>.</summary>
    /// <exception cref="InvalidOperationException">No scene is current.</exception>
    public static PhysicsWorld2D World => Scene.Current?.Physics2D
        ?? throw new InvalidOperationException("Physics2D queries need an active scene (Scene.Current).");

    public static Float2 Gravity
    {
        get => World.Gravity;
        set => World.Gravity = value;
    }

    public static bool QueriesHitTriggers
    {
        get => World.QueriesHitTriggers;
        set => World.QueriesHitTriggers = value;
    }

    public static bool AutoSyncTransforms
    {
        get => World.AutoSyncTransforms;
        set => World.AutoSyncTransforms = value;
    }

    public static void SyncTransforms() => World.SyncTransforms();

    public static void IgnoreLayerCollision(int layer1, int layer2, bool ignore = true)
        => CollisionMatrix.SetLayerCollision(layer1, layer2, !ignore);

    public static bool GetIgnoreLayerCollision(int layer1, int layer2)
        => !CollisionMatrix.GetLayerCollision(layer1, layer2);

    // ── Raycast / Linecast ─────────────────────────────────────────────────

    public static RaycastHit2D Raycast(Float2 origin, Float2 direction, float distance = float.PositiveInfinity)
    {
        float clamped = float.IsFinite(distance) ? distance : 100_000f;
        World.Raycast(origin, direction, clamped, out RaycastHit2D hit);
        return hit;
    }

    public static RaycastHit2D Raycast(Float2 origin, Float2 direction, float distance, LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        float clamped = float.IsFinite(distance) ? distance : 100_000f;
        World.Raycast(origin, direction, clamped, out RaycastHit2D hit, layerMask, triggerInteraction);
        return hit;
    }

    public static bool Raycast(Float2 origin, Float2 direction, float maxDistance, out RaycastHit2D hit)
        => World.Raycast(origin, direction, maxDistance, out hit);

    public static bool Raycast(Float2 origin, Float2 direction, float maxDistance, out RaycastHit2D hit,
        LayerMask layerMask, QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
        => World.Raycast(origin, direction, maxDistance, out hit, layerMask, triggerInteraction);

    public static int RaycastNonAlloc(Float2 origin, Float2 direction, Span<RaycastHit2D> results,
        float distance = 100_000f)
        => World.Raycast(origin, direction, distance, results);

    public static int RaycastNonAlloc(Float2 origin, Float2 direction, Span<RaycastHit2D> results,
        float distance, LayerMask layerMask, QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
        => World.Raycast(origin, direction, distance, results, layerMask, triggerInteraction);

    public static RaycastHit2D Linecast(Float2 start, Float2 end)
    {
        World.Linecast(start, end, out RaycastHit2D hit);
        return hit;
    }

    public static RaycastHit2D Linecast(Float2 start, Float2 end, LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        World.Linecast(start, end, out RaycastHit2D hit, layerMask, triggerInteraction);
        return hit;
    }

    public static bool Linecast(Float2 start, Float2 end, out RaycastHit2D hit)
        => World.Linecast(start, end, out hit);

    public static bool Linecast(Float2 start, Float2 end, out RaycastHit2D hit,
        LayerMask layerMask, QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
        => World.Linecast(start, end, out hit, layerMask, triggerInteraction);

    // ── Shape Casts ────────────────────────────────────────────────────────

    public static RaycastHit2D BoxCast(Float2 origin, Float2 size, float angleDegrees, Float2 direction,
        float distance = 100_000f)
    {
        float clamped = float.IsFinite(distance) ? distance : 100_000f;
        World.BoxCast(origin, size, angleDegrees, direction, clamped, out RaycastHit2D hit);
        return hit;
    }

    public static RaycastHit2D BoxCast(Float2 origin, Float2 size, float angleDegrees, Float2 direction,
        float distance, LayerMask layerMask, QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        float clamped = float.IsFinite(distance) ? distance : 100_000f;
        World.BoxCast(origin, size, angleDegrees, direction, clamped, out RaycastHit2D hit, layerMask, triggerInteraction);
        return hit;
    }

    public static int BoxCastNonAlloc(Float2 origin, Float2 size, float angleDegrees, Float2 direction,
        Span<RaycastHit2D> results, float distance = 100_000f)
        => World.BoxCast(origin, size, angleDegrees, direction, distance, results);

    public static int BoxCastNonAlloc(Float2 origin, Float2 size, float angleDegrees, Float2 direction,
        Span<RaycastHit2D> results, float distance, LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
        => World.BoxCast(origin, size, angleDegrees, direction, distance, results, layerMask, triggerInteraction);

    public static RaycastHit2D CircleCast(Float2 origin, float radius, Float2 direction,
        float distance = 100_000f)
    {
        float clamped = float.IsFinite(distance) ? distance : 100_000f;
        World.CircleCast(origin, radius, direction, clamped, out RaycastHit2D hit);
        return hit;
    }

    public static RaycastHit2D CircleCast(Float2 origin, float radius, Float2 direction,
        float distance, LayerMask layerMask, QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
    {
        float clamped = float.IsFinite(distance) ? distance : 100_000f;
        World.CircleCast(origin, radius, direction, clamped, out RaycastHit2D hit, layerMask, triggerInteraction);
        return hit;
    }

    public static int CircleCastNonAlloc(Float2 origin, float radius, Float2 direction,
        Span<RaycastHit2D> results, float distance = 100_000f)
        => World.CircleCast(origin, radius, direction, distance, results);

    public static int CircleCastNonAlloc(Float2 origin, float radius, Float2 direction,
        Span<RaycastHit2D> results, float distance, LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
        => World.CircleCast(origin, radius, direction, distance, results, layerMask, triggerInteraction);

    // ── Overlaps ───────────────────────────────────────────────────────────

    public static Collider2D? OverlapPoint(Float2 point)
        => World.OverlapPoint(point);

    public static Collider2D? OverlapPoint(Float2 point, LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
        => World.OverlapPoint(point, layerMask, triggerInteraction);

    public static int OverlapPointNonAlloc(Float2 point, Span<Collider2D> results)
        => World.OverlapPoint(point, results);

    public static int OverlapPointNonAlloc(Float2 point, Span<Collider2D> results, LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
        => World.OverlapPoint(point, results, layerMask, triggerInteraction);

    public static Collider2D? OverlapCircle(Float2 point, float radius)
        => World.OverlapCircle(point, radius);

    public static Collider2D? OverlapCircle(Float2 point, float radius, LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
        => World.OverlapCircle(point, radius, layerMask, triggerInteraction);

    public static int OverlapCircleNonAlloc(Float2 point, float radius, Span<Collider2D> results)
        => World.OverlapCircle(point, radius, results);

    public static int OverlapCircleNonAlloc(Float2 point, float radius, Span<Collider2D> results,
        LayerMask layerMask, QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
        => World.OverlapCircle(point, radius, results, layerMask, triggerInteraction);

    public static Collider2D? OverlapBox(Float2 point, Float2 size, float angleDegrees)
        => World.OverlapBox(point, size, angleDegrees);

    public static Collider2D? OverlapBox(Float2 point, Float2 size, float angleDegrees, LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
        => World.OverlapBox(point, size, angleDegrees, layerMask, triggerInteraction);

    public static int OverlapBoxNonAlloc(Float2 point, Float2 size, float angleDegrees, Span<Collider2D> results)
        => World.OverlapBox(point, size, angleDegrees, results);

    public static int OverlapBoxNonAlloc(Float2 point, Float2 size, float angleDegrees, Span<Collider2D> results,
        LayerMask layerMask, QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
        => World.OverlapBox(point, size, angleDegrees, results, layerMask, triggerInteraction);

    public static Collider2D? OverlapArea(Float2 pointA, Float2 pointB)
        => World.OverlapArea(pointA, pointB);

    public static Collider2D? OverlapArea(Float2 pointA, Float2 pointB, LayerMask layerMask,
        QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
        => World.OverlapArea(pointA, pointB, layerMask, triggerInteraction);

    public static int OverlapAreaNonAlloc(Float2 pointA, Float2 pointB, Span<Collider2D> results)
        => World.OverlapArea(pointA, pointB, results);

    public static int OverlapAreaNonAlloc(Float2 pointA, Float2 pointB, Span<Collider2D> results,
        LayerMask layerMask, QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.UseGlobal)
        => World.OverlapArea(pointA, pointB, results, layerMask, triggerInteraction);
}
