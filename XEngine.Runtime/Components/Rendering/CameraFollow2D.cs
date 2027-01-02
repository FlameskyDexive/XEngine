// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Orthographic XY follow. The unrounded window, smoothing state and displayed
/// position are kept separate, so even very slow movement reaches the next pixel.</summary>
[AddComponentMenu("2D/Camera Follow 2D")]
[RequireComponent(typeof(Camera))]
[ExecutionOrder(900)]
public sealed class CameraFollow2D : MonoBehaviour
{
    public GameObject? Follow;
    /// <summary>Camera offset from the target in world units.</summary>
    public Float2 Offset;
    /// <summary>Full width and height of the central free area as fractions of the viewport.</summary>
    public Float2 DeadZone = new(.1f, .1f);
    /// <summary>Optional Tilemap or other GridLayer2D. Takes precedence over manual limits.</summary>
    public GameObject? BoundsSource;
    public bool UseLimits;
    [ShowIf(nameof(UseLimits))] public Float2 LimitMin = new(-10, -5);
    [ShowIf(nameof(UseLimits))] public Float2 LimitMax = new(10, 5);
    /// <summary>Seconds per axis to remove 63% of the remaining error. Zero is immediate.</summary>
    [FoldoutGroup("Advanced", false)] public Float2 Damping = new(.12f, .12f);
    /// <summary>Predict travel in seconds per axis. Zero disables prediction.</summary>
    [FoldoutGroup("Advanced", false)] public Float2 LookaheadTime;
    [FoldoutGroup("Advanced", false)] public float LookaheadSmoothing = .15f;
    [FoldoutGroup("Advanced", false)] public float MaxLookahead = 2f;

    private GameObject? _target;
    private Float2 _window, _smooth, _lead, _previous, _output;
    private int _width, _height;

    public Float2 SmoothedPosition => _smooth;
    public Float2 ViewSize { get; private set; }

    public void UsePlatformerPreset()
    {
        Offset = new(0, .5f);
        DeadZone = new(.12f, .32f);
        Damping = new(.12f, .2f);
        LookaheadTime = new(.18f, 0);
        LookaheadSmoothing = .15f;
        MaxLookahead = 2;
    }

    public void UseTopDownPreset()
    {
        Offset = default;
        DeadZone = new(.1f, .1f);
        Damping = new(.12f, .12f);
        LookaheadTime = default;
        LookaheadSmoothing = .15f;
        MaxLookahead = 2;
    }

    public override void OnDisable() => _target = null;

    [HotPath]
    public override void LateUpdate()
    {
        Camera? camera = Camera.FindComponent2D<Camera>(GameObject);
        if (camera is { Enabled: true } && camera.TryGetOutputSize(out int w, out int h))
            UpdateCamera(Time.DeltaTime, w, h);
    }

    /// <summary>Cut to the target immediately after teleporting, discarding all velocity history.</summary>
    public void ResetSmoothing()
    {
        _target = null;
        if (Camera.FindComponent2D<Camera>(GameObject) is not { } camera) return;
        if (!camera.TryGetOutputSize(out int width, out int height))
        {
            width = _width;
            height = _height;
        }
        UpdateCamera(0, width, height);
    }

    public bool TryGetLimits(out Float2 min, out Float2 max)
    {
        if (Camera.FindComponent2D<GridLayer2D>(BoundsSource) is { } layer &&
            layer.TryGetWorldBounds(out min, out max)) return true;
        min = new(MathF.Min(LimitMin.X, LimitMax.X), MathF.Min(LimitMin.Y, LimitMax.Y));
        max = new(MathF.Max(LimitMin.X, LimitMax.X), MathF.Max(LimitMin.Y, LimitMax.Y));
        return UseLimits;
    }

    /// <summary>Full world size of the displayed rect. Width and height refer to the full
    /// output target before applying camera viewport or pixel-perfect cropping.</summary>
    public Float2 GetViewSize(int width, int height) =>
        Camera.FindComponent2D<Camera>(GameObject) is { } camera ? Measure(camera, width, height, out _) : default;

    // A fresh perspective Camera has an unused half-unit default height. Match the inspector
    // presets on first conversion, while respecting authored orthographic sizes.
    internal static float DefaultHeight(Camera camera) =>
        !camera.IsOrthographic && camera.OrthographicSize == .5f ? 10f : MathF.Max(.0001f, camera.OrthographicSize);

    private Float2 Measure(Camera camera, int width, int height, out float step)
    {
        var pixel = Camera.FindComponent2D<PixelPerfectCamera>(GameObject);
        camera.GetViewPixels(width, height, 1, pixel, out _, out _, out uint w, out uint h, out _, out _);
        step = 0;
        float size = pixel is { Enabled: true }
            ? pixel.GetLens((int)w, (int)h, out _, out step) : DefaultHeight(camera);
        return new(size * camera.ViewAspect(w, h), size);
    }

    internal bool OwnsPosition(Float3 position) =>
        _target is { IsDisposed: false } && ReferenceEquals(_target, Follow) &&
        position.X == _output.X && position.Y == _output.Y;

    internal void RefreshViewport(int width, int height)
    {
        if (_width != width || _height != height) UpdateCamera(0, width, height);
    }

    /// <summary>Manual step for a custom simulation loop. LateUpdate calls this automatically.</summary>
    [HotPath]
    public bool UpdateCamera(float deltaTime, int width, int height, bool snap = false)
    {
        if (Follow is not { IsDisposed: false } target || ReferenceEquals(target, GameObject) ||
            Camera.FindComponent2D<Camera>(GameObject) is not { } camera)
        {
            _target = null;
            return false;
        }
        if (width <= 0 || height <= 0) return false;
        _width = width;
        _height = height;
        ViewSize = Measure(camera, width, height, out float step);
        camera.ProjectionMode = Camera.ProjectionType.Orthographic;
        camera.OrthographicSize = ViewSize.Y;
        Float3 pos = target.Transform.Position;
        Float2 point = new(pos.X, pos.Y);
        float dt = float.IsFinite(deltaTime) ? MathF.Max(0, deltaTime) : 0;
        snap |= !ReferenceEquals(target, _target);
        _target = target;
        if (snap)
        {
            _lead = default;
            _window = point + Offset;
        }
        else
        {
            if (dt > 0)
            {
                float max = MathF.Max(0, MaxLookahead);
                Float2 velocity = (point - _previous) / dt;
                Float2 wanted = new(Math.Clamp(velocity.X * MathF.Max(0, LookaheadTime.X), -max, max),
                    Math.Clamp(velocity.Y * MathF.Max(0, LookaheadTime.Y), -max, max));
                _lead += (wanted - _lead) * Response(LookaheadSmoothing, dt);
            }
            Float2 aim = point + Offset + _lead;
            float x = Math.Clamp(DeadZone.X, 0, 1) * ViewSize.X * .5f;
            float y = Math.Clamp(DeadZone.Y, 0, 1) * ViewSize.Y * .5f;
            _window = new(Math.Clamp(_window.X, aim.X - x, aim.X + x),
                Math.Clamp(_window.Y, aim.Y - y, aim.Y + y));
        }
        _previous = point;
        if (TryGetLimits(out Float2 min, out Float2 upper))
        {
            Shrink(ref min.X, ref upper.X, ViewSize.X);
            Shrink(ref min.Y, ref upper.Y, ViewSize.Y);
        }
        else
        {
            min = new(float.NegativeInfinity, float.NegativeInfinity);
            upper = new(float.PositiveInfinity, float.PositiveInfinity);
        }

        _window = Clamp(_window, min, upper);
        _smooth = snap ? _window : Clamp(_smooth + (_window - _smooth) *
            new Float2(Response(Damping.X, dt), Response(Damping.Y, dt)), min, upper);
        _output = step > 0 ? new(SnapInside(_smooth.X, min.X, upper.X, step),
            SnapInside(_smooth.Y, min.Y, upper.Y, step)) : _smooth;
        Float3 current = camera.Transform.Position;
        if (current.X != _output.X || current.Y != _output.Y)
            camera.Transform.Position = new(_output.X, _output.Y, current.Z);
        return true;
    }

    private static float Response(float seconds, float dt) =>
        seconds <= 0 ? 1 : 1 - MathF.Exp(-dt / seconds);

    private static Float2 Clamp(Float2 point, Float2 min, Float2 max) =>
        new(Math.Clamp(point.X, min.X, max.X), Math.Clamp(point.Y, min.Y, max.Y));

    private static void Shrink(ref float min, ref float max, float extent)
    {
        if (max - min <= extent) min = max = (min + max) * .5f;
        else { min += extent * .5f; max -= extent * .5f; }
    }

    private static float SnapInside(float value, float min, float max, float step)
    {
        float low = MathF.Ceiling(min / step), high = MathF.Floor(max / step);
        // No pixel fits this axis. Keep the only possible center instead of showing an edge.
        if (low > high) return (min + max) * .5f;
        return Math.Clamp(Math.Clamp(MathF.Round(value / step), low, high) * step, min, max);
    }
}
