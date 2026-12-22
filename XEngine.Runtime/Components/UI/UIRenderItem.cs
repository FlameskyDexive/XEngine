// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using XEngine.Vector.Geometry;

namespace XEngine.Runtime.UI;

/// <summary>
/// A rounded-rect clip region contributed by a mask (see <see cref="RectMask"/>), optionally
/// retaining an outer ancestor clip region so nested <see cref="RectMask"/>s intersect in shader space.
/// </summary>
internal readonly struct UIClip
{
    public readonly UIBehaviour Source;   // inner mask element - its model gives world->local matrix
    public readonly Float4 Rect;          // (minX, minY, maxX, maxY) in mask-local pivot-centered pixels
    public readonly float Radius;
    public readonly float Softness;

    // Optional outer clip (for nested RectMask / RectMask2D intersection).
    public readonly UIBehaviour? OuterSource;
    public readonly Float4 OuterRect;
    public readonly float OuterRadius;
    public readonly float OuterSoftness;

    public bool HasOuter => OuterSource != null;

    public UIClip(UIBehaviour source, Float4 rect, float radius, float softness,
        UIBehaviour? outerSource = null, Float4 outerRect = default, float outerRadius = 0f, float outerSoftness = 0f)
    {
        Source = source; Rect = rect; Radius = radius; Softness = softness;
        OuterSource = outerSource; OuterRect = outerRect; OuterRadius = outerRadius; OuterSoftness = outerSoftness;
    }
}

/// <summary>
/// One drawable UI primitive. Wraps a <see cref="UIBehaviour"/>'s baked mesh and material
/// and exposes them through <see cref="IRenderable"/>.
/// </summary>
internal sealed class UIRenderItem : IRenderable
{
    // -------- Identity --------
    public UIBehaviour Owner = null!;
    public GameCanvas  Canvas = null!;
    internal CanvasRenderNode Node = null!;

    // -------- GPU payload --------
    public Mesh        Mesh     = null!;
    public Material    Material = null!;

    // -------- Per-frame state --------
    public Float4x4      Model;
    public PropertyState Props = new();
    public UIContext RenderContext;

    // -------- Sort + lifecycle --------
    public long   SortKey;
    public UISurface Surface;
    public uint   LastTransformVersion;
    public uint   LastClipTransformVersion;
    public uint   LastClip2TransformVersion;
    public UIDirtyFlags PropertyCacheState;
    public bool UseSecondaryProperties;

    // -------- Clip (mask) state (set by the canvas during BuildRecursive) --------
    public bool         HasClip;
    public UIBehaviour? ClipSource;
    public Float4x4     ClipToLocal;
    public Float4       ClipRect;
    public float        ClipRadius;
    public float        ClipSoftness;

    public bool         HasClip2;
    public UIBehaviour? ClipSource2;
    public Float4x4     ClipToLocal2;
    public Float4       ClipRect2;
    public float        ClipRadius2;
    public float        ClipSoftness2;

    public uint         StencilDepth;

    /// <summary>Neutral clip projection used by the Runtime Canvas host.</summary>
    public CanvasClipState ClipState
    {
        get
        {
            CanvasClipState rectState;
            if (HasClip && HasClip2)
            {
                rectState = CanvasClipState.RectNested(
                    ClipToLocal, ClipRect, ClipRadius, ClipSoftness,
                    ClipToLocal2, ClipRect2, ClipRadius2, ClipSoftness2);
            }
            else if (HasClip)
            {
                rectState = CanvasClipState.Rect(ClipToLocal, ClipRect, ClipRadius, ClipSoftness);
            }
            else
            {
                rectState = CanvasClipState.None;
            }

            return StencilDepth > 0
                ? CanvasClipState.WithStencil(rectState, StencilDepth)
                : rectState;
        }
    }

    // ============================================================
    // IRenderable implementation
    // ============================================================

    public Material GetMaterial() => Material;
    public int GetLayer() => Owner.GameObject.LayerIndex;
    public ShadowCastingMode ShadowCastingMode => ShadowCastingMode.Off;
    public int GetSubMeshIndex() => -1;

    public Float3 GetPosition() => Float4x4.TransformPoint(Float3.Zero, Model);

    public void GetRenderingData(ViewerData v, out PropertyState p, out Mesh m, out Float4x4 model, out InstanceData[]? inst)
    {
        if ((PropertyCacheState & (UIDirtyFlags.Material | UIDirtyFlags.Hierarchy)) != 0)
        {
            Props.Clear();
            Props.SetInt("_ObjectID", Owner.InstanceID);
            if (UseSecondaryProperties)
                Owner.PopulateSecondaryProperties(Props, RenderContext);
            else
                Owner.PopulateProperties(Props, RenderContext);
            PropertyCacheState = UIDirtyFlags.None;
        }

        if (HasClip)
        {
            Props.SetFloat("_ClipEnable", 1f);
            Props.SetMatrix("_ClipToLocal", ClipToLocal);
            Props.SetVector("_ClipRect", ClipRect);
            Props.SetFloat("_ClipRadius", ClipRadius);
            Props.SetFloat("_ClipSoftness", ClipSoftness);
        }
        else
        {
            Props.SetFloat("_ClipEnable", 0f);
        }

        if (HasClip2)
        {
            Props.SetFloat("_ClipEnable2", 1f);
            Props.SetMatrix("_ClipToLocal2", ClipToLocal2);
            Props.SetVector("_ClipRect2", ClipRect2);
            Props.SetFloat("_ClipRadius2", ClipRadius2);
            Props.SetFloat("_ClipSoftness2", ClipSoftness2);
        }
        else
        {
            Props.SetFloat("_ClipEnable2", 0f);
        }

        p = Props; m = Mesh; model = Model; inst = null;
    }

    public void GetCullingData(out bool ok, out AABB bounds)
    {
        ok = Mesh.IsValid();
        if (!ok) { bounds = default; return; }
        bounds = Mesh.bounds.TransformBy(Model);
    }

    // ============================================================
    // Lifecycle helpers
    // ============================================================

    internal void Initialize(UIBehaviour owner, GameCanvas canvas, Mesh mesh, Material material,
                             Float4x4 model, long sortKey, UISurface surface, UIClip? clip,
                             in UIContext context, bool useSecondaryProperties = false, uint stencilDepth = 0)
    {
        Owner = owner; Canvas = canvas;
        Mesh = mesh; Material = material;
        Model = model;
        SortKey = sortKey;
        Surface = surface;
        RenderContext = context;
        UseSecondaryProperties = useSecondaryProperties;
        StencilDepth = stencilDepth;
        LastTransformVersion = owner.Transform.Version;
        PropertyCacheState = UIDirtyFlags.All;

        if (clip is { } c)
        {
            HasClip = true;
            ClipSource = c.Source;
            ClipRect = c.Rect;
            ClipRadius = c.Radius;
            ClipSoftness = c.Softness;
            ClipToLocal = canvas.BuildItemModel(c.Source).Invert();
            LastClipTransformVersion = c.Source.Transform.Version;

            if (c.OuterSource != null)
            {
                HasClip2 = true;
                ClipSource2 = c.OuterSource;
                ClipRect2 = c.OuterRect;
                ClipRadius2 = c.OuterRadius;
                ClipSoftness2 = c.OuterSoftness;
                ClipToLocal2 = canvas.BuildItemModel(c.OuterSource).Invert();
                LastClip2TransformVersion = c.OuterSource.Transform.Version;
            }
            else
            {
                HasClip2 = false;
                ClipSource2 = null;
                LastClip2TransformVersion = 0;
            }
        }
        else
        {
            HasClip = false;
            ClipSource = null;
            LastClipTransformVersion = 0;
            HasClip2 = false;
            ClipSource2 = null;
            LastClip2TransformVersion = 0;
        }
    }

    /// <summary>
    /// Patches <see cref="Model"/> and clip matrices when either the owning transform OR any
    /// ancestor mask's transform changed since last rebuild.
    /// </summary>
    internal void RefreshModelIfDirty()
    {
        uint v = Owner.Transform.Version;
        if (v != LastTransformVersion)
        {
            Model = Canvas.BuildItemModel(Owner);
            LastTransformVersion = v;
        }

        if (HasClip && ClipSource != null)
        {
            uint cv = ClipSource.Transform.Version;
            if (cv != LastClipTransformVersion)
            {
                ClipToLocal = Canvas.BuildItemModel(ClipSource).Invert();
                LastClipTransformVersion = cv;
            }
        }

        if (HasClip2 && ClipSource2 != null)
        {
            uint cv2 = ClipSource2.Transform.Version;
            if (cv2 != LastClip2TransformVersion)
            {
                ClipToLocal2 = Canvas.BuildItemModel(ClipSource2).Invert();
                LastClip2TransformVersion = cv2;
            }
        }
    }
}
