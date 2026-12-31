#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_vulkan_readback.cs
using XEngine.Runtime;
using XEngine.Runtime.Backends.Vulkan;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Vector;

int validationErrors = 0;
Debug.OnLog += (message, _, level) =>
{
    if (level is LogSeverity.Error or LogSeverity.Exception)
    {
        Interlocked.Increment(ref validationErrors);
        Console.Error.WriteLine(message);
    }
};
GraphicsBackendSelection.Preferred = GraphicsBackend.Vulkan;
bool surface = args.Contains("--surface");
if (surface)
{
    Window.InitWindow("Vulkan readback test", 96, 64, Silk.NET.Windowing.WindowState.Normal,
        VSync: false, startHidden: true);
    Window.InternalWindow.Initialize();
}
else Graphics.Initialize(debug: true);
try
{
    var device = (VulkanGraphicsDevice)Graphics.BackendDevice!;
    using var target = new RenderTexture(8, 8, true, [TextureImageFormat.Color4b]);
    var image = target.MainTexture;
    byte[] pixels = new byte[8 * 8 * 4];

    void Clear(int channel)
    {
        using var cmd = Graphics.GetCommandBuffer();
        cmd.SetRenderTarget(target.frameBuffer);
        cmd.SetViewport(0, 0, 8, 8);
        cmd.ClearRenderTarget(ClearFlags.Color | ClearFlags.Depth,
            new Color(channel == 0 ? 1 : 0, channel == 1 ? 1 : 0, channel == 2 ? 1 : 0, 1f));
        Graphics.Submit(cmd);
    }
    void Check(byte[] bytes, int channel, string label)
    {
        for (int i = 0; i < pixels.Length; ++i)
        {
            int c = i % 4;
            if (bytes[i] != (c == channel || c == 3 ? 255 : 0))
                throw new Exception($"{label} expected channel {channel}, got RGBA {bytes[0]} {bytes[1]} {bytes[2]} {bytes[3]}.");
        }
    }
    // Mirror the real virtual geometry expansion path. CPU pages must
    // observe the expansion just recorded, including a second read in one frame.
    var shader = Shader.LoadDefault(DefaultShader.VirtualGeometryCull);
    if (!shader.GetPass("ExpandPages").TryGetVariant(null, out var kernel) || kernel == null)
        throw new Exception("Missing virtual geometry expansion kernel.");
    using var pages = Graphics.CreateBuffer(BufferType.StructuredBuffer, new uint[] { 1,1,0,0, 0,0,3,0 });
    using var first = Graphics.CreateBuffer(BufferType.StructuredBuffer, new uint[] { 2,0,1 });
    using var second = Graphics.CreateBuffer(BufferType.StructuredBuffer, new uint[] { 1,2,0 });
    using var output = Graphics.CreateBuffer(BufferType.IndirectBuffer, new uint[3]);
    void Expand(GraphicsBuffer indices, uint expected)
    {
        using var cmd = Graphics.GetCommandBuffer();
        cmd.SetComputeShader(kernel);
        cmd.SetBuffer("_PageIndices", indices);
        cmd.SetBuffer("_ExpandedIndices", output);
        cmd.SetBuffer("_PageClusters", pages);
        cmd.DispatchCompute(1, 1, 1);
        Graphics.Submit(cmd);
        var bytes = device.ReadBuffer(device.Buffers[output.Handle], 0, 12);
        if (BitConverter.ToUInt32(bytes) != expected)
            throw new Exception("Mid-frame read returned stale expanded geometry indices.");
    }
    Clear(2);
    image.GetData<byte>(pixels);
    Check(pixels, 2, "Initial image");
    for (int frame = 0; frame < 5; frame++)
    {
        Graphics.BeginFrame();
        if (surface && !device.IsFrameRecordingActive) throw new Exception("Expected an open Vulkan frame.");
        try
        {
            for (int channel = 0; channel < 3; channel++)
            {
                Clear(channel);
                image.GetData<byte>(pixels);
                Check(pixels, channel, "Read during frame");
                Clear((channel + 1) % 3);
                Check(device.ReadTexture2D(device.Images[target.InternalTextures[0].Handle.Handle], 4),
                    (channel + 1) % 3, "Direct texture read during frame");
            }
            Expand(first, 2);
            Expand(second, 1);
            Clear(2);
        }
        finally { Graphics.EndFrameAndWait(); }
        image.GetData<byte>(pixels);
        Check(pixels, 2, "After frame");
    }
}
finally
{
    Graphics.Dispose();
    if (surface) Window.InternalWindow.Dispose();
}
if (validationErrors != 0)
    throw new InvalidOperationException($"Vulkan readback logged {validationErrors} validation or runtime errors.");
Console.WriteLine("PASS Vulkan texture readback and virtual geometry indices follow buffered commands and preserve later draws.");
