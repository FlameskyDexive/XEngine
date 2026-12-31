// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Batch = XEngine.Runtime.Rendering.VirtualGeometry.VirtualGeometryBatchData;

namespace XEngine.Editor.Build.Profiles;

/// <summary>Produce a shared authoring asset from the finest triangles in an
/// instanced mesh batch. No placement, name or material-specific LOD rules.
/// The host tool is only needed on import, before platform page packing.</summary>
public static class BatchGeometryHierarchyBuilder
{
    /// <summary>Upper bound on simplification of the always-resident frontier in model
    /// units. This affects initial residency. Runtime detail uses projected error.</summary>
    public const float DefaultResidentError = .62f;

    public static void Build(byte[] source, string compiler, Stream output, float rootError = DefaultResidentError)
    {
        if (!BitConverter.IsLittleEndian || !output.CanSeek || !output.CanWrite)
            throw new NotSupportedException("A seekable little-endian output is required.");
        if (!Path.IsPathFullyQualified(compiler) || !File.Exists(compiler))
            throw new FileNotFoundException("Build Tools/VirtualGeometry and pass its xengine-clusters executable.", compiler);
        if (!(rootError > 0f && float.IsFinite(rootError))) throw new ArgumentOutOfRangeException(nameof(rootError));
        if (!source.AsSpan().StartsWith(Batch.Signature))
            throw new InvalidDataException("Expected a source XVBATCH1 asset.");
        var batch = new Batch(source);
        using var child = Process.Start(new ProcessStartInfo(compiler)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true
        }) ?? throw new InvalidOperationException("Cannot start the cluster compiler.");
        try
        {
            using var input = new BinaryReader(child.StandardOutput.BaseStream);
            using var pipe = new BinaryWriter(child.StandardInput.BaseStream);
            using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
            writer.Write(Batch.HierarchySignature);
            writer.Write(batch.Vertices.Length);
            long indexHeader = output.Position;
            writer.Write(0);
            writer.Write(batch.Meshes.Length);
            int total = 0;
            byte[] reply = [];
            using var raw = new MemoryStream();
            using var packed = new MemoryStream();
            using var parts = new BinaryWriter(raw, Encoding.UTF8, leaveOpen: true);
            foreach (var mesh in batch.Meshes)
            {
                byte[] name = Encoding.UTF8.GetBytes(mesh.Name);
                writer.Write(name.Length);
                writer.Write(name);
                writer.Write(mesh.Low.X); writer.Write(mesh.Low.Y); writer.Write(mesh.Low.Z);
                writer.Write(mesh.Extent.X); writer.Write(mesh.Extent.Y); writer.Write(mesh.Extent.Z);
                writer.Write(mesh.Parts.Length);
                raw.SetLength(0);
                packed.SetLength(0);
                var seams = SharedPositions(batch, mesh);
                foreach (var part in mesh.Parts)
                {
                    var leaf = part.Levels[0];
                    var vertices = batch.Vertices.AsSpan(leaf.Vertex, part.VertexCount);
                    var bytes = MemoryMarshal.AsBytes(vertices);
                    parts.Write(part.Slot);
                    parts.Write(part.VertexCount);
                    pipe.Write(part.VertexCount);
                    pipe.Write(leaf.Count);
                    pipe.Write(rootError);
                    pipe.Write(mesh.Low.X); pipe.Write(mesh.Low.Y); pipe.Write(mesh.Low.Z);
                    pipe.Write(mesh.Extent.X); pipe.Write(mesh.Extent.Y); pipe.Write(mesh.Extent.Z);
                    pipe.Write(bytes);
                    pipe.Write(MemoryMarshal.AsBytes(batch.Indices.AsSpan(leaf.First, leaf.Count)));
                    byte[] locks = new byte[vertices.Length];
                    if (seams != null)
                        for (int i = 0; i < vertices.Length; i++)
                            if (seams[Key(vertices[i])] == -1) locks[i] = 1;
                    pipe.Write(locks);
                    pipe.Flush();
                    int length = input.ReadInt32();
                    if (length < 4 || length > 256 << 20) throw new InvalidDataException("Unexpected hierarchy size.");
                    if (reply.Length < length) reply = GC.AllocateUninitializedArray<byte>(length);
                    Span<byte> dst = reply.AsSpan(0, length);
                    input.BaseStream.ReadExactly(dst);
                    parts.Write(dst[..4]);
                    parts.Write(bytes);
                    parts.Write(dst[4..]);
                    total = checked(total + CountIndices(dst, leaf.Count));
                }
                using (var zip = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
                    zip.Write(raw.GetBuffer().AsSpan(0, checked((int)raw.Length)));
                writer.Write((int)raw.Length);
                writer.Write((int)packed.Length);
                writer.Write(packed.GetBuffer().AsSpan(0, (int)packed.Length));
            }
            pipe.Write(0);
            pipe.Flush();
            child.WaitForExit();
            if (child.ExitCode != 0) throw new InvalidDataException("Cluster compiler failed.");
            writer.Write(batch.Payload.Span);
            long end = output.Position;
            output.Position = indexHeader;
            writer.Write(total);
            output.Position = end;
            output.SetLength(end);
        }
        finally
        {
            if (!child.HasExited) child.Kill();
        }
    }

    // Vertices use mesh-wide position quantization. A seam shared by different
    // material or address ranges must remain fixed at *every* refinement.
    private static ulong Key(in Batch.Vertex v) => v.XY | ((ulong)(v.Z & 65535u) << 32);

    private static Dictionary<ulong, int>? SharedPositions(Batch batch, Batch.Mesh mesh)
    {
        if (mesh.Parts.Length < 2) return null;
        var parts = new Dictionary<ulong, int>();
        for (int p = 0; p < mesh.Parts.Length; p++)
        {
            var part = mesh.Parts[p];
            foreach (ref readonly var v in batch.Vertices.AsSpan(part.Levels[0].Vertex, part.VertexCount))
            {
                ulong key = Key(v);
                if (!parts.TryAdd(key, p) && parts[key] != p) parts[key] = -1;
            }
        }
        return parts;
    }

    private static int CountIndices(ReadOnlySpan<byte> data, int sourceCount)
    {
        int n = BitConverter.ToInt32(data);
        if (n < 1 || n > 65536) throw new InvalidDataException("Invalid group count.");
        int size = 0, original = 0;
        data = data[4..];
        for (int i = 0; i < n; i++)
        {
            int indices = BitConverter.ToInt32(data);
            int clusters = BitConverter.ToInt32(data[4..]);
            if (indices < 3 || clusters < 1 || clusters > indices / 3 || indices > (1 << 25))
                throw new InvalidDataException("Invalid cluster bounds.");
            for (int j = 0; j < clusters; j++)
                if (BitConverter.ToInt32(data[(32 + 20 * clusters + 4 * j)..]) == -1)
                    original = checked(original + (int)BitConverter.ToSingle(data[(32 + j * 20 + 16)..]));
            size = checked(size + indices);
            data = data[checked(32 + 24 * clusters + 2 * indices)..];
        }
        if (!data.IsEmpty || original != sourceCount) throw new InvalidDataException("Incomplete source coverage.");
        return size;
    }
}
