// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Editor.GUI.SceneView.Editors;

// Shape coordinates match DrawGizmos. Size is the full extent, including both capsule caps.
internal readonly record struct ColliderGeometry(Float3 Center, Float3 Size, int HeightAxis = -1)
{
    internal const float MinSize = 0.01f;
    internal static Float3 XYZ(Float2 v) => new(v.X, v.Y, 0);
    internal static Float2 XY(Float3 v) => new(v.X, v.Y);

    internal static ColliderGeometry Read(MonoBehaviour target)
    {
        if (target is ShadowCaster2D) return new(Float3.Zero, Float3.Zero);
        Float3 center = target is Collider c ? c.Center : XYZ(((Collider2D)target).Offset);
        return target switch
        {
            BoxCollider b => new(center, b.Size),
            BoxCollider2D b => new(center, XYZ(b.Size)),
            SphereCollider s => new(center, new Float3(2 * s.Radius)),
            CircleCollider2D c2 => new(center, new Float3(2 * c2.Radius, 2 * c2.Radius, 0)),
            CapsuleCollider c3 => new(center, new Float3(2 * c3.Radius, MathF.Max(c3.Height, 2 * c3.Radius), 2 * c3.Radius), 1),
            CapsuleCollider2D cap when cap.Direction == CapsuleDirection2D.Vertical =>
                new(center, new Float3(2 * cap.Radius, MathF.Max(cap.Height, 2 * cap.Radius), 0), 1),
            CapsuleCollider2D cap => new(center, new Float3(MathF.Max(cap.Height, 2 * cap.Radius), 2 * cap.Radius, 0), 0),
            CylinderCollider cy => new(center, new Float3(2 * cy.Radius, cy.Height, 2 * cy.Radius), 1),
            ConeCollider cone => new(center, new Float3(2 * cone.Radius, cone.Height, 2 * cone.Radius), 1),
            _ => new(center, Float3.Zero)
        };
    }

    internal Float3 Face(int axis, int sign, bool cone)
    {
        Float3 point = Center;
        if (cone) point.Y -= Size.Y * 0.25f;
        if (cone && axis == 1)
            point.Y += sign > 0 ? Size.Y : 0;
        else
            point[axis] += sign * Size[axis] * 0.5f;
        return point;
    }

    // Start-relative, so crossing the minimum and dragging back never moves the fixed face.
    internal ColliderGeometry Resize(MonoBehaviour target, int axis, int sign, float delta, bool symmetric, bool uniform = false)
    {
        Float3 size = Size, center = Center;
        bool capsule = target is CapsuleCollider or CapsuleCollider2D;
        bool radial = target is not (BoxCollider or BoxCollider2D) && axis != HeightAxis;
        // Cone.Center is a quarter of its height above the base.
        float fraction = target is ConeCollider && axis == 1 ? (sign > 0 ? 0.75f : 0.25f) : 0.5f;
        float min = radial ? 2 * MinSize : capsule && !uniform ? size[1 - HeightAxis] : MinSize;
        float extent = MathF.Max(min, Size[axis] + sign * delta / (symmetric ? fraction : 1));
        if (uniform && Size[axis] > 0)
        {
            float factor = extent / Size[axis];
            for (int i = 0; i < (target is Collider2D ? 2 : 3); i++)
            {
                float limit = target is not (BoxCollider or BoxCollider2D) && i != HeightAxis ? 2 * MinSize : MinSize;
                if (Size[i] > 0) factor = MathF.Max(factor, limit / Size[i]);
            }
            size *= factor;
        }
        else if (radial)
        {
            for (int i = 0; i < (target is Collider2D ? 2 : 3); i++)
                if (i != HeightAxis) size[i] = extent;
            if (capsule) size[HeightAxis] = MathF.Max(size[HeightAxis], extent);
        }
        else size[axis] = extent;
        if (!symmetric) center[axis] += sign * (size[axis] - Size[axis]) * (1 - fraction);
        return new(center, size, HeightAxis);
    }

    internal void Apply(MonoBehaviour target)
    {
        var current = Read(target);
        if (Center != current.Center)
        {
            if (target is Collider c)
            {
                c.Center = Center;
                if (Size == current.Size) c.OnValidate();
            }
            else ((Collider2D)target).Offset = XY(Center);
        }
        if (Size == current.Size) return;
        float radius = Size[HeightAxis == 0 ? 1 : 0] * 0.5f;
        switch (target)
        {
            case BoxCollider box: box.Size = Size; break;
            case BoxCollider2D box: box.Size = XY(Size); break;
            case SphereCollider sphere: sphere.Radius = radius; break;
            case CircleCollider2D circle: circle.Radius = radius; break;
            case CapsuleCollider cap:
                if (cap.Radius != radius) cap.Radius = radius;
                if (cap.Height != Size.Y) cap.Height = Size.Y;
                break;
            case CapsuleCollider2D cap:
                if (cap.Radius != radius) cap.Radius = radius;
                if (cap.Height != Size[HeightAxis]) cap.Height = Size[HeightAxis];
                break;
            case CylinderCollider cylinder:
                if (cylinder.Radius != radius) cylinder.Radius = radius;
                if (cylinder.Height != Size.Y) cylinder.Height = Size.Y;
                break;
            case ConeCollider cone:
                if (cone.Radius != radius) cone.Radius = radius;
                if (cone.Height != Size.Y) cone.Height = Size.Y;
                break;
        }
    }
}
