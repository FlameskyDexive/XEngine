// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Runtime;

public class VertexFormat
{
    public Element[] Elements;
    /// <summary>Total bytes per vertex across all streams. For a single-stream layout this is the stream stride.</summary>
    public int Size;
    /// <summary>Per-vertex streams in ascending source-stream order. Binding indices are compact and start at zero.</summary>
    public VertexStream[] Streams { get; private set; } = [];

    private int _layoutId;

    /// <summary>
    /// Interned identity of this vertex declaration's CONTENT (semantics, types, counts,
    /// offsets, source streams, strides, divisors, normalization, total size). Two formats describing the same
    /// layout share one id, so pipeline-state caches can key on the declaration instead of the
    /// vertex-array object — identical-layout meshes then share PSOs. Interning uses exact
    /// content equality (no hashing shortcuts), so distinct layouts can never collide.
    /// </summary>
    public int LayoutId => _layoutId != 0 ? _layoutId : _layoutId = VertexLayoutRegistry.GetId(this);

    /// <summary>Returns whether both formats describe the same complete vertex-buffer layout.</summary>
    internal bool HasSameLayout(VertexFormat? other)
    {
        if (other is null || Elements is null || other.Elements is null
            || Size != other.Size || Elements.Length != other.Elements.Length
            || Streams.Length != other.Streams.Length)
            return false;

        for (int i = 0; i < Streams.Length; i++)
            if (Streams[i] != other.Streams[i])
                return false;

        for (int i = 0; i < Elements.Length; i++)
        {
            Element a = Elements[i];
            Element b = other.Elements[i];
            if (a.Semantic != b.Semantic || a.Type != b.Type || a.Count != b.Count
                || a.Offset != b.Offset || a.Stride != b.Stride || a.Stream != b.Stream
                || a.Divisor != b.Divisor || a.Normalized != b.Normalized)
                return false;
        }

        return true;
    }

    /// <summary>Exact-content interning registry backing <see cref="LayoutId"/>.</summary>
    private static class VertexLayoutRegistry
    {
        private static readonly object s_lock = new();
        private static readonly System.Collections.Generic.List<VertexFormat> s_canonical = new(32);

        public static int GetId(VertexFormat format)
        {
            lock (s_lock)
            {
                for (int i = 0; i < s_canonical.Count; i++)
                {
                    if (SameLayout(s_canonical[i], format))
                        return i + 1; // ids start at 1 so 0 means "not yet interned"
                }
                s_canonical.Add(format);
                return s_canonical.Count;
            }
        }

        private static bool SameLayout(VertexFormat a, VertexFormat b)
            => a.HasSameLayout(b);
    }

    public VertexFormat() { }

    public VertexFormat(Element[] elements)
    {
        ArgumentNullException.ThrowIfNull(elements);

        if (elements.Length == 0) throw new($"The argument '{nameof(elements)}' is null!");

        Elements = elements;

        int maxStream = 0;
        for (int i = 0; i < Elements.Length; i++)
        {
            if (Elements[i].Stream > maxStream) maxStream = Elements[i].Stream;
        }

        int[] streamStrides = new int[maxStream + 1];
        for (int i = 0; i < Elements.Length; i++)
        {
            Element element = Elements[i];
            int elementSize = ElementSize(element.Type, element.Count);
            element.Offset = checked((short)streamStrides[element.Stream]);
            element.Stride = checked((short)elementSize);
            streamStrides[element.Stream] = checked(streamStrides[element.Stream] + elementSize);
        }

        var streams = new System.Collections.Generic.List<VertexStream>(streamStrides.Length);
        for (int i = 0; i < streamStrides.Length; i++)
        {
            int stride = streamStrides[i];
            if (stride == 0) continue;
            streams.Add(new VertexStream((byte)i, streams.Count, stride));
            Size = checked(Size + stride);
        }
        Streams = streams.ToArray();
    }

    /// <summary>Returns the compact backend binding index for a source stream.</summary>
    public int GetBindingIndex(byte sourceStream)
    {
        for (int i = 0; i < Streams.Length; i++)
            if (Streams[i].SourceStream == sourceStream)
                return Streams[i].BindingIndex;
        throw new ArgumentOutOfRangeException(nameof(sourceStream), sourceStream, "The vertex format does not contain this stream.");
    }

    /// <summary>Returns the byte stride for a source stream.</summary>
    public int GetStreamStride(byte sourceStream)
    {
        for (int i = 0; i < Streams.Length; i++)
            if (Streams[i].SourceStream == sourceStream)
                return Streams[i].Stride;
        throw new ArgumentOutOfRangeException(nameof(sourceStream), sourceStream, "The vertex format does not contain this stream.");
    }

    private static int ElementSize(VertexType type, byte count) => type switch
    {
        VertexType.Byte or VertexType.UnsignedByte => count,
        VertexType.Short => 2 * count,
        VertexType.Int or VertexType.UnsignedInt or VertexType.Float => 4 * count,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unsupported vertex component type."),
    };

    public readonly record struct VertexStream(byte SourceStream, int BindingIndex, int Stride);

    public class Element
    {
        public uint Semantic;
        public VertexType Type;
        public byte Count;
        public short Offset; // Automatically assigned in VertexFormats constructor
        public short Stride; // Element byte size; stream stride is available from VertexFormat.GetStreamStride.
        public byte Stream; // Source stream index, preserved for Inspector display; backend bindings are compacted.
        public short Divisor;
        public bool Normalized;
        public Element() { }
        public Element(VertexSemantic semantic, VertexType type, byte count, short divisor = 0, bool normalized = false, byte stream = 0)
        {
            Semantic = (uint)semantic;
            Type = type;
            Count = count;
            Stream = stream;
            Divisor = divisor;
            Normalized = normalized;
        }
        public Element(uint semantic, VertexType type, byte count, short divisor = 0, bool normalized = false, byte stream = 0)
        {
            Semantic = semantic;
            Type = type;
            Count = count;
            Stream = stream;
            Divisor = divisor;
            Normalized = normalized;
        }
    }

    public enum VertexSemantic
    {
        Position = 0,
        TexCoord0 = 1,
        TexCoord1 = 2,
        Normal = 3,
        Color = 4,
        Tangent = 5,
        BoneIndex = 6,
        BoneWeight = 7,
        // Locations 8..13 are reserved for GPU_INSTANCING per-instance attributes (TEXCOORD8..13).
        TexCoord2 = 14,
        TexCoord3 = 15,
    }

    /// <summary>
    /// Component type for a vertex attribute.
    /// <para>
    /// Numeric values match OpenGL <c>GL_BYTE</c> / <c>GL_UNSIGNED_BYTE</c> /
    /// <c>GL_SHORT</c> / <c>GL_INT</c> / <c>GL_FLOAT</c> so the OpenGL path can pass
    /// them through raw. The stride logic in <see cref="VertexFormat"/> constructors
    /// includes the OpenGL unsigned-int value for integer vertex data.
    /// </para>
    /// <para>
    /// Other backends must not treat these as native API enums — map via a
    /// <c>VertexTypeMapper</c> table (OpenGL: identity; Vulkan/D3D12: to
    /// <c>VkFormat</c> / <c>DXGI_FORMAT</c>). Do not renumber these values without
    /// updating Size calculation and any serialized mesh data.
    /// </para>
    /// </summary>
    public enum VertexType
    {
        Byte = 5120,
        UnsignedByte = 5121,
        Short = 5122,
        Int = 5124,
        UnsignedInt = 5125,
        Float = 5126,
    }
}
