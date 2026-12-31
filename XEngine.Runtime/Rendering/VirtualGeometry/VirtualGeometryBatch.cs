// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering.VirtualGeometry;

/// <summary>
/// A read-only ray approximation shared by any number of placed objects. Keep the arrays
/// alive and unchanged for the lifetime of the scene. Raster visibility never affects GI.
/// </summary>
public readonly record struct VirtualGeometryRayInstance(
    Float3[] Positions, uint[] Indices, Float4x4 Transform, Float3 Albedo, Float3 Emission);

/// <summary>
/// One draw per material for an instanced virtual geometry working set. Each static vertex
/// page has up to 65536 vertices. A visible section describes a run of clusters of one page;
/// its ordinal occupies the high 16 bits of the expanded index, the page-local vertex the low 16.
/// The vertex shader uses SV_VertexID and the four storage buffers instead of a mesh stream.
/// Only compact cluster references cross the bus on a view change, never transformed vertices.
/// </summary>
public sealed partial class VirtualGeometryBatch : IDisposable
{
    public const int ClusterTriangles = 128;
    private const int ClusterIndices = ClusterTriangles * 3;
    // A contiguous span has one source offset and one destination. A workgroup
    // can expand up to four adjacent meshlets with a single descriptor. Keep
    // visibility counters in logical cluster units, independent of dispatch size.
    private const int WorkIndices = ClusterIndices * 4;
    private const int MaxSections = 65535;
    private const int MaxIndices = 32 * 1024 * 1024;
    // Storage formats intentionally match Slang uint4. Bind world metadata independently
    // of atlas page, so repeated models share vertices even with different materials.
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Section(uint VertexBase, uint Instance, uint Surface, uint Flags);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Cluster(uint Source, uint Destination, uint Count, uint SectionId);

    /// <summary>Control the color pass only. Selection, residency and projected error do not change.</summary>
    public enum SectionFilter
    {
        /// <summary>Draw all indices selected by the visibility and detail traversal.</summary>
        Disabled,
        /// <summary>Use the device recommendation and current geometry density.</summary>
        Automatic,
        /// <summary>Request coverage on every compatible view, for testing or profiling.</summary>
        Enabled
    }

    /// <summary>GPU data is caller-owned. Source indices must be page-local, range 0..65535.</summary>
    public readonly record struct Storage(GraphicsBuffer Vertices, GraphicsBuffer Indices,
        GraphicsBuffer Instances, GraphicsBuffer Surfaces, int IndexCount)
    {
        /// <summary>Two 16-bit indices per uint, low half first. The count and offsets remain in indices.</summary>
        public bool PackedIndices { get; init; }
        /// <summary>One or more expanded index buffers per view. Zero detects the device budget.</summary>
        public int ExpansionBuffers { get; init; }
        /// <summary>Group opaque ranges by material across physical partitions.
        /// Preserves order within a material and each complete instance set.
        /// Leave off when different materials have ordering dependencies.</summary>
        public bool GroupOpaqueByMaterial { get; init; }

        /// <summary>Allow same-frame prepass IDs to compact the opaque draw.
        /// Requires a VisibleSections pass matching Prepass and Opaque coverage.
        /// Only enable for order-independent opaque and cutout materials.</summary>
        public SectionFilter FilterVisibleSections { get; init; }
        /// <summary>Reserve material boundaries for DrawPlanarReflection.
        /// Requires VirtualGeometryInstance layout and undeformed positions.</summary>
        public bool FilterReflections { get; init; }
    }

    private readonly Storage _storage;
    private readonly int _sourceIndexCount;
    private readonly TextureExpansion? _textureExpansion;
    private readonly BatchDraw[] _draws;
    private readonly VirtualGeometryRayInstance[] _rays;
    private readonly int _firstRay;
    private readonly GameObject _owner;
    private readonly AABB _bounds;
    private readonly GraphicsBuffer _emptyStream;
    private readonly PropertyState _properties = new();
    private readonly RHI.Shaders.ShaderVariant? _expand;
    // Keep the compact descriptors for every partition. Beyond the cache
    // limit, re-expand only when a different partition overwrote this slot.
    // The vertex array follows its buffer through growth, even when several
    // previously published partitions refer to the same slot.
    private sealed class IndexSlot
    {
        public int Capacity;
        public GraphicsBuffer? Buffer;
        public GraphicsVertexArray? Array;
        public VirtualGeometryBatch? Contents;
        public bool Filtered;

        public void Reserve(int indices, VirtualGeometryBatch batch)
        {
            if (Capacity >= indices) return;
            int capacity = Grow(indices, MaxIndices);
            var buffer = batch._textureExpansion?.CreateIndexBuffer(capacity) ?? CreateExpansionBuffer(capacity);
            GraphicsVertexArray array;
            try
            {
                array = Graphics.CreateVertexArray(new VertexFormat([new VertexFormat.Element(
                    VertexFormat.VertexSemantic.Position, VertexFormat.VertexType.Float, 3)]), batch._emptyStream, buffer);
            }
            catch
            {
                Graphics.DeferDispose(buffer);
                throw;
            }
            if (Array != null) Graphics.DeferDispose(Array);
            if (Buffer != null) Graphics.DeferDispose(Buffer);
            VirtualGeometrySystem.TrackPageBytes(4L * (capacity - Capacity));
            Capacity = capacity;
            Buffer = buffer;
            Array = array;
            Contents = null;
        }

        public void Retire()
        {
            if (Array != null) Graphics.DeferDispose(Array);
            if (Buffer != null) Graphics.DeferDispose(Buffer);
            VirtualGeometrySystem.TrackPageBytes(-4L * Capacity);
        }
    }

    private readonly IndexSlot _slot;
    private readonly int _remainingSlots;
    private readonly bool _ownsSlot;
    private GraphicsVertexArray? _vao => _slot.Array;
    private GraphicsBuffer? _indices => _slot.Buffer;
    private GraphicsBuffer? _sections;
    private GraphicsBuffer? _clusters;
    private int _sectionCapacity, _clusterCapacity;
    private Section[] _sectionTable = [];
    private Cluster[] _clusterTable = [];
    // The worker only fills these lists. A large view can need more than one
    // 16-bit section table or device binding. Allocate the GPU resources for a
    // new partition later, on the rendering thread, without dropping any runs.
    private struct RunList
    {
        public Range[]? Items;
        public int Start, Count;

        public void Add(Range range)
        {
            if (Items == null || Count == Items.Length)
                Array.Resize(ref Items, Math.Max(8, 2 * Count));
            Items[Count++] = range;
        }
    }

    private sealed class Cut
    {
        public readonly RunList[] Runs;
        public RunList[]? Opaque;
        public int Sections, Clusters, Workgroups, Indices;
        public long Revision;
        public Cut? Next;

        public Cut(int pages)
        {
            Runs = new RunList[pages];
        }

        public void Reset()
        {
            Revision++;
            Sections = Clusters = Workgroups = Indices = 0;
            for (int i = 0; i < Runs.Length; i++) Runs[i].Count = 0;
        }
    }

    private readonly Cut _first;
    private Cut _writing;
    private RunList[]? _byMaterial;
    private Cut? _uploadedCut;
    private long _uploadedRevision;
    // An optional set of stable, disjoint instance lists. A list may
    // need several physical index buffers. The next list starts at its own
    // head so pending writes cannot overwrite a different displayed list.
    private Cut[] _segmentHeads = [];
    private Cut[] _segmentTails = [];
    private int _segment, _segmentCount = 1, _lastComplete;
    private bool _canPublishSegment;
    private readonly TextureStorage? _textures;
    private VirtualGeometryBatch? _next;
    private bool _hasNext;
    private long _resident;
    private bool _disposed;
    private readonly VirtualGeometryBatch _root;
    private bool _pendingExpansion;
    private bool _dirty;
    internal int PublishedSections { get; private set; }
    internal int PublishedClusters { get; private set; }
    internal int PublishedWorkgroups { get; private set; }
    internal int PublishedIndices { get; private set; }
    public int VisibleClusters { get; private set; }
    public int VisibleTriangles { get; private set; }
    public int RayInstanceCount => _rays.Length;

    // Reserve an id range separate from the common owner * 31 + slot keys. Replacing a
    // batch invalidates the owning scene's structure so old instances are retired at sync.
    private static int s_rayBase = 1 << 30;

    public VirtualGeometryBatch(GameObject owner, in AABB worldBounds, in Storage storage, Material[] materials,
        VirtualGeometryRayInstance[] rays)
        : this(owner, worldBounds, storage, null, materials, rays) { }

    public VirtualGeometryBatch(GameObject owner, in AABB worldBounds, in TextureStorage storage, Material[] materials,
        VirtualGeometryRayInstance[] rays)
        : this(owner, worldBounds, default, storage, materials, rays) { }

    private VirtualGeometryBatch(GameObject owner, in AABB worldBounds, Storage storage, TextureStorage? textures,
        Material[] materials, VirtualGeometryRayInstance[] rays, Cut? partition = null, VirtualGeometryBatch? parent = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(materials);
        ArgumentNullException.ThrowIfNull(rays);
        _sourceIndexCount = textures?.SourceIndices.Length ?? storage.IndexCount;
        if (materials.Length == 0 || _sourceIndexCount <= 0)
            throw new ArgumentException("Empty virtual geometry batch.");
        if (textures == null && !VirtualGeometryGpuCulling.IsSupported)
            throw new NotSupportedException("An indexed storage-buffer graphics backend is required.");
        _root = parent?._root ?? this;
        _storage = storage;
        _partition = parent == null ? 0 : parent._partition + 1;
        _textures = textures;
        // Texture-backed index updates are issued by the CPU. They need
        // separate storage until submitted, independently of compute slots.
        int slots = parent != null ? parent._remainingSlots : textures != null ? int.MaxValue :
            storage.ExpansionBuffers > 0 ? storage.ExpansionBuffers :
            WorldRenderBudget.ExpansionLimit(WorldDeviceProfile.Detect());
        _ownsSlot = slots > 0;
        _remainingSlots = Math.Max(0, slots - 1);
        _writing = _first = partition ?? new Cut(materials.Length);
        _owner = owner;
        _bounds = worldBounds;
        _rays = rays;
        _firstRay = System.Threading.Interlocked.Add(ref s_rayBase, rays.Length) - rays.Length;
        if (_firstRay < 0) throw new InvalidOperationException("Virtual geometry ray id range exhausted.");
        _draws = new BatchDraw[materials.Length];
        for (int i = 0; i < materials.Length; i++)
            _draws[i] = new BatchDraw(this, materials[i], i);
        if (textures is { } tex)
            _textureExpansion = new TextureExpansion(tex, _properties);
        else
        {
            var kernel = Shader.LoadDefault(DefaultShader.VirtualGeometryCull).GetPass("ExpandPages");
            if (!kernel.TryGetVariant(null, out _expand!))
                throw new InvalidOperationException("Missing virtual geometry page expansion kernel.");
        }
        // The backend VAO contract requires one stream. Vertex pulling has no live inputs.
        _emptyStream = Graphics.CreateBuffer(BufferType.VertexBuffer, new float[3]);
        _properties.SetInt("_ObjectID", owner.InstanceID);
        _slot = _ownsSlot ? ClaimExpansionSlot() : parent!._slot;
        if (parent == null && DrawBoundaries != 0 && storage.FilterVisibleSections != SectionFilter.Disabled)
            System.Threading.Interlocked.Increment(ref s_visibilityOwners);
        if (_rays.Length != 0) owner.Scene?.BumpStructureVersion();
    }

    public void Collect(List<IRenderable> destination)
    {
        if (_disposed) return;
        for (var part = this; part != null; part = part._hasNext ? part._next : null)
        {
            for (int i = 0; i < part._draws.Length; i++)
                if ((i == 0 && part._rays.Length > 0) || part._draws[i].Count > 0)
                    destination.Add(part._draws[i]);
        }
    }

    /// <summary>Begin building a cut. Published ranges stay valid until Publish.</summary>
    public void Begin() => Begin(1);

    /// <summary>
    /// Partition a view into stable disjoint instance sets. Record them in
    /// the same order every update. Keep every material of one instance
    /// together. Pin the last complete view's pages and the incoming pages
    /// until Publish finishes. Begin(1) retains atomic whole-view updates.
    /// </summary>
    public void Begin(int segments)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfLessThan(segments, 1);
        _canPublishSegment = segments == _lastComplete;
        // Abandoning an incomplete update requires a whole view on retry.
        _lastComplete = 0;
        _segment = 0;
        _segmentCount = segments;
        if (segments > 1 && _segmentHeads.Length < segments)
        {
            int old = _segmentHeads.Length;
            Array.Resize(ref _segmentHeads, segments);
            Array.Resize(ref _segmentTails, segments);
            for (int i = old; i < segments; i++)
                _segmentHeads[i] = i == 0 ? _first : new Cut(_draws.Length);
        }
        StartPart(_first);
    }

    /// <summary>
    /// Finish a complete set of instances and start the next. On the
    /// rendering thread, request early publication to distribute changes
    /// across frames. Returns true if new and still-displayed sets were
    /// published together. The first update, a restart or a partition count
    /// change always waits for the final Publish. Do not mix incompatible
    /// view modes. A worker may call this with publish set to false.
    /// </summary>
    public bool NextSegment(bool publish = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_segment + 1 >= _segmentCount)
            throw new InvalidOperationException("Use Publish for the final segment.");
        FinishPart();
        _segmentTails[_segment] = _writing;
        bool changed = publish && _canPublishSegment;
        if (changed) PublishSegments();
        StartPart(_segmentHeads[++_segment]);
        return changed;
    }

    internal readonly record struct Range(Section Entry, int First, int Count);

    /// <summary>Append an already selected LOD section. Each range is split into bounded
    /// workgroups. Within each group the placement and index order are deterministic.</summary>
    public void Select(int material, int firstIndex, int indexCount, int baseVertex, int instance, int surface, uint flags = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (indexCount == 0) return;
        if ((uint)material >= (uint)_draws.Length || indexCount < 0 || firstIndex < 0 ||
            indexCount % 3 != 0 || firstIndex > _sourceIndexCount - indexCount ||
            baseVertex < 0 || instance < 0 || surface < 0)
            throw new ArgumentOutOfRangeException(nameof(indexCount));
        if (_textureExpansion != null && ((baseVertex | instance | surface) > 0xffffff || flags > 0xffffff))
            throw new ArgumentOutOfRangeException(nameof(baseVertex), "Texture-backed section fields must fit 24 bits.");
        var entry = new Section((uint)baseVertex, (uint)instance, (uint)surface, flags);
        while (indexCount > 0)
        {
            int count = Math.Min(indexCount, MaxIndices / 3 * 3);
            if (_byMaterial != null)
            {
                _byMaterial[material].Add(new Range(entry, firstIndex, count));
                firstIndex += count;
                indexCount -= count;
                continue;
            }
            if (_writing.Sections == MaxSections || count > MaxIndices - _writing.Indices)
            {
                _writing = _writing.Next ??= new Cut(_draws.Length);
                _writing.Reset();
            }
            _writing.Runs[material].Add(new Range(entry, firstIndex, count));
            _writing.Sections++;
            _writing.Indices += count;
            _writing.Clusters += (count + ClusterIndices - 1) / ClusterIndices;
            _writing.Workgroups += (count + WorkIndices - 1) / WorkIndices;
            firstIndex += count;
            indexCount -= count;
        }
    }

    private static int Grow(int n, int limit) => Math.Min(limit, (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(n, 64)));

    private void StartPart(Cut head)
    {
        _writing = head;
        _writing.Reset();
        if (!_storage.GroupOpaqueByMaterial) return;
        _byMaterial = head.Opaque ??= new RunList[_draws.Length];
        for (int i = 0; i < _byMaterial.Length; i++) _byMaterial[i].Count = 0;
    }

    // A view can span many device buffers. Cutting it in submission order
    // repeats most material draws in every buffer. Instead let each opaque
    // list span adjacent buffers. Published slices refer to their segment's
    // backing arrays without copying or changing any section or index.
    private void FinishPart()
    {
        if (_byMaterial == null) return;
        for (int material = 0; material < _byMaterial.Length; material++)
        {
            ref readonly var source = ref _byMaterial[material];
            int cursor = 0;
            while (cursor < source.Count)
            {
                if (_writing.Sections == MaxSections || source.Items![cursor].Count > MaxIndices - _writing.Indices)
                {
                    _writing = _writing.Next ??= new Cut(_draws.Length);
                    _writing.Reset();
                }
                int end = Math.Min(source.Count, cursor + MaxSections - _writing.Sections);
                int start = cursor, indices = _writing.Indices, clusters = 0, workgroups = 0;
                while (cursor < end)
                {
                    int count = source.Items![cursor].Count;
                    if (count > MaxIndices - indices) break;
                    indices += count;
                    clusters += (count + ClusterIndices - 1) / ClusterIndices;
                    workgroups += (count + WorkIndices - 1) / WorkIndices;
                    cursor++;
                }
                _writing.Runs[material] = new RunList { Items = source.Items, Start = start, Count = cursor - start };
                _writing.Sections += cursor - start;
                _writing.Indices = indices;
                _writing.Clusters += clusters;
                _writing.Workgroups += workgroups;
            }
        }
        _byMaterial = null;
    }

    public void Publish()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_segment + 1 != _segmentCount)
            throw new InvalidOperationException("Record each geometry segment before publishing the view.");
        FinishPart();
        if (_segmentCount > 1) _segmentTails[_segment] = _writing;
        PublishSegments();
        _lastComplete = _segmentCount;
    }

    private Cut? NextCut(Cut cut, ref int segment)
    {
        if (_segmentCount == 1) return cut == _writing ? null : cut.Next;
        if (cut != _segmentTails[segment]) return cut.Next;
        return ++segment < _segmentCount ? _segmentHeads[segment] : null;
    }

    private void PublishSegments()
    {
        VisibleClusters = VisibleTriangles = 0;
        var part = this;
        int segment = 0;
        for (Cut? cut = _first; cut != null;)
        {
            var next = NextCut(cut, ref segment);
            // Reserve the whole shared tail before uploading any part.
            if (part._ownsSlot && part._remainingSlots == 0 && next != null)
            {
                int maximum = cut.Indices;
                int index = segment;
                for (var scan = next; scan != null; scan = NextCut(scan, ref index))
                    maximum = Math.Max(maximum, scan.Indices);
                part._slot.Reserve(maximum, part);
            }
            // An earlier set can grow or shrink, shifting ranges between
            // physical slots. Only reuse a table at the same slot when both
            // its source and revision match.
            if (part._uploadedCut != cut || part._uploadedRevision != cut.Revision)
            {
                part.PublishPart(cut);
                part._uploadedCut = cut;
                part._uploadedRevision = cut.Revision;
            }
            VisibleClusters += part.PublishedClusters;
            VisibleTriangles += part.PublishedIndices / 3;
            part._hasNext = next != null;
            if (next == null) break;
            if (part._next == null)
            {
                var materials = new Material[_draws.Length];
                for (int i = 0; i < materials.Length; i++) materials[i] = _draws[i].GetMaterial();
                part._next = new VirtualGeometryBatch(_owner, _bounds, _storage, _textures, materials, [], next, part);
            }
            cut = next;
            part = part._next;
        }
        _pendingExpansion = _textureExpansion == null && _remainingSlots > 0 && _hasNext;
    }

    private void PublishPart(Cut cut)
    {
        if (cut.Sections == 0)
        {
            for (int i = 0; i < _draws.Length; i++) _draws[i].Count = 0;
            PublishedSections = PublishedClusters = PublishedWorkgroups = PublishedIndices = 0;
            _dirty = false;
            return;
        }
        if (_sectionCapacity < cut.Sections)
        {
            _sectionCapacity = Grow(cut.Sections, MaxSections);
            _sectionTable = new Section[_sectionCapacity];
            if (_sections != null) Graphics.DeferDispose(_sections);
            if (_textureExpansion == null)
                _sections = Graphics.CreateBuffer(BufferType.StructuredBuffer, _sectionTable, dynamic: true);
        }
        if (_clusterCapacity < cut.Workgroups)
        {
            _clusterCapacity = Grow(cut.Workgroups, MaxSections + MaxIndices / WorkIndices);
            _clusterTable = new Cluster[_clusterCapacity + 1 + DrawBoundaries];
            if (_clusters != null) Graphics.DeferDispose(_clusters);
            if (_textureExpansion == null)
                _clusters = Graphics.CreateBuffer(BufferType.StructuredBuffer, _clusterTable, dynamic: true);
        }
        _slot.Reserve(cut.Indices, this);
        long bytes = 16L * (_textureExpansion != null ? 65536 : _sectionCapacity + _clusterTable.Length);
        VirtualGeometrySystem.TrackPageBytes(bytes - _resident);
        _resident = bytes;

        int index = 0, section = 0, cluster = 0;
        for (int i = 0; i < _draws.Length; i++)
        {
            BatchDraw draw = _draws[i];
            draw.First = index;
            int startCluster = cluster;
            // Keep the inner loop on value arrays. Iterating a generic
            // collection here crosses the WASM interpreter for each section.
            ref readonly var runs = ref cut.Runs[i];
            for (int j = 0; j < runs.Count; j++)
            {
                ref readonly var run = ref runs.Items![runs.Start + j];
                _sectionTable[section] = run.Entry;
                for (int start = 0; start < run.Count; start += WorkIndices)
                {
                    int count = Math.Min(WorkIndices, run.Count - start);
                    _clusterTable[++cluster] = new Cluster((uint)(run.First + start), (uint)index, (uint)count, (uint)section);
                    index += count;
                }
                section++;
            }
            draw.Count = index - draw.First;
            if (DrawBoundaries != 0)
                _clusterTable[1 + cut.Workgroups + i] = new Cluster((uint)startCluster, (uint)cluster, 0, 0);
        }
        PublishedSections = section;
        PublishedClusters = cut.Clusters;
        PublishedWorkgroups = cluster;
        PublishedIndices = index;
        _dirty = true;
    }

    // All indexed compute paths support sized device-local allocations. Each
    // referenced index is written by ExpandPages before the draw. Mapping a
    // zero-filled 64-128 MiB CPU mirror is both redundant and a frame-time spike.
    private static GraphicsBuffer CreateExpansionBuffer(int capacity)
    {
        var buffer = new GraphicsBuffer(BufferType.IndirectBuffer, checked((uint)capacity * sizeof(uint)),
            sizeof(uint), Graphics.Device);
        using var cmd = Graphics.GetCommandBuffer("VirtualGeometry.AllocateExpandedIndices");
        cmd.EncodeCreateBuffer(buffer, dynamic: false, ReadOnlySpan<byte>.Empty);
        Graphics.Submit(cmd);
        return buffer;
    }

    internal static (uint X, uint Y) ExpansionGrid(int count)
    {
        if (count < 1) throw new ArgumentOutOfRangeException(nameof(count));
        uint x = count <= 65535 ? (uint)count : 1024u;
        return (x, ((uint)count + x - 1) / x);
    }

    // A published view can span several independent index buffers. Prepare
    // them in one compute phase before the first draw, even when material
    // sorting starts with a later partition. Do not interrupt the graphics
    // pass at every page boundary. Spill partitions still stream through
    // their one shared buffer in actual draw order.
    private bool NeedsExpansion => PublishedIndices != 0 && (_dirty || _slot.Contents != this || _slot.Filtered);
    private VirtualGeometryBatch? NextExclusive =>
        _hasNext && _next is { _ownsSlot: true } next && (next._remainingSlots > 0 || !next._hasNext)
        ? next : null;

    private void PrepareExpansion(CommandBuffer cmd)
    {
        for (var part = this; part != null; part = part.NextExclusive)
            if (part.NeedsExpansion) part.PrepareInput(cmd);
        for (var part = this; part != null; part = part.NextExclusive)
            if (part.NeedsExpansion) part.DispatchExpansion(cmd);
        for (var part = this; part != null; part = part.NextExclusive)
            if (part.NeedsExpansion) part.FinishExpansion(cmd);
        _pendingExpansion = false;
    }

    internal void Expand(CommandBuffer cmd)
    {
        if (_secondary != null) _secondary.Filtered = false;
        if (_root._pendingExpansion) _root.PrepareExpansion(cmd);
        if (PublishedIndices == 0 || (!_dirty && (_textureExpansion != null || (_slot.Contents == this && !_slot.Filtered)))) return;
        if (_textureExpansion != null)
        {
            _textureExpansion.Publish(cmd, this);
            _dirty = false;
            return;
        }
        PrepareInput(cmd);
        DispatchExpansion(cmd);
        FinishExpansion(cmd);
    }

    private void PrepareInput(CommandBuffer cmd, bool transition = true)
    {
        if (_dirty)
        {
            var grid = ExpansionGrid(PublishedWorkgroups);
            _clusterTable[0] = new Cluster((uint)PublishedWorkgroups, grid.X, _storage.PackedIndices ? 1u : 0u, VisibilityHeader);
            cmd.UpdateBuffer<Section>(_sections!, _sectionTable.AsSpan(0, PublishedSections));
            cmd.UpdateBuffer<Cluster>(_clusters!, _clusterTable.AsSpan(0, PublishedWorkgroups + 1 + DrawBoundaries));
        }
        if (transition && _slot.Contents != null) cmd.ResourceBarrier(GpuBarrierKind.VertexToCompute, _indices!);
    }

    private void DispatchExpansion(CommandBuffer cmd)
    {
        var grid = ExpansionGrid(PublishedWorkgroups);
        cmd.SetComputeShader(_expand!);
        cmd.SetBuffer("_PageIndices", _storage.Indices);
        cmd.SetBuffer("_ExpandedIndices", _indices!);
        cmd.SetBuffer("_PageClusters", _clusters!);
        cmd.DispatchCompute(grid.X, grid.Y, 1);
    }

    private void FinishExpansion(CommandBuffer cmd)
    {
        cmd.ResourceBarrier(GpuBarrierKind.ComputeToVertex, _indices!);
        RenderStats.RecordVirtualGeometryPages(PublishedClusters, _dirty ? 16L * (PublishedSections + PublishedWorkgroups + 1 + DrawBoundaries) : 0L);
        _slot.Contents = this;
        _slot.Filtered = false;
        _dirty = false;
    }

    internal void Bind(CommandBuffer cmd)
    {
        if (_textureExpansion != null) return;
        cmd.SetBuffer("_VgVertices", _storage.Vertices, 0);
        cmd.SetBuffer("_VgSections", _sections!, 1);
        cmd.SetBuffer("_VgInstances", _storage.Instances, 2);
        cmd.SetBuffer("_VgSurfaces", _storage.Surfaces, 3);
    }

    /// <summary>
    /// Record another view of the published cut in an already configured target, e.g.
    /// a reflection or a mask. Uses the named pass on each material, in page order.
    /// The caller provides camera uniforms and chooses the pass's winding convention.
    /// </summary>
    public void DrawPass(CommandBuffer command, string passName)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(passName);
        ObjectDisposedException.ThrowIf(_disposed, this);
        for (var part = this; part != null; part = part._hasNext ? part._next : null)
            if (part.PublishedIndices != 0) part.DrawPublished(command, passName);
    }

    private void DrawPublished(CommandBuffer command, string passName, bool filtered = false)
    {
        if (!filtered) Expand(command);
        foreach (BatchDraw draw in _draws)
        {
            if (draw.Count == 0) continue;
            Material material = draw.GetMaterial();
            if (material.Shader is not { } shader) continue;
            int index = shader.GetPassIndex(passName);
            if (index < 0) continue;
            var pass = shader.GetPass(index);
            if (!pass.TryGetMaterialVariant(material, out var variant) || variant == null) continue;
            command.SetShader(variant);
            command.SetRasterState(pass.ResolveState(material));
            command.SetMaterialProperties(material);
            command.SetInstanceProperties(_properties);
            command.SetMatrix("xengine_ObjectToWorld", Float4x4.Identity);
            Bind(command);
            if (filtered) DrawVisible(command, draw);
            else command.DrawIndexed(draw.VertexArray, Topology.Triangles, (uint)draw.Count, (uint)draw.First, 0, true);
            RenderStats.RecordVirtualGeometryDraw(0);
        }
    }

    /// <summary>
    /// Draw the complete resident cut with one inspection material, without a
    /// second selection or a per-triangle CPU mesh. On storage-buffer backends
    /// the vertex id is the sequential corner number. Read _VgExpandedIndices
    /// (slot 3, uint) to recover the packed section and page-local vertex.
    /// Slots 0..2 keep the normal page layout. Texture-backed fallback draws
    /// indexed geometry, so shaders there receive the packed id directly.
    /// The caller supplies the inspection render target and camera uniforms.
    /// </summary>
    public void DrawInspection(CommandBuffer command, Material material, int passIndex = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(material);
        // AssetRef may return null for a frame after an idle eviction.
        if (material.Shader is not { } inspection) return;
        var pass = inspection.GetPass(passIndex);
        if (!pass.TryGetMaterialVariant(material, out var shader) || shader == null) return;
        for (var part = this; part != null; part = part._hasNext ? part._next : null)
        {
            int count = part.PublishedIndices;
            if (count == 0) continue;
            part.Expand(command);
            command.SetShader(shader);
            command.SetRasterState(pass.ResolveState(material));
            command.SetMaterialProperties(material);
            command.SetInstanceProperties(part._properties);
            command.SetMatrix("xengine_ObjectToWorld", Float4x4.Identity);
            if (part._textureExpansion == null)
            {
                command.SetBuffer("_VgVertices", part._storage.Vertices, 0);
                command.SetBuffer("_VgSections", part._sections!, 1);
                command.SetBuffer("_VgInstances", part._storage.Instances, 2);
                command.SetBuffer("_VgExpandedIndices", part._indices!, 3);
                command.DrawArrays(part._vao!, Topology.Triangles, 0, (uint)count);
                RenderStats.RecordDraw(Topology.Triangles, (uint)count);
            }
            else
            {
                command.DrawIndexed(part._vao!, Topology.Triangles, (uint)count, 0, 0, true);
            }
            RenderStats.RecordVirtualGeometryDraw(0);
        }
    }

    internal int SyncRays(SurfaceCacheRayScene scene)
    {
        for (int i = 0; i < _rays.Length; i++)
        {
            ref readonly var proxy = ref _rays[i];
            scene.AddOrUpdateInstance(_firstRay + i, proxy.Positions, proxy.Indices, proxy.Transform,
                proxy.Albedo, proxy.Emission, false);
        }
        return _rays.Length;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_rays.Length != 0) _owner.Scene?.BumpStructureVersion();
        _next?.Dispose();
        if (_ownsSlot) _slot.Retire();
        if (_sections != null) Graphics.DeferDispose(_sections);
        if (_clusters != null) Graphics.DeferDispose(_clusters);
        if (_root == this && DrawBoundaries != 0 && _storage.FilterVisibleSections != SectionFilter.Disabled)
            System.Threading.Interlocked.Decrement(ref s_visibilityOwners);
        ReleaseVisibility();
        ReleaseReflection();
        _textureExpansion?.Retire();
        Graphics.DeferDispose(_emptyStream);
        VirtualGeometrySystem.TrackPageBytes(-_resident);
    }

    internal sealed class BatchDraw(VirtualGeometryBatch parent, Material material, int slot) : IRenderable
    {
        internal readonly VirtualGeometryBatch Batch = parent;
        internal int First, Count;
        internal GraphicsVertexArray VertexArray => Batch._vao!;
        public int GetSubMeshIndex() => slot;
        public Material GetMaterial() => material;
        public GameObject GetOwner() => Batch._owner;
        public int GetLayer() => Batch._owner.LayerIndex;
        public Float3 GetPosition() => Batch._owner.Transform.Position;
        public ShadowCastingMode ShadowCastingMode => ShadowCastingMode.Off;
        public void GetCullingData(out bool isRenderable, out AABB bounds)
        {
            isRenderable = true;
            bounds = Batch._bounds;
        }
        public void GetRenderingData(ViewerData viewer, out PropertyState properties, out Mesh mesh, out Float4x4 model,
            out InstanceData[]? instanceData)
        {
            mesh = null!;
            properties = Batch._properties;
            model = Float4x4.Identity;
            instanceData = null;
        }
    }
}
