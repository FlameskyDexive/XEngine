// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.Text;

using XEngine.Echo;
using XEngine.Runtime.AssetStreaming;

namespace XEngine.Editor.Build.Profiles;

/// <summary>Split an importer's portable page archive after selecting the platform variant.
/// The cache, project's GUIDs and Resources addresses are unchanged.</summary>
internal static class BuildWorldPages
{
    internal static byte[] Transform(byte[] payload, string contentDirectory, bool handheld = false, bool streamTexture = false)
    {
        bool geometry = payload.Length >= (handheld ? 128 : 256) * 1024 && payload.AsSpan().IndexOf("VGData"u8) >= 0;
        if (!geometry && !streamTexture && payload.AsSpan().IndexOf("XWPAGE1\0"u8) < 0) return payload;
        using var input = new MemoryStream(payload, writable: false);
        using var reader = new BinaryReader(input);
        EchoObject echo = EchoObject.ReadFromBinary(reader);
        if (echo.TagType != EchoType.Compound) return payload;
        if (geometry && echo.TryGet("VGData", out var vg) && vg.TagType == EchoType.ByteArray
            && echo.TryGet("SourceTriangleCount", out _))
            return VirtualGeometryPageBuilder.Cook(payload, echo, contentDirectory, handheld);
        if (streamTexture && echo.TryGet("ImageFormat", out _))
            return WorldTexturePageBuilder.Cook(payload, echo, contentDirectory, handheld);
        if (!echo.TryGet("Bytes", out var bytes) || bytes.TagType != EchoType.ByteArray ||
            !WorldPageArchive.HasSignature(bytes.ByteArrayValue)) return payload;
        var archive = new WorldPageArchive(bytes.ByteArrayValue);
        echo["Bytes"] = new EchoObject(Extract(archive, contentDirectory));
        return Write(echo);
    }

    internal static byte[] Extract(WorldPageArchive archive, string contentDirectory)
    {
        string folder = Path.Combine(contentDirectory, "WorldPages");
        Directory.CreateDirectory(folder);
        return archive.Extract((page, data) =>
        {
            string path = Path.Combine(contentDirectory, page.Path);
            File.WriteAllBytes(path, data.Span);
        });
    }

    internal static byte[] Write(EchoObject echo)
    {
        using var output = new MemoryStream();
        using (var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true))
            echo.WriteToBinary(writer);
        return output.ToArray();
    }
}