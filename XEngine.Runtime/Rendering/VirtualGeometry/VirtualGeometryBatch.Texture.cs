// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering.VirtualGeometry;

public sealed partial class VirtualGeometryBatch
{
    /// <summary>Vertex pulling for ES 3 / WebGL2. The caller owns the data textures and
    /// retains the source indices for CPU expansion. _VgSectionTex has 256 columns of
    /// RGBA32F (vertex base, instance, surface, flags). These integers must fit 24 bits.
    /// The shader determines the layout of the other textures.</summary>
    public readonly record struct TextureStorage(Texture2D Vertices, uint[] SourceIndices,
        Texture2D Instances, Texture2D Surfaces);

    private sealed class TextureExpansion
    {
        private readonly uint[] _source;
        private readonly Texture2D _sections;
        private Float4[] _scratch = [];

        public TextureExpansion(TextureStorage storage, PropertyState properties)
        {
            _source = storage.SourceIndices;
            _sections = new Texture2D(256, 256, false, TextureImageFormat.Float4);
            _sections.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
            _sections.SetWrapModes(TextureWrap.ClampToEdge, TextureWrap.ClampToEdge);
            // A reflection cut can share all materials with the primary view.
            // The section map belongs to the cut, so bind it on the draw.
            properties.SetTexture("_VgVertexTex", storage.Vertices);
            properties.SetTexture("_VgInstanceTex", storage.Instances);
            properties.SetTexture("_VgSurfaceTex", storage.Surfaces);
            properties.SetTexture("_VgSectionTex", _sections);
        }

        public GraphicsBuffer CreateIndexBuffer(int capacity)
        {
            var buffer = new GraphicsBuffer(BufferType.ElementsBuffer, checked((uint)capacity * sizeof(uint)),
                sizeof(uint), Graphics.Device);
            using var cmd = Graphics.GetCommandBuffer("VirtualGeometry.AllocatePageIndices");
            cmd.EncodeCreateBuffer(buffer, dynamic: true, ReadOnlySpan<byte>.Empty);
            Graphics.Submit(cmd);
            return buffer;
        }

        public void Publish(CommandBuffer cmd, VirtualGeometryBatch batch)
        {
            int rows = (batch.PublishedSections + 255) >> 8;
            if (_scratch.Length < rows * 256) _scratch = new Float4[rows * 256];
            for (int i = 0; i < batch.PublishedSections; i++)
            {
                ref readonly Section s = ref batch._sectionTable[i];
                _scratch[i] = new Float4(s.VertexBase, s.Instance, s.Surface, s.Flags);
            }
            cmd.UpdateTexture<Float4>(_sections, 0, 0, 256, (uint)rows, _scratch.AsSpan(0, rows * 256));
            // Ranges cover [0, PublishedIndices) with no gaps. Generate into
            // the submission itself to avoid one retained array per view.
            var indices = cmd.ReserveIndexUpdate(batch._indices!, batch.PublishedIndices);
            for (int k = 0; k < batch.PublishedWorkgroups; k++)
            {
                ref readonly Cluster c = ref batch._clusterTable[k + 1];
                ExpandCpu(_source.AsSpan((int)c.Source, (int)c.Count),
                    indices.Slice((int)c.Destination, (int)c.Count), c.SectionId);
            }
            RenderStats.RecordVirtualGeometryPages(batch.PublishedClusters, rows * 4096L + batch.PublishedIndices * 4L);
        }

        public void Retire() => Graphics.DeferDispose(_sections);
    }

    internal static void ExpandCpu(ReadOnlySpan<uint> source, Span<uint> destination, uint sectionId)
    {
        if (source.Length != destination.Length || sectionId >= MaxSections)
            throw new ArgumentOutOfRangeException(nameof(sectionId));
        uint prefix = sectionId << 16;
        for (int i = 0; i < source.Length; i++)
            destination[i] = (source[i] & 65535u) | prefix;
    }
}
