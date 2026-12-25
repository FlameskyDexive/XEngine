// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.GUI.SceneView;
using XEngine.OrigamiUI.Gizmo;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Runtime.UI;
using XEngine.Vector;
using XEngine.Vector.Geometry;

namespace XEngine.Editor;

[SceneViewEditorFor(typeof(RectTransform))]
public sealed class UISceneEditor : ISceneViewEditor
{
    /// <summary>The grabbable handles, plus <see cref="Move"/> for the rect body.</summary>
    private enum Handle
    {
        None, Move,
        ResizeL, ResizeR, ResizeB, ResizeT,
        ResizeBL, ResizeBR, ResizeTR, ResizeTL,
        Pivot,
        AnchorBL, AnchorBR, AnchorTR, AnchorTL,
    }

    /// <summary>Snapshot of the layout fields this editor mutates - used for undo.</summary>
    private struct LayoutState
    {
        public Float2 AnchorMin, AnchorMax, Pivot, SizeDelta, AnchoredPosition;

        public static LayoutState Capture(RectTransform rt) => new()
        {
            AnchorMin = rt.AnchorMin,
            AnchorMax = rt.AnchorMax,
            Pivot = rt.Pivot,
            SizeDelta = rt.SizeDelta,
            AnchoredPosition = rt.AnchoredPosition,
        };

        public readonly void ApplyTo(RectTransform rt)
        {
            rt.AnchorMin = AnchorMin;
            rt.AnchorMax = AnchorMax;
            rt.Pivot = Pivot;
            rt.SizeDelta = SizeDelta;
            rt.AnchoredPosition = AnchoredPosition;
        }

        public readonly bool Matches(LayoutState o) =>
            AnchorMin.Equals(o.AnchorMin) && AnchorMax.Equals(o.AnchorMax) &&
            Pivot.Equals(o.Pivot) && SizeDelta.Equals(o.SizeDelta) &&
            AnchoredPosition.Equals(o.AnchoredPosition);
    }

    // ================================================================
    //  Constants / colors
    // ================================================================

    private static readonly Color32 OutlineColor        = Color32.FromArgb(235, 148, 200, 255);
    private static readonly Color32 SubtleOutlineColor  = Color32.FromArgb(165, 185, 215, 255);
    private static readonly Color32 CornerFillColor     = Color32.FromArgb(255, 66, 150, 250);
    private static readonly Color32 CornerBorderColor   = Color32.FromArgb(220, 18, 42, 76);
    private static readonly Color32 PivotColor          = Color32.FromArgb(255, 80, 215, 255);
    private static readonly Color32 AnchorColor         = Color32.FromArgb(235, 255, 212, 64);
    private static readonly Color32 MoveColor           = Color32.FromArgb(255, 102, 235, 160);
    private static readonly Color32 HotColor            = Color32.FromArgb(255, 255, 255, 255);

    private const float MinRectSize = 1f;
    private const float CornerHitRadius = 10f;
    private const float PointHitRadius = 9f;
    private const float EdgeHitRadius = 7f;
    private const float CornerDrawRadius = 4.5f;
    private const float PivotDrawRadius = 5f;
    private const float AnchorDrawSize = 8f;

    private GameObject? _targetGo;
    private RectTransform? _targetRect;

    private Handle _hover = Handle.None;
    private Handle _active = Handle.None;

    // Projected viewport-local screen coordinates captured during OnSceneInput for DrawOverlay.
    private bool _overlayValid;
    private bool _overlayFullHandles;
    private Float2 _sBL, _sBR, _sTR, _sTL;
    private Float2 _sPivot;
    private Float2 _sAnchorBL, _sAnchorBR, _sAnchorTR, _sAnchorTL;
    private Float2 _sRightDir = Float2.UnitX;
    private Float2 _sUpDir = -Float2.UnitY;
    private bool _hasScreenCorners, _hasScreenPivot, _hasScreenAnchors;
    private bool _anchorsStretched;

    // Drag anchoring - captured the frame a handle is grabbed.
    private Float2 _dragStartDesign;
    private Rect _dragStartRect;
    private LayoutState _dragStartState;

    // Move click-vs-drag: a press inside the rect body tentatively grabs Move; if the pointer doesn't
    // travel past ClickThreshold before release, it's treated as a plain selection click instead of a move.
    private bool _moveIsClick;
    private Float2 _dragStartMouse;
    private const float ClickThreshold = 4f;

    // Set when a left-press was acted on (drag begun or selection click handled) so the matching
    // release frame is consumed too - otherwise the viewport's OnClick (which fires on release)
    // would re-run the 3D pick on top of the selection this editor already applied.
    private bool _consumePress;

    // Coordinate frame frozen at grab. The element frame (BuildItemModel) depends on ComputedRect,
    // which changes as we resize/move, so the drag must keep a fixed frame or the size jitters as the
    // frame shifts under the cursor each frame (a feedback loop).
    private Float4x4 _dragWorldToFrame;
    private Float2 _dragFramePivot;
    private Float3 _dragPlaneNormal;
    private Float3 _dragPlaneOrigin;

    public int Priority => 0;

    internal GameObject? ActiveOverlayTarget => _overlayValid ? _targetGo : null;

    public void OnActivate(GameObject target)
    {
        _targetGo = target;
        _targetRect = target.RectTransform;
    }

    public void OnDeactivate()
    {
        if (ReferenceEquals(UIGizmos.SuppressedRectGizmoTarget, _targetGo))
            UIGizmos.SuppressedRectGizmoTarget = null;
        _targetGo = null;
        _targetRect = null;
        _hover = Handle.None;
        _active = Handle.None;
        _consumePress = false;
        _overlayValid = false;
    }

    public bool DrawToolbar(Paper paper, string id, XEngine.Scribe.FontFile font) => false;

    // Full interactive Rect handles replace the Transform gizmo when the Rect Tool is active
    // on a UI element under a GameCanvas. On Move/Rotate/Scale/Transform tools (or on non-canvas
    // objects / root canvases), the gizmo stays visible.
    public bool SuppressesTransformGizmo => SceneViewPanel.ActiveIsRectTool && TryResolveCanvas(out _, out _);

    private bool TryResolveCanvas(out GameCanvas canvas, out RectTransform rt)
    {
        canvas = null!;
        rt = null!;
        if (_targetGo == null || _targetGo.IsDisposed)
            return false;

        RectTransform? rect = _targetRect ?? _targetGo.RectTransform;
        if (rect == null)
            return false;

        GameCanvas? owner = _targetGo.GetComponentInParent<GameCanvas>(includeSelf: true);
        if (owner == null || ReferenceEquals(_targetGo, owner.GameObject))
            return false;

        canvas = owner;
        rt = rect;
        return true;
    }

    /// <summary>
    /// Refreshes screen-space handle coordinates after camera navigation / gizmo edits so the
    /// overlay stays locked to the rendered UI with zero frame lag.
    /// </summary>
    internal void RefreshOverlay(Camera camera, Rect viewport)
    {
        _overlayValid = false;
        _overlayFullHandles = SceneViewPanel.ActiveIsRectTool;

        if (!TryResolveCanvas(out GameCanvas canvas, out RectTransform rt))
            return;

        RenderTexture? sceneRT = camera.Target;
        Float2? prevScreenOverride = GameCanvas.ScreenSizeOverride;
        if (sceneRT != null && sceneRT.Width > 0 && sceneRT.Height > 0)
            GameCanvas.ScreenSizeOverride = new Float2(sceneRT.Width, sceneRT.Height);

        try
        {
            canvas.RebuildIfDirty();
            Rect cr = rt.ComputedRect;
            if (cr.Size.X <= 0f || cr.Size.Y <= 0f)
                return;

            Float4x4 frameToWorld = canvas.CanvasToWorld * canvas.BuildRectModel(rt);
            Float2 pivotCanvasPos = new(cr.Min.X + rt.Pivot.X * cr.Size.X, cr.Min.Y + rt.Pivot.Y * cr.Size.Y);
            Rect parentRect = ResolveParentRect(rt, canvas);
            Float4x4 parentFrameToWorld = BuildParentFrameToWorld(rt, canvas, out Float2 parentPivotCanvasPos);

            Float4x4 vp = BuildViewProjection(camera, viewport);
            CaptureOverlayProjection(viewport, vp, rt, cr, parentRect, frameToWorld, pivotCanvasPos, parentFrameToWorld, parentPivotCanvasPos);
        }
        finally
        {
            GameCanvas.ScreenSizeOverride = prevScreenOverride;
        }
    }

    public bool OnSceneInput(Camera camera, Scene scene, Rect viewport, Ray mouseRay, Float2 mousePos, bool viewportHovered)
    {
        _overlayValid = false;
        if (!TryResolveCanvas(out GameCanvas canvas, out RectTransform rt))
        {
            _hover = Handle.None;
            _active = Handle.None;
            return false;
        }

        bool rectToolActive = SceneViewPanel.ActiveIsRectTool;
        _overlayFullHandles = rectToolActive;

        // One-shot press latch: a release always clears it, no matter which path returns below,
        // and the release frame of a handled press is consumed so the viewport's OnClick (fired
        // on release) doesn't re-pick on top of the selection this editor already applied.
        bool leftReleased = Input.GetMouseButtonUp(0);
        bool consumeRelease = _consumePress && leftReleased;
        if (leftReleased)
            _consumePress = false;

        if (!rectToolActive)
        {
            _hover = Handle.None;
            _active = Handle.None;
        }

        RenderTexture? sceneRT = camera.Target;
        Float2? prevScreenOverride = GameCanvas.ScreenSizeOverride;
        if (sceneRT != null && sceneRT.Width > 0 && sceneRT.Height > 0)
            GameCanvas.ScreenSizeOverride = new Float2(sceneRT.Width, sceneRT.Height);

        try
        {
            // Pick up any edits applied on previous frames so ComputedRect is current.
            canvas.RebuildIfDirty();

            Rect cr = rt.ComputedRect;
            if (cr.Size.X <= 0 || cr.Size.Y <= 0)
            {
                _hover = Handle.None;
                _active = Handle.None;
                return false;
            }

            // Work in the element's own model frame (CanvasToWorld * BuildRectModel),
            // so the outline, handles and drag follow the element's (and its parents') rotation and
            // scale rather than the flat canvas plane.
            Float4x4 frameToWorld = canvas.CanvasToWorld * canvas.BuildRectModel(rt);
            Float4x4 worldToFrame = frameToWorld.Invert();
            Float2 pivotCanvasPos = new(cr.Min.X + rt.Pivot.X * cr.Size.X, cr.Min.Y + rt.Pivot.Y * cr.Size.Y);

            Float3 originW = Float4x4.TransformPoint(Float3.Zero, frameToWorld);
            Float3 rightW = Float4x4.TransformPoint(Float3.UnitX, frameToWorld) - originW;
            Float3 upW = Float4x4.TransformPoint(Float3.UnitY, frameToWorld) - originW;
            float worldPerPixel = Float3.Length(rightW);
            if (worldPerPixel < 1e-9f)
                return _active != Handle.None;
            rightW /= worldPerPixel;
            upW = Float3.Normalize(upW);
            Float3 normalW = Float3.Normalize(Float3.Cross(rightW, upW));

            Rect parentRect = ResolveParentRect(rt, canvas);
            Float4x4 parentFrameToWorld = BuildParentFrameToWorld(rt, canvas, out Float2 parentPivotCanvasPos);

            Float4x4 vp = BuildViewProjection(camera, viewport);
            CaptureOverlayProjection(viewport, vp, rt, cr, parentRect, frameToWorld, pivotCanvasPos, parentFrameToWorld, parentPivotCanvasPos);

            if (!rectToolActive)
                return false;

            // Camera navigation (RMB/MMB/Alt-orbit) takes over: don't hit-test or drag while orbiting / panning.
            bool camNav = Input.GetMouseButton(1) || Input.GetMouseButton(2) || Input.IsAltPressed;
            if (camNav && _active == Handle.None)
            {
                _hover = Handle.None;
                return false;
            }

            // While dragging, use the frame captured at grab so resizing the element doesn't shift the
            // frame under the cursor; while only hovering, the live frame tracks the current rect.
            bool dragging = _active != Handle.None;
            Float3 planeNormal = dragging ? _dragPlaneNormal : normalW;
            Float3 planeOrigin = dragging ? _dragPlaneOrigin : originW;
            Float4x4 hitWorldToFrame = dragging ? _dragWorldToFrame : worldToFrame;
            Float2 hitPivot = dragging ? _dragFramePivot : pivotCanvasPos;

            if (!GizmoUtils.IntersectPlane(planeNormal, planeOrigin, mouseRay.Origin, mouseRay.Direction, out float tHit))
            {
                if (_active != Handle.None) return true;
                _hover = Handle.None;
                return false;
            }
            Float3 worldHit = mouseRay.Origin + mouseRay.Direction * tHit;
            Float3 localHit = Float4x4.TransformPoint(worldHit, hitWorldToFrame);
            Float2 designHit = new(localHit.X + hitPivot.X, localHit.Y + hitPivot.Y);

            bool leftDown = Input.GetMouseButton(0);
            bool leftPressed = Input.GetMouseButtonDown(0);
            Handle activeBefore = _active;
            bool handledPress = false;

            // ---- Begin a drag ----
            if (_active == Handle.None)
            {
                _hover = HitTestScreen(cr, designHit, mousePos);

                if (leftPressed && viewportHovered && !camNav)
                {
                    handledPress = true;
                    if (_hover != Handle.None && _hover != Handle.Move)
                    {
                        BeginDrag(_hover, designHit, cr, rt);
                        _moveIsClick = false;
                    }
                    else if (_hover == Handle.Move)
                    {
                        BeginDrag(Handle.Move, designHit, cr, rt);
                        _moveIsClick = true;
                        _dragStartMouse = mousePos;
                    }
                    else
                    {
                        GameObject? topMost = UIPicker.Pick(scene, mouseRay);
                        if (topMost != null && !ReferenceEquals(topMost, _targetGo))
                        {
                            if (Input.IsCtrlPressed) Selection.ToggleSelection(topMost);
                            else Selection.Select(topMost);
                        }
                        else if (topMost == null && !Input.IsCtrlPressed && !Input.IsShiftPressed)
                        {
                            Selection.Clear();
                        }
                    }
                }
            }

            if (activeBefore == Handle.None && _active != Handle.None)
            {
                _dragWorldToFrame = worldToFrame;
                _dragFramePivot = pivotCanvasPos;
                _dragPlaneNormal = normalW;
                _dragPlaneOrigin = originW;
            }

            if (_active != Handle.None)
            {
                if (leftDown)
                {
                    if (_active == Handle.Move && _moveIsClick && Distance(mousePos, _dragStartMouse) > ClickThreshold)
                        _moveIsClick = false;

                    if (!(_active == Handle.Move && _moveIsClick))
                    {
                        ApplyDrag(rt, parentRect, designHit);
                        canvas.RebuildIfDirty();
                        if (!Application.IsPlaying)
                            EditorSceneManager.MarkDirty();
                        // Refresh overlay projection after edit so handles track the cursor on this same frame.
                        CaptureOverlayProjection(viewport, vp, rt, rt.ComputedRect, parentRect,
                            canvas.CanvasToWorld * canvas.BuildRectModel(rt),
                            new Float2(rt.ComputedRect.Min.X + rt.Pivot.X * rt.ComputedRect.Size.X,
                                       rt.ComputedRect.Min.Y + rt.Pivot.Y * rt.ComputedRect.Size.Y),
                            parentFrameToWorld, parentPivotCanvasPos);
                    }
                }
                else if (_active == Handle.Move && _moveIsClick)
                {
                    GameObject? topMost = UIPicker.Pick(scene, mouseRay);
                    if (topMost != null && !ReferenceEquals(topMost, _targetGo))
                    {
                        if (Input.IsCtrlPressed) Selection.ToggleSelection(topMost);
                        else Selection.Select(topMost);
                    }
                    _active = Handle.None;
                    _moveIsClick = false;
                }
                else
                {
                    if (!Application.IsPlaying && _targetGo != null)
                        RegisterUndo(_targetGo, _dragStartState, LayoutState.Capture(rt));
                    _active = Handle.None;
                }
            }

            if (handledPress)
                _consumePress = true;

            return activeBefore != Handle.None
                || _active != Handle.None
                || handledPress
                || (_consumePress && leftDown)
                || consumeRelease;
        }
        finally
        {
            GameCanvas.ScreenSizeOverride = prevScreenOverride;
        }
    }

    // ================================================================
    //  Screen-space projection & hit testing
    // ================================================================

    private static Float4x4 BuildViewProjection(Camera camera, Rect viewport)
    {
        if (camera.Target.IsValid() || Window.InternalWindow != null)
        {
            camera.UpdateRenderData();
            return camera.ProjectionMatrix * camera.GetViewMatrix();
        }

        // Headless fallback (e.g. unit tests without a graphics surface or RenderTexture).
        float aspect = viewport.Size.Y > 0f ? MathF.Max(0.0001f, viewport.Size.X / viewport.Size.Y) : 16f / 9f;
        Float4x4 proj = camera.ProjectionMode == Camera.ProjectionType.Orthographic
            ? Float4x4.CreateOrtho(camera.OrthographicSize * aspect, camera.OrthographicSize,
                camera.NearClipPlane, camera.FarClipPlane)
            : Float4x4.CreatePerspectiveFov(Maths.ToRadians(Maths.Clamp(camera.FieldOfView, 1f, 179f)),
                aspect, camera.NearClipPlane, camera.FarClipPlane);
        return proj * camera.GetViewMatrix();
    }

    private void CaptureOverlayProjection(Rect viewport, Float4x4 vp, RectTransform rt, Rect cr, Rect parentRect,
        Float4x4 frameToWorld, Float2 pivotCanvasPos, Float4x4 parentFrameToWorld, Float2 parentPivotCanvasPos)
    {
        Float3 ToWorld(Float2 d) => Float4x4.TransformPoint(new Float3(d.X - pivotCanvasPos.X, d.Y - pivotCanvasPos.Y, 0), frameToWorld);
        Float3 ParentToWorld(Float2 d) => Float4x4.TransformPoint(new Float3(d.X - parentPivotCanvasPos.X, d.Y - parentPivotCanvasPos.Y, 0), parentFrameToWorld);

        Float2? bl = GizmoUtils.WorldToScreen(viewport, vp, ToWorld(cr.Min));
        Float2? br = GizmoUtils.WorldToScreen(viewport, vp, ToWorld(new Float2(cr.Max.X, cr.Min.Y)));
        Float2? tr = GizmoUtils.WorldToScreen(viewport, vp, ToWorld(cr.Max));
        Float2? tl = GizmoUtils.WorldToScreen(viewport, vp, ToWorld(new Float2(cr.Min.X, cr.Max.Y)));
        _hasScreenCorners = bl.HasValue && br.HasValue && tr.HasValue && tl.HasValue;
        if (_hasScreenCorners)
        {
            _sBL = bl!.Value; _sBR = br!.Value; _sTR = tr!.Value; _sTL = tl!.Value;
            Float2 rVec = _sBR - _sBL;
            Float2 uVec = _sTL - _sBL;
            _sRightDir = Float2.LengthSquared(rVec) > 1e-4f ? Float2.Normalize(rVec) : Float2.UnitX;
            _sUpDir = Float2.LengthSquared(uVec) > 1e-4f ? Float2.Normalize(uVec) : -Float2.UnitY;
        }

        Float2 pivot = new(cr.Min.X + rt.Pivot.X * cr.Size.X, cr.Min.Y + rt.Pivot.Y * cr.Size.Y);
        Float2? sp = GizmoUtils.WorldToScreen(viewport, vp, ToWorld(pivot));
        _hasScreenPivot = sp.HasValue;
        if (sp.HasValue) _sPivot = sp.Value;

        float aMinX = parentRect.Min.X + rt.AnchorMin.X * parentRect.Size.X;
        float aMaxX = parentRect.Min.X + rt.AnchorMax.X * parentRect.Size.X;
        float aMinY = parentRect.Min.Y + rt.AnchorMin.Y * parentRect.Size.Y;
        float aMaxY = parentRect.Min.Y + rt.AnchorMax.Y * parentRect.Size.Y;
        Float2? abl = GizmoUtils.WorldToScreen(viewport, vp, ParentToWorld(new Float2(aMinX, aMinY)));
        Float2? abr = GizmoUtils.WorldToScreen(viewport, vp, ParentToWorld(new Float2(aMaxX, aMinY)));
        Float2? atr = GizmoUtils.WorldToScreen(viewport, vp, ParentToWorld(new Float2(aMaxX, aMaxY)));
        Float2? atl = GizmoUtils.WorldToScreen(viewport, vp, ParentToWorld(new Float2(aMinX, aMaxY)));
        _hasScreenAnchors = abl.HasValue && abr.HasValue && atr.HasValue && atl.HasValue;
        if (_hasScreenAnchors)
        {
            _sAnchorBL = abl!.Value; _sAnchorBR = abr!.Value; _sAnchorTR = atr!.Value; _sAnchorTL = atl!.Value;
        }
        _anchorsStretched = MathF.Abs(rt.AnchorMin.X - rt.AnchorMax.X) > 1e-4f
            || MathF.Abs(rt.AnchorMin.Y - rt.AnchorMax.Y) > 1e-4f;

        _overlayValid = _hasScreenCorners;
    }

    private Handle HitTestScreen(Rect cr, Float2 designHit, Float2 mousePos)
    {
        if (_hasScreenCorners)
        {
            Handle best = Handle.None;
            float bestDist = CornerHitRadius;
            void TestCorner(Handle h, Float2 c)
            {
                float d = Distance(mousePos, c);
                if (d < bestDist) { bestDist = d; best = h; }
            }
            TestCorner(Handle.ResizeBL, _sBL);
            TestCorner(Handle.ResizeBR, _sBR);
            TestCorner(Handle.ResizeTR, _sTR);
            TestCorner(Handle.ResizeTL, _sTL);
            if (best != Handle.None) return best;
        }

        if (_hasScreenPivot && Distance(mousePos, _sPivot) < PointHitRadius)
            return Handle.Pivot;

        if (_hasScreenCorners)
        {
            Handle edge = Handle.None;
            float edgeDist = EdgeHitRadius;
            void TestEdge(Handle h, Float2 a, Float2 b)
            {
                float d = DistanceToSegment(mousePos, a, b);
                if (d < edgeDist) { edgeDist = d; edge = h; }
            }
            TestEdge(Handle.ResizeB, _sBL, _sBR);
            TestEdge(Handle.ResizeT, _sTL, _sTR);
            TestEdge(Handle.ResizeL, _sBL, _sTL);
            TestEdge(Handle.ResizeR, _sBR, _sTR);
            if (edge != Handle.None) return edge;
        }

        if (_hasScreenAnchors)
        {
            Handle anchor = Handle.None;
            float anchorDist = PointHitRadius;
            void TestAnchor(Handle h, Float2 c)
            {
                float d = Distance(mousePos, c);
                if (d < anchorDist) { anchorDist = d; anchor = h; }
            }
            TestAnchor(Handle.AnchorBL, _sAnchorBL);
            TestAnchor(Handle.AnchorBR, _sAnchorBR);
            TestAnchor(Handle.AnchorTR, _sAnchorTR);
            TestAnchor(Handle.AnchorTL, _sAnchorTL);
            if (anchor != Handle.None) return anchor;
        }

        if (designHit.X >= cr.Min.X && designHit.X <= cr.Max.X && designHit.Y >= cr.Min.Y && designHit.Y <= cr.Max.Y)
            return Handle.Move;

        return Handle.None;
    }

    private static float DistanceToSegment(Float2 p, Float2 a, Float2 b)
    {
        Float2 ab = b - a;
        float lenSq = Float2.LengthSquared(ab);
        if (lenSq < 1e-6f) return Distance(p, a);
        float t = Maths.Clamp(Float2.Dot(p - a, ab) / lenSq, 0f, 1f);
        return Distance(p, a + ab * t);
    }

    // ================================================================
    //  Drag application
    // ================================================================

    private void ApplyDrag(RectTransform rt, Rect parentRect, Float2 designHit)
    {
        Float2 delta = designHit - _dragStartDesign;
        Rect s = _dragStartRect;
        float minX = s.Min.X, minY = s.Min.Y, maxX = s.Max.X, maxY = s.Max.Y;

        switch (_active)
        {
            case Handle.Move:
                minX += delta.X; maxX += delta.X;
                minY += delta.Y; maxY += delta.Y;
                break;

            case Handle.ResizeL: minX += delta.X; break;
            case Handle.ResizeR: maxX += delta.X; break;
            case Handle.ResizeB: minY += delta.Y; break;
            case Handle.ResizeT: maxY += delta.Y; break;

            case Handle.ResizeBL: minX += delta.X; minY += delta.Y; break;
            case Handle.ResizeBR: maxX += delta.X; minY += delta.Y; break;
            case Handle.ResizeTR: maxX += delta.X; maxY += delta.Y; break;
            case Handle.ResizeTL: minX += delta.X; maxY += delta.Y; break;

            case Handle.Pivot:
            {
                Float2 newPivot = new(
                    Maths.Clamp((designHit.X - s.Min.X) / Maths.Max(s.Size.X, 1e-4f), 0f, 1f),
                    Maths.Clamp((designHit.Y - s.Min.Y) / Maths.Max(s.Size.Y, 1e-4f), 0f, 1f));
                rt.Pivot = newPivot;
                // Re-pivoting keeps the element where it is on screen.
                ApplyDesiredRect(rt, parentRect, s.Min.X, s.Min.Y, s.Size.X, s.Size.Y);
                return;
            }

            case Handle.AnchorBL:
            case Handle.AnchorBR:
            case Handle.AnchorTR:
            case Handle.AnchorTL:
                ApplyAnchorDrag(rt, parentRect, designHit);
                return;
        }

        // Move / resize - keep a minimum size. (No per-frame pixel rounding: it made the size flicker
        // as the cursor moved sub-pixel; the drag tracks the cursor smoothly instead.)
        if (maxX - minX < MinRectSize)
        {
            if (_active is Handle.ResizeL or Handle.ResizeBL or Handle.ResizeTL)
                minX = maxX - MinRectSize;
            else
                maxX = minX + MinRectSize;
        }
        if (maxY - minY < MinRectSize)
        {
            if (_active is Handle.ResizeB or Handle.ResizeBL or Handle.ResizeBR)
                minY = maxY - MinRectSize;
            else
                maxY = minY + MinRectSize;
        }

        ApplyDesiredRect(rt, parentRect, minX, minY, maxX - minX, maxY - minY);
    }

    private void ApplyAnchorDrag(RectTransform rt, Rect parentRect, Float2 designHit)
    {
        if (parentRect.Size.X <= 1e-4f || parentRect.Size.Y <= 1e-4f)
            return;

        float nx = Maths.Clamp((designHit.X - parentRect.Min.X) / parentRect.Size.X, 0f, 1f);
        float ny = Maths.Clamp((designHit.Y - parentRect.Min.Y) / parentRect.Size.Y, 0f, 1f);

        // Hold Ctrl to snap anchors to quarter steps
        if (Input.GetKey(KeyCode.ControlLeft) || Input.GetKey(KeyCode.ControlRight))
        {
            nx = MathF.Round(nx * 4f) / 4f;
            ny = MathF.Round(ny * 4f) / 4f;
        }

        Float2 min = rt.AnchorMin, max = rt.AnchorMax;
        switch (_active)
        {
            case Handle.AnchorBL: min.X = nx; min.Y = ny; break;
            case Handle.AnchorBR: max.X = nx; min.Y = ny; break;
            case Handle.AnchorTR: max.X = nx; max.Y = ny; break;
            case Handle.AnchorTL: min.X = nx; max.Y = ny; break;
        }

        // Keep min <= max: clamp the edge that was just dragged.
        if (min.X > max.X)
        {
            if (_active is Handle.AnchorBL or Handle.AnchorTL) min.X = max.X;
            else max.X = min.X;
        }
        if (min.Y > max.Y)
        {
            if (_active is Handle.AnchorBL or Handle.AnchorBR) min.Y = max.Y;
            else max.Y = min.Y;
        }

        rt.AnchorMin = min;
        rt.AnchorMax = max;

        ApplyDesiredRect(rt, parentRect,
            _dragStartRect.Min.X, _dragStartRect.Min.Y,
            _dragStartRect.Size.X, _dragStartRect.Size.Y);
    }

    private static void ApplyDesiredRect(RectTransform rt, Rect parentRect, float posX, float posY, float width, float height)
    {
        float pX = parentRect.Min.X, pY = parentRect.Min.Y;
        float pW = parentRect.Size.X, pH = parentRect.Size.Y;

        float aMinX = pX + rt.AnchorMin.X * pW;
        float aMaxX = pX + rt.AnchorMax.X * pW;
        float aMinY = pY + rt.AnchorMin.Y * pH;
        float aMaxY = pY + rt.AnchorMax.Y * pH;

        // Inverse of RectTransform.ComputeRect - one formula for fixed and stretched anchors:
        //   sizeDelta   = desiredSize - anchorSpan
        //   anchoredPos = desiredMin - anchorMin + pivot * sizeDelta
        Float2 sizeDelta, anchored;
        sizeDelta.X = width - (aMaxX - aMinX);
        anchored.X = posX - aMinX + rt.Pivot.X * sizeDelta.X;
        sizeDelta.Y = height - (aMaxY - aMinY);
        anchored.Y = posY - aMinY + rt.Pivot.Y * sizeDelta.Y;

        rt.SizeDelta = sizeDelta;
        rt.AnchoredPosition = anchored;
    }

    // ================================================================
    //  Screen-space overlay drawing (Unity Rect Tool parity)
    // ================================================================

    public void DrawOverlay(Quill.Canvas canvas, Rect viewport)
    {
        if (!_overlayValid || !_hasScreenCorners) return;

        Float2 o = new((float)viewport.Min.X, (float)viewport.Min.Y);
        Float2 bl = o + _sBL, br = o + _sBR, tr = o + _sTR, tl = o + _sTL;

        bool moving = _overlayFullHandles && (_active == Handle.Move || (_active == Handle.None && _hover == Handle.Move));
        Color32 outline = !_overlayFullHandles ? SubtleOutlineColor : moving ? MoveColor : OutlineColor;
        canvas.BeginPath();
        canvas.MoveTo(bl.X, bl.Y);
        canvas.LineTo(br.X, br.Y);
        canvas.LineTo(tr.X, tr.Y);
        canvas.LineTo(tl.X, tl.Y);
        canvas.ClosePath();
        canvas.SetStrokeColor(outline);
        canvas.SetStrokeWidth(_overlayFullHandles ? 1.5f : 1.1f);
        canvas.Stroke();

        if (!_overlayFullHandles)
            return;

        // Highlight hovered/active edge segment.
        Handle hotEdge = _active != Handle.None ? _active : _hover;
        void DrawHotEdge(Handle h, Float2 a, Float2 b)
        {
            if (hotEdge != h) return;
            canvas.BeginPath();
            canvas.MoveTo(a.X, a.Y);
            canvas.LineTo(b.X, b.Y);
            canvas.SetStrokeColor(HotColor);
            canvas.SetStrokeWidth(2.6f);
            canvas.Stroke();
        }
        DrawHotEdge(Handle.ResizeB, bl, br);
        DrawHotEdge(Handle.ResizeT, tl, tr);
        DrawHotEdge(Handle.ResizeL, bl, tl);
        DrawHotEdge(Handle.ResizeR, br, tr);

        // Anchor triangles in parent space.
        if (_hasScreenAnchors)
        {
            Float2 abl = o + _sAnchorBL, abr = o + _sAnchorBR, atr = o + _sAnchorTR, atl = o + _sAnchorTL;
            bool draggingAnchor = _active is Handle.AnchorBL or Handle.AnchorBR or Handle.AnchorTR or Handle.AnchorTL;
            if (_anchorsStretched || draggingAnchor)
            {
                canvas.BeginPath();
                canvas.MoveTo(abl.X, abl.Y);
                canvas.LineTo(abr.X, abr.Y);
                canvas.LineTo(atr.X, atr.Y);
                canvas.LineTo(atl.X, atl.Y);
                canvas.ClosePath();
                canvas.SetStrokeColor(Color32.FromArgb(110, 255, 212, 64));
                canvas.SetStrokeWidth(1f);
                canvas.Stroke();
            }
            DrawAnchorTriangle(canvas, Handle.AnchorBL, abl, +1f, +1f);
            DrawAnchorTriangle(canvas, Handle.AnchorBR, abr, -1f, +1f);
            DrawAnchorTriangle(canvas, Handle.AnchorTR, atr, -1f, -1f);
            DrawAnchorTriangle(canvas, Handle.AnchorTL, atl, +1f, -1f);
        }

        // Pivot circle + crosshair.
        if (_hasScreenPivot)
        {
            Float2 p = o + _sPivot;
            bool hot = IsHot(Handle.Pivot);
            float r = hot ? PivotDrawRadius * 1.25f : PivotDrawRadius;
            Color32 col = hot ? HotColor : PivotColor;
            canvas.SetStrokeColor(col);
            canvas.SetStrokeWidth(1.5f);
            canvas.BeginPath();
            canvas.Circle(p.X, p.Y, r);
            canvas.Stroke();
            float tick = r + 3f;
            canvas.BeginPath();
            canvas.MoveTo(p.X - tick, p.Y); canvas.LineTo(p.X + tick, p.Y);
            canvas.MoveTo(p.X, p.Y - tick); canvas.LineTo(p.X, p.Y + tick);
            canvas.Stroke();
        }

        // 4 crisp blue corner handles (matching Unity's Rect Tool).
        DrawCornerDot(canvas, Handle.ResizeBL, bl);
        DrawCornerDot(canvas, Handle.ResizeBR, br);
        DrawCornerDot(canvas, Handle.ResizeTR, tr);
        DrawCornerDot(canvas, Handle.ResizeTL, tl);
    }

    private bool IsHot(Handle h) => _active == h || (_active == Handle.None && _hover == h);

    private void DrawCornerDot(Quill.Canvas canvas, Handle handle, Float2 center)
    {
        bool hot = IsHot(handle);
        float r = hot ? CornerDrawRadius * 1.3f : CornerDrawRadius;
        canvas.CircleFilled(center.X, center.Y, r, hot ? HotColor : CornerFillColor, 16);
        canvas.SetStrokeColor(CornerBorderColor);
        canvas.SetStrokeWidth(1.1f);
        canvas.BeginPath();
        canvas.Circle(center.X, center.Y, r);
        canvas.Stroke();
    }

    private void DrawAnchorTriangle(Quill.Canvas canvas, Handle handle, Float2 corner, float sx, float sy)
    {
        bool hot = IsHot(handle);
        float s = hot ? AnchorDrawSize * 1.3f : AnchorDrawSize;
        Float2 b = corner + _sRightDir * (sx * s);
        Float2 c = corner + _sUpDir * (sy * s);
        canvas.BeginPath();
        canvas.MoveTo(corner.X, corner.Y);
        canvas.LineTo(b.X, b.Y);
        canvas.LineTo(c.X, c.Y);
        canvas.ClosePath();
        canvas.SetFillColor(hot ? HotColor : AnchorColor);
        canvas.Fill();
    }

    // ================================================================
    //  Helpers
    // ================================================================

    private void BeginDrag(Handle handle, Float2 designHit, Rect cr, RectTransform rt)
    {
        _active = handle;
        _dragStartDesign = designHit;
        _dragStartRect = cr;
        _dragStartState = LayoutState.Capture(rt);
    }

    internal static Rect ResolveParentRect(RectTransform rt, GameCanvas canvas)
    {
        // A Canvas GameObject may carry a RectTransform (e.g. XGUI's Canvas template) whose
        // ComputedRect is never laid out (0x0). Always fall back to canvas.RootRect for direct
        // children of the canvas so anchor/pivot/drag math stays valid.
        GameObject? parentGo = rt.GameObject.Parent;
        if (parentGo != null && !ReferenceEquals(parentGo, canvas.GameObject))
        {
            RectTransform? parent = parentGo.RectTransform;
            if (parent != null && parent.ComputedRect.Size.X > 0f && parent.ComputedRect.Size.Y > 0f)
                return parent.ComputedRect;
        }
        return canvas.RootRect;
    }

    private static Float4x4 BuildParentFrameToWorld(RectTransform rt, GameCanvas canvas, out Float2 parentPivotCanvasPos)
    {
        GameObject? parentGo = rt.GameObject.Parent;
        if (parentGo != null && !ReferenceEquals(parentGo, canvas.GameObject)
            && parentGo.RectTransform is { } prt
            && prt.ComputedRect.Size.X > 0f && prt.ComputedRect.Size.Y > 0f)
        {
            Rect pcr = prt.ComputedRect;
            parentPivotCanvasPos = new Float2(pcr.Min.X + prt.Pivot.X * pcr.Size.X, pcr.Min.Y + prt.Pivot.Y * pcr.Size.Y);
            return canvas.CanvasToWorld * canvas.BuildRectModel(prt);
        }
        parentPivotCanvasPos = Float2.Zero;
        return canvas.CanvasToWorld;
    }

    private void RegisterUndo(GameObject go, LayoutState before, LayoutState after)
    {
        if (before.Matches(after))
            return;

        Guid id = go.Identifier;
        Undo.RegisterAction("Modify UI Rect",
            () => { RectTransform? rt = Undo.FindGO(id)?.RectTransform; if (rt != null) before.ApplyTo(rt); },
            () => { RectTransform? rt = Undo.FindGO(id)?.RectTransform; if (rt != null) after.ApplyTo(rt); });
    }

    private static float Distance(Float2 a, Float2 b)
    {
        float dx = a.X - b.X;
        float dy = a.Y - b.Y;
        return MathF.Sqrt(dx * dx + dy * dy);
    }
}
