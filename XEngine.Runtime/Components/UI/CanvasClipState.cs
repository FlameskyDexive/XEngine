// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Vector;

namespace XEngine.Runtime.UI;

/// <summary>Backend-neutral clipping state carried by a Canvas render node (supports 2-level nested RectMask + Stencil).</summary>
public readonly struct CanvasClipState : IEquatable<CanvasClipState>
{
    public static CanvasClipState None => default;

    public readonly bool Enabled;
    public readonly bool HasRect;
    public readonly bool HasRect2;
    public readonly bool UsesStencil;
    public readonly bool IsStencilWrite;
    public readonly bool IsStencilUnwind;
    public readonly bool SuppressStencilWriterColor;
    public readonly uint StencilDepth;
    public readonly uint StencilReference;
    public readonly Float4x4 ClipToLocal;
    public readonly Float4 ClipRect;
    public readonly float CornerRadius;
    public readonly float Softness;
    public readonly Float4x4 ClipToLocal2;
    public readonly Float4 ClipRect2;
    public readonly float CornerRadius2;
    public readonly float Softness2;

    public CanvasClipState(
        bool enabled,
        bool hasRect,
        bool usesStencil,
        bool isStencilWrite,
        bool isStencilUnwind,
        bool suppressStencilWriterColor,
        uint stencilDepth,
        uint stencilReference,
        in Float4x4 clipToLocal,
        in Float4 clipRect,
        float cornerRadius,
        float softness,
        bool hasRect2 = false,
        in Float4x4 clipToLocal2 = default,
        in Float4 clipRect2 = default,
        float cornerRadius2 = 0f,
        float softness2 = 0f)
    {
        Enabled = enabled;
        HasRect = hasRect;
        HasRect2 = hasRect2;
        UsesStencil = usesStencil;
        IsStencilWrite = isStencilWrite;
        IsStencilUnwind = isStencilUnwind;
        SuppressStencilWriterColor = suppressStencilWriterColor;
        StencilDepth = stencilDepth;
        StencilReference = stencilReference;
        ClipToLocal = clipToLocal;
        ClipRect = clipRect;
        CornerRadius = cornerRadius;
        Softness = softness;
        ClipToLocal2 = clipToLocal2;
        ClipRect2 = clipRect2;
        CornerRadius2 = cornerRadius2;
        Softness2 = softness2;
    }

    public static CanvasClipState Rect(
        in Float4x4 clipToLocal,
        in Float4 clipRect,
        float cornerRadius = 0f,
        float softness = 0f)
        => new(true, true, false, false, false, false, 0, 0, clipToLocal, clipRect, cornerRadius, softness);

    /// <summary>Creates a nested two-level rectangular shader clip (inner + outer intersection).</summary>
    public static CanvasClipState RectNested(
        in Float4x4 clipToLocal,
        in Float4 clipRect,
        float cornerRadius,
        float softness,
        in Float4x4 outerClipToLocal,
        in Float4 outerClipRect,
        float outerCornerRadius,
        float outerSoftness)
        => new(true, true, false, false, false, false, 0, 0,
            clipToLocal, clipRect, cornerRadius, softness,
            true, outerClipToLocal, outerClipRect, outerCornerRadius, outerSoftness);

    public static CanvasClipState Stencil(uint depth)
        => new(true, false, true, false, false, false, depth, depth, Float4x4.Identity, default, 0f, 0f);

    /// <summary>Creates a stencil test state, optionally preserving a 1- or 2-level rectangular shader clip.</summary>
    public static CanvasClipState WithStencil(in CanvasClipState rect, uint depth)
        => new(true, rect.HasRect, true, false, false, false, depth, depth,
            rect.ClipToLocal, rect.ClipRect, rect.CornerRadius, rect.Softness,
            rect.HasRect2, rect.ClipToLocal2, rect.ClipRect2, rect.CornerRadius2, rect.Softness2);

    /// <summary>Creates the state used while drawing a mask graphic. The graphic tests its
    /// parent stencil value and increments it to <paramref name="depth"/>.</summary>
    public static CanvasClipState StencilWrite(uint depth, uint parentDepth, bool suppressColor = false)
        => StencilWrite(depth, parentDepth, suppressColor, CanvasClipState.None);

    /// <summary>Creates a stencil writer while retaining an inherited rectangular shader clip.</summary>
    public static CanvasClipState StencilWrite(uint depth, uint parentDepth, bool suppressColor,
        in CanvasClipState rect)
        => new(true, rect.HasRect, true, true, false, suppressColor, depth, parentDepth,
            rect.ClipToLocal, rect.ClipRect, rect.CornerRadius, rect.Softness,
            rect.HasRect2, rect.ClipToLocal2, rect.ClipRect2, rect.CornerRadius2, rect.Softness2);

    /// <summary>Creates the colorless draw emitted after a mask subtree to restore its parent's
    /// stencil value before later siblings are rendered.</summary>
    public static CanvasClipState StencilUnwind(uint parentDepth, uint childDepth,
        in CanvasClipState rect)
        => new(true, rect.HasRect, true, false, true, true, parentDepth, childDepth,
            rect.ClipToLocal, rect.ClipRect, rect.CornerRadius, rect.Softness,
            rect.HasRect2, rect.ClipToLocal2, rect.ClipRect2, rect.CornerRadius2, rect.Softness2);

    public bool Equals(CanvasClipState other)
        => Enabled == other.Enabled
        && HasRect == other.HasRect
        && HasRect2 == other.HasRect2
        && UsesStencil == other.UsesStencil
        && IsStencilWrite == other.IsStencilWrite
        && IsStencilUnwind == other.IsStencilUnwind
        && SuppressStencilWriterColor == other.SuppressStencilWriterColor
        && StencilDepth == other.StencilDepth
        && StencilReference == other.StencilReference
        && ClipToLocal.Equals(other.ClipToLocal)
        && ClipRect.Equals(other.ClipRect)
        && CornerRadius.Equals(other.CornerRadius)
        && Softness.Equals(other.Softness)
        && (!HasRect2 || (ClipToLocal2.Equals(other.ClipToLocal2)
            && ClipRect2.Equals(other.ClipRect2)
            && CornerRadius2.Equals(other.CornerRadius2)
            && Softness2.Equals(other.Softness2)));

    public override bool Equals(object? obj) => obj is CanvasClipState other && Equals(other);
    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Enabled);
        hash.Add(HasRect);
        hash.Add(HasRect2);
        hash.Add(UsesStencil);
        hash.Add(IsStencilWrite);
        hash.Add(IsStencilUnwind);
        hash.Add(SuppressStencilWriterColor);
        hash.Add(StencilDepth);
        hash.Add(StencilReference);
        hash.Add(ClipToLocal);
        hash.Add(ClipRect);
        hash.Add(CornerRadius);
        hash.Add(Softness);
        if (HasRect2)
        {
            hash.Add(ClipToLocal2);
            hash.Add(ClipRect2);
            hash.Add(CornerRadius2);
            hash.Add(Softness2);
        }
        return hash.ToHashCode();
    }

    /// <summary>Tests a world-space point against all active rectangular clip regions (1 or 2 levels).</summary>
    internal bool ContainsWorldPoint(Float3 worldPoint)
    {
        if (!Enabled || !HasRect) return true;
        Float3 local1 = Float4x4.TransformPoint(worldPoint, ClipToLocal);
        if (!ContainsRoundedRect(new Float2(local1.X, local1.Y), ClipRect, CornerRadius))
            return false;
        if (HasRect2)
        {
            Float3 local2 = Float4x4.TransformPoint(worldPoint, ClipToLocal2);
            if (!ContainsRoundedRect(new Float2(local2.X, local2.Y), ClipRect2, CornerRadius2))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Tests a point already transformed into primary clip-local coordinates.
    /// </summary>
    internal bool ContainsLocalPoint(Float2 point)
    {
        if (!Enabled || !HasRect) return true;
        return ContainsRoundedRect(point, ClipRect, CornerRadius);
    }

    private static bool ContainsRoundedRect(Float2 point, in Float4 rect, float cornerRadius)
    {
        float minX = rect.X;
        float minY = rect.Y;
        float maxX = rect.Z;
        float maxY = rect.W;
        if (point.X < minX || point.X > maxX || point.Y < minY || point.Y > maxY)
            return false;

        float radius = MathF.Max(0f, cornerRadius);
        radius = MathF.Min(radius, MathF.Min(maxX - minX, maxY - minY) * 0.5f);
        if (radius <= 0f) return true;

        float dx = point.X < minX + radius ? point.X - (minX + radius)
            : point.X > maxX - radius ? point.X - (maxX - radius) : 0f;
        float dy = point.Y < minY + radius ? point.Y - (minY + radius)
            : point.Y > maxY - radius ? point.Y - (maxY - radius) : 0f;

        if (dx == 0f || dy == 0f) return true;
        return dx * dx + dy * dy <= radius * radius + 1e-5f;
    }
}
