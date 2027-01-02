using System;

using XEngine.Async;
using XEngine.Editor.Core;
using XEngine.PaperUI;
using XEngine.PaperUI.Events;
using XEngine.Runtime;
using XEngine.Vector;
using XEngine.Vector.Geometry;

namespace XEngine.Editor.GUI.Panels;

internal static class GameViewViewportNavigation
{
    internal const double WheelZoomSnapDelaySeconds = 0.2d;
    internal readonly record struct ScaleRange(float Minimum, float Maximum, float Fit, float Default);

    internal struct WheelZoomSnapSchedule
    {
        private uint _generation;
        private double _lastWheelTime;
        private bool _pending;

        internal uint Schedule(double now)
        {
            _lastWheelTime = now;
            _pending = true;
            _generation = unchecked(_generation + 1);
            return _generation;
        }

        internal bool IsCurrent(uint generation) => _pending && generation == _generation;

        internal bool IsDue(uint generation, double now)
            => IsCurrent(generation) && WheelZoomSnapDelayElapsed(_lastWheelTime, now);

        internal bool TryConsume(uint generation, double now)
        {
            if (!IsDue(generation, now)) return false;
            _pending = false;
            return true;
        }

        internal void Cancel()
        {
            _pending = false;
            _generation = unchecked(_generation + 1);
        }
    }

    internal static bool NavigationEnabled(bool isPlaying, bool isPaused) => !isPlaying || isPaused;

    internal static bool ForceLowResolutionAspectRatios(float backingScale) => backingScale == 1f;

    internal static bool IsAspectBasedResolution(int targetWidth, int targetHeight)
        => (targetWidth == 0 && targetHeight == 0) || (targetWidth < 0 && targetHeight < 0);

    internal static bool IsAspectRatioResolution(int targetWidth, int targetHeight)
        => targetWidth < 0 && targetHeight < 0;

    internal static bool UsesLowResolutionAspectRatios(
        int targetWidth, int targetHeight, bool enabled, float backingScale)
        => IsAspectBasedResolution(targetWidth, targetHeight)
            && (enabled || ForceLowResolutionAspectRatios(backingScale));

    internal static bool UsesLowResolutionAspectRatioMinimum(
        int targetWidth, int targetHeight, bool enabled, float backingScale)
        => targetWidth < 0 && targetHeight < 0
            && (enabled || ForceLowResolutionAspectRatios(backingScale));

    internal static float RenderTargetPixelsPerPoint(bool aspectBased, bool lowResolutionAspectRatios, float backingScale)
    {
        backingScale = float.IsFinite(backingScale) ? MathF.Max(0.01f, backingScale) : 1f;
        return aspectBased && lowResolutionAspectRatios ? 1f : backingScale;
    }

    /// <summary>
    /// Selects the initial preview zoom for a fixed render target.  A dock that is only a
    /// little smaller than the target used to default to a fractional linear preview (for
    /// example 1280x720 in a 1242x699 GameView became 0.9708x), which softened every pixel
    /// even though the camera rendered at the requested resolution.  Callers that own a fixed
    /// Game resolution can opt into native 1:1; other callers keep Unity's fit behavior.
    /// </summary>
    internal static float DefaultScaleForFit(float fit, float minimum, float maximum,
        bool preferNativePreview = false)
    {
        if (!float.IsFinite(fit) || !float.IsFinite(minimum) || !float.IsFinite(maximum))
            return Math.Clamp(1f, minimum, maximum);

        float defaultScale = preferNativePreview
            ? 1f
            : fit > 1f
                ? MathF.Floor(fit)
                : fit >= 0.9f
                    ? 1f
                    : fit;
        return Math.Clamp(defaultScale, minimum, maximum);
    }

    internal static bool ContainsPoint(Rect rect, Float2 point)
        => rect.Size.X > 0 && rect.Size.Y > 0
            && point.X >= rect.Min.X && point.X <= rect.Max.X
            && point.Y >= rect.Min.Y && point.Y <= rect.Max.Y;

    internal static ScaleRange GetScaleRange(
        Float2 targetPixels, Float2 viewportPoints, float backingScale,
        bool lowResolutionAspectRatios = false, bool preferNativePreview = false)
    {
        backingScale = float.IsFinite(backingScale) ? MathF.Max(0.01f, backingScale) : 1f;
        if (targetPixels.X <= 0f || targetPixels.Y <= 0f || viewportPoints.X <= 0f || viewportPoints.Y <= 0f)
        {
            float emptyMinimum = lowResolutionAspectRatios ? backingScale : 1f;
            return new ScaleRange(emptyMinimum, MathF.Max(5f * backingScale, emptyMinimum), 1f, emptyMinimum);
        }

        float fit = MathF.Min(viewportPoints.X * backingScale / targetPixels.X,
            viewportPoints.Y * backingScale / targetPixels.Y);
        float minimum = MathF.Min(1f, fit);
        if (lowResolutionAspectRatios)
            minimum = MathF.Max(minimum, backingScale);
        float maximum = MathF.Max(5f * backingScale, fit);
        float defaultScale = DefaultScaleForFit(fit, minimum, maximum, preferNativePreview);
        return new ScaleRange(minimum, maximum, fit, defaultScale);
    }

    internal static float ZoomByWheel(float scale, float delta, float minimum, float maximum)
        => delta == 0f ? scale : Math.Clamp(scale * MathF.Pow(1.01f, delta), minimum, maximum);

    internal static bool WheelZoomSnapDelayElapsed(double lastWheelTime, double now)
        => double.IsFinite(lastWheelTime) && double.IsFinite(now)
            && now - lastWheelTime > WheelZoomSnapDelaySeconds;

    internal static float ZoomByDrag(float scale, float delta, float minimum, float maximum)
        => Math.Clamp(scale * MathF.Max(0.01f, 1f + delta * 0.01f), minimum, maximum);

    internal static Float2 ScalePanAboutCenter(Float2 pan, float oldScale, float newScale)
    {
        if (oldScale <= 0f || newScale <= 0f) return pan;
        float ratio = newScale / oldScale;
        return new Float2(pan.X * ratio, pan.Y * ratio);
    }

    internal static Float2 PanBy(Float2 pan, Float2 delta, Float2 viewportSize, Float2 bodySize)
        => ClampPan(new Float2(pan.X + delta.X, pan.Y + delta.Y), viewportSize, bodySize);

    internal static Float2 ClampPan(Float2 pan, Float2 viewportSize, Float2 bodySize)
    {
        float maxX = MathF.Max(0f, (bodySize.X - viewportSize.X) * 0.5f);
        float maxY = MathF.Max(0f, (bodySize.Y - viewportSize.Y) * 0.5f);
        return new Float2(Math.Clamp(pan.X, -maxX, maxX), Math.Clamp(pan.Y, -maxY, maxY));
    }

    internal static Float2 ZoomAt(
        Float2 pan,
        Float2 anchor,
        Float2 viewportSize,
        Float2 targetPixels,
        float backingScale,
        float oldZoom,
        float newZoom,
        float bezelPixels)
    {
        if (backingScale <= 0f || oldZoom <= 0f || newZoom <= 0f
            || targetPixels.X <= 0f || targetPixels.Y <= 0f)
            return pan;

        bezelPixels = MathF.Max(0f, bezelPixels);
        float oldScale = oldZoom / backingScale;
        float newScale = newZoom / backingScale;
        Float2 oldBodySize = new(targetPixels.X * oldScale, targetPixels.Y * oldScale);
        Float2 oldBodyOrigin = new(
            (viewportSize.X - oldBodySize.X) * 0.5f + pan.X,
            (viewportSize.Y - oldBodySize.Y) * 0.5f + pan.Y);

        float oldDisplayWidth = MathF.Max(1f, targetPixels.X - bezelPixels * 2f) * oldScale;
        float oldDisplayHeight = MathF.Max(1f, targetPixels.Y - bezelPixels * 2f) * oldScale;
        Float2 oldDisplayOrigin = new(oldBodyOrigin.X + bezelPixels * oldScale, oldBodyOrigin.Y + bezelPixels * oldScale);
        float u = (anchor.X - oldDisplayOrigin.X) / oldDisplayWidth;
        float v = (anchor.Y - oldDisplayOrigin.Y) / oldDisplayHeight;

        Float2 newBodySize = new(targetPixels.X * newScale, targetPixels.Y * newScale);
        Float2 centeredBodyOrigin = new(
            (viewportSize.X - newBodySize.X) * 0.5f,
            (viewportSize.Y - newBodySize.Y) * 0.5f);
        float newDisplayWidth = MathF.Max(1f, targetPixels.X - bezelPixels * 2f) * newScale;
        float newDisplayHeight = MathF.Max(1f, targetPixels.Y - bezelPixels * 2f) * newScale;
        Float2 newPan = new(
            anchor.X - u * newDisplayWidth - centeredBodyOrigin.X - bezelPixels * newScale,
            anchor.Y - v * newDisplayHeight - centeredBodyOrigin.Y - bezelPixels * newScale);

        return ClampPan(newPan, viewportSize, newBodySize);
    }
}

public partial class GameViewPanel
{
    private enum ViewportGesture : byte { None, PanMiddle, PanAltLeft, ZoomAltRight }
    private ViewportGesture _viewportGesture;
    private Float2 _viewportGestureAnchor;
    private float _minimumScale = 0.25f;
    private float _maximumScale = 5f;
    private float _defaultScale = 1f;
    private bool _scaleRangeInitialized;
    private bool _scaleFollowsDefault = true;
    private float? _legacyZoomMultiplier;
    private GameViewViewportNavigation.WheelZoomSnapSchedule _wheelZoomSnap;
    private Float2 _wheelSnapViewport;
    private Float2 _wheelSnapTargetPixels;
    private float _wheelSnapBackingScale;
    private float _wheelSnapBezelPixels;
    private float _wheelSnapExpectedScale;

    private void UpdateViewportScaleRange(Float2 targetPixels, Float2 viewport, float backingScale)
    {
        GameViewViewportNavigation.ScaleRange range = GameViewViewportNavigation.GetScaleRange(
            targetPixels, viewport, backingScale, LowResolutionForCurrentScaleMinimum(backingScale),
            PreferNativePreviewScale);
        // A restored auto-fit scale belongs to the previous viewport. Recompute
        // it on the first layout too, while preserving explicit manual zoom.
        bool followsDefault = _zoom <= 0f || _scaleFollowsDefault
            || (_scaleRangeInitialized && MathF.Abs(_zoom - _defaultScale) < 0.0001f);

        if (_legacyZoomMultiplier is float legacyZoom)
        {
            _zoom = range.Fit * Math.Clamp(legacyZoom, 0.25f, 5f);
            followsDefault = MathF.Abs(legacyZoom - 1f) < 0.0001f;
            _legacyZoomMultiplier = null;
        }

        _minimumScale = range.Minimum;
        _maximumScale = range.Maximum;
        _defaultScale = range.Default;
        if (followsDefault)
        {
            _zoom = range.Default;
            _viewPan = Float2.Zero;
            _scaleFollowsDefault = true;
        }
        else
        {
            _zoom = Math.Clamp(_zoom, range.Minimum, range.Maximum);
            _scaleFollowsDefault = MathF.Abs(_zoom - range.Default) < 0.0001f;
        }
        _scaleRangeInitialized = true;
    }

    private void UpdateViewportNavigation(Paper paper, float width, float height, Float2 targetPixels, float backingScale, float bezelPixels)
    {
        _wheelSnapViewport = new Float2(width, height);
        _wheelSnapTargetPixels = targetPixels;
        _wheelSnapBackingScale = backingScale;
        _wheelSnapBezelPixels = bezelPixels;

        bool navigationEnabled = GameViewViewportNavigation.NavigationEnabled(
            Application.IsPlaying, Application.IsPaused);
        if (!navigationEnabled)
        {
            _viewportGesture = ViewportGesture.None;
            _wheelZoomSnap.Cancel();
            return;
        }

        Float2 viewport = new(width, height);
        float displayScale = _zoom / MathF.Max(0.01f, backingScale);
        Float2 bodySize = new(targetPixels.X * displayScale, targetPixels.Y * displayScale);

        bool bodyOverflows = bodySize.X > width + 0.5f || bodySize.Y > height + 0.5f;
        bool pointerOverView = GameViewViewportNavigation.ContainsPoint(_gameAreaAbsRect, paper.PointerPos);
        bool alt = Input.GetKey(KeyCode.AltLeft) || Input.GetKey(KeyCode.AltRight);
        bool command = Input.GetKey(KeyCode.ControlLeft) || Input.GetKey(KeyCode.ControlRight);

        if (_viewportGesture == ViewportGesture.None && pointerOverView)
        {
            if (bodyOverflows && !command && Input.GetMouseButtonDown(2))
                _viewportGesture = ViewportGesture.PanMiddle;
            else if (bodyOverflows && alt && Input.GetMouseButtonDown(0))
                _viewportGesture = ViewportGesture.PanAltLeft;
            else if (alt && Input.GetMouseButtonDown(1))
            {
                _viewportGesture = ViewportGesture.ZoomAltRight;
                _viewportGestureAnchor = new Float2(
                    paper.PointerPos.X - (float)_gameAreaAbsRect.Min.X,
                    paper.PointerPos.Y - (float)_gameAreaAbsRect.Min.Y);
            }
        }

        switch (_viewportGesture)
        {
            case ViewportGesture.PanMiddle when Input.GetMouseButton(2):
            case ViewportGesture.PanAltLeft when Input.GetMouseButton(0) && alt:
            {
                _viewPan = GameViewViewportNavigation.PanBy(_viewPan, paper.PointerDelta, viewport, bodySize);
                break;
            }
            case ViewportGesture.ZoomAltRight when Input.GetMouseButton(1) && alt:
            {
                float delta = paper.PointerDelta.X + paper.PointerDelta.Y;
                float nextZoom = GameViewViewportNavigation.ZoomByDrag(_zoom, delta, _minimumScale, _maximumScale);
                if (nextZoom != _zoom)
                    ApplyViewportZoom(nextZoom, _viewportGestureAnchor, viewport, targetPixels, backingScale, bezelPixels);
                break;
            }
            default:
                if (_viewportGesture != ViewportGesture.None)
                    _viewportGesture = ViewportGesture.None;
                break;
        }
    }

    private void ApplyViewportZoom(float zoom, Float2 anchor, Float2 viewport, Float2 targetPixels, float backingScale, float bezelPixels)
    {
        zoom = Math.Clamp(zoom, _minimumScale, _maximumScale);
        if (zoom == _zoom) return;
        _wheelZoomSnap.Cancel();
        _viewPan = GameViewViewportNavigation.ZoomAt(_viewPan, anchor, viewport, targetPixels,
            backingScale, _zoom, zoom, bezelPixels);
        _zoom = zoom;
        _scaleFollowsDefault = MathF.Abs(_zoom - _defaultScale) < 0.0001f;
    }

    private void SetScaleFromSlider(float scale)
    {
        _wheelZoomSnap.Cancel();
        scale = Math.Clamp(scale, _minimumScale, _maximumScale);
        if (_zoom > 0f && scale != _zoom)
            _viewPan = GameViewViewportNavigation.ScalePanAboutCenter(_viewPan, _zoom, scale);
        _zoom = scale;
        _scaleFollowsDefault = MathF.Abs(_zoom - _defaultScale) < 0.0001f;
        _renderSchedule.Invalidate();
    }

    private void HandleViewportWheel(Paper paper, ScrollEvent e, float width, float height)
    {
        if (!GameViewViewportNavigation.NavigationEnabled(Application.IsPlaying, Application.IsPaused)) return;

        GameViewDevice? device = _viewMode == GameViewMode.Simulator
            ? GameViewDevices.All[_deviceIndex]
            : null;
        Float2 content;
        if (device is not null)
        {
            content = device.BodySize(_landscape);
        }
        else
        {
            (int renderWidth, int renderHeight) = ResolveGameRenderSize(width, height, paper.DpiScale);
            content = new Float2(renderWidth, renderHeight);
        }
        Float2 viewport = new(width, height);
        UpdateViewportScaleRange(content, viewport, paper.DpiScale);
        GameViewViewportNavigation.ScaleRange range = GameViewViewportNavigation.GetScaleRange(
            content, viewport, paper.DpiScale, LowResolutionForCurrentScaleMinimum(paper.DpiScale),
            PreferNativePreviewScale);
        float bezel = device?.Bezel ?? 0f;

        float currentScale = _zoom > 0f ? _zoom : range.Default;
        float zoom = GameViewViewportNavigation.ZoomByWheel(currentScale, e.Delta, range.Minimum, range.Maximum);
        if (zoom != _zoom)
        {
            Float2 anchor = e.RelativePosition;
            _minimumScale = range.Minimum;
            _maximumScale = range.Maximum;
            ApplyViewportZoom(zoom, anchor, new Float2(width, height), content, paper.DpiScale, bezel);
            paper.RequestFollowUpFrame();
        }
        e.StopPropagation();

        // A trackpad already settles at the user's chosen scale. Snapping after
        // its momentum tail would undo small adjustments and shift the anchor.
        if (paper.IsPointerWheelPrecise)
        {
            _wheelZoomSnap.Cancel();
            return;
        }

        _wheelSnapViewport = viewport;
        _wheelSnapTargetPixels = content;
        _wheelSnapBackingScale = paper.DpiScale;
        _wheelSnapBezelPixels = bezel;
        _wheelSnapExpectedScale = _zoom;
        uint generation = _wheelZoomSnap.Schedule(Time.UnscaledTotalTime);
        SnapWheelZoomAfterIdle(generation).Forget();
    }

    private async XTaskVoid SnapWheelZoomAfterIdle(uint generation)
    {
        await XTask.Delay(TimeSpan.FromSeconds(GameViewViewportNavigation.WheelZoomSnapDelaySeconds),
            DelayType.Realtime, FrameTiming.Update);
        while (_wheelZoomSnap.IsCurrent(generation)
            && !_wheelZoomSnap.IsDue(generation, Time.UnscaledTotalTime))
        {
            await XTask.NextFrame(FrameTiming.Update);
        }

        if (!_wheelZoomSnap.TryConsume(generation, Time.UnscaledTotalTime)
            || !ReferenceEquals(ActiveInstance, this)
            || !GameViewViewportNavigation.NavigationEnabled(Application.IsPlaying, Application.IsPaused)
            || MathF.Abs(_zoom - _wheelSnapExpectedScale) > 0.0001f)
            return;

        GameViewViewportNavigation.ScaleRange range = GameViewViewportNavigation.GetScaleRange(
            _wheelSnapTargetPixels, _wheelSnapViewport, _wheelSnapBackingScale,
            LowResolutionForCurrentScaleMinimum(_wheelSnapBackingScale), PreferNativePreviewScale);
        _minimumScale = range.Minimum;
        _maximumScale = range.Maximum;
        float snappedZoom = SnapScaleSlider(_zoom, range.Minimum, range.Maximum);
        if (snappedZoom == _zoom) return;

        // Unity's delayed SnapZoom focuses the final snap at the view center. Individual wheel
        // events above remain continuously scaled around the pointer.
        Float2 focalPoint = new(_wheelSnapViewport.X * 0.5f, _wheelSnapViewport.Y * 0.5f);
        ApplyViewportZoom(snappedZoom, focalPoint, _wheelSnapViewport, _wheelSnapTargetPixels,
            _wheelSnapBackingScale, _wheelSnapBezelPixels);
        EditorApplication.Instance?.InvalidateSurface(
            EditorSurfaceDirtyReason.GameView | EditorSurfaceDirtyReason.ExplicitRepaint);
    }

}
