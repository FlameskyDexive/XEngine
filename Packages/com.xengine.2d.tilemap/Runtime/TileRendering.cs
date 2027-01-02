// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Runtime.CompilerServices;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Tilemaps;

// Keep bindings to the 0.1 engine's non-public rendering API in one place.
// These compile to direct calls, without reflection or boxing during collection.
internal static class TileRendering
{
    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "ResolveDefaultMaterial")]
    private static extern Material ResolveMaterial(SpriteRenderer? type);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_State")]
    private static extern PropertyState State(MaterialPropertyBlock block);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CopyFrom")]
    internal static extern void CopyFrom(MaterialPropertyBlock block, PropertyState? state);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_VertexBuffers")]
    private static extern GraphicsBuffer[] Streams(GraphicsVertexArray array);

    internal static Material DefaultMaterial() => ResolveMaterial(null);

    internal static PropertyState CopyProperties(MaterialPropertyBlock source)
    {
        var copy = new MaterialPropertyBlock();
        CopyFrom(copy, State(source));
        return State(copy);
    }

    // Package meshes have one float2 UV stream. Only animated frames take this path.
    internal static void UploadUV(Mesh mesh)
    {
        var uv = mesh.UV;
        if (mesh.HasUV && !mesh.HasUV2 && !mesh.HasUV3 && !mesh.HasUV4 && uv.Length == mesh.VertexCount &&
            mesh.VertexArrayObject is { IsDisposed: false } array && Streams(array) is { Length: >= 2 } buffers &&
            buffers[1] is { IsDisposed: false } stream && stream.SizeInBytes == uv.Length * 8)
        {
            using var cmd = Graphics.GetCommandBuffer("Tilemap.UploadUV");
            cmd.UpdateBuffer<Float2>(stream, uv);
            Graphics.Submit(cmd);
            RenderStats.RecordMeshVertexUpload(uv.Length * 8, 0);
            return;
        }
        mesh.AssignStreams(mesh.Vertices, uv, mesh.Colors32, mesh.Indices);
        mesh.Upload();
    }
}
