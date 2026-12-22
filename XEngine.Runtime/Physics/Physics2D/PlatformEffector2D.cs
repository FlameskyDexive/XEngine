// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using Box2D.NET;

using XEngine.Echo;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>
/// One-way platform effector for 2D colliders (Unity <c>PlatformEffector2D</c> parity).
/// Bodies approaching from below pass through; bodies descending onto the top surface within
/// <see cref="SurfaceArc"/> collide normally. Powered by Box2D PreSolve callbacks.
/// </summary>
[AddComponentMenu("Physics 2D/Platform Effector 2D")]
[ComponentIcon("\uf062")]
public sealed class PlatformEffector2D : MonoBehaviour
{
    [SerializeField] private bool useOneWay = true;
    [SerializeField] private float surfaceArc = 180f;
    [SerializeField] private float rotationalOffset;
    [SerializeField] private bool useColliderMask;
    [SerializeField] private LayerMask colliderMask = LayerMask.Everything;

    /// <summary>When true, collisions only resolve on the top surface arc.</summary>
    public bool UseOneWay
    {
        get => useOneWay;
        set => useOneWay = value;
    }

    /// <summary>Angle in degrees centered around the platform up vector that acts as solid ground.</summary>
    public float SurfaceArc
    {
        get => surfaceArc;
        set => surfaceArc = Maths.Clamp(value, 0f, 360f);
    }

    /// <summary>Additional Z rotation offset (degrees) applied to the platform's local +Y surface normal.</summary>
    public float RotationalOffset
    {
        get => rotationalOffset;
        set => rotationalOffset = value;
    }

    /// <summary>When true, only layers matching <see cref="ColliderMask"/> collide with this platform.</summary>
    public bool UseColliderMask
    {
        get => useColliderMask;
        set => useColliderMask = value;
    }

    public LayerMask ColliderMask
    {
        get => colliderMask;
        set => colliderMask = value;
    }

    public override void OnEnable()
    {
        NotifySiblingColliders(this);
    }

    public override void OnDisable()
    {
        NotifySiblingColliders(null);
    }

    public override void OnValidate()
    {
        surfaceArc = Maths.Clamp(surfaceArc, 0f, 360f);
        if (Enabled)
            NotifySiblingColliders(this);
    }

    private void NotifySiblingColliders(PlatformEffector2D? effector)
    {
        GameObject? go = GameObject;
        if (go == null)
            return;

        foreach (Collider2D collider in go.GetComponents<Collider2D>())
            collider.SetCachedPlatformEffector(effector);
    }

    /// <summary>
    /// Evaluated inside Box2D's PreSolve callback (zero allocation).
    /// <paramref name="normalFromPlatformToOther"/> points from this platform toward the colliding body.
    /// </summary>
    internal bool ShouldCollide(
        Collider2D platformCollider,
        Collider2D otherCollider,
        B2Vec2 normalFromPlatformToOther,
        B2Vec2 platformVelocity,
        B2Vec2 otherVelocity)
    {
        if (!Enabled)
            return true;

        if (useColliderMask && otherCollider.GameObject != null)
        {
            int layer = otherCollider.GameObject.LayerIndex;
            if ((uint)layer >= 32u || (colliderMask.Mask & (1u << layer)) == 0)
                return false;
        }

        if (!useOneWay)
            return true;

        if (surfaceArc <= 0f)
            return false;
        if (surfaceArc >= 360f)
            return true;

        float angleDeg = (platformCollider.Transform?.EulerAngles.Z ?? 0f) + rotationalOffset;
        float angleRad = Maths.Deg2Rad * angleDeg;
        // Local +Y rotated by angleRad: (-sin, cos).
        float upX = -Maths.Sin(angleRad);
        float upY = Maths.Cos(angleRad);

        // 1. Contact normal from platform -> other must fall within the platform's surface arc.
        float normalDot = normalFromPlatformToOther.X * upX + normalFromPlatformToOther.Y * upY;
        float halfArcRad = Maths.Deg2Rad * (surfaceArc * 0.5f);
        float minDot = surfaceArc <= 180f
            ? Maths.Max(0.01f, Maths.Cos(halfArcRad))
            : Maths.Cos(halfArcRad);

        if (normalDot < minDot)
            return false;

        // 2. If the incoming body is moving upward along the platform normal (jumping up through),
        // ignore the contact so thick platforms never snag or pop a rising character onto the top.
        float relVx = otherVelocity.X - platformVelocity.X;
        float relVy = otherVelocity.Y - platformVelocity.Y;
        float relAlongUp = relVx * upX + relVy * upY;
        if (relAlongUp > 0.05f)
            return false;

        return true;
    }
}
