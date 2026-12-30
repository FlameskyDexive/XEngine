#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_webgpu_submissions.cs
// Requires a real native WebGPU device. Use immediate commands as a reference.
using XEngine.Runtime;
using XEngine.Runtime.Backends.WebGPU;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Vector;

static void Check(bool ok, string reason)
{
    if (!ok) throw new InvalidOperationException(reason);
}

GraphicsBackendSelection.Preferred = GraphicsBackend.WebGPU;
Graphics.Initialize(debug: true);
try
{
    var gpu = (WebGPUGraphicsDevice)Graphics.BackendDevice!;
    int version = gpu.ValidationVersion;
    int views = 19;
    int bytes = 32 * 12 * sizeof(float);
    var patches = new GraphicsBuffer[views];
    var expected = new byte[views][];
    if (!Shader.LoadDefault(DefaultShader.SurfaceCacheCompute).GetPass("PatchUpdate").TryGetVariant(null, out var kernel)
        || kernel == null) throw new InvalidOperationException("No patch shader");

    float[] input = new float[bytes / sizeof(float)];
    for (int i = 0; i < 32; i++)
    {
        input[i * 12] = .02f * i;
        input[i * 12 + 5] = 1;
        input[i * 12 + 8] = i;
    }
    void Dispatch(GraphicsBuffer b, int count)
    {
        using var cmd = Graphics.GetCommandBuffer();
        cmd.SetComputeShader(kernel);
        cmd.SetInt("_PatchCount", count);
        cmd.SetBuffer("_Patches", b);
        cmd.DispatchCompute(1);
        Graphics.Submit(cmd);
    }
    byte[] Read(GraphicsBuffer b) => gpu.ReadBuffer(gpu.Buffers[b.Handle], 0, bytes);
    void Write(GraphicsBuffer b, float[] floats)
    {
        using var cmd = Graphics.GetCommandBuffer();
        cmd.UpdateBuffer<float>(b, floats);
        Graphics.Submit(cmd);
    }

    using var reference = Graphics.CreateBuffer(BufferType.StructuredBuffer, input, dynamic:true);
    for (int i = 0; i < views; ++i)
    {
        patches[i] = Graphics.CreateBuffer(BufferType.StructuredBuffer, input, dynamic:true);
        Write(reference, input);
        Dispatch(reference, i + 2);
        Check(gpu.PendingCommands == 0, "An out-of-frame submission was delayed");
        expected[i] = Read(reference);
        if (i != 0) Check(!expected[i].AsSpan().SequenceEqual(expected[i - 1]), "Identical probe results");
    }

    for (int frame = 0; frame < 3; ++frame)
    {
        foreach (var b in patches) Write(b, input);
        Graphics.BeginFrame();
        long before = gpu.SubmissionCount;
        for (int i = 0; i < views; ++i)
            Dispatch(patches[i], i + 2);
        Check(gpu.PendingCommands > 0, "No command buffering");
        Graphics.EndFrameAndWait();
        Check(gpu.PendingCommands == 0, "EndFrame did not submit the last commands");
        long submits = gpu.SubmissionCount - before;
        Check(submits > 0 && submits < views, "No reduction in submissions");
        for (int i = 0; i < views; ++i)
            Check(Read(patches[i]).AsSpan().SequenceEqual(expected[i]), $"Shared uniforms at frame {frame}, view {i}");
        Console.WriteLine($"PASS {views} dispatches in {submits} queue submissions with independent parameters");
    }

    using var rt = new RenderTexture(8, 8, true, [TextureImageFormat.Color4b]);
    void Clear(Color color)
    {
        using var cmd = Graphics.GetCommandBuffer();
        cmd.SetRenderTarget(rt.frameBuffer);
        cmd.SetViewport(0, 0, 8, 8);
        cmd.ClearRenderTarget(ClearFlags.Color | ClearFlags.Depth, color);
        Graphics.Submit(cmd);
    }
    Graphics.BeginFrame();
    Write(reference, input);
    Dispatch(reference, 7);
    Check(Read(reference).AsSpan().SequenceEqual(expected[5]), "Readback missed a buffered dispatch");
    Check(gpu.PendingCommands == 0, "Readback left work pending");
    Write(reference, input);
    Dispatch(reference, 7);
    Write(reference, input);
    Check(System.Runtime.InteropServices.MemoryMarshal.AsBytes(input.AsSpan()).SequenceEqual(Read(reference)),
        "A later queue write overtook earlier shader work");
    var texture = rt.InternalTextures[0];
    byte[] Pixels() => gpu.ReadTexture2D(gpu.Textures[texture.Handle.Handle], 0);
    Clear(new Color(1f, 0, 0, 1));
    byte[] pixels = Pixels();
    for (int i = 0; i < pixels.Length; i += 4)
        Check(pixels[i] == 255 && pixels[i+1] == 0 && pixels[i+2] == 0 && pixels[i+3] == 255, "Wrong cleared pixel");
    Clear(new Color(0, 0, 1f, 1));
    ulong beforeResources = gpu.GetFenceValue();
    var alias = Graphics.CreateFramebuffer([new() { Texture = texture.Handle }], 8, 8);
    Check(alias.Handle != 0 && gpu.PendingCommands == 1, "Creating a framebuffer flushed existing draws");
    alias.Dispose();
    bool invalid = false;
    try { Graphics.CreateFramebuffer([], 8, 8); }
    catch (NotSupportedException) { invalid = true; }
    Check(invalid, "Invalid attachments must fail synchronously");
    texture.SetData<byte>(pixels.AsMemory(), 0, 0, 8, 8);
    Check(beforeResources == gpu.GetFenceValue(), "Resource commands waited for GPU completion");
    Check(gpu.PendingCommands == 0, "The texture write overtook an earlier clear");
    Check(Pixels().AsSpan().SequenceEqual(pixels), "Texture update overtook a queued pass");
    using (var cmd = Graphics.GetCommandBuffer())
    {
        cmd.SetRenderTarget(rt.frameBuffer);
        cmd.SetViewport(0, 0, 8, 8);
        cmd.ClearRenderTarget(ClearFlags.Color | ClearFlags.Depth, new Color(0, 0, 1, 1));
        cmd.EncodeUpdateTexture2D(texture.Handle, 0, 0, 0, 8, 8, pixels);
        Graphics.Submit(cmd);
    }
    Check(Pixels().AsSpan().SequenceEqual(pixels), "An upload overtook a clear in the same command stream");
    Clear(new Color(0, 1f, 0, 1));
    gpu.WaitIdle();
    Check(gpu.PendingCommands == 0, "Idle wait left queued work");
    Graphics.EndFrameAndWait();
    foreach (var b in patches) b.Dispose();
    Check(version == gpu.ValidationVersion, "WebGPU validation error");
    Console.WriteLine("PASS mid-frame readback, buffer and texture overwrites, pixels, idle and frame ordering");
}
finally
{
    Graphics.FlushDeferredDisposes();
    Graphics.Dispose();
}
