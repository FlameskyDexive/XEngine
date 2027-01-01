// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Individual screen edges that a safe-area fitter should conform to.</summary>
[Flags]
public enum SafeAreaEdges
{
    None = 0,
    Left = 1 << 0,
    Right = 1 << 1,
    Top = 1 << 2,
    Bottom = 1 << 3,
    Horizontal = Left | Right,
    Vertical = Top | Bottom,
    All = Left | Right | Top | Bottom,
}

/// <summary>How a safe-area layout controller applies safe insets to a <see cref="RectTransform"/>.</summary>
public enum SafeAreaApplyMode
{
    /// <summary>
    /// Sets normalized <see cref="RectTransform.AnchorMin"/> and <see cref="RectTransform.AnchorMax"/>
    /// from the safe rectangle so layout is independent of canvas scale mode and preserves clean
    /// <see cref="RectTransform.SizeDelta"/> / <see cref="RectTransform.AnchoredPosition"/> offsets.
    /// </summary>
    Anchors = 0,

    /// <summary>
    /// Stretches anchors to (0,0)-(1,1) and subtracts scaled pixel insets via
    /// <see cref="RectTransform.SizeDelta"/> and <see cref="RectTransform.AnchoredPosition"/>.
    /// </summary>
    PixelOffsets = 1,
}

/// <summary>Configuration controlling how safe-area insets and display cutouts constrain a UI container.</summary>
public readonly record struct SafeAreaConformOptions(
    SafeAreaEdges Edges = SafeAreaEdges.All,
    SafeAreaApplyMode ApplyMode = SafeAreaApplyMode.Anchors,
    bool SymmetricX = false,
    bool SymmetricY = false,
    bool CutoutsOnly = false,
    Float4 ExtraPadding = default)
{
    public static SafeAreaConformOptions Default => new(SafeAreaEdges.All, SafeAreaApplyMode.Anchors);
}

/// <summary>
/// Insets that screen-space UI should avoid. Values are measured in physical framebuffer pixels
/// from the left, top, right, and bottom edges respectively.
/// </summary>
public readonly record struct WindowSafeAreaInsets(int Left, int Top, int Right, int Bottom)
{
    public static WindowSafeAreaInsets None => default;

    /// <summary>Resolves the usable rectangle in top-left origin framebuffer coordinates.</summary>
    public WindowSafeArea ToSafeArea(int framebufferWidth, int framebufferHeight)
    {
        int width = Math.Max(0, framebufferWidth);
        int height = Math.Max(0, framebufferHeight);
        int left = Math.Clamp(Left, 0, width);
        int top = Math.Clamp(Top, 0, height);
        int right = Math.Clamp(Right, 0, width - left);
        int bottom = Math.Clamp(Bottom, 0, height - top);
        return new WindowSafeArea(left, top, width - left - right, height - top - bottom);
    }

    /// <summary>
    /// Resolves the usable rectangle in bottom-left origin (+Y up) physical pixel coordinates,
    /// matching <see cref="Screen.SafeArea"/> and <see cref="RectTransform"/> space.
    /// </summary>
    public Rect ToBottomUpRect(int framebufferWidth, int framebufferHeight)
    {
        int width = Math.Max(0, framebufferWidth);
        int height = Math.Max(0, framebufferHeight);
        int left = Math.Clamp(Left, 0, width);
        int top = Math.Clamp(Top, 0, height);
        int right = Math.Clamp(Right, 0, width - left);
        int bottom = Math.Clamp(Bottom, 0, height - top);
        return new Rect(left, bottom, width - right, height - top);
    }

    /// <summary>Applies per-edge masks and optional horizontal/vertical symmetry to these insets.</summary>
    public WindowSafeAreaInsets ApplyOptions(in SafeAreaConformOptions options)
    {
        int left = Math.Max(0, Left);
        int right = Math.Max(0, Right);
        int top = Math.Max(0, Top);
        int bottom = Math.Max(0, Bottom);

        if (options.SymmetricX)
        {
            int maxX = Math.Max(left, right);
            left = maxX;
            right = maxX;
        }
        if (options.SymmetricY)
        {
            int maxY = Math.Max(top, bottom);
            top = maxY;
            bottom = maxY;
        }

        if ((options.Edges & SafeAreaEdges.Left) == 0) left = 0;
        if ((options.Edges & SafeAreaEdges.Right) == 0) right = 0;
        if ((options.Edges & SafeAreaEdges.Top) == 0) top = 0;
        if ((options.Edges & SafeAreaEdges.Bottom) == 0) bottom = 0;

        return new WindowSafeAreaInsets(left, top, right, bottom);
    }

    /// <summary>
    /// Converts a top-left origin OS cutout bounding box into bottom-left origin (+Y up) physical
    /// framebuffer pixel coordinates.
    /// </summary>
    public static Rect FromTopLeftCutoutRect(
        float topLeftX, float topLeftY, float width, float height,
        int framebufferWidth, int framebufferHeight)
    {
        float fbW = Math.Max(0, framebufferWidth);
        float fbH = Math.Max(0, framebufferHeight);
        float minX = Math.Clamp(topLeftX, 0f, fbW);
        float maxX = Math.Clamp(topLeftX + Math.Max(0f, width), minX, fbW);
        float maxY = Math.Clamp(fbH - topLeftY, 0f, fbH);
        float minY = Math.Clamp(fbH - (topLeftY + Math.Max(0f, height)), 0f, maxY);
        return new Rect(minX, minY, maxX, maxY);
    }

    /// <summary>
    /// Computes minimal edge insets that avoid every physical display cutout rectangle
    /// (in bottom-left origin +Y up framebuffer pixels) without reserving non-cutout gesture bars.
    /// </summary>
    public static WindowSafeAreaInsets FromCutouts(
        ReadOnlySpan<Rect> cutouts, int framebufferWidth, int framebufferHeight)
    {
        if (cutouts.Length == 0 || framebufferWidth <= 0 || framebufferHeight <= 0)
            return None;

        int left = 0;
        int top = 0;
        int right = 0;
        int bottom = 0;
        float fbW = framebufferWidth;
        float fbH = framebufferHeight;

        for (int i = 0; i < cutouts.Length; i++)
        {
            Rect c = cutouts[i];
            if (c.Size.X <= 0f || c.Size.Y <= 0f)
                continue;

            // Assign each cutout to the closest display edge so a top notch only pads Top and
            // a side punch-hole/Dynamic Island in landscape only pads that side edge.
            float distLeft = Math.Max(0f, c.Min.X);
            float distRight = Math.Max(0f, fbW - c.Max.X);
            float distBottom = Math.Max(0f, c.Min.Y);
            float distTop = Math.Max(0f, fbH - c.Max.Y);

            float minDist = MathF.Min(MathF.Min(distLeft, distRight), MathF.Min(distTop, distBottom));
            if (minDist == distTop)
                top = Math.Max(top, (int)MathF.Ceiling(fbH - c.Min.Y));
            else if (minDist == distBottom)
                bottom = Math.Max(bottom, (int)MathF.Ceiling(c.Max.Y));
            else if (minDist == distLeft)
                left = Math.Max(left, (int)MathF.Ceiling(c.Max.X));
            else
                right = Math.Max(right, (int)MathF.Ceiling(fbW - c.Min.X));
        }

        return new WindowSafeAreaInsets(
            Math.Clamp(left, 0, framebufferWidth),
            Math.Clamp(top, 0, framebufferHeight),
            Math.Clamp(right, 0, framebufferWidth),
            Math.Clamp(bottom, 0, framebufferHeight));
    }
}

/// <summary>A framebuffer-pixel rectangle (top-left origin) that remains visible and unobscured by system UI.</summary>
public readonly record struct WindowSafeArea(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}
