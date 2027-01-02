// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Threading;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;

namespace XEngine.Runtime.Rendering.VirtualGeometry;

public sealed partial class VirtualGeometryBatch
{
    // Skip the extra pass-eligibility walk entirely in scenes without opted-in batches.
    private static int s_visibilityOwners;
    private const int MaxVisibilityPages = 16;
    private const int VisibilityFlags = MaxVisibilityPages * 65536;
    private const int ScanWidth = 256;
    private readonly int _partition;
    private GraphicsBuffer? _visible, _addresses, _arguments;
    private int _addressCapacity;
    private IndexSlot? _secondary;
    private int _spareSlots;
    private IndexSlot ColorSlot => _secondary ?? _slot;
    internal GraphicsVertexArray VisibleArray => ColorSlot.Array!;

    // Ordinary partitions grow from the front of the view's existing index
    // budget. Cached color buffers grow from the back. As the view widens,
    // transfer any colliding secondary allocation to the new primary slot.
    // A shared scratch tail always has priority over caching the color draw.
    private IndexSlot ClaimExpansionSlot()
    {
        if (_storage.FilterVisibleSections != SectionFilter.Disabled && _textures == null)
        {
            _root._spareSlots = _remainingSlots;
            if (_remainingSlots < _partition && _remainingSlots < MaxVisibilityPages)
            {
                var previous = _root;
                for (int i = 0; i < _remainingSlots; ++i) previous = previous._next!;
                if (previous._secondary is { } available)
                {
                    previous._secondary = null;
                    return available;
                }
            }
        }
        return new IndexSlot();
    }
    private long _visibilityBytes;
    private VisibilityKernels? _kernels;

    /// <summary>Temporarily bypass compaction for this root, for example to
    /// compare the same cut before and after filtering. Does not enable
    /// compaction if Storage.FilterVisibleSections is disabled.</summary>
    public bool SectionFilteringEnabled { get; set; } = true;
    internal long VisibilityPasses { get; private set; }
    private bool _lastDense;

    // Fixed work scales with the target area, while vertex work scales
    // with the number of selected triangles. Hysteresis avoids switching
    // the attachment layout when moving near a density boundary.
    internal static bool IsDense(int triangles, int width, int height, bool previous) =>
        width > 0 && height > 0 && triangles / (previous ? 2L : 3L) >= (long)width * height;

    private int DrawBoundaries => (_storage.FilterVisibleSections != SectionFilter.Disabled || _storage.FilterReflections) &&
        _textures == null && _draws.Length <= 65535 &&
        _partition < MaxVisibilityPages ? _draws.Length : 0;
    private uint VisibilityHeader => DrawBoundaries == 0 ? 0 :
        ((uint)(_partition + 1) << 16) | (uint)DrawBoundaries;
    private bool CanCompact => DrawBoundaries != 0 && PublishedIndices > 0 && _ownsSlot &&
        (_remainingSlots != 0 || !_hasNext);

    internal bool CapturesSections(VirtualGeometryBatch? root) => _root == root && DrawBoundaries != 0;
    internal bool CanDrawVisible(VirtualGeometryBatch? root) =>
        CapturesSections(root) && ColorSlot.Contents == this && ColorSlot.Filtered;

    private sealed record VisibilityKernels(ShaderVariant Clear, ShaderVariant Mark, ShaderVariant Scan,
        ShaderVariant Arguments, ShaderVariant Expand)
    {
        internal static VisibilityKernels Load()
        {
            var shader = Shader.LoadDefault(DefaultShader.VirtualGeometryCull);
            ShaderVariant Kernel(string name)
            {
                var pass = shader.GetPass(name);
                if (!pass.TryGetVariant(null, out var variant) || variant == null)
                    throw new InvalidOperationException($"Missing virtual geometry kernel: {name}.");
                return variant;
            }
            return new(Kernel("ClearVisibleSections"), Kernel("MarkVisibleSections"),
                Kernel("ScanVisibleSections"), Kernel("VisibleSectionArgs"), Kernel("ExpandVisibleSections"));
        }
    }

    // The ID space is local to one published batch. The ordinary draw path
    // remains valid with mixed cameras, shared scratch slots and other passes.
    internal static VirtualGeometryBatch? VisibilityOwner(List<IRenderable> renderables, bool[]? culled,
        Camera? camera = null, int width = 0, int height = 0)
    {
        if (Volatile.Read(ref s_visibilityOwners) == 0 || Graphics.MaxFramebufferColorAttachments < 3 ||
            Graphics.BackendDevice?.Backend is not (GraphicsBackend.WebGPU or GraphicsBackend.Vulkan) ||
            Graphics.BackendDevice.Capabilities.DisableVirtualGeometryCompaction)
            return null;
        VirtualGeometryBatch? owner = null;
        bool any = false;
        for (int i = 0; i < renderables.Count; i++)
        {
            if ((culled != null && culled[i]) || renderables[i] is not BatchDraw draw || draw.Count == 0) continue;
            var part = draw.Batch;
            if (part._storage.FilterVisibleSections == SectionFilter.Disabled ||
                !part._root.SectionFilteringEnabled || part.DrawBoundaries == 0 ||
                (owner != null && owner != part._root)) return null;
            if (owner == null)
            {
                owner = part._root;
                if (owner._storage.FilterVisibleSections == SectionFilter.Automatic)
                {
                    owner._lastDense = camera?.WorldBudget.Current.PreferSectionFiltering == true &&
                        IsDense(owner.VisibleTriangles, width, height, owner._lastDense);
                    if (!owner._lastDense) return null;
                }
            }
            var material = draw.GetMaterial();
            if (material.IsNotValid() || !material.PrepareRenderAssets()) return null;
            var shader = material.Shader;
            // Use the same queue overrides as DrawRenderables. A visible-sections
            // variant on its own is insufficient: with no matching prepass,
            // the indirect draw would incorrectly discard the entire material.
            int prepasses = 0, opaque = 0;
            foreach (var candidate in shader.PassArray)
            {
                if (candidate.HasCompute && !candidate.HasHlslGraphics) continue;
                if (candidate.IsDrawnFor(material, "LightMode", "Prepass", true)) prepasses++;
                if (candidate.IsDrawnFor(material, "RenderOrder", "Opaque", true)) opaque++;
            }
            if (opaque == 0 && prepasses == 0) continue;
            int pass = shader.GetPassIndex("VisibleSections");
            if (prepasses != 1 || opaque != 1 || pass < 0) return null;
            var ids = shader.GetPass(pass);
            if (!ids.HasTag("LightMode", "VisibleSections") ||
                !ids.TryGetMaterialVariant(material, out var variant) || variant == null) return null;
            any |= part.CanCompact;
        }
        return any ? owner : null;
    }

    // A stationary view can reuse a published cut. Restore its full indices
    // as one compute phase before binding any prepass attachments.
    internal void PrepareCoverage(CommandBuffer cmd) => PrepareExpansion(cmd);

    internal void BindVisibility(CommandBuffer cmd) => cmd.SetBuffer("_VgPageHeader", _clusters!, 14);

    private void ReserveVisibility()
    {
        int needed = PublishedWorkgroups + (PublishedWorkgroups + ScanWidth - 1) / ScanWidth;
        if (_addressCapacity < needed)
        {
            _addressCapacity = Grow(needed, 512 * (ScanWidth + 1));
            if (_addresses != null) Graphics.DeferDispose(_addresses);
            _addresses = Graphics.CreateBuffer(BufferType.StructuredBuffer, new uint[_addressCapacity]);
        }
        _arguments ??= Graphics.CreateBuffer(BufferType.IndirectBuffer, new uint[5 * _draws.Length]);
        long total = sizeof(uint) * ((long)_addressCapacity + 5L * _draws.Length +
            (_visible == null ? 0 : VisibilityFlags));
        VirtualGeometrySystem.TrackPageBytes(total - _visibilityBytes);
        _visibilityBytes = total;
    }

    // These commands are issued after the depth prepass and before any
    // color draw. No data is read back and no earlier camera is consulted.
    internal void CompactVisible(CommandBuffer cmd, Texture2D coverage)
    {
        var kernels = _kernels ??= VisibilityKernels.Load();
        _visible ??= Graphics.CreateBuffer(BufferType.StructuredBuffer, new uint[VisibilityFlags]);
        cmd.SetComputeShader(kernels.Clear);
        cmd.SetBuffer("_VgVisible", _visible);
        cmd.DispatchCompute(VisibilityFlags / ScanWidth, 1, 1);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeToCompute, _visible);

        cmd.SetComputeShader(kernels.Mark);
        cmd.SetTexture("_VgCoverage", coverage);
        cmd.SetBuffer("_VgVisible", _visible);
        cmd.DispatchCompute(((uint)coverage.Width + 15) / 16, ((uint)coverage.Height + 15) / 16, 1);
        cmd.ResourceBarrier(GpuBarrierKind.ComputeToCompute, _visible);

        CompactFlags(cmd, kernels, false);
    }

    private void CompactFlags(CommandBuffer cmd, VisibilityKernels kernels, bool reflected)
    {
        for (var part = this; part != null; part = part.NextExclusive)
        {
            if (!part.CanCompact || (!reflected && part._slot.Contents != part)) continue;
            part.ReserveVisibility();
            cmd.SetComputeShader(kernels.Scan);
            cmd.SetBuffer("_PageClusters", part._clusters!);
            cmd.SetBuffer("_VgVisible", _visible!);
            cmd.SetBuffer("_VgAddresses", part._addresses!);
            cmd.DispatchCompute(((uint)part.PublishedWorkgroups + ScanWidth - 1) / ScanWidth, 1, 1);
            cmd.ResourceBarrier(GpuBarrierKind.ComputeToCompute, part._addresses!);

            cmd.SetComputeShader(kernels.Arguments);
            cmd.SetBuffer("_PageClusters", part._clusters!);
            cmd.SetBuffer("_VgAddresses", part._addresses!);
            cmd.SetBuffer("_VgArguments", part._arguments!);
            cmd.DispatchCompute(1, 1, 1);
            cmd.ResourceBarrier(GpuBarrierKind.ComputeToCompute, part._addresses!);
            cmd.ResourceBarrier(GpuBarrierKind.ComputeToIndirect, part._arguments!);

            // Retain full prepass indices if a spare slot is available.
            // Under pressure, reuse the same buffer and expand it again
            // before the next unfiltered draw. Both paths preserve order.
            if (!reflected && part._partition < _spareSlots)
            {
                part._secondary ??= new IndexSlot();
                part._secondary.Reserve(part.PublishedIndices, part);
            }
            var color = part.ColorSlot;
            if (color.Contents != null) cmd.ResourceBarrier(GpuBarrierKind.VertexToCompute, color.Buffer!);
            cmd.SetComputeShader(kernels.Expand);
            cmd.SetBuffer("_PageIndices", _storage.Indices);
            cmd.SetBuffer("_PageClusters", part._clusters!);
            cmd.SetBuffer("_VgAddresses", part._addresses!);
            cmd.SetBuffer("_ExpandedIndices", color.Buffer!);
            var grid = ExpansionGrid(part.PublishedWorkgroups);
            cmd.DispatchCompute(grid.X, grid.Y, 1);
            cmd.ResourceBarrier(GpuBarrierKind.ComputeToVertex, color.Buffer!);
            color.Contents = part;
            color.Filtered = true;
            if (reflected)
            {
                RenderStats.RecordVirtualGeometryPages(part.PublishedClusters, part._dirty ?
                    16L * (part.PublishedSections + part.PublishedWorkgroups + 1 + part.DrawBoundaries) : 0L);
                part._dirty = false;
            }
            part.VisibilityPasses++;
        }
    }

    internal GraphicsBuffer VisibleArguments => _arguments!;

    internal void DrawVisible(CommandBuffer cmd, BatchDraw draw) =>
        cmd.DrawIndexedIndirect(VisibleArray, Topology.Triangles, VisibleArguments,
            (uint)draw.GetSubMeshIndex() * (5 * sizeof(uint)), true);

    private void ReleaseVisibility()
    {
        _secondary?.Retire();
        if (_visible != null) Graphics.DeferDispose(_visible);
        if (_addresses != null) Graphics.DeferDispose(_addresses);
        if (_arguments != null) Graphics.DeferDispose(_arguments);
        VirtualGeometrySystem.TrackPageBytes(-_visibilityBytes);
    }
}
