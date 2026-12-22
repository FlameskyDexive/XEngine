// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using XEngine.Scribe.Sdf;

namespace XEngine.Scribe.Bitmap;

// Result of rasterizing a single glyph directly into a pixel-grid-aligned analytical coverage bitmap.
internal struct CoverageGlyphResult
{
    public byte[] Rgba;     // width*height*4, R=G=B = analytical area coverage (0..255), A = 255
    public int Width;
    public int Height;

    // Integer pixel offsets from the snapped pen origin (X) and snapped baseline (Y, Y-down).
    public int OffsetX;
    public int OffsetY;

    // Matching bounds in font units (Y-up) for callers that use font-unit Region* coordinates.
    public double Rx0, Ry0, Rx1, Ry1;
}

// Analytical horizontal area-coverage × 8× vertical supersampled scanline rasterizer for crisp
// pixel-grid UI typography (<= 28 physical px). Reuses Scribe's exact cubic/quadratic/line
// scanline intersections and nonzero-winding rule so overlapping contours never carve seams and
// thin counters stay razor open without SDF bilinear collapse.
internal static class CoverageScanlineRasterizer
{
    private const int VerticalOversample = 8;
    private const double InvVerticalOversample = 1.0 / VerticalOversample;

    public static bool TryGenerate(FontFile font, int glyphIndex, float pixelSize, out CoverageGlyphResult result)
    {
        result = default;
        if (glyphIndex < 0 || pixelSize <= 0f)
            return false;

        Shape shape = SdfScanlineGenerator.BuildShape(font, glyphIndex);
        if (shape == null)
            return false;

        double s = font.ScaleForSize(pixelSize); // physical pixels per font unit
        if (s <= 0.0)
            return false;

        double bx0 = double.MaxValue, by0 = double.MaxValue, bx1 = -double.MaxValue, by1 = -double.MaxValue;
        shape.Bound(ref bx0, ref by0, ref bx1, ref by1);
        if (bx1 < bx0 || by1 < by0)
            return false;

        // Exact integer pixel bounds around ink with a 1px transparent guard border so bilinear
        // sampling at quad edges never bleeds into neighboring atlas entries.
        // Screen Y is Y-down relative to baseline (yFont = 0 -> yScreen = 0, so top is -by1 * s).
        int ix0 = (int)Math.Floor(bx0 * s) - 1;
        int ix1 = (int)Math.Ceiling(bx1 * s) + 1;
        int iyTop = (int)Math.Floor(-by1 * s) - 1;
        int iyBot = (int)Math.Ceiling(-by0 * s) + 1;

        int w = ix1 - ix0;
        int h = iyBot - iyTop;
        if (w <= 0 || h <= 0 || w > 4096 || h > 4096)
            return false;

        int ec = 0;
        foreach (var c in shape.Contours) ec += c.Edges.Count;
        var edges = new EdgeSegment[ec];
        var eMinY = new double[ec];
        var eMaxY = new double[ec];
        int ei = 0;
        foreach (var c in shape.Contours)
        {
            foreach (var ed in c.Edges)
            {
                edges[ei] = ed;
                double a = double.MaxValue, b = double.MaxValue, cc = -double.MaxValue, d = -double.MaxValue;
                ed.Bound(ref a, ref b, ref cc, ref d);
                eMinY[ei] = b;
                eMaxY[ei] = d;
                ++ei;
            }
        }

        byte[] rgba = new byte[w * h * 4];
        double[] rowCov = new double[w];
        double[] xs = new double[3];
        int[] dys = new int[3];
        var crossings = new List<(double pos, int dy)>(16);
        Comparison<(double pos, int dy)> byPos = (a, b) => a.pos.CompareTo(b.pos);

        for (int row = 0; row < h; ++row)
        {
            Array.Clear(rowCov, 0, w);
            bool rowTouched = false;

            for (int sub = 0; sub < VerticalOversample; ++sub)
            {
                double yScreen = iyTop + row + (sub + 0.5) * InvVerticalOversample;
                double yShape = -yScreen / s;

                crossings.Clear();
                for (int e = 0; e < ec; ++e)
                {
                    if (yShape < eMinY[e] || yShape > eMaxY[e]) continue;
                    int n = edges[e].ScanlineIntersections(xs, dys, yShape);
                    for (int k = 0; k < n; ++k)
                        crossings.Add((xs[k] * s - ix0, dys[k]));
                }

                if (crossings.Count == 0)
                    continue;

                crossings.Sort(byPos);

                // Nonzero-winding analytical span integration across horizontal pixels.
                int wnd = 0;
                double spanStart = 0.0;
                for (int i = 0; i < crossings.Count; ++i)
                {
                    var cr = crossings[i];
                    int before = wnd;
                    wnd += cr.dy;
                    if (before == 0 && wnd != 0)
                    {
                        spanStart = cr.pos;
                    }
                    else if (before != 0 && wnd == 0)
                    {
                        double spanEnd = cr.pos;
                        if (spanEnd <= spanStart) continue;

                        int c0 = Math.Max(0, (int)Math.Floor(spanStart));
                        int c1 = Math.Min(w - 1, (int)Math.Floor(spanEnd));
                        for (int col = c0; col <= c1; ++col)
                        {
                            double left = spanStart > col ? spanStart : col;
                            double right = spanEnd < (col + 1) ? spanEnd : (col + 1);
                            if (right > left)
                            {
                                rowCov[col] += (right - left);
                                rowTouched = true;
                            }
                        }
                    }
                }
            }

            int rowOffset = row * w * 4;
            if (!rowTouched)
            {
                // Transparent row: RGB = 0, A = 255 (matches SDF atlas alpha convention).
                for (int col = 0; col < w; ++col)
                    rgba[rowOffset + col * 4 + 3] = 255;
                continue;
            }

            for (int col = 0; col < w; ++col)
            {
                double cov = rowCov[col] * InvVerticalOversample;
                byte b = ToByte(cov);
                int o = rowOffset + col * 4;
                rgba[o + 0] = b;
                rgba[o + 1] = b;
                rgba[o + 2] = b;
                rgba[o + 3] = 255;
            }
        }

        result = new CoverageGlyphResult
        {
            Rgba = rgba,
            Width = w,
            Height = h,
            OffsetX = ix0,
            OffsetY = iyTop,
            Rx0 = ix0 / s,
            Rx1 = ix1 / s,
            Ry1 = -iyTop / s,
            Ry0 = -iyBot / s,
        };
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte ToByte(double v)
    {
        if (v <= 0.0) return 0;
        if (v >= 1.0) return 255;
        int i = (int)(v * 255.0 + 0.5);
        return i < 0 ? (byte)0 : (i > 255 ? (byte)255 : (byte)i);
    }
}
