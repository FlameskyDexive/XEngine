// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Vector;

namespace XEngine.Runtime.UI;

/// <summary>
/// Constrains a <see cref="RectTransform"/> to the current display safe area or physical cutout
/// region. Supports both resolution-independent normalized anchors (<see cref="SafeAreaApplyMode.Anchors"/>,
/// recommended) and direct scaled pixel offsets (<see cref="SafeAreaApplyMode.PixelOffsets"/>),
/// per-edge selection, symmetric landscape padding, cutout-only avoidance, and nested non-fullscreen
/// parent projection in +Y up coordinates.
/// </summary>
public static class SafeAreaLayout
{
    private const float LayoutEpsilon = 1e-5f;

    /// <summary>Test hook. When set, fitters use these insets instead of <see cref="Screen.SafeAreaInsets"/>.</summary>
    public static WindowSafeAreaInsets? InsetsOverride { get; set; }

    public static WindowSafeAreaInsets ResolveInsets()
        => InsetsOverride ?? Screen.SafeAreaInsets;

    /// <summary>
    /// Resolves effective physical-pixel insets for <paramref name="options"/> against a screen of
    /// size <paramref name="screenSize"/>, honoring <see cref="SafeAreaConformOptions.CutoutsOnly"/>,
    /// symmetry, and per-edge masks.
    /// </summary>
    public static WindowSafeAreaInsets ResolveEffectiveInsets(
        in SafeAreaConformOptions options,
        Float2 screenSize)
    {
        int screenW = Math.Max(1, (int)MathF.Round(screenSize.X));
        int screenH = Math.Max(1, (int)MathF.Round(screenSize.Y));

        WindowSafeAreaInsets raw = options.CutoutsOnly && InsetsOverride == null
            ? WindowSafeAreaInsets.FromCutouts(Screen.CutoutsSpan, screenW, screenH)
            : ResolveInsets();

        return raw.ApplyOptions(options);
    }

    /// <summary>
    /// Legacy pixel-offset safe-area application: stretches anchors to (0,0)-(1,1) and subtracts
    /// scaled physical insets via <see cref="RectTransform.SizeDelta"/> and
    /// <see cref="RectTransform.AnchoredPosition"/>.
    /// </summary>
    public static void Apply(RectTransform rectTransform, WindowSafeAreaInsets insets, float scaleFactor,
        bool conformX, bool conformY)
    {
        float scale = Maths.Max(scaleFactor, 0.001f);
        float left = conformX ? insets.Left / scale : 0f;
        float right = conformX ? insets.Right / scale : 0f;
        float top = conformY ? insets.Top / scale : 0f;
        float bottom = conformY ? insets.Bottom / scale : 0f;

        ApplyPixelOffsets(rectTransform, left, top, right, bottom);
    }

    /// <summary>
    /// Applies safe-area layout for a <see cref="RectTransform"/> under <paramref name="canvas"/>
    /// using full <see cref="SafeAreaConformOptions"/>. Projects <see cref="Screen.SafeArea"/> into
    /// <paramref name="parentRect"/> so nested sub-panels (such as top bars or bottom action bars)
    /// only avoid the edges they actually overlap.
    /// </summary>
    public static void Apply(
        RectTransform rectTransform,
        GameCanvas? canvas,
        in Rect parentRect,
        in SafeAreaConformOptions options)
    {
        ArgumentNullException.ThrowIfNull(rectTransform);

        float scale = canvas != null ? Maths.Max(canvas.ScaleFactor, 0.001f) : 1f;
        Float2 screenSize = ResolveCanvasScreenSize(canvas, parentRect, scale);
        WindowSafeAreaInsets effective = ResolveEffectiveInsets(options, screenSize);

        if (options.ApplyMode == SafeAreaApplyMode.PixelOffsets)
        {
            float left = effective.Left / scale + options.ExtraPadding.X;
            float bottom = effective.Bottom / scale + options.ExtraPadding.Y;
            float right = effective.Right / scale + options.ExtraPadding.Z;
            float top = effective.Top / scale + options.ExtraPadding.W;
            ApplyPixelOffsets(rectTransform, left, top, right, bottom);
            return;
        }

        int screenW = Math.Max(1, (int)MathF.Round(screenSize.X));
        int screenH = Math.Max(1, (int)MathF.Round(screenSize.Y));
        Rect safeRectPx = effective.ToBottomUpRect(screenW, screenH);
        Rect parentScreenRectPx = new(
            parentRect.Min.X * scale,
            parentRect.Min.Y * scale,
            parentRect.Max.X * scale,
            parentRect.Max.Y * scale);

        ApplyNormalized(rectTransform, safeRectPx, screenSize, parentScreenRectPx, options.ExtraPadding);
    }

    /// <summary>
    /// Maps a bottom-left origin (+Y up) physical-pixel <paramref name="safeArea"/> onto normalized
    /// <see cref="RectTransform.AnchorMin"/> and <see cref="RectTransform.AnchorMax"/> within
    /// <paramref name="parentScreenRect"/>. Idempotent: leaves layout state untouched when values
    /// already match within floating-point epsilon.
    /// </summary>
    public static void ApplyNormalized(
        RectTransform rectTransform,
        Rect safeArea,
        Float2 screenSize,
        Rect parentScreenRect,
        Float4 extraPadding = default)
    {
        ArgumentNullException.ThrowIfNull(rectTransform);

        float screenW = Maths.Max(screenSize.X, 1f);
        float screenH = Maths.Max(screenSize.Y, 1f);

        float parentMinX = parentScreenRect.Size.X > 0.001f ? parentScreenRect.Min.X : 0f;
        float parentMinY = parentScreenRect.Size.Y > 0.001f ? parentScreenRect.Min.Y : 0f;
        float parentMaxX = parentScreenRect.Size.X > 0.001f ? parentScreenRect.Max.X : screenW;
        float parentMaxY = parentScreenRect.Size.Y > 0.001f ? parentScreenRect.Max.Y : screenH;
        float parentW = Maths.Max(parentMaxX - parentMinX, 1f);
        float parentH = Maths.Max(parentMaxY - parentMinY, 1f);

        // Intersect the display safe rectangle with this element's parent rectangle in screen
        // pixels so a bottom-docked panel is never pushed down by a top notch, and a top bar is
        // never pushed up by a bottom home indicator.
        float clampedMinX = Math.Clamp(Math.Max(parentMinX, safeArea.Min.X), parentMinX, parentMaxX);
        float clampedMaxX = Math.Clamp(Math.Min(parentMaxX, safeArea.Max.X), clampedMinX, parentMaxX);
        float clampedMinY = Math.Clamp(Math.Max(parentMinY, safeArea.Min.Y), parentMinY, parentMaxY);
        float clampedMaxY = Math.Clamp(Math.Min(parentMaxY, safeArea.Max.Y), clampedMinY, parentMaxY);

        Float2 anchorMin = new(
            Math.Clamp((clampedMinX - parentMinX) / parentW, 0f, 1f),
            Math.Clamp((clampedMinY - parentMinY) / parentH, 0f, 1f));
        Float2 anchorMax = new(
            Math.Clamp((clampedMaxX - parentMinX) / parentW, anchorMin.X, 1f),
            Math.Clamp((clampedMaxY - parentMinY) / parentH, anchorMin.Y, 1f));

        float padLeft = extraPadding.X;
        float padBottom = extraPadding.Y;
        float padRight = extraPadding.Z;
        float padTop = extraPadding.W;

        Float2 targetSizeDelta = new(-padLeft - padRight, -padBottom - padTop);
        Float2 pivot = rectTransform.Pivot;
        Float2 targetAnchoredPos = new(
            padLeft * (1f - pivot.X) - pivot.X * padRight,
            padBottom * (1f - pivot.Y) - pivot.Y * padTop);

        AssignIfChanged(rectTransform, anchorMin, anchorMax, targetSizeDelta, targetAnchoredPos);
    }

    private static void ApplyPixelOffsets(RectTransform rectTransform, float left, float top, float right, float bottom)
    {
        Float2 pivot = rectTransform.Pivot;
        Float2 sizeDelta = new(-left - right, -bottom - top);
        Float2 anchoredPos = new(
            left * (1f - pivot.X) - pivot.X * right,
            bottom * (1f - pivot.Y) - pivot.Y * top);

        AssignIfChanged(rectTransform, Float2.Zero, Float2.One, sizeDelta, anchoredPos);
    }

    private static void AssignIfChanged(
        RectTransform rt,
        Float2 anchorMin,
        Float2 anchorMax,
        Float2 sizeDelta,
        Float2 anchoredPos)
    {
        if (!ApproxEqual(rt.AnchorMin, anchorMin)) rt.AnchorMin = anchorMin;
        if (!ApproxEqual(rt.AnchorMax, anchorMax)) rt.AnchorMax = anchorMax;
        if (!ApproxEqual(rt.SizeDelta, sizeDelta)) rt.SizeDelta = sizeDelta;
        if (!ApproxEqual(rt.AnchoredPosition, anchoredPos)) rt.AnchoredPosition = anchoredPos;
    }

    private static bool ApproxEqual(Float2 a, Float2 b) =>
        MathF.Abs(a.X - b.X) <= LayoutEpsilon && MathF.Abs(a.Y - b.Y) <= LayoutEpsilon;

    private static Float2 ResolveCanvasScreenSize(GameCanvas? canvas, in Rect parentRect, float scale)
    {
        if (canvas != null && !canvas.UseWorldSpace)
        {
            Rect root = canvas.RootRect;
            if (root.Size.X > 0.001f && root.Size.Y > 0.001f)
                return new Float2(root.Size.X * scale, root.Size.Y * scale);
        }
        if (Screen.IsSimulatedDisplay)
            return new Float2(Screen.Width, Screen.Height);
        if (GameCanvas.ScreenSizeOverride is { } ov && ov.X > 0f && ov.Y > 0f)
            return ov;
        if (parentRect.Size.X > 0.001f && parentRect.Size.Y > 0.001f)
            return new Float2(parentRect.Size.X * scale, parentRect.Size.Y * scale);
        return new Float2(Screen.Width, Screen.Height);
    }
}
