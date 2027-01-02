// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Scribe;
using XEngine.Vector;
using XEngine.Vector.Spatial;

using PaperTextAlignment = XEngine.PaperUI.TextAlignment;
using Color32 = XEngine.Vector.Color32;

namespace XEngine.Editor.GUI.Panels;

public sealed partial class FrameDebuggerPanel
{
    private const float EventTitleHeight = 24f;
    private const float TabsHeight = 26f;
    private const float SubToolbarHeight = 56f;
    private const float PixelBarHeight = 20f;

    // Channel/levels preview runs through a FrameDebugPreview blit into a panel-owned RT —
    // the Quill canvas then draws that RT plain (PaperRenderer can't bind custom shaders).
    private Material? _previewMaterial;
    private RenderTexture? _previewRt;

    // Mesh Preview tab: an isolated PreviewRenderer scene showing the selected draw's mesh,
    // optionally with a Lines edge-mesh wireframe overlay.
    private PreviewRenderer? _meshPreview;
    private Mesh? _meshPreviewMesh;
    private bool _meshPreviewWire;
    private int _meshDisplayMode; // 0=Shaded 1=Shaded+Wireframe

    private void DrawRightColumn(Paper paper, FontFile font, float width, float height)
    {
        FrameCapture? capture = FrameDebugger.LastCapture;
        FrameEvent? ev = GetSelectedEvent(capture);
        if (capture == null || ev == null)
        {
            using (paper.Column("fd_right").Width(width).Height(height).Enter())
                EditorGUI.EmptyState(paper, "fd_right_empty", "Select an event in the tree.", font);
            return;
        }

        CapturedOp? op = GetSelectedOp(capture);
        using (paper.Column("fd_right").Width(width).Height(height).Enter())
        {
            DrawEventTitle(paper, font, width, ev, op);
            DrawOutputTabs(paper, width, ev);

            float previewH = Math.Clamp(_previewHeight, PreviewMinHeight, Math.Max(PreviewMinHeight, height - 200f));
            using (paper.Column("fd_preview").Width(width).Height(previewH).Enter())
            {
                float subH = _outputTab == 0 ? SubToolbarHeight : 28f;
                float imgH = previewH - subH - (_outputTab == 0 ? PixelBarHeight : 0f);
                if (imgH < 40f) imgH = 40f;
                try
                {
                    if (_outputTab == 0)
                    {
                        DrawOutputSubToolbar(paper, font, width, capture);
                        DrawOutputViewport(paper, font, width, imgH, capture);
                        DrawPixelInspectorBar(paper, font, width);
                    }
                    else
                    {
                        DrawMeshSubToolbar(paper, font, width, ev);
                        DrawMeshViewport(paper, font, width, imgH, ev);
                    }
                }
                catch (Exception ex)
                {
                    // A failed preview (shader compile, RT churn) must degrade to a message,
                    // never take the details pane down with it.
                    Runtime.Debug.LogError("[FrameDebugger] preview failed: " + ex);
                    paper.Box("fd_preview_error").Width(width - 12).Height(40)
                        .Text("Preview failed: " + ex.Message, font)
                        .TextColor(EditorTheme.AccentText).FontSize(EditorTheme.FontSizeSmall)
                        .Alignment(PaperTextAlignment.MiddleCenter);
                }
            }

            DrawHSplitter(paper, width);
            float detailsH = height - EventTitleHeight - TabsHeight - previewH - SplitterSize;
            if (detailsH < 80f) detailsH = 80f;
            try
            {
                DrawDetails(paper, font, width, detailsH);
            }
            catch (Exception ex)
            {
                Runtime.Debug.LogError("[FrameDebugger] details failed: " + ex);
                paper.Box("fd_details_error").Width(width - 12).Height(40)
                    .Text("Details failed: " + ex.Message, font)
                    .TextColor(EditorTheme.AccentText).FontSize(EditorTheme.FontSizeSmall)
                    .Alignment(PaperTextAlignment.MiddleCenter);
            }
        }
    }

    // "Event #3 Clear (color+depth+stencil)"
    private static void DrawEventTitle(Paper paper, FontFile font, float width, FrameEvent ev, CapturedOp? op)
    {
        FontFile titleFont = EditorTheme.FontSemiBold ?? font;
        paper.Box("fd_evtitle").Width(width).Height(EventTitleHeight)
            .Text($"  Event #{ev.Index + 1} {FrameDebuggerLabels.DescribeKind(ev, op)}", titleFont)
            .TextColor(EditorTheme.Ink500).FontSize(EditorTheme.FontSizeLarge)
            .Alignment(PaperTextAlignment.MiddleLeft);
    }

    // [ Output | Mesh Preview ] joined full-width segmented control.
    private void DrawOutputTabs(Paper paper, float width, FrameEvent ev)
    {
        bool isDraw = ev.Kind is FrameEventKind.Draw or FrameEventKind.DrawInstanced;
        using (paper.Row("fd_tabs_row").Width(width).Height(TabsHeight).Padding(4, 4, 1, 1).Enter())
        {
            var group = Origami.ButtonGroup(paper, "fd_tabs", _outputTab, i => _outputTab = i)
                .Joined().FullWidth()
                .Item("Output");
            if (isDraw)
                group.Item("Mesh Preview");
            else
                group.DisabledItem("Mesh Preview", tooltip: "Mesh preview is available for draw events");
            group.Show();
        }
        if (!isDraw)
            _outputTab = 0;
    }

    // Row 1: [RT 0 ▾] [Color 0 / Depth ▾]  Channels [All|R|G|B|A]  Overlay [Std|Depth|Diff|Alpha]
    // Row 2: Exposure EV [——]  Levels [——■———■——]  [Auto]  [Fit] [1:1]
    private void DrawOutputSubToolbar(Paper paper, FontFile font, float width, FrameCapture capture)
    {
        using (paper.Column("fd_prevbar_col").Width(width).Height(SubToolbarHeight).Enter())
        {
            using (paper.Row("fd_prevbar").Width(width).Height(28f).Padding(6, 6, 3, 2).RowBetween(4).Enter())
            {
                RebuildRtOptions(capture);
                if (_rtIndex >= _rtOptions.Count) _rtIndex = 0;
                Origami.Dropdown(paper, "fd_rt", _rtIndex, i => { _rtIndex = i; _attachmentSlot = 0; _pixelReadbackBytes = null; }, _rtOptions.ToArray())
                    .Width(138).Show();

                RebuildAttachmentOptions(capture);
                int attIdx = 0;
                for (int i = 0; i < _attachmentValues.Count; i++)
                    if (_attachmentValues[i] == _attachmentSlot) { attIdx = i; break; }
                Origami.Dropdown(paper, "fd_att", attIdx, i =>
                {
                    if (i >= 0 && i < _attachmentValues.Count)
                    {
                        _attachmentSlot = _attachmentValues[i];
                        if (_attachmentSlot == -1 && _overlayMode == 0) _overlayMode = 1;
                        else if (_attachmentSlot >= 0 && _overlayMode == 1) _overlayMode = 0;
                        _pixelReadbackBytes = null;
                    }
                }, _attachmentOptions.ToArray()).Width(84).Show();

                Origami.ButtonGroup(paper, "fd_channels", _channelIndex, i => _channelIndex = i)
                    .Joined()
                    .Item("All").Item("R").Item("G").Item("B").Item("A")
                    .Show();

                Origami.ButtonGroup(paper, "fd_overlay", _overlayMode, i =>
                {
                    _overlayMode = i;
                    FrameDebugger.DiffPrevEventEnabled = (i == 2);
                    if (i == 2) RepaintViews();
                })
                    .Joined()
                    .Item("Std").Item("Depth").Item("Diff").Item("Alpha")
                    .Show();
            }

            using (paper.Row("fd_prevbar2").Width(width).Height(28f).Padding(6, 6, 2, 3).RowBetween(4).Enter())
            {
                paper.Box("fd_ev_lbl").Width(44).Text($"EV {_exposureEv:+0.0;-0.0;0.0}", font)
                    .TextColor(EditorTheme.InkDim).FontSize(EditorTheme.FontSizeSmall)
                    .Alignment(PaperTextAlignment.MiddleLeft);
                Origami.Slider(paper, "fd_exposure", _exposureEv, v => _exposureEv = v, -8f, 8f)
                    .ShowValue(false).Width(96).Show();

                paper.Box("fd_lv_lbl").Width(38).Text("Levels", font)
                    .TextColor(EditorTheme.InkDim).FontSize(EditorTheme.FontSizeSmall)
                    .Alignment(PaperTextAlignment.MiddleLeft);
                Origami.RangeSlider(paper, "fd_levels", _levelsMin, _levelsMax,
                        (lo, hi) => { _levelsMin = lo; _levelsMax = hi; }, 0f, 1f)
                    .ShowValue(false)
                    .TrackGradient(System.Drawing.Color.Black, System.Drawing.Color.White)
                    .Width(UnitValue.StretchOne).Show();

                Origami.Button(paper, "fd_auto_lv", "Auto", () => TryAutoLevels(capture))
                    .Ghost().Width(40).Height(20).Tooltip("Auto-fit Levels to visible pixel range").Show();
                Origami.Button(paper, "fd_zoom_fit", "Fit", () => { _previewZoom = 1f; _previewPan = Float2.Zero; })
                    .Ghost().Width(32).Height(20).Tooltip("Fit preview to viewport").Show();
                Origami.Button(paper, "fd_zoom_1x", "1:1", () => { _previewZoom = 2f; _previewPan = Float2.Zero; })
                    .Ghost().Width(32).Height(20).Tooltip("Inspect at 2x zoom (scroll wheel adjusts zoom)").Show();
            }
        }
    }

    private void RebuildAttachmentOptions(FrameCapture capture)
    {
        _attachmentOptions.Clear();
        _attachmentValues.Clear();
        GpuStateSnapshot? snap = GetSelectedSnapshot();
        RenderTargetInfo info = snap?.RenderTarget ?? RenderTargetInfo.Backbuffer();
        if (_rtIndex > 0 && _rtIndex - 1 < capture.RenderTargets.Count)
            info = capture.RenderTargets[_rtIndex - 1].Info;

        int colors = Math.Max(0, info.ColorAttachmentCount);
        for (int i = 0; i < colors; i++)
        {
            _attachmentOptions.Add($"Color {i}");
            _attachmentValues.Add(i);
        }
        if (info.HasDepth || FrameDebugger.HasEventDepthSnapshot)
        {
            _attachmentOptions.Add("Depth");
            _attachmentValues.Add(-1);
        }
        if (_attachmentOptions.Count == 0)
        {
            _attachmentOptions.Add("Color 0");
            _attachmentValues.Add(0);
        }
        bool found = false;
        for (int i = 0; i < _attachmentValues.Count; i++)
            if (_attachmentValues[i] == _attachmentSlot) { found = true; break; }
        if (!found)
            _attachmentSlot = _attachmentValues[0];
    }

    private void DrawOutputViewport(Paper paper, FontFile font, float width, float height, FrameCapture capture)
    {
        Texture2D? source = ResolvePreviewTexture(capture, out string? note);
        Texture2D? display = source != null ? BlitPreview(source) : null;

        Texture2D? captured = display;
        Texture2D? inspectSource = source;
        paper.Box("fd_preview_img").Width(width - 12).Height(height).Clip()
            .OnScroll(e =>
            {
                float factor = e.Delta > 0 ? 1.15f : (1f / 1.15f);
                _previewZoom = Math.Clamp(_previewZoom * factor, 0.25f, 8f);
            })
            .OnDragging(e =>
            {
                if (_previewZoom > 1.01f)
                    _previewPan = new Float2(_previewPan.X + (float)e.Delta.X, _previewPan.Y + (float)e.Delta.Y);
            })
            .OnPostLayout((handle, rect) =>
            {
                float rx = (float)rect.Min.X, ry = (float)rect.Min.Y;
                float rw = (float)rect.Size.X, rh = (float)rect.Size.Y;

                float drawX = rx, drawY = ry, drawW = rw, drawH = rh;
                if (captured != null && !captured.IsDisposed)
                {
                    float aspect = captured.Width / MathF.Max(1f, captured.Height);
                    drawW = (rw - 8f) * _previewZoom;
                    drawH = drawW / aspect;
                    if (_previewZoom <= 1f && drawH > rh - 8f) { drawH = (rh - 8f) * _previewZoom; drawW = drawH * aspect; }
                    drawX = rx + (rw - drawW) * 0.5f + _previewPan.X;
                    drawY = ry + (rh - drawH) * 0.5f + _previewPan.Y;

                    // Update Pixel Inspector when pointer hovers inside the image rect.
                    float px = (float)paper.PointerPos.X;
                    float py = (float)paper.PointerPos.Y;
                    if (px >= drawX && px <= drawX + drawW && py >= drawY && py <= drawY + drawH
                        && inspectSource != null && !inspectSource.IsDisposed)
                    {
                        float u = Math.Clamp((px - drawX) / MathF.Max(1f, drawW), 0f, 0.9999f);
                        float v = Math.Clamp((py - drawY) / MathF.Max(1f, drawH), 0f, 0.9999f);
                        UpdatePixelInspector(inspectSource, u, v);
                    }
                }

                paper.Draw(ref handle, (canvas, rct) =>
                {
                    float cx = (float)rct.Min.X, cy = (float)rct.Min.Y;
                    float cw = (float)rct.Size.X, ch = (float)rct.Size.Y;
                    DrawCheckerboard(canvas, cx, cy, cw, ch);

                    if (captured == null || captured.IsDisposed)
                        return;

                    canvas.SetBrushTexture(captured);
                    canvas.SetBrushTextureTransform(
                        RenderTargetPreview.Transform(drawX, drawY, drawW, drawH));
                    canvas.RectFilled(drawX, drawY, drawW, drawH, Color32.FromArgb(255, 255, 255, 255));
                    canvas.ClearBrushTexture();
                });
            });

        if (display == null || note != null)
        {
            paper.Box("fd_preview_msg").Width(width - 12).Height(20)
                .Text(note ?? "No preview available for this target", font)
                .TextColor(EditorTheme.InkDim).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(PaperTextAlignment.MiddleCenter)
                .PositionType(PositionType.SelfDirected);
        }
    }

    private void DrawPixelInspectorBar(Paper paper, FontFile font, float width)
    {
        FontFile mono = EditorTheme.FontMono ?? font;
        string text;
        if (_pixelInspectValid)
        {
            byte r8 = (byte)Math.Clamp((int)MathF.Round(_pixelInspectRgba.X * 255f), 0, 255);
            byte g8 = (byte)Math.Clamp((int)MathF.Round(_pixelInspectRgba.Y * 255f), 0, 255);
            byte b8 = (byte)Math.Clamp((int)MathF.Round(_pixelInspectRgba.Z * 255f), 0, 255);
            byte a8 = (byte)Math.Clamp((int)MathF.Round(_pixelInspectRgba.W * 255f), 0, 255);
            float lum = 0.2126f * _pixelInspectRgba.X + 0.7152f * _pixelInspectRgba.Y + 0.0722f * _pixelInspectRgba.Z;
            text = $"  Pixel ({_pixelInspectCoord.X}, {_pixelInspectCoord.Y})   RGBA ({_pixelInspectRgba.X:0.000}, {_pixelInspectRgba.Y:0.000}, {_pixelInspectRgba.Z:0.000}, {_pixelInspectRgba.W:0.000})   #{r8:X2}{g8:X2}{b8:X2}{a8:X2}   Lum {lum:0.000}   Zoom {_previewZoom:0.00}x";
        }
        else
        {
            text = $"  Hover preview to inspect pixel RGBA   ·   Scroll to zoom ({_previewZoom:0.00}x)";
        }

        paper.Box("fd_pixel_bar").Width(width).Height(PixelBarHeight)
            .BackgroundColor(EditorTheme.Neutral100)
            .Text(text, mono).TextColor(EditorTheme.Ink300).FontSize(10f)
            .Alignment(PaperTextAlignment.MiddleLeft).TextTruncate().IsNotInteractable();
    }

    private void UpdatePixelInspector(Texture2D source, float u, float v)
    {
        if (Graphics.IsHeadless || FrameDebugger.IsCapturing) return;
        int curEv = FrameDebugger.SelectedEventIndex;
        if (_pixelReadbackBytes == null || _pixelReadbackEvent != curEv || _pixelReadbackSlot != _attachmentSlot
            || _pixelReadbackWidth != (int)source.Width || _pixelReadbackHeight != (int)source.Height)
        {
            try
            {
                Texture2D readSrc = _previewRt != null && !_previewRt.IsDisposed && _previewRt.InternalTextures.Length > 0
                    ? _previewRt.InternalTextures[0]
                    : source;
                if (readSrc.ImageFormat == TextureImageFormat.Color4b && readSrc.Width > 0 && readSrc.Height > 0)
                {
                    byte[] bytes = new byte[readSrc.Width * readSrc.Height * 4];
                    readSrc.GetData<byte>(bytes);
                    _pixelReadbackBytes = bytes;
                    _pixelReadbackWidth = (int)readSrc.Width;
                    _pixelReadbackHeight = (int)readSrc.Height;
                    _pixelReadbackEvent = curEv;
                    _pixelReadbackSlot = _attachmentSlot;
                }
            }
            catch
            {
                _pixelReadbackBytes = null;
            }
        }

        if (_pixelReadbackBytes == null || _pixelReadbackWidth <= 0 || _pixelReadbackHeight <= 0)
            return;

        int x = Math.Clamp((int)(u * _pixelReadbackWidth), 0, _pixelReadbackWidth - 1);
        int y = Math.Clamp((int)(v * _pixelReadbackHeight), 0, _pixelReadbackHeight - 1);
        int offset = (y * _pixelReadbackWidth + x) * 4;
        if (offset + 3 >= _pixelReadbackBytes.Length) return;

        _pixelInspectCoord = new Int2(x, y);
        _pixelInspectRgba = new Float4(
            _pixelReadbackBytes[offset] / 255f,
            _pixelReadbackBytes[offset + 1] / 255f,
            _pixelReadbackBytes[offset + 2] / 255f,
            _pixelReadbackBytes[offset + 3] / 255f);
        _pixelInspectValid = true;
    }

    private void TryAutoLevels(FrameCapture capture)
    {
        Texture2D? src = ResolvePreviewTexture(capture, out _);
        if (src == null || src.IsDisposed || Graphics.IsHeadless) return;
        if (src.ImageFormat != TextureImageFormat.Color4b || src.Width == 0 || src.Height == 0)
        {
            _levelsMin = 0f;
            _levelsMax = 1f;
            _exposureEv = 0f;
            return;
        }
        try
        {
            byte[] bytes = new byte[src.Width * src.Height * 4];
            src.GetData<byte>(bytes);
            int stride = Math.Max(1, (int)(src.Width * src.Height / 16384)) * 4;
            float lo = 1f, hi = 0f;
            for (int i = 0; i + 3 < bytes.Length; i += stride)
            {
                float r = bytes[i] / 255f;
                float g = bytes[i + 1] / 255f;
                float b = bytes[i + 2] / 255f;
                float v = _channelIndex switch
                {
                    1 => r,
                    2 => g,
                    3 => b,
                    4 => bytes[i + 3] / 255f,
                    _ => MathF.Max(r, MathF.Max(g, b)),
                };
                if (v < lo) lo = v;
                if (v > hi) hi = v;
            }
            if (hi > lo + 0.001f)
            {
                _levelsMin = lo;
                _levelsMax = hi;
            }
            else
            {
                _levelsMin = 0f;
                _levelsMax = 1f;
            }
        }
        catch
        {
            _levelsMin = 0f;
            _levelsMax = 1f;
        }
    }

    /// <summary>Runs the channel/levels shader over the source into the panel-owned preview RT.
    /// Re-blits every panel frame: under truncated replay the source content changes each
    /// frame while its identity stays the same.</summary>
    private Texture2D? BlitPreview(Texture2D source)
    {
        if (source.IsDisposed || Graphics.IsHeadless)
            return null;

        // Never blit during the capture frame — in full-frame mode the panel's own preview
        // work would be recorded into the capture. Show the previous preview instead.
        if (FrameDebugger.IsCapturing)
            return TextureOf(_previewRt) ?? source;

        if (_previewMaterial == null)
        {
            Shader shader = Shader.LoadDefault(DefaultShader.FrameDebugPreview);
            if (!shader.IsValid()) return source;
            _previewMaterial = new Material(shader);
        }

        int w = (int)source.Width, h = (int)source.Height;
        if (_previewRt == null || _previewRt.IsDisposed || _previewRt.Width != w || _previewRt.Height != h)
        {
            if (_previewRt != null && !_previewRt.IsDisposed)
                Graphics.DeferDispose(_previewRt);
            _previewRt = new RenderTexture(w, h, false, [TextureImageFormat.Color4b]);
            _previewRt.SetDebugName("FrameDebugger preview");
        }

        _previewMaterial.SetFloat("_ChannelMode", _channelIndex);
        _previewMaterial.SetFloat("_LevelsMin", _levelsMin);
        _previewMaterial.SetFloat("_LevelsMax", _levelsMax);
        _previewMaterial.SetFloat("_Exposure", _exposureEv);
        _previewMaterial.SetFloat("_OverlayMode", _overlayMode);
        _previewMaterial.SetFloat("_DiffGain", 8f);
        Texture2D? prevTex = _overlayMode == 2 ? (FrameDebugger.GetPrevEventColorSnapshot() ?? source) : source;
        _previewMaterial.SetTexture("_PrevTex", prevTex);

        using CommandBuffer cmd = Graphics.GetCommandBuffer("FrameDebugger.Preview");
        cmd.Blit(source, _previewRt, _previewMaterial);
        Graphics.Submit(cmd);

        return TextureOf(_previewRt);
    }

    public override void OnClosed()
    {
        DisposePaintRegions();
        if (_previewRt is { IsDisposed: false })
            Graphics.DeferDispose(_previewRt);
        _previewRt = null;
        _previewMaterial = null;
        _meshPreview?.Dispose();
        _meshPreview = null;
        _meshPreviewMesh = null;
    }

    /// <summary>Preview source: index 0 = the selected event's bound target; N = capture RT N-1.
    /// A backbuffer target falls back to the Game view's texture (the closest live image).</summary>
    private Texture2D? ResolvePreviewTexture(FrameCapture capture, out string? note)
    {
        note = null;
        if (_rtIndex > 0)
        {
            if (_rtIndex - 1 >= capture.RenderTargets.Count)
                return null;
            CapturedRenderTarget crt = capture.RenderTargets[_rtIndex - 1];
            if (crt.Info.IsTransient)
                note = "transient RT — contents may have been reused";
            return TextureOfAttachment(crt.Texture, _attachmentSlot);
        }

        GpuStateSnapshot? snap = GetSelectedSnapshot();
        if (snap == null)
            return null;
        RenderTargetInfo info = snap.RenderTarget;

        // Prefer the event-boundary snapshot captured before FinalFrameRestore or transient RT
        // pool reuse. Supports MRT Color 0..N and Depth (including depth-only ShadowAtlas).
        if (FrameDebugger.ActiveSnapshotEventIndex == FrameDebugger.SelectedEventIndex)
        {
            Texture2D? eventSnap = (_attachmentSlot == -1 || info.IsDepthOnly)
                ? FrameDebugger.GetEventDepthSnapshot()
                : FrameDebugger.GetEventColorSnapshot(_attachmentSlot);
            if (eventSnap != null)
                return eventSnap;
        }

        if (!info.IsBackbuffer)
        {
            IReadOnlyList<CapturedRenderTarget> targets = capture.RenderTargets;
            for (int i = 0; i < targets.Count; i++)
            {
                if (targets[i].Info.Name != info.Name) continue;
                if (targets[i].Info.IsTransient)
                    note = "transient RT — contents may have been reused";
                if (targets[i].Texture is { IsMultisampled: true })
                    note = "MSAA RT — awaiting event-boundary resolve";
                return TextureOfAttachment(targets[i].Texture, _attachmentSlot);
            }
            note = $"contents of {info.Name} are not available";
            return null;
        }

        var game = GameViewPanel.ActiveInstance;
        Texture2D? tex = game != null ? GameViewPanel.GetDisplayTexture(game.RenderTarget) : null;
        if (tex == null)
            note = "no Game view open — backbuffer contents unavailable";
        return tex;
    }

    private static Texture2D? TextureOfAttachment(RenderTexture? rt, int slot)
    {
        if (rt == null || rt.IsDisposed) return null;
        if (slot == -1)
            return rt.HasDepthAttachment && rt.InternalDepth != null && !rt.InternalDepth.IsDisposed ? rt.InternalDepth : null;
        if ((uint)slot < (uint)rt.InternalTextures.Length)
        {
            Texture2D color = rt.InternalTextures[slot];
            return color.IsDisposed ? null : color;
        }
        return TextureOf(rt);
    }

    private static Texture2D? TextureOf(RenderTexture? rt)
    {
        if (rt == null || rt.IsDisposed) return null;
        if (rt.InternalTextures.Length > 0)
        {
            Texture2D color = rt.InternalTextures[0];
            return color.IsDisposed ? null : color;
        }
        if (rt.HasDepthAttachment && rt.InternalDepth != null && !rt.InternalDepth.IsDisposed)
            return rt.InternalDepth;
        return null;
    }

    /// <summary>RT dropdown: "RT 0" (bound target) + every distinct capture RT.</summary>
    private void RebuildRtOptions(FrameCapture capture)
    {
        if (ReferenceEquals(_cachedCapture, capture) && _rtOptions.Count > 0)
            return;
        _rtOptions.Clear();
        _rtOptions.Add("RT 0");
        IReadOnlyList<CapturedRenderTarget> targets = capture.RenderTargets;
        for (int i = 0; i < targets.Count; i++)
        {
            RenderTargetInfo info = targets[i].Info;
            _rtOptions.Add($"{info.Name} {info.Width}x{info.Height}");
        }
    }

    /// <summary>Keep the RT preview synchronized with the selected event's render target.</summary>
    private void FollowSelectedRt()
    {
        _rtIndex = 0;
    }

    // ── Mesh Preview tab ─────────────────────────────────────────────────────────

    private void DrawMeshSubToolbar(Paper paper, FontFile font, float width, FrameEvent ev)
    {
        using (paper.Row("fd_meshbar").Width(width).Height(SubToolbarHeight).Padding(6, 6, 3, 3).RowBetween(4).Enter())
        {
            Origami.ButtonGroup(paper, "fd_mesh_mode", _meshDisplayMode, i => _meshDisplayMode = i)
                .Joined()
                .Item("Shaded").Item("Wireframe")
                .Show();

            GpuStateSnapshot? snap = GetSelectedSnapshot();
            Mesh? mesh = ev.Annotation?.Mesh.Res;
            string caption = mesh != null
                ? $"{mesh.Name}   {mesh.VertexCount} verts, {mesh.IndexCount} indices, {mesh.MeshTopology}"
                : ev.Annotation != null && !string.IsNullOrEmpty(ev.Annotation.MeshName)
                    ? $"{ev.Annotation.MeshName}   {snap?.IndexCount ?? 0} indices, {snap?.Topology}"
                    : "(no mesh identity for this draw)";
            paper.Box("fd_mesh_caption").Width(UnitValue.StretchOne)
                .Text(caption, font)
                .TextColor(EditorTheme.Ink300).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(PaperTextAlignment.MiddleLeft);
        }
    }

    private void DrawMeshViewport(Paper paper, FontFile font, float width, float height, FrameEvent ev)
    {
        Mesh? mesh = ev.Annotation?.Mesh.Res;
        if (mesh == null || mesh.IsDisposed)
        {
            paper.Box("fd_mesh_viewport").Width(width - 12).Height(height)
                .Text("No live mesh reference for this draw", font)
                .TextColor(EditorTheme.InkDim).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(PaperTextAlignment.MiddleCenter)
                .BackgroundColor(EditorTheme.Neutral100);
            return;
        }

        _meshPreview ??= new PreviewRenderer();
        bool wire = _meshDisplayMode == 1;
        if (!ReferenceEquals(_meshPreviewMesh, mesh) || _meshPreviewWire != wire)
        {
            _meshPreviewMesh = mesh;
            _meshPreviewWire = wire;
            _meshPreview.SetupForMesh(mesh, new Material(Shader.LoadDefault(DefaultShader.Standard)));
            if (wire)
                AttachWireframeOverlay(_meshPreview, mesh);
            _meshPreview.MarkPreviewDirty();
        }

        _meshPreview.DrawPreview(paper, "fd_mesh_preview", width - 12, height);
    }

    /// <summary>Adds a Lines edge mesh over the shaded subject (deduped triangle edges,
    /// capped so a dense mesh cannot stall the editor).</summary>
    private static void AttachWireframeOverlay(PreviewRenderer preview, Mesh mesh)
    {
        GameObject? subject = preview.SubjectGameObject;
        if (subject == null) return;

        Mesh? edges = BuildEdgeMesh(mesh);
        if (edges == null) return;

        var wireGo = new GameObject("PreviewWireframe") { HideFlags = HideFlags.HideAndDontSave };
        var renderer = wireGo.AddComponent<MeshRenderer>();
        renderer.Mesh = edges;
        var material = new Material(Shader.LoadDefault(DefaultShader.Unlit));
        material.SetColor("_Color", new Color(0.55f, 0.75f, 1f, 1f));
        renderer.Material = material;
        wireGo.SetParent(subject);
    }

    private static Mesh? BuildEdgeMesh(Mesh source)
    {
        const int maxEdges = 200_000;
        if (source.MeshTopology != Topology.Triangles)
            return null;
        Float3[] vertices = source.VerticesForEngine;
        uint[] indices = source.IndicesForEngine;
        if (vertices.Length == 0 || indices.Length < 3)
            return null;

        var seen = new HashSet<ulong>();
        var edgeIndices = new List<uint>(Math.Min(indices.Length * 2, maxEdges * 2));
        for (int i = 0; i + 2 < indices.Length && seen.Count < maxEdges; i += 3)
        {
            AddEdge(indices[i], indices[i + 1], seen, edgeIndices);
            AddEdge(indices[i + 1], indices[i + 2], seen, edgeIndices);
            AddEdge(indices[i + 2], indices[i], seen, edgeIndices);
        }
        if (edgeIndices.Count < 2)
            return null;

        var edgeMesh = new Mesh
        {
            Vertices = vertices,
            Indices = edgeIndices.ToArray(),
            MeshTopology = Topology.Lines,
        };
        return edgeMesh;
    }

    private static void AddEdge(uint a, uint b, HashSet<ulong> seen, List<uint> indices)
    {
        ulong key = a < b ? ((ulong)a << 32) | b : ((ulong)b << 32) | a;
        if (!seen.Add(key)) return;
        indices.Add(a);
        indices.Add(b);
    }

    private static void DrawCheckerboard(XEngine.Quill.Canvas canvas, float rx, float ry, float rw, float rh)
    {
        const float cell = 10f;
        var ca = Color32.FromArgb(255, 44, 40, 54);
        var cb = Color32.FromArgb(255, 34, 30, 44);
        int cols = (int)MathF.Ceiling(rw / cell);
        int rows = (int)MathF.Ceiling(rh / cell);
        for (int cy = 0; cy < rows; cy++)
            for (int cx = 0; cx < cols; cx++)
            {
                float px = rx + cx * cell, py = ry + cy * cell;
                float cw = MathF.Min(cell, rx + rw - px), ch = MathF.Min(cell, ry + rh - py);
                canvas.RectFilled(px, py, cw, ch, ((cx + cy) & 1) == 0 ? ca : cb);
            }
    }
}
