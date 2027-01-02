// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

namespace XEngine.Runtime.SceneManagement;

/// <summary>
/// Parameters controlling how a scene is loaded and whether it participates in shared or local physics.
/// </summary>
public readonly struct LoadSceneParameters
{
    /// <summary>Whether to replace existing scenes or load additively.</summary>
    public LoadSceneMode LoadSceneMode { get; }

    /// <summary>Whether this scene shares default physics worlds or isolates 3D and/or 2D physics.</summary>
    public LocalPhysicsMode LocalPhysicsMode { get; }

    public LoadSceneParameters(
        LoadSceneMode loadSceneMode = LoadSceneMode.Single,
        LocalPhysicsMode localPhysicsMode = LocalPhysicsMode.None)
    {
        LoadSceneMode = loadSceneMode;
        LocalPhysicsMode = localPhysicsMode;
    }
}
