// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

namespace XEngine.Runtime.SceneManagement;

/// <summary>
/// Controls whether loading a scene replaces currently loaded scenes or adds alongside them.
/// </summary>
public enum LoadSceneMode
{
    /// <summary>
    /// Closes all currently loaded scenes (preserving the persistent DontDestroyOnLoad scene)
    /// and loads the new scene as the active scene.
    /// </summary>
    Single = 0,

    /// <summary>
    /// Loads the scene alongside currently loaded scenes without unloading them.
    /// </summary>
    Additive = 1,
}
