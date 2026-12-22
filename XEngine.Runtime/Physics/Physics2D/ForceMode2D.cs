// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

namespace XEngine.Runtime;

/// <summary>
/// Option for how to apply a force using <see cref="Rigidbody2D.AddForce(Vector.Float2, ForceMode2D)"/>
/// or <see cref="Rigidbody2D.AddTorque(float, ForceMode2D)"/>. Matches Unity's <c>ForceMode2D</c>.
/// </summary>
public enum ForceMode2D
{
    /// <summary>Add a force to the rigidbody using its mass (Newtons, integrated over FixedDeltaTime).</summary>
    Force = 0,

    /// <summary>Add an instant impulse to the rigidbody using its mass (N·s).</summary>
    Impulse = 1,
}
