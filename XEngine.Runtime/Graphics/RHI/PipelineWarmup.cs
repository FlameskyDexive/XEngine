// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime.RHI.Shaders;

namespace XEngine.Runtime.RHI;

internal interface IPipelineWarmer
{
    void Warmup(PipelineWarmup job);
}

// VAO and framebuffer handles are assigned by earlier jobs on the render thread.
// Derive the key here, after those jobs, using the same layout identity as a draw.
internal sealed record PipelineWarmup(ShaderVariant Shader, GraphicsVertexArray Vao, Topology Topology,
    RasterizerState Raster, bool Index32Bit, GraphicsFrameBuffer? Target)
{
    internal GraphicsPipelineKey Key(int samples = 1) =>
        new(Shader, Vao.Handle, Topology, Raster, Index32Bit, Vao.Format, Vao.InstanceFormat, samples);

    internal void Execute(IGraphicsDevice device)
    {
        if (device is not IPipelineWarmer warmer || !device.IsInitialized || device.IsDeviceLost ||
            Vao.IsDisposed || Vao.Handle == 0 || Target is { Handle: 0 }) return;
        try { warmer.Warmup(this); }
        catch (Exception ex)
        {
            // A speculative pipeline must never terminate the render loop.
            Debug.LogWarning($"Pipeline warmup skipped for variant {Shader.Id}: {ex.Message}");
        }
    }
}
