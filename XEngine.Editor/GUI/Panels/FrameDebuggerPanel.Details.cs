// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Scribe;
using XEngine.Vector;

using PaperTextAlignment = XEngine.PaperUI.TextAlignment;

namespace XEngine.Editor.GUI.Panels;

public sealed partial class FrameDebuggerPanel
{
    private void DrawDetails(Paper paper, FontFile font, float width, float height)
    {
        GpuStateSnapshot? snap = GetSelectedSnapshot();
        if (snap == null)
        {
            EditorGUI.EmptyState(paper, "fd_details_empty", "Select an event in the tree.", font);
            return;
        }

        FrameCapture? capture = FrameDebugger.LastCapture;
        CapturedOp? op = GetSelectedOp(capture);
        FrameEvent? ev = GetSelectedEvent(capture);
        _rowOrdinal = 0;

        Origami.ScrollView(paper, "fd_details_scroll", width, height).Body(() =>
        {
            using (paper.Column("fd_details").Width(width - 8).Padding(8, 8, 6, 8).Enter())
            {
                DrawBatchBanner(paper, font, snap, ev);
                DrawDetailsBox(paper, font, width - 24, snap, op, ev);
                DrawPropertyFoldouts(paper, font, snap);
            }
        });
    }

    private void DrawBatchBanner(Paper paper, FontFile font, GpuStateSnapshot snap, FrameEvent? ev)
    {
        DrawAnnotation? ann = snap.Annotation ?? ev?.Annotation;
        if (ann == null || (string.IsNullOrEmpty(ann.BatchKind) && string.IsNullOrEmpty(ann.BatchBreakReason)))
            return;

        bool isBatched = ann.BatchKind.Contains("Instancing", StringComparison.OrdinalIgnoreCase)
            || ann.BatchKind.Contains("Static", StringComparison.OrdinalIgnoreCase)
            || snap.InstanceCount > 1;

        var bg = isBatched
            ? System.Drawing.Color.FromArgb(45, 52, 168, 83)
            : System.Drawing.Color.FromArgb(45, 224, 152, 48);
        var accent = isBatched ? EditorTheme.Green400 : EditorTheme.AccentText;

        string headline = string.IsNullOrEmpty(ann.BatchKind) ? "Draw Call" : ann.BatchKind;
        string detail = string.IsNullOrEmpty(ann.BatchBreakReason) ? "" : $"  —  {ann.BatchBreakReason}";

        int ord = _rowOrdinal++;
        using (paper.Row($"fd_batch_banner_{ord}").Width(UnitValue.StretchOne).Height(24).Margin(0, 0, 0, 4).Padding(8, 8, 0, 0).Rounded(4)
            .BackgroundColor(bg).Enter())
        {
            paper.Box($"fd_batch_lbl_{ord}").Width(UnitValue.StretchOne).Height(24)
                .Text(headline + detail, font).TextColor(accent).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(PaperTextAlignment.MiddleLeft).TextTruncate().IsNotInteractable();
        }
    }

    // ── Details key/value block (expanded by default) ─────────────────────────────

    private void DrawDetailsBox(
        Paper paper, FontFile font, float width, GpuStateSnapshot snap, CapturedOp? op, FrameEvent? ev)
    {
        FoldSection(paper, "fd_details_sec", "Details", () =>
        {
            RenderTargetInfo rt = snap.RenderTarget;
            string rtFlags = (rt.IsTransient ? "  (transient)" : "")
                + (rt.SampleCount > 1 ? $"  ({rt.SampleCount}x MSAA)" : "");
            KV(paper, font, "RenderTarget", rt.Name + rtFlags);
            KV(paper, font, "Size", $"{rt.Width}x{rt.Height}");
            if (rt.ColorFormats.Length > 1)
                KV(paper, font, "Color Formats", string.Join(", ", rt.ColorFormats));
            else
                KV(paper, font, "Format", string.IsNullOrEmpty(rt.ColorFormat) ? (rt.IsDepthOnly ? "(depth-only)" : "-") : rt.ColorFormat);
            if (!string.IsNullOrEmpty(rt.DepthFormat))
                KV(paper, font, "Depth Format", rt.DepthFormat);
            KV(paper, font, "Color Actions", $"{snap.ColorLoadAction} / Store");
            KV(paper, font, "Depth Actions", $"{snap.DepthLoadAction} / Store");
            if (ev != null && ev.GpuTimeMs >= 0f)
                KV(paper, font, "GPU Pass Time", $"{ev.GpuTimeMs:0.000} ms");

            switch (snap.EventKind)
            {
                case FrameEventKind.Clear:
                    DrawClearDetails(paper, font, snap, op);
                    break;
                case FrameEventKind.Draw:
                case FrameEventKind.DrawInstanced:
                    DrawDrawDetails(paper, font, snap, ev);
                    break;
                case FrameEventKind.Blit:
                    KV(paper, font, "Blit", snap.EventLabel);
                    break;
                case FrameEventKind.Dispatch:
                    KV(paper, font, "Dispatch", snap.EventLabel);
                    if (!string.IsNullOrEmpty(snap.ShaderLabel))
                        KV(paper, font, "Compute Shader", snap.ShaderLabel);
                    break;
                default:
                    KV(paper, font, "Event", snap.EventLabel);
                    break;
            }

            KV(paper, font, "Command Buffer", snap.CommandBufferName ?? "-");
            uint vw = snap.ViewportW == 0 ? rt.Width : snap.ViewportW;
            uint vh = snap.ViewportH == 0 ? rt.Height : snap.ViewportH;
            KV(paper, font, "Viewport", $"({snap.ViewportX}, {snap.ViewportY}, {vw}, {vh})");
            if (snap.ScissorEnabled)
                KV(paper, font, "Scissor Rect", $"({snap.ScissorX}, {snap.ScissorY}, {snap.ScissorW}, {snap.ScissorH})");
        }, defaultExpanded: true);
    }

    private void DrawClearDetails(Paper paper, FontFile font, GpuStateSnapshot snap, CapturedOp? op)
    {
        if (op == null) return;
        if ((op.ClearFlags & ClearFlags.Color) != 0)
        {
            var c = op.ClearColor;
            KVColor(paper, font, "Clear Color", c);
        }
        if ((op.ClearFlags & ClearFlags.Depth) != 0)
            KV(paper, font, "Clear Depth", $"{op.ClearDepth:0.000}");
        if ((op.ClearFlags & ClearFlags.Stencil) != 0)
            KV(paper, font, "Clear Stencil", FormatStencil(op.ClearStencil));
    }

    private void DrawDrawDetails(Paper paper, FontFile font, GpuStateSnapshot snap, FrameEvent? ev)
    {
        DrawAnnotation? ann = snap.Annotation ?? ev?.Annotation;

        string shader = ann != null && !string.IsNullOrEmpty(ann.ShaderName)
            ? ann.ShaderName
            : snap.ShaderAssetName;
        if (!string.IsNullOrEmpty(shader))
            KVLink(paper, font, "Shader", shader, ann != null && ann.ShaderAssetId != Guid.Empty ? () => Selection.Ping(ann.ShaderAssetId) : null);

        string pass = ann != null && !string.IsNullOrEmpty(ann.PassName)
            ? $"{ann.PassName} (#{ann.PassIndex})"
            : snap.ShaderPassName;
        if (!string.IsNullOrEmpty(pass))
            KV(paper, font, "Pass", pass);

        if (ann != null && !string.IsNullOrEmpty(ann.MaterialName))
            KVLink(paper, font, "Material", ann.MaterialName, ann.MaterialAssetId != Guid.Empty ? () => Selection.Ping(ann.MaterialAssetId) : null);
        if (ann != null && !string.IsNullOrEmpty(ann.ObjectName))
        {
            Action? goAction = ann.GameObjectId != Guid.Empty
                ? () => { var go = Undo.FindGO(ann.GameObjectId); if (go != null) Selection.Select(go); }
                : null;
            KVLink(paper, font, "GameObject", ann.ObjectName, goAction);
        }

        string keywords = ann is { Keywords.Length: > 0 }
            ? string.Join(" ", ann.Keywords)
            : snap.VariantKeywords;
        if (!string.IsNullOrEmpty(keywords))
            KV(paper, font, "Keywords", keywords);

        RasterizerState raster = snap.Raster;
        string blendStr = raster.DoBlend
            ? (raster.HasSeparateAlphaBlend || raster.HasSeparateAlphaBlendMode
                ? $"RGB({raster.BlendSrc} {raster.BlendDst} {raster.Blend})  A({raster.BlendSrcAlpha} {raster.BlendDstAlpha} {raster.BlendAlpha})"
                : $"{raster.BlendSrc} {raster.BlendDst} ({raster.Blend})")
            : "Off";
        KV(paper, font, "Blend", blendStr);
        KV(paper, font, "ColorMask", raster.ColorMask.ToString());
        KV(paper, font, "ZTest", raster.DepthTest ? raster.Depth.ToString() : "Off");
        KV(paper, font, "ZWrite", raster.DepthWrite ? "On" : "Off");
        KV(paper, font, "Cull / Fill", $"{raster.CullFace} / {raster.FillMode} ({raster.Winding})");
        if (raster.StencilEnabled)
            KV(paper, font, "Stencil", $"{raster.StencilFunc} Ref {raster.StencilRef} (R:0x{raster.StencilReadMask:X2} W:0x{raster.StencilWriteMask:X2})");

        KV(paper, font, "Topology", snap.Topology.ToString());
        int tris = ann is { TriangleCount: > 0 } ? ann.TriangleCount : (int)(snap.IndexCount / 3);
        KV(paper, font, "Indices / Tris", $"{snap.IndexCount} indices ({tris} tris)");
        if (snap.InstanceCount > 1)
            KV(paper, font, "Instances", snap.InstanceCount.ToString());
        if (!string.IsNullOrEmpty(snap.ShaderLabel))
            KV(paper, font, "Variant", snap.ShaderLabel);
    }

    // ── Property foldouts ─────────────────────────────────────────────────────────

    private void DrawPropertyFoldouts(Paper paper, FontFile font, GpuStateSnapshot snap)
    {
        DrawAnnotation? ann = snap.Annotation;

        FoldSection(paper, "fd_meshes", "Meshes & Geometry", () =>
        {
            string meshLabel = ann?.MeshName is { Length: > 0 } m ? m : "(none)";
            KVLink(paper, font, "Mesh", meshLabel, ann != null && ann.MeshAssetId != Guid.Empty ? () => Selection.Ping(ann.MeshAssetId) : null);
            if (ann != null && ann.SubMeshIndex >= 0)
                KV(paper, font, "SubMesh", ann.SubMeshIndex.ToString());
            KV(paper, font, "Topology", snap.Topology.ToString());
            if (ann != null && ann.VertexCount > 0)
                KV(paper, font, "Vertices", ann.VertexCount.ToString());
            int tris = ann is { TriangleCount: > 0 } ? ann.TriangleCount : (int)(snap.IndexCount / 3);
            KV(paper, font, "Triangles", tris.ToString());
            KV(paper, font, "Indices", $"{snap.IndexCount} ({(snap.Index32Bit ? "32-bit" : "16-bit")})");
            if (snap.StartIndex > 0 || snap.BaseVertex != 0)
                KV(paper, font, "Start / BaseVertex", $"{snap.StartIndex} / {snap.BaseVertex}");
            if (snap.DrawArraysFirst > 0)
                KV(paper, font, "First Vertex", snap.DrawArraysFirst.ToString());
            KV(paper, font, "Instances", Math.Max(1u, snap.InstanceCount).ToString());
            if (ann != null && !string.IsNullOrEmpty(ann.VertexLayout))
                KV(paper, font, "Vertex Layout", ann.VertexLayout);
        });

        FoldSection(paper, "fd_kw", "Keywords (Local / Global / Variant)", () =>
        {
            bool any = false;
            if (ann?.Keywords is { Length: > 0 } localKws)
            {
                KV(paper, font, "Local", string.Join(" ", localKws));
                any = true;
            }
            if (ann?.GlobalKeywords is { Length: > 0 } globalKws)
            {
                KV(paper, font, "Global", string.Join(" ", globalKws));
                any = true;
            }
            if (!string.IsNullOrEmpty(snap.VariantKeywords))
            {
                KV(paper, font, "Compiled Variant", snap.VariantKeywords);
                any = true;
            }
            if (!any) Line(paper, font, "(none)");
        });

        FoldSection(paper, "fd_tex", "Textures", () =>
        {
            bool any = false;
            any |= DrawPropertyStateTextures(paper, font, snap.MaterialProperties, "");
            any |= DrawPropertyStateTextures(paper, font, snap.InstanceProperties, "(inst) ");
            foreach (KeyValuePair<string, string> kv in snap.UniformTextures)
            {
                KV(paper, font, kv.Key, kv.Value);
                any = true;
            }
            if (!any) Line(paper, font, "(none)");
        });

        FoldSection(paper, "fd_vals", "Colors / Ints / Floats / Vectors / Matrices", () =>
        {
            bool any = false;
            any |= DrawPropertyStateValues(paper, font, snap.MaterialProperties, "");
            any |= DrawPropertyStateValues(paper, font, snap.InstanceProperties, "(inst) ");
            any |= DrawPropertyStateValues(paper, font, snap.Globals, "(global) ");

            foreach (KeyValuePair<string, int> kv in snap.UniformInts)
            { KV(paper, font, kv.Key, kv.Value.ToString()); any = true; }
            foreach (KeyValuePair<string, float> kv in snap.UniformFloats)
            { KV(paper, font, kv.Key, $"{kv.Value:0.####}"); any = true; }
            foreach (KeyValuePair<string, Float2> kv in snap.UniformVec2)
            { KV(paper, font, kv.Key, FormatVec2(kv.Value)); any = true; }
            foreach (KeyValuePair<string, Float3> kv in snap.UniformVec3)
            { KV(paper, font, kv.Key, FormatVec3(kv.Value)); any = true; }
            foreach (KeyValuePair<string, Float4> kv in snap.UniformVec4)
            { KV(paper, font, kv.Key, FormatVec4(kv.Value)); any = true; }
            foreach (KeyValuePair<string, Float4x4> kv in snap.UniformMatrices)
            { KVMatrix(paper, font, kv.Key, kv.Value); any = true; }

            if (!any) Line(paper, font, "(none)");
        });

        FoldSection(paper, "fd_bufs", "Buffers", () =>
        {
            bool any = false;
            if (snap.MaterialProperties != null)
            {
                foreach (KeyValuePair<string, GraphicsBuffer> kv in snap.MaterialProperties._buffers)
                { KV(paper, font, kv.Key, kv.Value == null ? "(null)" : $"Buffer#{kv.Value.Handle} {kv.Value.SizeInBytes}B"); any = true; }
            }
            if (snap.InstanceProperties != null)
            {
                foreach (KeyValuePair<string, GraphicsBuffer> kv in snap.InstanceProperties._buffers)
                { KV(paper, font, "(inst) " + kv.Key, kv.Value == null ? "(null)" : $"Buffer#{kv.Value.Handle} {kv.Value.SizeInBytes}B"); any = true; }
            }
            foreach (KeyValuePair<string, string> kv in snap.UniformBuffers)
            {
                if (!kv.Key.StartsWith("global:", StringComparison.Ordinal))
                    continue;
                KV(paper, font, kv.Key["global:".Length..], kv.Value);
                any = true;
            }
            if (!any) Line(paper, font, "(none)");
        });

        FoldSection(paper, "fd_cbuffers", "Constant Buffers", () =>
        {
            bool any = false;
            foreach (KeyValuePair<string, string> kv in snap.UniformBuffers)
            {
                if (kv.Key.StartsWith("global:", StringComparison.Ordinal))
                    continue;
                KV(paper, font, kv.Key, kv.Value);
                any = true;
            }
            if (!any) Line(paper, font, "(none)");
        });

        if (_showRasterSection)
        {
            RasterizerState raster = snap.Raster;
            FoldSection(paper, "fd_raster", "Rasterizer State", () =>
            {
                KV(paper, font, "Color Blend", $"{raster.DoBlend}  Src {raster.BlendSrc}  Dst {raster.BlendDst}  Op {raster.Blend}");
                KV(paper, font, "Alpha Blend", $"{raster.BlendSrcAlpha}  Dst {raster.BlendDstAlpha}  Op {raster.BlendAlpha}");
                KV(paper, font, "Color Mask", raster.ColorMask.ToString());
                KV(paper, font, "Depth", $"Test {raster.DepthTest}  Write {raster.DepthWrite}  Func {raster.Depth}");
                KV(paper, font, "Cull / Fill", $"{raster.CullFace}  Fill {raster.FillMode}  Winding {raster.Winding}");
                KV(paper, font, "Stencil", $"{raster.StencilEnabled}  Func {raster.StencilFunc}  Ref {raster.StencilRef}");
                KV(paper, font, "Stencil Masks", $"Read 0x{raster.StencilReadMask:X2}  Write 0x{raster.StencilWriteMask:X2}");
                KV(paper, font, "Stencil Ops", $"Pass {raster.StencilPassOp}  Fail {raster.StencilFailOp}  ZFail {raster.StencilZFailOp}");
                KV(paper, font, "Scissor", snap.ScissorEnabled
                    ? $"Enabled ({snap.ScissorX}, {snap.ScissorY}, {snap.ScissorW}, {snap.ScissorH})"
                    : "Disabled");
            });
        }
    }

    private bool DrawPropertyStateTextures(Paper paper, FontFile font, PropertyState? state, string prefix)
    {
        if (state == null) return false;
        bool any = false;
        foreach (KeyValuePair<string, AssetRef<Texture2D>> kv in state._textures)
        {
            Texture2D? tex = kv.Value.Res;
            Action? ping = kv.Value.AssetID != Guid.Empty ? () => Selection.Ping(kv.Value.AssetID) : null;
            string label = tex == null ? "(null)" : $"{tex.Name} {tex.Width}x{tex.Height} {tex.ImageFormat}";
            KVLink(paper, font, prefix + kv.Key, label, ping);
            any = true;
        }
        foreach (KeyValuePair<string, AssetRef<Texture3D>> kv in state._textures3D)
        {
            Texture3D? tex = kv.Value.Res;
            Action? ping = kv.Value.AssetID != Guid.Empty ? () => Selection.Ping(kv.Value.AssetID) : null;
            string label = tex == null ? "(null)" : $"3D {tex.Name} {tex.Width}x{tex.Height}x{tex.Depth}";
            KVLink(paper, font, prefix + kv.Key, label, ping);
            any = true;
        }
        foreach (KeyValuePair<string, AssetRef<Texture2DArray>> kv in state._textures2DArray)
        {
            Texture2DArray? tex = kv.Value.Res;
            Action? ping = kv.Value.AssetID != Guid.Empty ? () => Selection.Ping(kv.Value.AssetID) : null;
            string label = tex == null ? "(null)" : $"2DArray {tex.Name} {tex.Width}x{tex.Height} [{tex.Layers}]";
            KVLink(paper, font, prefix + kv.Key, label, ping);
            any = true;
        }
        foreach (KeyValuePair<string, AssetRef<Cubemap>> kv in state._texturesCube)
        {
            Cubemap? tex = kv.Value.Res;
            Action? ping = kv.Value.AssetID != Guid.Empty ? () => Selection.Ping(kv.Value.AssetID) : null;
            string label = tex == null ? "(null)" : $"Cube {tex.Name} {tex.Size}x{tex.Size}";
            KVLink(paper, font, prefix + kv.Key, label, ping);
            any = true;
        }
        return any;
    }

    private bool DrawPropertyStateValues(Paper paper, FontFile font, PropertyState? state, string prefix)
    {
        if (state == null) return false;
        bool any = false;
        foreach (KeyValuePair<string, Color> kv in state._colors)
        { KVColor(paper, font, prefix + kv.Key, kv.Value); any = true; }
        foreach (KeyValuePair<string, int> kv in state._ints)
        { KV(paper, font, prefix + kv.Key, kv.Value.ToString()); any = true; }
        foreach (KeyValuePair<string, float> kv in state._floats)
        { KV(paper, font, prefix + kv.Key, $"{kv.Value:0.####}"); any = true; }
        foreach (KeyValuePair<string, Float2> kv in state._vectors2)
        { KV(paper, font, prefix + kv.Key, FormatVec2(kv.Value)); any = true; }
        foreach (KeyValuePair<string, Float3> kv in state._vectors3)
        { KV(paper, font, prefix + kv.Key, FormatVec3(kv.Value)); any = true; }
        foreach (KeyValuePair<string, Float4> kv in state._vectors4)
        { KV(paper, font, prefix + kv.Key, FormatVec4(kv.Value)); any = true; }
        foreach (KeyValuePair<string, Float4x4> kv in state._matrices)
        { KVMatrix(paper, font, prefix + kv.Key, kv.Value); any = true; }
        foreach (KeyValuePair<string, float[]> kv in state._floatArr)
        { KV(paper, font, prefix + kv.Key, $"float[{kv.Value?.Length ?? 0}]"); any = true; }
        foreach (KeyValuePair<string, Float4[]> kv in state._vector4Arr)
        { KV(paper, font, prefix + kv.Key, $"float4[{kv.Value?.Length ?? 0}]"); any = true; }
        foreach (KeyValuePair<string, Float4x4[]> kv in state._matrixArr)
        { KV(paper, font, prefix + kv.Key, $"mat4[{kv.Value?.Length ?? 0}]"); any = true; }
        return any;
    }

    // ── Row helpers (deterministic ordinal IDs — no text-hash collisions) ────────

    private void FoldSection(Paper paper, string id, string title, Action body, bool defaultExpanded = false)
    {
        bool expanded = _foldStates.TryGetValue(id, out bool stored) ? stored : defaultExpanded;
        Origami.Foldout(paper, id, title)
            .Expanded(expanded, v => _foldStates[id] = v)
            .Body(body);
    }

    private void KV(Paper paper, FontFile font, string key, string value)
    {
        int ordinal = _rowOrdinal++;
        using (paper.Row($"fd_kv_{ordinal}").Width(UnitValue.StretchOne).Height(18).Enter())
        {
            paper.Box($"fd_kvk_{ordinal}").Width(156)
                .Text(key, font).TextColor(EditorTheme.Ink300)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();
            paper.Box($"fd_kvv_{ordinal}").Width(UnitValue.StretchOne)
                .Text(value, EditorTheme.FontMono ?? font).TextColor(EditorTheme.Ink500)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();
        }
    }

    private void KVLink(Paper paper, FontFile font, string key, string value, Action? onClick)
    {
        if (onClick == null)
        {
            KV(paper, font, key, value);
            return;
        }
        int ordinal = _rowOrdinal++;
        using (paper.Row($"fd_kv_{ordinal}").Width(UnitValue.StretchOne).Height(18).Enter())
        {
            paper.Box($"fd_kvk_{ordinal}").Width(156)
                .Text(key, font).TextColor(EditorTheme.Ink300)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();
            paper.Box($"fd_kvv_{ordinal}").Width(UnitValue.StretchOne)
                .Text(value, EditorTheme.FontMono ?? font).TextColor(EditorTheme.AccentText)
                .Hovered.BackgroundColor(EditorTheme.Hover).End()
                .FontSize(EditorTheme.FontSizeSmall).Alignment(PaperTextAlignment.MiddleLeft).TextTruncate()
                .OnClick(_ => onClick());
        }
    }

    private void KVColor(Paper paper, FontFile font, string key, Color c)
    {
        int ordinal = _rowOrdinal++;
        byte r = (byte)Math.Clamp((int)MathF.Round(c.R * 255f), 0, 255);
        byte g = (byte)Math.Clamp((int)MathF.Round(c.G * 255f), 0, 255);
        byte b = (byte)Math.Clamp((int)MathF.Round(c.B * 255f), 0, 255);
        using (paper.Row($"fd_kv_{ordinal}").Width(UnitValue.StretchOne).Height(18).RowBetween(6).Enter())
        {
            paper.Box($"fd_kvk_{ordinal}").Width(150)
                .Text(key, font).TextColor(EditorTheme.Ink300)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();
            paper.Box($"fd_kvc_{ordinal}").Width(14).Height(12).Margin(0, 0, 3, 3).Rounded(2)
                .BackgroundColor(System.Drawing.Color.FromArgb(255, r, g, b)).IsNotInteractable();
            paper.Box($"fd_kvv_{ordinal}").Width(UnitValue.StretchOne)
                .Text($"({c.R:0.###}, {c.G:0.###}, {c.B:0.###}, {c.A:0.###})", EditorTheme.FontMono ?? font)
                .TextColor(EditorTheme.Ink500).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(PaperTextAlignment.MiddleLeft).TextTruncate();
        }
    }

    private void KVMatrix(Paper paper, FontFile font, string key, Float4x4 m)
    {
        KV(paper, font, key, $"[{m.c0.X:0.##}, {m.c1.X:0.##}, {m.c2.X:0.##}, {m.c3.X:0.##}]");
        KV(paper, font, "", $"[{m.c0.Y:0.##}, {m.c1.Y:0.##}, {m.c2.Y:0.##}, {m.c3.Y:0.##}]");
        KV(paper, font, "", $"[{m.c0.Z:0.##}, {m.c1.Z:0.##}, {m.c2.Z:0.##}, {m.c3.Z:0.##}]");
        KV(paper, font, "", $"[{m.c0.W:0.##}, {m.c1.W:0.##}, {m.c2.W:0.##}, {m.c3.W:0.##}]");
    }

    private void Line(Paper paper, FontFile font, string text)
    {
        int ordinal = _rowOrdinal++;
        paper.Box($"fd_line_{ordinal}").Width(UnitValue.StretchOne).Height(18)
            .Text(text, font).TextColor(EditorTheme.Ink300)
            .FontSize(EditorTheme.FontSizeSmall).Alignment(PaperTextAlignment.MiddleLeft);
    }

    private static string FormatStencil(int stencil) =>
        $"(0b{Convert.ToString(stencil & 0xFF, 2).PadLeft(8, '0')}) {stencil}";

    private static string FormatVec2(Float2 v) => $"{v.X:0.###}, {v.Y:0.###}";
    private static string FormatVec3(Float3 v) => $"{v.X:0.###}, {v.Y:0.###}, {v.Z:0.###}";
    private static string FormatVec4(Float4 v) => $"{v.X:0.###}, {v.Y:0.###}, {v.Z:0.###}, {v.W:0.###}";
}
