// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Editor.GUI.Panels;

/// <summary>Physical cutout silhouette simulated on the device screen edge.</summary>
internal enum GameViewCutoutShape
{
    None = 0,
    DynamicIsland = 1,
    Notch = 2,
    PunchHoleCenter = 3,
    TriplePill = 4,
}

/// <summary>
/// Computed runtime &amp; overlay metrics for one simulated device at a concrete RenderTexture size
/// and orientation. Shared as the single source of truth by <see cref="Screen.SetSimulatedDisplay"/>
/// and the Game View simulator overlay so visual guides always match XGUI layout to the pixel.
/// </summary>
internal readonly record struct SimulatedDisplayMetrics(
    WindowSafeAreaInsets Insets,
    Rect[] CutoutsBottomUp,
    Rect[] CutoutsTopLeftNormalized,
    float Dpi);

/// <summary>
/// A phone or tablet the Game view can frame the game image in. All measurements are in the device's
/// own portrait pixels, so the whole body scales as one unit when it is fitted into the panel.
/// </summary>
/// <param name="Name">Label shown in the device picker.</param>
/// <param name="Width">Screen width in portrait orientation.</param>
/// <param name="Height">Screen height in portrait orientation.</param>
/// <param name="Bezel">Body border thickness around the screen.</param>
/// <param name="CornerRadius">Screen corner rounding.</param>
/// <param name="NotchWidth">Width of the top cutout, or 0 for a device without one.</param>
/// <param name="NotchHeight">Height of the top safe-area inset / status bar / cutout band.</param>
/// <param name="HomeIndicator">Height of the bottom gesture area in portrait, or 0 for a home-button device.</param>
/// <param name="CutoutShape">Physical silhouette of the camera cutout.</param>
/// <param name="CutoutOffsetFromTop">Gap between the top screen edge and the cutout body (e.g. Dynamic Island / punch-hole).</param>
/// <param name="CutoutBodyHeight">Physical height of the cutout silhouette (may be smaller than safe-area top band).</param>
/// <param name="LandscapeBottomInset">Bottom gesture-bar safe inset in landscape orientation.</param>
/// <param name="Dpi">Physical screen pixel density (DPI).</param>
internal sealed record GameViewDevice(
    string Name,
    int Width,
    int Height,
    float Bezel,
    float CornerRadius,
    float NotchWidth,
    float NotchHeight,
    float HomeIndicator,
    GameViewCutoutShape CutoutShape = GameViewCutoutShape.None,
    float CutoutOffsetFromTop = 0f,
    float CutoutBodyHeight = 0f,
    float LandscapeBottomInset = 0f,
    float LandscapeOppositeInset = 0f,
    float Dpi = 420f)
{
    /// <summary>Longest render-target edge. Device-native resolutions get downsampled to stay cheap.</summary>
    private const int MaxRenderEdge = 1600;

    /// <summary>Screen size including the body border, in device pixels.</summary>
    public Float2 BodySize(bool landscape) => landscape
        ? new Float2(Height + Bezel * 2f, Width + Bezel * 2f)
        : new Float2(Width + Bezel * 2f, Height + Bezel * 2f);

    /// <summary>
    /// Render-target size for this device. The aspect ratio is exact (that is what gameplay layout
    /// depends on) but the resolution is capped, since a 1179x2556 target costs the editor a lot for
    /// pixels that get scaled down into a small panel anyway.
    /// </summary>
    public (int width, int height) RenderSize(bool landscape)
    {
        int w = landscape ? Height : Width;
        int h = landscape ? Width : Height;

        int longest = Math.Max(w, h);
        if (longest > MaxRenderEdge)
        {
            float k = MaxRenderEdge / (float)longest;
            w = Math.Max(1, (int)MathF.Round(w * k));
            h = Math.Max(1, (int)MathF.Round(h * k));
        }
        return (w, h);
    }

    public static bool IsLandscape(ScreenOrientation orientation) =>
        orientation is ScreenOrientation.LandscapeLeft or ScreenOrientation.LandscapeRight;

    /// <summary>
    /// Computes physical safe-area insets and cutout rectangles scaled into
    /// (<paramref name="renderWidth"/>, <paramref name="renderHeight"/>) for
    /// <paramref name="orientation"/>.
    /// </summary>
    public SimulatedDisplayMetrics ComputeSafeAreaMetrics(
        ScreenOrientation orientation,
        int renderWidth,
        int renderHeight)
    {
        int rw = Math.Max(1, renderWidth);
        int rh = Math.Max(1, renderHeight);
        bool landscape = IsLandscape(orientation);

        float devW = landscape ? Height : Width;
        float devH = landscape ? Width : Height;
        float scaleX = rw / MathF.Max(1f, devW);
        float scaleY = rh / MathF.Max(1f, devH);

        float topInsetDev = MathF.Max(0f, NotchHeight);
        float bottomInsetDev = landscape
            ? MathF.Max(0f, LandscapeBottomInset > 0f ? LandscapeBottomInset : HomeIndicator * 0.55f)
            : MathF.Max(0f, HomeIndicator);
        float oppositeInsetDev = MathF.Max(0f, LandscapeOppositeInset);

        int insetLeft = 0;
        int insetTop = 0;
        int insetRight = 0;
        int insetBottom = 0;

        switch (orientation)
        {
            case ScreenOrientation.LandscapeLeft:
                // Top camera edge rotates onto the left edge; home indicator sits at the bottom.
                // Rounded-corner devices (e.g. iOS UIKit) also reserve an opposite-side safe inset.
                insetLeft = (int)MathF.Round(topInsetDev * scaleX);
                insetRight = (int)MathF.Round(oppositeInsetDev * scaleX);
                insetBottom = (int)MathF.Round(bottomInsetDev * scaleY);
                break;

            case ScreenOrientation.LandscapeRight:
                // Top camera edge rotates onto the right edge; home indicator sits at the bottom.
                insetRight = (int)MathF.Round(topInsetDev * scaleX);
                insetLeft = (int)MathF.Round(oppositeInsetDev * scaleX);
                insetBottom = (int)MathF.Round(bottomInsetDev * scaleY);
                break;

            case ScreenOrientation.PortraitUpsideDown:
                // Top camera edge rotates to the bottom edge.
                insetBottom = (int)MathF.Round(topInsetDev * scaleY);
                insetTop = (int)MathF.Round(bottomInsetDev * scaleY);
                break;

            default: // Portrait
                insetTop = (int)MathF.Round(topInsetDev * scaleY);
                insetBottom = (int)MathF.Round(bottomInsetDev * scaleY);
                break;
        }

        // Compute normalized top-left cutout rect + bottom-up pixel cutout rect
        Rect[] cutoutsBottomUp = Array.Empty<Rect>();
        Rect[] cutoutsTopLeftNorm = Array.Empty<Rect>();

        if (CutoutShape != GameViewCutoutShape.None && NotchWidth > 0f && NotchHeight > 0f)
        {
            float cW = NotchWidth;
            float cH = CutoutBodyHeight > 0f ? CutoutBodyHeight : NotchHeight * 0.65f;
            float cGap = MathF.Max(0f, CutoutOffsetFromTop);

            float tlX, tlY, tlW, tlH;
            switch (orientation)
            {
                case ScreenOrientation.LandscapeLeft:
                    tlX = cGap;
                    tlY = (devH - cW) * 0.5f;
                    tlW = cH;
                    tlH = cW;
                    break;

                case ScreenOrientation.LandscapeRight:
                    tlX = devW - cGap - cH;
                    tlY = (devH - cW) * 0.5f;
                    tlW = cH;
                    tlH = cW;
                    break;

                case ScreenOrientation.PortraitUpsideDown:
                    tlX = (devW - cW) * 0.5f;
                    tlY = devH - cGap - cH;
                    tlW = cW;
                    tlH = cH;
                    break;

                default: // Portrait
                    tlX = (devW - cW) * 0.5f;
                    tlY = cGap;
                    tlW = cW;
                    tlH = cH;
                    break;
            }

            Rect bottomUp = WindowSafeAreaInsets.FromTopLeftCutoutRect(
                tlX * scaleX, tlY * scaleY, tlW * scaleX, tlH * scaleY, rw, rh);
            Rect normTopLeft = new(
                Math.Clamp(tlX / devW, 0f, 1f),
                Math.Clamp(tlY / devH, 0f, 1f),
                Math.Clamp((tlX + tlW) / devW, 0f, 1f),
                Math.Clamp((tlY + tlH) / devH, 0f, 1f));

            cutoutsBottomUp = new[] { bottomUp };
            cutoutsTopLeftNorm = new[] { normTopLeft };
        }

        return new SimulatedDisplayMetrics(
            new WindowSafeAreaInsets(insetLeft, insetTop, insetRight, insetBottom),
            cutoutsBottomUp,
            cutoutsTopLeftNorm,
            Dpi);
    }
}

/// <summary>The device presets offered by the Game view's simulator mode.</summary>
internal static class GameViewDevices
{
    public static readonly GameViewDevice[] All =
    {
        new("iPhone 15 Pro (1179x2556)", 1179, 2556, 42f, 160f, 372f, 177f, 102f,
            GameViewCutoutShape.DynamicIsland, CutoutOffsetFromTop: 33f, CutoutBodyHeight: 108f, LandscapeBottomInset: 63f, LandscapeOppositeInset: 177f, Dpi: 460f),
        new("iPhone SE (750x1334)", 750, 1334, 70f, 24f, 0f, 40f, 0f,
            GameViewCutoutShape.None, CutoutOffsetFromTop: 0f, CutoutBodyHeight: 0f, LandscapeBottomInset: 0f, LandscapeOppositeInset: 0f, Dpi: 326f),
        new("Pixel 8 (1080x2400)", 1080, 2400, 34f, 120f, 68f, 118f, 48f,
            GameViewCutoutShape.PunchHoleCenter, CutoutOffsetFromTop: 26f, CutoutBodyHeight: 68f, LandscapeBottomInset: 36f, LandscapeOppositeInset: 0f, Dpi: 428f),
        new("Galaxy S23 (1080x2340)", 1080, 2340, 30f, 110f, 60f, 104f, 44f,
            GameViewCutoutShape.PunchHoleCenter, CutoutOffsetFromTop: 22f, CutoutBodyHeight: 60f, LandscapeBottomInset: 34f, LandscapeOppositeInset: 0f, Dpi: 425f),
        new("iPad Pro 11\" (1668x2388)", 1668, 2388, 96f, 90f, 0f, 48f, 60f,
            GameViewCutoutShape.None, CutoutOffsetFromTop: 0f, CutoutBodyHeight: 0f, LandscapeBottomInset: 60f, LandscapeOppositeInset: 0f, Dpi: 264f),
        new("iPad mini (1488x2266)", 1488, 2266, 84f, 80f, 0f, 48f, 60f,
            GameViewCutoutShape.None, CutoutOffsetFromTop: 0f, CutoutBodyHeight: 0f, LandscapeBottomInset: 60f, LandscapeOppositeInset: 0f, Dpi: 326f),
        new("iPhone 14 (1170x2532)", 1170, 2532, 42f, 148f, 480f, 141f, 102f,
            GameViewCutoutShape.Notch, CutoutOffsetFromTop: 0f, CutoutBodyHeight: 96f, LandscapeBottomInset: 63f, LandscapeOppositeInset: 141f, Dpi: 460f),
        new("Mate 60 Pro (1260x2720)", 1260, 2720, 34f, 128f, 260f, 128f, 56f,
            GameViewCutoutShape.TriplePill, CutoutOffsetFromTop: 26f, CutoutBodyHeight: 66f, LandscapeBottomInset: 42f, LandscapeOppositeInset: 0f, Dpi: 440f),
    };
}
