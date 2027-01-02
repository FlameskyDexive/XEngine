// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Editor.Theming;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Vector;

using Color = System.Drawing.Color;
using Color32 = XEngine.Vector.Color32;

namespace XEngine.Editor.GUI.Panels;

/// <summary>
/// Device simulator chrome for the Game view: the phone body behind the game image, its physical
/// cutout overlay (Dynamic Island, notch, punch-hole, triple-pill) in all four orientations, and
/// live safe-area guides derived from the exact <see cref="SimulatedDisplayMetrics"/> pushed into
/// <see cref="Screen.SafeArea"/> and <see cref="Screen.Cutouts"/>.
/// </summary>
public partial class GameViewPanel
{
    private static readonly Color32 BodyFill = Color32.FromArgb(255, 24, 24, 27);
    private static readonly Color32 BodyEdge = Color32.FromArgb(255, 63, 63, 70);
    private static readonly Color32 SafeAreaLine = Color32.FromArgb(215, 56, 189, 248);
    private static readonly Color32 UnsafeBandFill = Color32.FromArgb(46, 239, 68, 68);
    private static readonly Color32 CutoutGuideStroke = Color32.FromArgb(200, 245, 158, 11);
    private static readonly Color32 CameraLensFill = Color32.FromArgb(255, 12, 14, 20);
    private static readonly Color32 CameraLensRing = Color32.FromArgb(255, 42, 48, 64);

    /// <summary>The phone body behind the game image.</summary>
    private static void DrawDeviceBody(Paper paper, GameViewDevice device,
        float x, float y, float w, float h, float scale)
    {
        float bezel = device.Bezel * scale;
        float bodyRadius = device.CornerRadius * scale + bezel;

        paper.Box("gv_sim_body")
            .PositionType(PositionType.SelfDirected).Position(x, y).Size(w, h)
            .IsNotInteractable()
            .OnPostLayout((handle, rect) => paper.Draw(ref handle, (canvas, r) =>
            {
                float bx = (float)r.Min.X;
                float by = (float)r.Min.Y;
                float bw = (float)r.Size.X;
                float bh = (float)r.Size.Y;

                canvas.RoundedRectFilled(bx, by, bw, bh, bodyRadius, bodyRadius, bodyRadius, bodyRadius,
                    BodyFill);

                canvas.RoundedRect(bx + 0.5f, by + 0.5f, bw - 1f, bh - 1f,
                    bodyRadius, bodyRadius, bodyRadius, bodyRadius);
                canvas.SetStrokeColor(BodyEdge);
                canvas.SetStrokeWidth(1f);
                canvas.Stroke();
            }));
    }

    /// <summary>
    /// Draws the physical cutout silhouette (Dynamic Island, notch, punch-hole, triple-pill) ON TOP
    /// of the game texture using the exact normalized cutout rectangles pushed to <see cref="Screen.Cutouts"/>,
    /// plus optional unsafe-region shading and safe-area border when <paramref name="showSafeArea"/> is enabled.
    /// </summary>
    private static void DrawDeviceCutoutAndSafeArea(
        Paper paper,
        GameViewDevice device,
        SimulatedDisplayMetrics metrics,
        int rtW,
        int rtH,
        float x,
        float y,
        float w,
        float h,
        bool showSafeArea)
    {
        paper.Box("gv_sim_overlay")
            .PositionType(PositionType.SelfDirected).Position(x, y).Size(w, h)
            .IsNotInteractable()
            .OnPostLayout((handle, rect) => paper.Draw(ref handle, (canvas, r) =>
            {
                float rx = (float)r.Min.X;
                float ry = (float)r.Min.Y;
                float rw = (float)r.Size.X;
                float rh = (float)r.Size.Y;
                if (rw <= 2f || rh <= 2f) return;

                float pxToDispX = rw / MathF.Max(1f, rtW);
                float pxToDispY = rh / MathF.Max(1f, rtH);
                float insetL = metrics.Insets.Left * pxToDispX;
                float insetT = metrics.Insets.Top * pxToDispY;
                float insetR = metrics.Insets.Right * pxToDispX;
                float insetB = metrics.Insets.Bottom * pxToDispY;
                float devDisplayScale = MathF.Min(
                    rw / MathF.Max(1f, rw > rh ? device.Height : device.Width),
                    rh / MathF.Max(1f, rw > rh ? device.Width : device.Height));
                float screenRound = device.CornerRadius * devDisplayScale;

                // 1. Safe-area overlay: scissor the full rounded-glass silhouette onto each unsafe inset
                // band so the translucent shading conforms strictly inside the rounded display corners.
                if (showSafeArea)
                {
                    void FillUnsafeBand(float bx, float by, float bw, float bh)
                    {
                        if (bw <= 0.5f || bh <= 0.5f) return;
                        canvas.SaveState();
                        canvas.IntersectScissor(bx, by, bw, bh);
                        canvas.RoundedRectFilled(rx, ry, rw, rh, screenRound, screenRound, screenRound, screenRound, UnsafeBandFill);
                        canvas.RestoreState();
                    }

                    FillUnsafeBand(rx, ry, rw, insetT);
                    FillUnsafeBand(rx + insetL, ry + rh - insetB, rw - insetL - insetR, insetB);
                    FillUnsafeBand(rx, ry + insetT, insetL, rh - insetT);
                    FillUnsafeBand(rx + rw - insetR, ry + insetT, insetR, rh - insetT);

                    float sx = rx + insetL;
                    float sy = ry + insetT;
                    float sw = rw - insetL - insetR;
                    float sh = rh - insetT - insetB;
                    if (sw > 2f && sh > 2f)
                    {
                        canvas.Rect(sx + 0.5f, sy + 0.5f, sw - 1f, sh - 1f);
                        canvas.SetStrokeColor(SafeAreaLine);
                        canvas.SetStrokeWidth(1.5f);
                        canvas.Stroke();
                    }
                }

                // 2. Physical display cutout silhouette drawn directly on top of the game surface
                for (int i = 0; i < metrics.CutoutsTopLeftNormalized.Length; i++)
                {
                    Rect norm = metrics.CutoutsTopLeftNormalized[i];
                    float cx = rx + norm.Min.X * rw;
                    float cy = ry + norm.Min.Y * rh;
                    float cw = norm.Size.X * rw;
                    float ch = norm.Size.Y * rh;
                    if (cw < 2f || ch < 2f) continue;

                    float round = device.CutoutShape switch
                    {
                        GameViewCutoutShape.Notch => MathF.Min(cw, ch) * 0.30f,
                        _ => MathF.Min(cw, ch) * 0.5f,
                    };

                    canvas.RoundedRectFilled(cx, cy, cw, ch, round, round, round, round, BodyFill);

                    if (device.CutoutShape == GameViewCutoutShape.PunchHoleCenter)
                    {
                        float lens = MathF.Min(cw, ch) * 0.55f;
                        float lx = cx + (cw - lens) * 0.5f;
                        float ly = cy + (ch - lens) * 0.5f;
                        canvas.RoundedRectFilled(lx, ly, lens, lens, lens * 0.5f, lens * 0.5f, lens * 0.5f, lens * 0.5f, CameraLensFill);
                        canvas.RoundedRect(lx, ly, lens, lens, lens * 0.5f, lens * 0.5f, lens * 0.5f, lens * 0.5f);
                        canvas.SetStrokeColor(CameraLensRing);
                        canvas.SetStrokeWidth(1f);
                        canvas.Stroke();
                    }
                    else if (device.CutoutShape == GameViewCutoutShape.TriplePill)
                    {
                        bool horizontal = cw >= ch;
                        float hole = (horizontal ? ch : cw) * 0.52f;
                        for (int k = -1; k <= 1; k++)
                        {
                            float hx = horizontal ? cx + cw * (0.5f + k * 0.28f) - hole * 0.5f : cx + (cw - hole) * 0.5f;
                            float hy = horizontal ? cy + (ch - hole) * 0.5f : cy + ch * (0.5f + k * 0.28f) - hole * 0.5f;
                            canvas.RoundedRectFilled(hx, hy, hole, hole, hole * 0.5f, hole * 0.5f, hole * 0.5f, hole * 0.5f, CameraLensFill);
                        }
                    }

                    if (showSafeArea)
                    {
                        canvas.RoundedRect(cx, cy, cw, ch, round, round, round, round);
                        canvas.SetStrokeColor(CutoutGuideStroke);
                        canvas.SetStrokeWidth(1f);
                        canvas.Stroke();
                    }
                }
            }));
    }
}
