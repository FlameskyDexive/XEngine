// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Runtime.SceneManagement;

/// <summary>
/// Controls whether a managed scene shares <see cref="SceneManager"/>'s default physics world(s)
/// or owns isolated local physics simulation world(s).
/// </summary>
[Flags]
public enum LocalPhysicsMode
{
    /// <summary>Shares the default 3D and 2D physics worlds across managed scenes.</summary>
    None = 0,

    /// <summary>Creates a private 3D <see cref="PhysicsWorld"/> isolated to this scene.</summary>
    Physics3D = 1,

    /// <summary>Creates a private 2D <see cref="PhysicsWorld2D"/> isolated to this scene.</summary>
    Physics2D = 2,
}
