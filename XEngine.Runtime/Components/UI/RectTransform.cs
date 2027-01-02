// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.UI;
using XEngine.Runtime.Rendering;

namespace XEngine.Vector;

/// <summary>
/// A component that stores anchor, pivot, and size information for 2D UI layout. It is a standalone
/// component (not a <see cref="Transform"/> subclass), required by every UI element; rotation, scale
/// and Z come from the GameObject's regular Transform.
/// </summary>
/// <remarks>
/// <para>
/// The UI coordinate system is <b>+Y up</b>: anchors, pivots and
/// <see cref="AnchoredPosition"/> all grow upward, so increasing
/// <c>AnchoredPosition.Y</c> moves an element toward the top of the screen.
/// </para>
/// <para>
/// <b>Anchors</b> define how the element's edges attach to its parent rect.
/// Values are normalized (0-1): (0,0) is bottom-left, (1,1) is top-right.
/// When <see cref="AnchorMin"/> == <see cref="AnchorMax"/>, the element has a
/// fixed size controlled by <see cref="SizeDelta"/>. When they differ, the
/// element stretches to fill the anchor range and <see cref="SizeDelta"/>
/// acts as a padding offset.
/// </para>
/// <para>
/// <b>Pivot</b> is the local origin of the element (0-1). (0,0) is bottom-left,
/// (1,1) is top-right, (0.5, 0.5) is center.
/// </para>
/// </remarks>
public sealed class RectTransform : MonoBehaviour
{
    private static ulong s_globalLayoutVersion;
    [SerializeIgnore] private uint _layoutVersion;

    /// <summary>Monotonic scene-wide layout mutation counter used by Canvas convergence checks.</summary>
    public static ulong GlobalLayoutVersion => s_globalLayoutVersion;

    /// <summary>Version of this RectTransform's authored or computed layout state.</summary>
    public uint LayoutVersion => _layoutVersion;

    /// <summary>
    /// The minimum anchor point (lower-left corner of the anchor rectangle).
    /// </summary>
    [SerializeField] private Float2 _anchorMin = new(0.5f, 0.5f);
    public Float2 AnchorMin
    {
        get => _anchorMin;
        set => SetField(ref _anchorMin, value);
    }

    /// <summary>
    /// The maximum anchor point (upper-right corner of the anchor rectangle).
    /// </summary>
    [SerializeField] private Float2 _anchorMax = new(0.5f, 0.5f);
    public Float2 AnchorMax
    {
        get => _anchorMax;
        set => SetField(ref _anchorMax, value);
    }

    /// <summary>
    /// The pivot point of the element, in normalized coordinates (0-1).
    /// (0.5, 0.5) means the center.
    /// </summary>
    [SerializeField] private Float2 _pivot = new(0.5f, 0.5f);
    public Float2 Pivot
    {
        get => _pivot;
        set => SetField(ref _pivot, value);
    }

    /// <summary>
    /// When the anchors are together, this represents the width and height of the rect.
    /// When the anchors are apart, this is the amount added to the anchor-defined size.
    /// </summary>
    [SerializeField] private Float2 _sizeDelta = new(100f, 100f);
    public Float2 SizeDelta
    {
        get => _sizeDelta;
        set => SetField(ref _sizeDelta, value);
    }

    /// <summary>
    /// The position of the pivot relative to the anchor reference point, in pixels.
    /// </summary>
    [SerializeField] private Float2 _anchoredPosition = Float2.Zero;
    public Float2 AnchoredPosition
    {
        get => _anchoredPosition;
        set => SetField(ref _anchoredPosition, value);
    }

    /// <summary>
    /// The computed screen-space rect after layout, set by the GameCanvas during tree construction.
    /// </summary>
    public Rect ComputedRect
    {
        get => _computedRect;
        set
        {
            if (_computedRect.Equals(value)) return;
            _computedRect = value;
            TouchLayout();
        }
    }

    [SerializeIgnore] private Rect _computedRect;

    // Rotation / scale / Z live on the GameObject's regular Transform; the RectTransform proxies them so
    // UI code (layout, gizmos, inspector) reads them through one place while anchors/pivot/size drive XY.
    public Quaternion LocalRotation { get => Transform.LocalRotation; set => Transform.LocalRotation = value; }
    public Float3 LocalEulerAngles { get => Transform.LocalEulerAngles; set => Transform.LocalEulerAngles = value; }
    public Float3 LocalScale { get => Transform.LocalScale; set => Transform.LocalScale = value; }
    public Float3 LocalPosition { get => Transform.LocalPosition; set => Transform.LocalPosition = value; }

    public enum Axis
    {
        Horizontal = 0,
        Vertical = 1,
    }

    public enum Edge
    {
        Left = 0,
        Right = 1,
        Top = 2,
        Bottom = 3,
    }

    /// <summary>UGUI-compatible 3D anchored position (XY = <see cref="AnchoredPosition"/>, Z = <see cref="LocalPosition"/>.Z).</summary>
    public Float3 AnchoredPosition3D
    {
        get => new(_anchoredPosition.X, _anchoredPosition.Y, Transform.LocalPosition.Z);
        set
        {
            AnchoredPosition = new Float2(value.X, value.Y);
            Float3 lp = Transform.LocalPosition;
            if (Maths.Abs(lp.Z - value.Z) > 1e-6f)
            {
                Transform.LocalPosition = new Float3(lp.X, lp.Y, value.Z);
                TouchLayout();
                MarkLayoutDirty();
            }
        }
    }

    /// <summary>Offset of the lower-left corner of the rectangle relative to the lower-left anchor.</summary>
    public Float2 OffsetMin
    {
        get => new(_anchoredPosition.X - _sizeDelta.X * _pivot.X, _anchoredPosition.Y - _sizeDelta.Y * _pivot.Y);
        set
        {
            Float2 offset = value - OffsetMin;
            SizeDelta -= offset;
            AnchoredPosition += new Float2(offset.X * (1f - _pivot.X), offset.Y * (1f - _pivot.Y));
        }
    }

    /// <summary>Offset of the upper-right corner of the rectangle relative to the upper-right anchor.</summary>
    public Float2 OffsetMax
    {
        get => new(_anchoredPosition.X + _sizeDelta.X * (1f - _pivot.X), _anchoredPosition.Y + _sizeDelta.Y * (1f - _pivot.Y));
        set
        {
            Float2 offset = value - OffsetMax;
            SizeDelta += offset;
            AnchoredPosition += new Float2(offset.X * _pivot.X, offset.Y * _pivot.Y);
        }
    }

    /// <summary>Pivot-centered local rectangle matching UGUI <c>RectTransform.rect</c>.</summary>
    public Rect LocalRect
    {
        get
        {
            Float2 size = _computedRect.Size;
            float minX = -_pivot.X * size.X;
            float minY = -_pivot.Y * size.Y;
            return new Rect(minX, minY, minX + size.X, minY + size.Y);
        }
    }

    /// <summary>Fills 4 corners in pivot-centered local space: bottom-left, top-left, top-right, bottom-right.</summary>
    public void GetLocalCorners(Float3[] fourCornersArray)
    {
        if (fourCornersArray == null || fourCornersArray.Length < 4) return;
        Rect r = LocalRect;
        fourCornersArray[0] = new Float3(r.Min.X, r.Min.Y, 0f);
        fourCornersArray[1] = new Float3(r.Min.X, r.Max.Y, 0f);
        fourCornersArray[2] = new Float3(r.Max.X, r.Max.Y, 0f);
        fourCornersArray[3] = new Float3(r.Max.X, r.Min.Y, 0f);
    }

    /// <summary>Fills 4 corners in world space (canvas-to-world * element model): BL, TL, TR, BR.</summary>
    public void GetWorldCorners(Float3[] fourCornersArray)
    {
        if (fourCornersArray == null || fourCornersArray.Length < 4) return;
        GetLocalCorners(fourCornersArray);
        GameCanvas? canvas = GameObject.GetComponentInParent<GameCanvas>(includeSelf: true);
        Float4x4 matrix = canvas != null
            ? canvas.CanvasToWorld * canvas.BuildRectModel(this)
            : Transform.LocalToWorldMatrix;
        for (int i = 0; i < 4; i++)
            fourCornersArray[i] = Float4x4.TransformPoint(fourCornersArray[i], matrix);
    }

    /// <summary>Makes the RectTransform calculated rect have the specified size along <paramref name="axis"/>.</summary>
    public void SetSizeWithCurrentAnchors(Axis axis, float size)
    {
        Rect parentRect = GetParentRectSizeFallback();
        if (axis == Axis.Horizontal)
        {
            float parentSpan = parentRect.Size.X * (_anchorMax.X - _anchorMin.X);
            SizeDelta = new Float2(size - parentSpan, _sizeDelta.Y);
        }
        else
        {
            float parentSpan = parentRect.Size.Y * (_anchorMax.Y - _anchorMin.Y);
            SizeDelta = new Float2(_sizeDelta.X, size - parentSpan);
        }
    }

    /// <summary>Sets anchors, size, and offset to place this rect <paramref name="inset"/> pixels from <paramref name="edge"/>.</summary>
    public void SetInsetAndSizeFromParentEdge(Edge edge, float inset, float size)
    {
        switch (edge)
        {
            case Edge.Left:
                AnchorMin = new Float2(0f, _anchorMin.Y);
                AnchorMax = new Float2(0f, _anchorMax.Y);
                SizeDelta = new Float2(size, _sizeDelta.Y);
                AnchoredPosition = new Float2(inset + size * _pivot.X, _anchoredPosition.Y);
                break;
            case Edge.Right:
                AnchorMin = new Float2(1f, _anchorMin.Y);
                AnchorMax = new Float2(1f, _anchorMax.Y);
                SizeDelta = new Float2(size, _sizeDelta.Y);
                AnchoredPosition = new Float2(-inset - size * (1f - _pivot.X), _anchoredPosition.Y);
                break;
            case Edge.Bottom:
                AnchorMin = new Float2(_anchorMin.X, 0f);
                AnchorMax = new Float2(_anchorMax.X, 0f);
                SizeDelta = new Float2(_sizeDelta.X, size);
                AnchoredPosition = new Float2(_anchoredPosition.X, inset + size * _pivot.Y);
                break;
            case Edge.Top:
                AnchorMin = new Float2(_anchorMin.X, 1f);
                AnchorMax = new Float2(_anchorMax.X, 1f);
                SizeDelta = new Float2(_sizeDelta.X, size);
                AnchoredPosition = new Float2(_anchoredPosition.X, -inset - size * (1f - _pivot.Y));
                break;
        }
    }

    private Rect GetParentRectSizeFallback()
    {
        // Skip the canvas GameObject itself: it may carry an un-laid-out RectTransform
        // (e.g. from XGUI's Canvas template) whose ComputedRect is empty.
        GameObject? parentGo = GameObject.Parent;
        if (parentGo != null && parentGo.GetComponent<GameCanvas>() == null && parentGo.RectTransform is { } prt)
            return prt.ComputedRect;
        if (GameObject.GetComponentInParent<GameCanvas>(includeSelf: true) is { } canvas)
            return canvas.RootRect;
        return new Rect(0, 0, 0, 0);
    }


    /// <summary>
    /// Computes the pixel rect of this element given the parent's pixel rect.
    /// </summary>
    /// <param name="parentRect">The parent's screen-space rect.</param>
    /// <returns>The computed rect in screen-space pixels.</returns>
    public Rect ComputeRect(Rect parentRect)
    {
        float parentX = parentRect.Min.X;
        float parentY = parentRect.Min.Y;
        float parentW = parentRect.Size.X;
        float parentH = parentRect.Size.Y;

        // Anchor positions in parent space (+Y up: min is the lower edge, max the upper edge).
        float anchorMinX = parentX + AnchorMin.X * parentW;
        float anchorMinY = parentY + AnchorMin.Y * parentH;
        float anchorMaxX = parentX + AnchorMax.X * parentW;
        float anchorMaxY = parentY + AnchorMax.Y * parentH;

        // One formula for both fixed and stretched anchors:
        //   size       = anchorSpan + sizeDelta
        //   min-corner = anchorMin + anchoredPosition - pivot * sizeDelta
        // When the anchors coincide, anchorSpan is 0 so sizeDelta is the literal size and the pivot
        // places it about the anchor point. When they differ, sizeDelta pads the anchor span, split by
        // the pivot (not symmetrically) so a non-center pivot on a stretched rect stays put. No branch,
        // no anchor-equality epsilon.
        float width  = (anchorMaxX - anchorMinX) + SizeDelta.X;
        float height = (anchorMaxY - anchorMinY) + SizeDelta.Y;
        float posX = anchorMinX + AnchoredPosition.X - Pivot.X * SizeDelta.X;
        float posY = anchorMinY + AnchoredPosition.Y - Pivot.Y * SizeDelta.Y;

        // Rect.Min is the bottom-left corner, Rect.Max the top-right (+Y up).
        ComputedRect = new Rect(posX, posY, posX + width, posY + height);
        return ComputedRect;
    }

    public void MarkLayoutDirty()
    {
        // Walk the component list directly: every RectTransform property write ends here, and the
        // generic GetComponents iterator pair allocated on each of them (ScrollRect moves its
        // content every scrolled frame).
        List<MonoBehaviour> components = GameObject._components;
        for (int i = 0; i < components.Count; i++)
        {
            if (components[i] is UIBehaviour ui) ui.MarkDirty(UIDirtyFlags.Layout | UIDirtyFlags.Vertices);
        }
        GameObject.GetComponentInParent<GameCanvas>(includeSelf: true)?.MarkRectTransformLayoutDirty(GameObject);
    }

    /// <summary>
    /// Backing-field setter for the layout properties above. Assigns only on a real change
    /// and flags the owning elements + canvas for a layout rebuild. Mirrors
    /// <see cref="UIBehaviour.SetField{T}"/> - the single value-change check for the UI,
    /// shared by code, inspector edits, and undo (via <c>PropertyGrid.ApplyFieldValue</c>).
    /// </summary>
    private bool SetField<T>(ref T field, T value)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        TouchLayout();
        MarkLayoutDirty();
        return true;
    }

    private void TouchLayout()
    {
        _layoutVersion++;
        s_globalLayoutVersion++;
    }
}
