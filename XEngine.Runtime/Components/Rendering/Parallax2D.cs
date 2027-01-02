// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Scroll a layer relative to the final displayed camera position. With repetition
/// enabled, provide a tiled background covering the view plus one period on each enabled axis.</summary>
[AddComponentMenu("2D/Parallax 2D")]
[ExecutionOrder(1100)]
public sealed class Parallax2D : MonoBehaviour
{
    /// <summary>Assign a camera object, or place the layer under the camera.</summary>
    public GameObject? Camera;
    /// <summary>Zero stays on screen, one stays in world space. Values above one are foreground.</summary>
    public Float2 ScrollScale = new(.5f, .5f);
    /// <summary>Pattern period in world units. Zero disables wrapping on that axis.</summary>
    public Float2 RepeatSize;

    private GameObject? _source;
    private Float2 _origin, _cameraOrigin;

    public override void OnEnable() => ResetOrigin();
    public override void OnDisable() => _source = null;

    private GameObject? Source()
    {
        if (Camera is { IsDisposed: false }) return Camera;
        for (var parent = GameObject.Parent; parent != null; parent = parent.Parent)
            if (Runtime.Camera.FindComponent2D<Runtime.Camera>(parent) != null) return parent;
        return null;
    }

    /// <summary>Keep the current placement as the reference for future scrolling.</summary>
    public void ResetOrigin()
    {
        _source = Source();
        if (_source == null || ReferenceEquals(GameObject, _source)) return;
        var p = Transform.Position;
        var c = _source.Transform.Position;
        _origin = new(p.X, p.Y);
        _cameraOrigin = new(c.X, c.Y);
    }

    [HotPath]
    public override void LateUpdate()
    {
        var camera = Source();
        if (camera == null || ReferenceEquals(camera, GameObject)) { _source = null; return; }
        if (!ReferenceEquals(_source, camera)) ResetOrigin();
        var c = camera.Transform.Position;
        float x = Scroll(c.X - _cameraOrigin.X, ScrollScale.X, RepeatSize.X) + _origin.X;
        float y = Scroll(c.Y - _cameraOrigin.Y, ScrollScale.Y, RepeatSize.Y) + _origin.Y;
        var pos = Transform.Position;
        if (pos.X != x || pos.Y != y) Transform.Position = new(x, y, pos.Z);
    }

    private static float Scroll(float delta, float scale, float period)
    {
        if (period <= 0) return delta * (1 - scale);
        // Wrap the layer relative to the viewport, not the world origin.
        float offset = -delta * scale;
        return delta + (offset - MathF.Floor(offset / period + .5f) * period);
    }
}
