// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Place on a Collider2D. Multiple zones can share a group on their parent.</summary>
[AddComponentMenu("2D/Combat/Hurtbox")]
public sealed class Hurtbox2D : MonoBehaviour
{
    /// <summary>Explicit owner for detached zones. Defaults to the closest parent group.</summary>
    public HitGroup2D? Group;
    /// <summary>Resolved hit identity.</summary>
    public HitGroup2D? Owner => Group ?? GetComponentInParent<HitGroup2D>();

    public override void DrawGizmos()
    {
        var owner = Owner;
        var tint = owner is null ? Color.Red : owner.Guard == Guard2D.Open && !owner.Invulnerable ? Color.Green : Color.Blue;
        if (GetComponent<CircleCollider2D>() is { } circle)
            Debug.DrawWireCircle(Transform.TransformPoint(new Float3(circle.Offset.X, circle.Offset.Y, 0)), Float3.UnitZ, circle.Radius, tint);
        else if (GetComponent<BoxCollider2D>() is { } box)
            Debug.DrawWireCube(Transform.TransformPoint(new Float3(box.Offset.X, box.Offset.Y, 0)),
                new Float3(box.Size.X * .5f, box.Size.Y * .5f, 0), tint);
    }
}
