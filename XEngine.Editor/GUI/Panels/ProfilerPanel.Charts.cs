// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.CompilerServices;
using XEngine.Editor.Theming;
using XEngine.PaperUI;
using XEngine.Quill;
using XEngine.Runtime.Profiling;
using XEngine.Scribe;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

public sealed partial class ProfilerPanel
{
    private int ActiveModuleCount()
    {
        int n = 0;
        if ((_visibleModules & ModuleFlags.Cpu) != 0) n++;
        if ((_visibleModules & ModuleFlags.Gpu) != 0) n++;
        if ((_visibleModules & ModuleFlags.Rendering) != 0) n++;
        if ((_visibleModules & ModuleFlags.Memory) != 0) n++;
        if ((_visibleModules & ModuleFlags.Subsystems) != 0) n++;
        return Math.Max(1, n);
    }

    private float ChartRowsHeight() => ChartH * ActiveModuleCount() + 6f;

    private void DrawCharts(Paper paper, FontFile font, float width)
    {
        _ = font;
        _drawChartWidth = width;
        paper.Box("prof_charts").Width(width).Height(ChartRowsHeight())
            .BackgroundColor(EditorTheme.Neutral100)
            .Rounded(6)
            .OnClick(0, (_, e) => SelectFrameAtX((float)e.RelativePosition.X, width))
            .OnDragging(e => SelectFrameAtX((float)e.RelativePosition.X, width))
            .OnPostLayout((handle, layoutRect) =>
            {
                _ = layoutRect;
                if (!Program.ProfilerPaintIncremental)
                {
                    paper.Draw(ref handle, _drawChartsAction);
                    return;
                }
                uint style = unchecked((uint)HashCode.Combine(
                    EditorTheme.Ink500.ToArgb(), EditorTheme.InkDim.ToArgb(),
                    EditorTheme.BorderSoft.ToArgb(), EditorTheme.FontSize, EditorTheme.FontSizeSmall,
                    RuntimeHelpers.GetHashCode(EditorTheme.DefaultFont), (int)_visibleModules));
                uint content = 0;
                if (_historyCount > 0 && TryGetSample(0, out FrameSample newest, out _))
                {
                    content = (uint)BitConverter.SingleToInt32Bits(newest.FrameMs)
                        ^ (uint)BitConverter.SingleToInt32Bits(newest.GpuFrameMs)
                        ^ (uint)newest.Batches
                        ^ (uint)BitConverter.SingleToInt32Bits(newest.HeapMb)
                        ^ (uint)newest.GcAllocBytes;
                }
                ulong version = ((ulong)style << 32) | ((uint)_historyCount ^ content
                    ^ (uint)BitConverter.SingleToInt32Bits(_drawChartWidth));
                ulong detail = ((ulong)(uint)_historyHead << 32) | (uint)(_selectedOffset + 1);
                paper.DrawVersioned(ref handle, "profiler.charts", version, detail,
                    s_chartPaintSource, EditorTheme.DefaultFont, _drawChartsAction);
            });
    }

    private void DrawChartsDeferred(Canvas canvas, Rect r)
        => DrawChartsContent(canvas, r, _drawChartWidth);

    private void SelectFrameAtX(float relX, float width)
    {
        if (_historyCount == 0) return;
        float plotX = ChartLabelW;
        float plotW = width - ChartLabelW - 6f;
        if (relX < plotX) return;
        float t = Math.Clamp((relX - plotX) / MathF.Max(1f, plotW), 0f, 1f);
        int offsetFromNewest = (int)MathF.Round((1f - t) * (_historyCount - 1));
        _selectedOffset = Math.Clamp(offsetFromNewest, 0, _historyCount - 1);
    }

    private void DrawChartsContent(Canvas canvas, Rect r, float width)
    {
        float left = (float)r.Min.X;
        float top = (float)r.Min.Y;
        float plotX = left + ChartLabelW;
        float plotW = MathF.Max(40f, width - ChartLabelW - 8f);

        int row = 0;
        FrameSample cur = default;
        bool hasSample = _historyCount > 0 && TryGetSample(_selectedOffset >= 0 ? _selectedOffset : 0, out cur, out _);

        if ((_visibleModules & ModuleFlags.Cpu) != 0)
        {
            float y = top + row * ChartH;
            DrawCpuStackedStrip(canvas, plotX, y + 3f, plotW, ChartH - 6f);
            string val = hasSample ? $"{cur.FrameMs:0.0} ms" : "frame ms";
            DrawChartLabel(canvas, left + 8f, y + 8f, "CPU Usage", val, new Color32(96, 165, 250, 255));
            if (row > 0) canvas.RectFilled(left, y, width, 1f, EditorTheme.BorderSoft);
            row++;
        }

        if ((_visibleModules & ModuleFlags.Gpu) != 0)
        {
            float y = top + row * ChartH;
            DrawGpuStrip(canvas, plotX, y + 3f, plotW, ChartH - 6f);
            string val = hasSample && cur.GpuFrameMs >= 0f ? $"{cur.GpuFrameMs:0.00} ms" : "GPU ms";
            DrawChartLabel(canvas, left + 8f, y + 8f, "GPU Usage", val, new Color32(34, 197, 94, 255));
            if (row > 0) canvas.RectFilled(left, y, width, 1f, EditorTheme.BorderSoft);
            row++;
        }

        if ((_visibleModules & ModuleFlags.Rendering) != 0)
        {
            float y = top + row * ChartH;
            DrawRenderingStrip(canvas, plotX, y + 3f, plotW, ChartH - 6f);
            string val = hasSample ? $"{cur.Draws}d / {cur.Batches}b" : "draws/batches";
            DrawChartLabel(canvas, left + 8f, y + 8f, "Rendering", val, new Color32(251, 146, 60, 255));
            if (row > 0) canvas.RectFilled(left, y, width, 1f, EditorTheme.BorderSoft);
            row++;
        }

        if ((_visibleModules & ModuleFlags.Memory) != 0)
        {
            float y = top + row * ChartH;
            DrawMemoryStrip(canvas, plotX, y + 3f, plotW, ChartH - 6f);
            string val = hasSample ? $"{cur.HeapMb:0.0} MB | {cur.GcAllocBytes / 1024f:0.0} KB" : "heap / alloc";
            DrawChartLabel(canvas, left + 8f, y + 8f, "Memory", val, new Color32(239, 68, 68, 255));
            if (row > 0) canvas.RectFilled(left, y, width, 1f, EditorTheme.BorderSoft);
            row++;
        }

        if ((_visibleModules & ModuleFlags.Subsystems) != 0)
        {
            float y = top + row * ChartH;
            DrawSubsystemsStrip(canvas, plotX, y + 3f, plotW, ChartH - 6f);
            string val = hasSample ? $"3D:{cur.Bodies3D} 2D:{cur.Bodies2D} UI:{cur.UiDraws}" : "phys / ui";
            DrawChartLabel(canvas, left + 8f, y + 8f, "Physics/UI", val, new Color32(6, 182, 212, 255));
            if (row > 0) canvas.RectFilled(left, y, width, 1f, EditorTheme.BorderSoft);
            row++;
        }

        // Left rail separator
        canvas.RectFilled(plotX - 4f, top + 2f, 1f, ChartRowsHeight() - 4f, EditorTheme.BorderSoft);

        // Selected-frame vertical cursor across all active modules
        if (_selectedOffset >= 0 && _historyCount > 1)
        {
            float t = 1f - _selectedOffset / (float)(_historyCount - 1);
            float x = plotX + t * plotW;
            canvas.RectFilled(x, top + 2f, 1.5f, ChartRowsHeight() - 4f, Color.FromArgb(235, 255, 255, 255));
        }
    }

    private void DrawCpuStackedStrip(Canvas canvas, float x, float y, float w, float h)
    {
        if (_historyCount == 0) return;
        // Use a resilient ceiling so a single cold-start hitch does not flatten the entire chart.
        float max = 33.4f;
        int highCount = 0;
        for (int i = 0; i < _historyCount; i++)
        {
            if (TryGetSample(i, out FrameSample s, out _) && s.FrameMs > 33.4f)
                highCount++;
        }
        float softCap = highCount > _historyCount / 4 ? 120f : 50f;
        for (int i = 0; i < _historyCount; i++)
        {
            if (TryGetSample(i, out FrameSample s, out _))
                max = MathF.Max(max, MathF.Min(s.FrameMs, softCap));
        }

        float barW = w / _historyCount;
        float drawW = MathF.Max(1f, barW - 0.5f);
        float innerH = h - 4f;

        Color32 cRender = FromRgba32(ProfilerCategory.Render.ColorRgba, 215);
        Color32 cScripts = FromRgba32(ProfilerCategory.Scripts.ColorRgba, 215);
        Color32 cPhysics = FromRgba32(ProfilerCategory.Physics.ColorRgba, 215);
        Color32 cAnim = FromRgba32(ProfilerCategory.Animation.ColorRgba, 215);
        Color32 cAudio = FromRgba32(ProfilerCategory.Audio.ColorRgba, 215);
        Color32 cGui = FromRgba32(ProfilerCategory.Gui.ColorRgba, 215);
        Color32 cEditor = FromRgba32(ProfilerCategory.Editor.ColorRgba, 215);
        Color32 cOther = new(120, 134, 156, 155);

        for (int i = 0; i < _historyCount; i++)
        {
            if (!TryGetSample(i, out FrameSample s, out _)) continue;
            float bx = x + w - (i + 1) * barW;
            float clampedMs = MathF.Min(s.FrameMs, max);
            float totalH = MathF.Max(1f, (clampedMs / max) * innerH);
            float baseY = y + h;

            // Background total bar (captures uninstrumented/vsync/wait remainder)
            canvas.RectFilled(bx, baseY - totalH, drawW, totalH, cOther);

            float sumCat = s.CatRenderMs + s.CatScriptsMs + s.CatPhysicsMs + s.CatAnimMs
                + s.CatAudioMs + s.CatGuiMs + s.CatLoadingMs + s.CatEditorMs + s.CatOtherMs;
            float scale = sumCat > clampedMs && sumCat > 0.001f ? (clampedMs / sumCat) : 1f;
            float cursorY = baseY;

            cursorY = DrawStackSegment(canvas, bx, drawW, cursorY, (s.CatRenderMs * scale / max) * innerH, cRender);
            cursorY = DrawStackSegment(canvas, bx, drawW, cursorY, (s.CatScriptsMs * scale / max) * innerH, cScripts);
            cursorY = DrawStackSegment(canvas, bx, drawW, cursorY, (s.CatPhysicsMs * scale / max) * innerH, cPhysics);
            cursorY = DrawStackSegment(canvas, bx, drawW, cursorY, (s.CatAnimMs * scale / max) * innerH, cAnim);
            cursorY = DrawStackSegment(canvas, bx, drawW, cursorY, (s.CatAudioMs * scale / max) * innerH, cAudio);
            cursorY = DrawStackSegment(canvas, bx, drawW, cursorY, (s.CatGuiMs * scale / max) * innerH, cGui);
            cursorY = DrawStackSegment(canvas, bx, drawW, cursorY, (s.CatEditorMs * scale / max) * innerH, cEditor);

            // GC collection spike marker along top edge
            if (s.Gen0 > 0 || s.Gen1 > 0 || s.Gen2 > 0)
            {
                Color32 gcCol = s.Gen2 > 0 ? new Color32(239, 68, 68, 255) : new Color32(250, 204, 21, 230);
                canvas.RectFilled(bx, y, MathF.Max(2f, drawW), 4f, gcCol);
            }
        }

        // 60 FPS (16.67 ms) and 30 FPS (33.33 ms) budget reference lines
        float y60 = y + h - (16.667f / max) * innerH;
        float y30 = y + h - (33.333f / max) * innerH;
        canvas.RectFilled(x, y60, w, 1f, new Color32(74, 222, 128, 100));
        canvas.RectFilled(x, y30, w, 1f, new Color32(251, 113, 133, 100));
    }

    private static float DrawStackSegment(Canvas canvas, float bx, float w, float bottomY, float segH, Color32 col)
    {
        if (segH < 0.5f) return bottomY;
        float topY = bottomY - segH;
        canvas.RectFilled(bx, topY, w, segH, col);
        return topY;
    }

    private void DrawGpuStrip(Canvas canvas, float x, float y, float w, float h)
    {
        if (_historyCount == 0) return;
        float max = 16.7f;
        bool anyGpu = false;
        for (int i = 0; i < _historyCount; i++)
        {
            if (TryGetSample(i, out FrameSample s, out _) && s.GpuFrameMs >= 0f)
            {
                anyGpu = true;
                max = MathF.Max(max, s.GpuFrameMs);
            }
        }
        if (!anyGpu) return;

        float barW = w / _historyCount;
        float drawW = MathF.Max(1f, barW - 0.5f);
        float innerH = h - 4f;
        var col = new Color32(34, 197, 94, 195);
        for (int i = 0; i < _historyCount; i++)
        {
            if (!TryGetSample(i, out FrameSample s, out _) || s.GpuFrameMs < 0f) continue;
            float bh = MathF.Max(1f, (s.GpuFrameMs / max) * innerH);
            float bx = x + w - (i + 1) * barW;
            canvas.RectFilled(bx, y + h - bh, drawW, bh, col);
        }
        float y60 = y + h - (16.667f / max) * innerH;
        canvas.RectFilled(x, y60, w, 1f, new Color32(74, 222, 128, 90));
    }

    private void DrawRenderingStrip(Canvas canvas, float x, float y, float w, float h)
    {
        if (_historyCount == 0) return;
        float max = 10f;
        for (int i = 0; i < _historyCount; i++)
        {
            if (TryGetSample(i, out FrameSample s, out _))
                max = MathF.Max(max, MathF.Max(s.Draws + s.ShadowDraws, s.Batches));
        }

        float barW = w / _historyCount;
        float drawW = MathF.Max(1f, barW - 0.5f);
        float innerH = h - 4f;
        var drawsCol = new Color32(251, 146, 60, 170);
        var shadowCol = new Color32(250, 204, 21, 185);
        var batchesCol = new Color32(56, 189, 248, 220);

        for (int i = 0; i < _historyCount; i++)
        {
            if (!TryGetSample(i, out FrameSample s, out _)) continue;
            float bx = x + w - (i + 1) * barW;
            float totalDraws = s.Draws + s.ShadowDraws;
            float dh = MathF.Max(1f, (totalDraws / max) * innerH);
            canvas.RectFilled(bx, y + h - dh, drawW, dh, drawsCol);
            if (s.ShadowDraws > 0)
            {
                float sh = (s.ShadowDraws / max) * innerH;
                canvas.RectFilled(bx, y + h - dh, drawW, MathF.Max(1f, sh), shadowCol);
            }
            if (s.Batches > 0)
            {
                float by = y + h - (s.Batches / max) * innerH;
                canvas.RectFilled(bx, by, drawW, 1.5f, batchesCol);
            }
        }
    }

    private void DrawMemoryStrip(Canvas canvas, float x, float y, float w, float h)
    {
        if (_historyCount == 0) return;
        float maxHeap = 16f;
        float maxAllocKb = 64f;
        for (int i = 0; i < _historyCount; i++)
        {
            if (TryGetSample(i, out FrameSample s, out _))
            {
                maxHeap = MathF.Max(maxHeap, s.HeapMb);
                maxAllocKb = MathF.Max(maxAllocKb, s.GcAllocBytes / 1024f);
            }
        }

        float barW = w / _historyCount;
        float drawW = MathF.Max(1f, barW - 0.5f);
        float innerH = h - 4f;
        var heapCol = new Color32(74, 222, 128, 125);
        var allocCol = new Color32(239, 68, 68, 220);

        for (int i = 0; i < _historyCount; i++)
        {
            if (!TryGetSample(i, out FrameSample s, out _)) continue;
            float bx = x + w - (i + 1) * barW;
            float hh = MathF.Max(1f, (s.HeapMb / maxHeap) * innerH);
            canvas.RectFilled(bx, y + h - hh, drawW, hh, heapCol);

            float allocKb = s.GcAllocBytes / 1024f;
            if (allocKb > 0.01f)
            {
                float ah = MathF.Max(1.5f, (allocKb / maxAllocKb) * (innerH * 0.65f));
                canvas.RectFilled(bx, y + h - ah, drawW, ah, allocCol);
            }
        }
    }

    private void DrawSubsystemsStrip(Canvas canvas, float x, float y, float w, float h)
    {
        if (_historyCount == 0) return;
        float max = 10f;
        for (int i = 0; i < _historyCount; i++)
        {
            if (TryGetSample(i, out FrameSample s, out _))
                max = MathF.Max(max, s.Bodies3D + s.Bodies2D + s.UiDraws);
        }

        float barW = w / _historyCount;
        float drawW = MathF.Max(1f, barW - 0.5f);
        float innerH = h - 4f;
        var physCol = FromRgba32(ProfilerCategory.Physics.ColorRgba, 195);
        var uiCol = FromRgba32(ProfilerCategory.Gui.ColorRgba, 195);

        for (int i = 0; i < _historyCount; i++)
        {
            if (!TryGetSample(i, out FrameSample s, out _)) continue;
            float bx = x + w - (i + 1) * barW;
            float curY = y + h;
            curY = DrawStackSegment(canvas, bx, drawW, curY, ((s.Bodies3D + s.Bodies2D) / max) * innerH, physCol);
            DrawStackSegment(canvas, bx, drawW, curY, (s.UiDraws / max) * innerH, uiCol);
        }
    }

    private void DrawChartLabel(Canvas canvas, float x, float y, string title, string value, Color32 accent)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null) return;
        canvas.RectFilled(x - 5f, y + 2f, 3f, 28f, accent);
        var titleLayout = canvas.CreateLayout(title, new TextLayoutSettings
        { Font = font, PixelSize = EditorTheme.FontSize, LineHeight = 1f, Quality = FontQuality.Normal });
        canvas.DrawLayout(titleLayout, x + 2f, y, EditorTheme.Ink500);
        var unitLayout = canvas.CreateLayout(value, new TextLayoutSettings
        { Font = font, PixelSize = EditorTheme.FontSizeSmall, LineHeight = 1f, Quality = FontQuality.Normal });
        canvas.DrawLayout(unitLayout, x + 2f, y + 17f, EditorTheme.InkDim);
    }
}
