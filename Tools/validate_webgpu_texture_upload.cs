#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false
#:property AllowUnsafeBlocks=true

using XEngine.Runtime;
using XEngine.Runtime.Backends.WebGPU;
using XEngine.Runtime.Backends.WebGPU.Native;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;

static void Check(bool valid, string detail)
{
    if (!valid) throw new Exception(detail);
}

static void Reject<T>(Action operation) where T : Exception
{
    try { operation(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}");
}

static void Layout(TextureImageFormat format, uint w, uint h, uint pw, uint ph, uint row, uint rows)
{
    var c = WebGPUFormats.GetCopyLayout(format, w, h);
    Check((c.Width, c.Height, c.RowBytes, c.Rows) == (pw, ph, row, rows), $"{format} {w}x{h}: {c}");
    Check(c.Size(6) == Texture.GetDataSize(format, w, h) * 6, "Six layers must pack tightly");
}

Layout(TextureImageFormat.Color4b, 5, 7, 5, 7, 20, 7);
Layout(TextureImageFormat.Etc2Rgb8, 12, 8, 12, 8, 24, 2);
Layout(TextureImageFormat.Etc2Rgba8Srgb, 15, 5, 16, 8, 64, 2);
Layout(TextureImageFormat.Etc2Rgb8Srgb, 1, 1, 4, 4, 8, 1);
Layout(TextureImageFormat.Astc4x4, 2, 2, 4, 4, 16, 1);
Layout(TextureImageFormat.Astc6x6Srgb, 13, 7, 18, 12, 48, 2);
Layout(TextureImageFormat.Astc8x8, 1, 3, 8, 8, 16, 1);
Reject<ArgumentException>(() => WebGPUFormats.GetCopyLayout(TextureImageFormat.Etc2Rgb8, 4, 4, 2, 0));
Reject<ArgumentOutOfRangeException>(() => WebGPUFormats.GetCopyLayout(TextureImageFormat.Color4b, 0, 7));
Reject<OverflowException>(() => WebGPUFormats.GetCopyLayout(TextureImageFormat.Float4, uint.MaxValue, 1));
Reject<ArgumentException>(() => WebGPUFormats.CheckStorage(TextureImageFormat.Etc2Rgb8, 15, 8, 1, true, false));
Reject<ArgumentException>(() => WebGPUFormats.CheckStorage(TextureImageFormat.Color4b, 8, 8, 5, true, false));
Reject<NotSupportedException>(() => WebGPUFormats.CheckStorage(TextureImageFormat.Astc6x6, 12, 6, 3, true, false));
Reject<NotSupportedException>(() => WebGPUFormats.CheckStorage(TextureImageFormat.Etc2Rgba8, 8, 8, 3, false, true));
WebGPUFormats.CheckStorage(TextureImageFormat.Etc2Rgb8, 12, 8, 4, true, false);
WebGPUFormats.CheckStorage(TextureImageFormat.Astc6x6, 12, 6, 4, false, true);
var diagnostics = new List<string>();
Debug.OnLog += (message, _, severity) =>
{
    if (severity is LogSeverity.Error or LogSeverity.Exception) diagnostics.Add(message);
};
GraphicsBackendSelection.Preferred = GraphicsBackend.WebGPU;
Graphics.Initialize(debug: true);
try
{
    var gpu = (WebGPUGraphicsDevice)Graphics.BackendDevice!;
    int initial = gpu.ValidationVersion;
    var caps = gpu.Capabilities;
    unsafe void RoundTrip(TextureImageFormat format, uint width, uint height, uint hint)
    {
        using var tex = Graphics.CreateTexture(TextureType.Texture2D, format);
        tex.MipLevelsHint = hint;
        var data = new List<byte[]>();
        int count = 1 + System.Numerics.BitOperations.Log2(Math.Max(width, height));
        for (int m = 0; m < count; ++m)
        {
            uint w = Math.Max(1u, width >> m), h = Math.Max(1u, height >> m);
            byte[] bytes = new byte[Texture.GetDataSize(format, w, h)];
            for (int i = 0; i < bytes.Length; ++i) bytes[i] = (byte)(55 + i * 7 + m * 17);
            data.Add(bytes);
            if (WebGPUFormats.IsCompressed(format))
                Graphics.CompressedTexImage2D(tex, m, w, h, bytes);
            else
                fixed (byte* ptr = bytes) Graphics.TexImage2D(tex, m, w, h, 0, ptr);
        }
        using (var cmd = Graphics.GetCommandBuffer()) Graphics.SubmitAndWait(cmd);
        var resource = gpu.Textures[tex.Handle];
        Check(resource.MipLevels == count, $"Missing levels for {format}");
        for (int m = 0; m < count; ++m)
            Check(gpu.ReadTexture2D(resource, (uint)m).AsSpan().SequenceEqual(data[m]),
                $"Wrong bytes for {format} mip {m} (hint {hint})");
    }

    RoundTrip(TextureImageFormat.Color4b, 13, 7, 4);
    RoundTrip(TextureImageFormat.Color4b, 5, 19, 1);
    RoundTrip(TextureImageFormat.Color4b, 13, 7, 2);
    if (caps.SupportsEtc2)
    {
        RoundTrip(TextureImageFormat.Etc2Rgb8, 12, 8, 4);
        RoundTrip(TextureImageFormat.Etc2Rgba8Srgb, 12, 8, 1);
    }
    if (caps.SupportsAstc)
    {
        RoundTrip(TextureImageFormat.Astc6x6, 12, 6, 4);
        RoundTrip(TextureImageFormat.Astc8x8Srgb, 24, 8, 1);
    }
    Check(gpu.ValidationVersion == initial && diagnostics.Count == 0, string.Join("\n", diagnostics));
    Console.WriteLine($"PASS packed block rows, alignment, array strides, 2D mip round trips (ETC2={caps.SupportsEtc2}, ASTC={caps.SupportsAstc})");
}
finally
{
    Graphics.Dispose();
}
