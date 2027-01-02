#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_vulkan_readback.cs
using MemoryFlags = Silk.NET.Vulkan.MemoryPropertyFlags;
using XEngine.Runtime;
using XEngine.Runtime.Backends.Vulkan;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Vector;

const MemoryFlags required = MemoryFlags.HostVisibleBit | MemoryFlags.HostCoherentBit;
const MemoryFlags preferred = MemoryFlags.HostCachedBit;
var heap = new Silk.NET.Vulkan.PhysicalDeviceMemoryProperties { MemoryTypeCount = 4 };
heap.MemoryTypes[0].PropertyFlags = preferred | MemoryFlags.HostVisibleBit; // not coherent
heap.MemoryTypes[1].PropertyFlags = required;
heap.MemoryTypes[2].PropertyFlags = required;
heap.MemoryTypes[3].PropertyFlags = required | preferred;
if (VulkanGraphicsDevice.SelectMemoryType(ref heap, 15, required, preferred) != 3 ||
    VulkanGraphicsDevice.SelectMemoryType(ref heap, 15, required, 0) != 1 ||
    VulkanGraphicsDevice.SelectMemoryType(ref heap, 7, required, preferred) != 1 ||
    VulkanGraphicsDevice.SelectMemoryType(ref heap, 5, required, preferred) != 2)
    throw new Exception("Vulkan memory preference, compatibility mask or first eligible fallback failed.");
try
{
    VulkanGraphicsDevice.SelectMemoryType(ref heap, 1, required, preferred);
    throw new Exception("Readback must never silently accept noncoherent memory.");
}
catch (InvalidOperationException) { }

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
    if (args.Contains("--measure"))
    {
        const int width = 3840, height = 2160;
        using var source = new Texture2D(width, height, false, TextureImageFormat.Color4b);
        byte[] expected = new byte[width * height * 4];
        new Random(2026).NextBytes(expected);
        source.SetData<byte>(expected);
        byte[] result = new byte[expected.Length];
        var times = new double[12];
        for (int i = -2; i < times.Length; i++)
        {
            Array.Clear(result);
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            source.GetData<byte>(result);
            double elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (!result.AsSpan().SequenceEqual(expected))
                throw new Exception($"4K Vulkan readback {i} changed texture data.");
            if (i >= 0) times[i] = elapsed;
        }
        Array.Sort(times);
        Console.WriteLine($"4K RGBA8 verified reads={times.Length}, median={(times[5] + times[6]) * 0.5:F3} ms, max={times[^1]:F3} ms.");
    }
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
