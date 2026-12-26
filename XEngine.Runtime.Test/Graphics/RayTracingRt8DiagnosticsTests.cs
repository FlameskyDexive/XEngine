// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Rendering.RayTracing;
using XEngine.Runtime.RHI;
using XEngine.Runtime.RHI.Shaders;

using Xunit;

namespace XEngine.Runtime.Test.Rhi;

/// <summary>
/// RT-8 acceptance tests covering RenderStats ray-tracing telemetry, StandardRenderPipelineAsset
/// ray-tracing settings &amp; validation, RenderingDebugger RT snapshot + debug view state,
/// FrameDebugger decoding of all 8 ray-tracing opcodes, and ShaderGraph ray-tracing pass metadata.
/// </summary>
public sealed class RayTracingRt8DiagnosticsTests
{
    [Fact]
    public void RenderStats_RecordsAndPromotes_RayTracingTelemetry()
    {
        RenderStats.BeginFrame();
        RenderStats.RecordRayTracing(
            activeBackend: 2,
            instanceCount: 42,
            uniqueBlasCount: 12,
            accelStructMemoryBytes: 8 * 1024 * 1024,
            activeEffectsMask: 0b01_1111,
            sceneSyncMs: 0.35f,
            dispatchRaysCount: 2,
            pathTraceSamples: 64);
        RenderStats.EndFrame();

        RenderStats.Frame last = RenderStats.Last;
        Assert.Equal(2, last.RtActiveBackend);
        Assert.Equal(42, last.RtInstanceCount);
        Assert.Equal(12, last.RtUniqueBlasCount);
        Assert.Equal(8 * 1024 * 1024, last.RtAccelStructMemoryBytes);
        Assert.Equal(0b01_1111, last.RtActiveEffectsMask);
        Assert.InRange(last.RtSceneSyncMs, 0.34f, 0.36f);
        Assert.Equal(2, last.RtDispatchRaysCount);
        Assert.Equal(64, last.PathTraceAccumulatedSamples);

        // Next frame resets all RT telemetry to 0 when RT is inactive (zero-cost idle).
        RenderStats.BeginFrame();
        RenderStats.EndFrame();
        Assert.Equal(0, RenderStats.Last.RtActiveBackend);
        Assert.Equal(0, RenderStats.Last.RtInstanceCount);
        Assert.Equal(0, RenderStats.Last.RtDispatchRaysCount);
    }

    [Fact]
    public void StandardRenderPipelineAsset_ValidatesRayTracingDefaultsAndBounds()
    {
        var asset = new StandardRenderPipelineAsset();
        Assert.False(asset.EnableRayTracing);
        Assert.Equal(RayTracingBackend.Auto, asset.RayTracingBackend);
        Assert.Equal(~0u, asset.RayTracingCullingLayerMask);
        Assert.Equal(0f, asset.RayTracingCullingRadius);
        Assert.Equal(4, asset.RayTracingMaxRecursionDepth);

        // Invalid values clamp cleanly on OnValidate.
        asset.RayTracingBackend = (RayTracingBackend)99;
        asset.RayTracingCullingRadius = -50f;
        asset.RayTracingMaxRecursionDepth = 999;
        asset.OnValidate();
        Assert.Equal(RayTracingBackend.Auto, asset.RayTracingBackend);
        Assert.Equal(0f, asset.RayTracingCullingRadius);
        Assert.Equal(16, asset.RayTracingMaxRecursionDepth);

        asset.RayTracingMaxRecursionDepth = 0;
        asset.RayTracingCullingRadius = float.NaN;
        asset.OnValidate();
        Assert.Equal(1, asset.RayTracingMaxRecursionDepth);
        Assert.Equal(0f, asset.RayTracingCullingRadius);
    }

    [Fact]
    public void RenderingDebugger_CapturesRayTracingSnapshot_AndDebugView()
    {
        RenderStats.BeginFrame();
        RenderStats.RecordRayTracing(
            activeBackend: 2,
            instanceCount: 15,
            uniqueBlasCount: 5,
            accelStructMemoryBytes: 512 * 1024,
            activeEffectsMask: 0x05,
            sceneSyncMs: 0.12f,
            dispatchRaysCount: 1,
            pathTraceSamples: 16);
        RenderStats.EndFrame();

        RayTracingDebugView prev = RenderingDebugger.ActiveRayTracingView;
        try
        {
            RenderingDebugger.ActiveRayTracingView = RayTracingDebugView.RayTracedReflections;
            RenderingDebugSnapshot snap = RenderingDebugger.Capture(new StandardRenderPipeline());
            Assert.Equal("Hardware", snap.RtActiveBackend);
            Assert.Equal(15, snap.RtInstanceCount);
            Assert.Equal(5, snap.RtUniqueBlasCount);
            Assert.Equal(512 * 1024, snap.RtAccelStructMemoryBytes);
            Assert.Equal(0x05, snap.RtActiveEffectsMask);
            Assert.Equal(1, snap.RtDispatchRaysCount);
            Assert.Equal(16, snap.PathTraceAccumulatedSamples);
            Assert.Equal(RayTracingDebugView.RayTracedReflections, snap.RtDebugView);
        }
        finally
        {
            RenderingDebugger.ActiveRayTracingView = prev;
        }
    }

    [Fact]
    public void FrameDebugger_DecodesAndClassifies_AllEightRayTracingOpcodes()
    {
        using var blas = new GraphicsAccelerationStructure(AccelerationStructureLevel.BottomLevel, AccelerationStructureBuildFlags.PreferFastTrace, submitCreate: false);
        using var tlas = new GraphicsAccelerationStructure(AccelerationStructureLevel.TopLevel, AccelerationStructureBuildFlags.AllowUpdate, submitCreate: false);
        var pipeDesc = new RayTracingPipelineDesc
        {
            Name = "TestRtPipe",
            Format = ShaderBytecodeFormat.Dxil,
            LibraryBytecode = new byte[] { 1, 2, 3, 4 },
            BindingLayout = new ShaderBindingLayout(),
            RayGenEntryPoint = "RayGen",
            MissEntryPoints = new[] { "Miss" },
            HitGroups = new[] { new RayTracingHitGroupDesc("HG0", "CH0") },
        };
        var rtPipe = new GraphicsRayTracingPipeline(pipeDesc, ownerDevice: null);

        using var cmd = Graphics.GetCommandBuffer();
        cmd.EncodeCreateAccelerationStructure(blas);
        cmd.BuildBottomLevelAS(blas, new RayTracingTriangleGeometryDesc[2], isUpdate: true);
        cmd.EncodeCreateAccelerationStructure(tlas);
        cmd.BuildTopLevelAS(tlas, new RayTracingInstanceDesc[3], isUpdate: false);
        cmd.SetAccelerationStructure("_SceneAS", tlas);
        cmd.EncodeCreateRayTracingPipeline(rtPipe);
        cmd.DispatchRays(rtPipe, 1920, 1080, 1, missShaderIndex: 1);
        cmd.EncodeDisposeRayTracingPipeline(rtPipe);
        cmd.EncodeDisposeAccelerationStructure(tlas);
        cmd.EncodeDisposeAccelerationStructure(blas);

        var decoded = new List<CapturedOp>();
        var propStates = new List<PropertyState>();
        CommandBufferDecoder.Decode(cmd, "RayTracingFrame", null, decoded, propStates);

        Assert.Equal(10, decoded.Count);
        Assert.Equal("CreateAS BottomLevel", decoded[0].Label);
        Assert.False(decoded[0].ShowInTree);

        Assert.Equal("BuildBLAS (2 geoms, refit)", decoded[1].Label);
        Assert.True(decoded[1].ShowInTree);

        Assert.Equal("CreateAS TopLevel", decoded[2].Label);
        Assert.Equal("BuildTLAS (3 insts)", decoded[3].Label);
        Assert.True(decoded[3].ShowInTree);

        Assert.Equal("SetAS _SceneAS", decoded[4].Label);
        Assert.Equal("CreateRTPipeline TestRtPipe", decoded[5].Label);

        Assert.Equal("DispatchRays TestRtPipe 1920x1080x1 (miss=1)", decoded[6].Label);
        Assert.True(decoded[6].ShowInTree);

        Assert.Equal("DisposeRTPipeline", decoded[7].Label);
        Assert.Equal("DisposeAS", decoded[8].Label);
        Assert.Equal("DisposeAS", decoded[9].Label);
    }

    [Fact]
    public void ShaderGraph_LitTarget_EmitsRayTracingTag_WhenSupported()
    {
        var graph = ShaderGraphAsset.CreateLitConstantGraph();
        Assert.True(graph.SupportsRayTracing);
        string srcWithRt = ShaderGraphCompiler.CompileToSource(graph);
        Assert.Contains("\"RayTracing\" = \"Supported\"", srcWithRt);
        Assert.True(ShaderGraphCompiler.TryCompileToShader(graph, out var parsedWithRt, out string err1), err1);
        Assert.NotNull(parsedWithRt);

        graph.SupportsRayTracing = false;
        string srcNoRt = ShaderGraphCompiler.CompileToSource(graph);
        Assert.DoesNotContain("\"RayTracing\" = \"Supported\"", srcNoRt);
        Assert.True(ShaderGraphCompiler.TryCompileToShader(graph, out var parsedNoRt, out string err2), err2);
        Assert.NotNull(parsedNoRt);
    }
}
