// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Runtime;

/// <summary>
/// Controls which degrees of freedom are frozen for a <see cref="Rigidbody2D"/> via native
/// Box2D <c>B2MotionLocks</c>. Matches Unity's <c>RigidbodyConstraints2D</c>.
/// </summary>
[Flags]
public enum RigidbodyConstraints2D
{
    None = 0,
    FreezePositionX = 1 << 0,
    FreezePositionY = 1 << 1,
    FreezeRotation = 1 << 2,
    FreezePosition = FreezePositionX | FreezePositionY,
    FreezeAll = FreezePosition | FreezeRotation,
}
