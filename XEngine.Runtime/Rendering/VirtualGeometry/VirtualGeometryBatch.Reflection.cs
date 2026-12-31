// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering.VirtualGeometry;

/// <summary>
/// Horizontal planar mirror with a known receiver height interval. Axes and
/// optical half-angle tangents describe the unreflected perspective camera.
/// Jitter is in normalized image units along the camera's right and up axes.
/// SampleRadius must enclose all reflection lookups in normalized UV, including
/// ripples, filter taps and antialiasing. All samplers must clamp at the edges.
/// </summary>
public readonly record struct PlanarReflectionView(
    Float3 Eye, Float3 Forward, Float3 Right, Float3 Up, Float2 HalfTangents,
    float Near, float Far, Float2 Jitter, float Height, Float2 ReceiverHeights, Float2 SampleRadius)
{
    /// <summary>Maximum optical depth at which the effect samples this
    /// reflection, or zero to include the full depth range.</summary>
    public float ReceiverFar { get; init; }

    /// <summary>Minimum absolute Y of the normalized world normal at a
    /// receiver. Positive values require the camera's encoded view normals.</summary>
    public float MinimumUp { get; init; }

    internal bool Valid =>
        MinimumUp is >= 0 and <= 1 && ReceiverFar >= 0 && float.IsFinite(ReceiverFar) &&
        Near > 0 && Far > Near && HalfTangents.X > 0 && HalfTangents.Y > 0 &&
        ReceiverHeights.X <= ReceiverHeights.Y && SampleRadius.X >= 0 && SampleRadius.Y >= 0 &&
        float.IsFinite(Near + Far + HalfTangents.X + HalfTangents.Y + Height +
            ReceiverHeights.X + ReceiverHeights.Y + SampleRadius.X + SampleRadius.Y + Jitter.X + Jitter.Y) &&
        float.IsFinite(Float3.Dot(Eye, Eye)) &&
        MathF.Abs(Float3.Dot(Forward, Forward) - 1) < .001f &&
        MathF.Abs(Float3.Dot(Right, Right) - 1) < .001f &&
        MathF.Abs(Float3.Dot(Up, Up) - 1) < .001f &&
        MathF.Abs(Float3.Dot(Right, Up)) < .001f && MathF.Abs(Float3.Dot(Right, Forward)) < .001f &&
        MathF.Abs(Float3.Dot(Up, Forward)) < .001f;
}

public sealed partial class VirtualGeometryBatch
{
    private GraphicsBuffer? _planeTiles, _planeView;
    private ReflectionKernels? _reflectionKernels;
    private const int PlaneWords = 2 * 32 * 32;
    private const int ViewVectors = 7;
    private const int PlaneBytes = PlaneWords * sizeof(uint) + ViewVectors * 16;

    private sealed record ReflectionKernels(ShaderVariant Coverage, ShaderVariant Prefix, ShaderVariant Test)
    {
        internal static ReflectionKernels Load()
        {
            var shader = Shader.LoadDefault(DefaultShader.VirtualGeometryCull);
            ShaderVariant Kernel(string name)
            {
                if (!shader.GetPass(name).TryGetVariant(null, out var variant) || variant == null)
                    throw new InvalidOperationException($"Missing virtual geometry kernel: {name}.");
                return variant;
            }
            return new(Kernel("ReceiverCoverage"), Kernel("ReceiverPrefix"), Kernel("CullReceiverSections"));
        }
    }

    /// <summary>
    /// Draw a single reflected view, excluding whole sections whose projected
    /// instance box cannot contribute at any receiver pixel. Use standard
    /// unmodified VirtualGeometryInstance positions, a non-jittered mirror,
    /// a matching viewport and the displayed camera's current depth and normals.
    /// Use a separate batch if the prepass also filters the primary cut. Falls
    /// back to DrawPass for unsupported backends, invalid views and spill.
    /// </summary>
    public void DrawPlanarReflection(CommandBuffer command, string passName,
        RenderTexture depthNormals, in PlanarReflectionView view)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(depthNormals);
        ArgumentException.ThrowIfNullOrWhiteSpace(passName);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var device = Graphics.BackendDevice;
        var backend = device?.Backend;
        if (!_storage.FilterReflections || !SectionFilteringEnabled || _textures != null ||
            _storage.FilterVisibleSections != SectionFilter.Disabled ||
            backend is not (GraphicsBackend.WebGPU or GraphicsBackend.Vulkan) ||
            device!.Capabilities.DisableVirtualGeometryCompaction ||
            !view.Valid || !CanCompact || depthNormals.Width < 32 || depthNormals.Height < 32 ||
            depthNormals.SampleCount > 1 || depthNormals.InternalDepth == null || depthNormals.InternalTextures.Length == 0)
        {
            DrawPass(command, passName);
            return;
        }

        var cameraDepth = depthNormals.InternalDepth;
        var kernels = _reflectionKernels ??= ReflectionKernels.Load();
        _visible ??= Graphics.CreateBuffer(BufferType.StructuredBuffer, new uint[VisibilityFlags]);
        if (_planeTiles == null)
        {
            _planeTiles = Graphics.CreateBuffer(BufferType.StructuredBuffer, new uint[PlaneWords]);
            _planeView = Graphics.CreateBuffer(BufferType.StructuredBuffer, new Float4[ViewVectors], dynamic: true);
            VirtualGeometrySystem.TrackPageBytes(PlaneBytes);
        }
        // Two texels cover tile rounding and the bilinear footprint. The
        // current projection jitter moves the sample relative to its pixel.
        var pad = new Float2(MathF.Abs(view.Jitter.X) + 2f / cameraDepth.Width,
            MathF.Abs(view.Jitter.Y) + 2f / cameraDepth.Height) + view.SampleRadius;
        Span<Float4> info = stackalloc Float4[ViewVectors];
        info[0] = new(view.Eye, view.Near);
        info[1] = new(view.Forward, view.Far);
        info[2] = new(view.Right, view.HalfTangents.X);
        info[3] = new(view.Up, view.HalfTangents.Y);
        info[4] = new(view.ReceiverHeights.X, view.ReceiverHeights.Y, pad.X, pad.Y);
        info[5] = new(view.Jitter.X, view.Jitter.Y, 2f * ShadowAtlas.GetProjectedYScale(), view.Height);
        info[6] = new(view.ReceiverFar > 0 ? view.ReceiverFar : view.Far,
            MathF.Max(0, view.MinimumUp - .003f), 0, 0);
        command.UpdateBuffer<Float4>(_planeView!, info);

        for (var part = this; part != null; part = part.NextExclusive)
            if (part.CanCompact && part._dirty) part.PrepareInput(command, false);
        command.SetComputeShader(kernels.Coverage);
        command.SetTexture("_CameraDepthTexture", cameraDepth);
        command.SetTexture("_CameraNormalsTexture", depthNormals.MainTexture);
        command.SetBuffer("_VgPlaneView", _planeView!);
        command.SetBuffer("_VgTiles", _planeTiles);
        command.DispatchCompute(32, 32, 1);
        command.ResourceBarrier(GpuBarrierKind.ComputeToCompute, _planeTiles);

        command.SetComputeShader(kernels.Prefix);
        command.SetBuffer("_VgTiles", _planeTiles);
        command.DispatchCompute(1, 1, 1);
        command.ResourceBarrier(GpuBarrierKind.ComputeToCompute, _planeTiles);

        // Every published section is written, including explicit zeros.
        // No readback or previous-frame visibility can affect this draw.
        for (var part = this; part != null; part = part.NextExclusive)
        {
            if (!part.CanCompact) continue;
            command.SetComputeShader(kernels.Test);
            command.SetBuffer("_PageClusters", part._clusters!);
            command.SetBuffer("_VgSections", part._sections!);
            command.SetBuffer("_VgInstances", _storage.Instances);
            command.SetBuffer("_VgPlaneView", _planeView!);
            command.SetBuffer("_VgTiles", _planeTiles);
            command.SetBuffer("_VgVisible", _visible);
            command.DispatchCompute(((uint)part.PublishedSections + 127) / 128, 1, 1);
        }
        command.ResourceBarrier(GpuBarrierKind.ComputeToCompute, _visible);
        CompactFlags(command, _kernels ??= VisibilityKernels.Load(), true);
        _pendingExpansion = false;
        for (var part = this; part != null; part = part._hasNext ? part._next : null)
            if (part.PublishedIndices != 0) part.DrawPublished(command, passName, part.CanCompact);
    }

    private void ReleaseReflection()
    {
        if (_planeTiles == null) return;
        Graphics.DeferDispose(_planeTiles);
        Graphics.DeferDispose(_planeView!);
        VirtualGeometrySystem.TrackPageBytes(-PlaneBytes);
    }
}
