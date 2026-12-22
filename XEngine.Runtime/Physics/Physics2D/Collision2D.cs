// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>A single contact point reported by Box2D for a <see cref="Collision2D"/>.</summary>
public struct ContactPoint2D
{
    public Float2 Point;
    public Float2 Normal;
    public float Separation;
    public float NormalImpulse;
    public float TangentImpulse;
    public Collider2D? Collider;
    public Collider2D? OtherCollider;
}

/// <summary>Contact or trigger pair delivered from the reused Physics2D event queue (zero heap alloc).</summary>
public struct Collision2D
{
    public Collider2D? Collider;
    public Collider2D? OtherCollider;
    public Rigidbody2D? Rigidbody;
    public Rigidbody2D? OtherRigidbody;

    /// <summary>Relative linear velocity of the colliding bodies (<c>otherVelocity - selfVelocity</c>).</summary>
    public Float2 RelativeVelocity;

    /// <summary>Primary contact normal pointing from <see cref="OtherCollider"/> toward <see cref="Collider"/>.</summary>
    public Float2 Normal;

    /// <summary>Number of valid inline contacts (0..2) in <see cref="Contact0"/> and <see cref="Contact1"/>.</summary>
    public int ContactCount;

    public ContactPoint2D Contact0;
    public ContactPoint2D Contact1;

    public readonly ContactPoint2D GetContact(int index) => index switch
    {
        0 when ContactCount > 0 => Contact0,
        1 when ContactCount > 1 => Contact1,
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    public readonly int GetContacts(Span<ContactPoint2D> contacts)
    {
        int n = Maths.Min(ContactCount, contacts.Length);
        if (n > 0) contacts[0] = Contact0;
        if (n > 1) contacts[1] = Contact1;
        return n;
    }
}
