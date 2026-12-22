// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

namespace XEngine.Runtime.UI;

/// <summary>
/// Render mode for a <see cref="GameCanvas"/>.
/// </summary>
public enum RenderMode
{
    /// <summary>
    /// The GameCanvas is rendered as an overlay on top of the entire screen.
    /// UI elements are sized in screen-space pixels.
    /// </summary>
    ScreenSpaceOverlay = 0,

    /// <summary>
    /// The GameCanvas lives in world space, positioned by its GameObject transform - a physical panel
    /// in the scene. Design pixels map 1:1 to world units (scale the transform to resize).
    /// </summary>
    WorldSpace = 1,

    /// <summary>
    /// The GameCanvas is placed at <see cref="GameCanvas.PlaneDistance"/> in front of its
    /// <see cref="GameCanvas.RenderCamera"/> (or <see cref="Camera.Main"/>), filling the camera
    /// frustum so UI elements participate in scene depth, 3D/Spine interleaving, and camera post-processing.
    /// </summary>
    ScreenSpaceCamera = 2,
}
