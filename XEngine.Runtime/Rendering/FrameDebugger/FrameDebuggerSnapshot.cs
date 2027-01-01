// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Runtime.Resources;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Manages Frame Debugger-owned render-target snapshots captured at the exact selected event
/// boundary (and optionally the previous event for pixel diffing). Captures run outside any
/// tracked scope so they are never recorded or truncated, isolating preview readback from
/// transient RT pool reuse, MSAA sampling limits, depth-only targets, and post-scope restores.
/// </summary>
internal sealed class FrameDebuggerSnapshotStore : IDisposable
{
    private RenderTexture?[] _colorSnapshots = new RenderTexture?[Graphics.MaxFramebufferColorAttachments];
    private RenderTexture? _depthSnapshot;
    private RenderTexture? _prevColorSnapshot;

    public int CapturedEventIndex { get; private set; } = -1;
    public int CapturedPrevEventIndex { get; private set; } = -1;
    public int ColorAttachmentCount { get; private set; }
    public bool HasDepthSnapshot => _depthSnapshot is { IsDisposed: false };
    public bool CapturedThisFrame { get; set; }

    public Texture2D? GetColorTexture(int attachmentIndex)
    {
        if ((uint)attachmentIndex >= (uint)_colorSnapshots.Length) return null;
        RenderTexture? rt = _colorSnapshots[attachmentIndex];
        if (rt == null || rt.IsDisposed || rt.InternalTextures.Length == 0) return null;
        Texture2D tex = rt.InternalTextures[0];
        return tex.IsDisposed ? null : tex;
    }

    public Texture2D? GetDepthTexture()
    {
        if (_depthSnapshot == null || _depthSnapshot.IsDisposed || _depthSnapshot.InternalTextures.Length == 0)
            return null;
        Texture2D tex = _depthSnapshot.InternalTextures[0];
        return tex.IsDisposed ? null : tex;
    }

    public Texture2D? GetPrevColorTexture()
    {
        if (_prevColorSnapshot == null || _prevColorSnapshot.IsDisposed || _prevColorSnapshot.InternalTextures.Length == 0)
            return null;
        Texture2D tex = _prevColorSnapshot.InternalTextures[0];
        return tex.IsDisposed ? null : tex;
    }

    public void Invalidate()
    {
        CapturedEventIndex = -1;
        CapturedPrevEventIndex = -1;
        ColorAttachmentCount = 0;
        CapturedThisFrame = false;
    }

    /// <summary>
    /// Captures all color attachments (resolving MSAA if needed) and depth attachment from
    /// <paramref name="source"/> into debugger-owned 1x snapshots. Must execute outside a tracked
    /// Frame Debugger scope (or suspend scope internally) so the snapshot commands are never skipped.
    /// </summary>
    public bool CaptureFrom(RenderTexture source, int eventIndex, bool isPrevEvent)
    {
        if (source == null || source.IsDisposed || Graphics.IsHeadless)
            return false;
        if (source.Width <= 0 || source.Height <= 0)
            return false;

        int w = source.Width;
        int h = source.Height;
        Texture2D[] colors = source.InternalTextures;
        int colorCount = Math.Min(colors.Length, _colorSnapshots.Length);

        if (isPrevEvent)
        {
            if (colorCount > 0 && !colors[0].IsDisposed)
            {
                TextureImageFormat fmt = ResolveColorSnapshotFormat(colors[0].ImageFormat);
                EnsureSnapshot(ref _prevColorSnapshot, w, h, fmt, "FrameDebugger.PrevSnapshot");
                CopyColorAttachment(source, colors[0], _prevColorSnapshot!, attachmentIndex: 0);
                CapturedPrevEventIndex = eventIndex;
                CapturedThisFrame = true;
                return true;
            }
            if (source.HasDepthAttachment && source.InternalDepth != null && !source.InternalDepth.IsDisposed && !source.IsMultisampled)
            {
                EnsureSnapshot(ref _prevColorSnapshot, w, h, TextureImageFormat.Float, "FrameDebugger.PrevDepthSnapshot");
                CopyDepthAttachment(source.InternalDepth, _prevColorSnapshot!);
                CapturedPrevEventIndex = eventIndex;
                CapturedThisFrame = true;
                return true;
            }
            return false;
        }

        ColorAttachmentCount = colorCount;
        for (int i = 0; i < colorCount; i++)
        {
            Texture2D srcColor = colors[i];
            if (srcColor.IsDisposed) continue;
            if (source.IsMultisampled && i > 0) continue;
            TextureImageFormat fmt = ResolveColorSnapshotFormat(srcColor.ImageFormat);
            EnsureSnapshot(ref _colorSnapshots[i], w, h, fmt, $"FrameDebugger.ColorSnapshot[{i}]");
            CopyColorAttachment(source, srcColor, _colorSnapshots[i]!, i);
            if (_colorSnapshots[i]!.InternalTextures.Length > 0)
                _colorSnapshots[i]!.InternalTextures[0].Srgb = srcColor.Srgb;
        }

        for (int i = colorCount; i < _colorSnapshots.Length; i++)
        {
            if (_colorSnapshots[i] is { IsDisposed: false } unused)
            {
                Graphics.DeferDispose(unused);
                _colorSnapshots[i] = null;
            }
        }

        if (source.HasDepthAttachment && source.InternalDepth != null && !source.InternalDepth.IsDisposed && !source.IsMultisampled)
        {
            EnsureSnapshot(ref _depthSnapshot, w, h, TextureImageFormat.Float, "FrameDebugger.DepthSnapshot");
            CopyDepthAttachment(source.InternalDepth, _depthSnapshot!);
        }
        else if (_depthSnapshot is { IsDisposed: false })
        {
            Graphics.DeferDispose(_depthSnapshot);
            _depthSnapshot = null;
        }

        CapturedEventIndex = eventIndex;
        CapturedThisFrame = true;
        return colorCount > 0 || HasDepthSnapshot;
    }

    private static void CopyColorAttachment(RenderTexture sourceRt, Texture2D srcTex, RenderTexture dstRt, int attachmentIndex)
    {
        using CommandBuffer cmd = Graphics.GetCommandBuffer("FrameDebugger.EventSnapshot");
        if (sourceRt.IsMultisampled)
        {
            if (attachmentIndex == 0 && sourceRt.InternalTextures.Length == 1)
                cmd.ResolveTexture(sourceRt, dstRt);
        }
        else
        {
            cmd.Blit(srcTex, dstRt);
        }
        Graphics.Submit(cmd);
    }

    private static void CopyDepthAttachment(Texture2D depthTex, RenderTexture dstRt)
    {
        using CommandBuffer cmd = Graphics.GetCommandBuffer("FrameDebugger.DepthSnapshot");
        cmd.Blit(depthTex, dstRt);
        Graphics.Submit(cmd);
    }

    private static void EnsureSnapshot(ref RenderTexture? slot, int w, int h, TextureImageFormat fmt, string debugName)
    {
        if (slot != null && !slot.IsDisposed && slot.Width == w && slot.Height == h
            && slot.InternalTextures.Length > 0 && slot.InternalTextures[0].ImageFormat == fmt)
            return;

        if (slot is { IsDisposed: false })
            Graphics.DeferDispose(slot);

        slot = new RenderTexture(w, h, false, [fmt]);
        slot.SetDebugName(debugName);
    }

    internal static TextureImageFormat ResolveColorSnapshotFormat(TextureImageFormat src) => src switch
    {
        TextureImageFormat.Float or TextureImageFormat.Float2 or TextureImageFormat.Float3 or TextureImageFormat.Float4 => TextureImageFormat.Float4,
        _ => TextureImageFormat.Color4b,
    };

    public void Dispose()
    {
        for (int i = 0; i < _colorSnapshots.Length; i++)
        {
            if (_colorSnapshots[i] is { IsDisposed: false } rt)
                Graphics.DeferDispose(rt);
            _colorSnapshots[i] = null;
        }
        if (_depthSnapshot is { IsDisposed: false })
            Graphics.DeferDispose(_depthSnapshot);
        _depthSnapshot = null;
        if (_prevColorSnapshot is { IsDisposed: false })
            Graphics.DeferDispose(_prevColorSnapshot);
        _prevColorSnapshot = null;
        Invalidate();
    }
}
