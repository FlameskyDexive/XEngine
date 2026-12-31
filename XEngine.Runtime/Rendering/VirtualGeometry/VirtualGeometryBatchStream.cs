// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using static XEngine.Runtime.Rendering.VirtualGeometry.VirtualGeometryBatchData;

namespace XEngine.Runtime.Rendering.VirtualGeometry;

/// <summary>Shared vertex and index pools for all views of an instanced world.
/// ResolveLevel can run on a selection worker. Complete it before PublishSelection
/// or changing the prefetch plan, and before Advance. A partially transferred cut
/// is never exposed to the renderer.</summary>
public sealed class VirtualGeometryBatchStream : IDisposable
{
    // One storage binding per pool. The cooker uses the same address bounds
    // when estimating the effect of page-local vertex duplication.
    internal const int VertexSlots = 1 << 23;
    internal const int IndexWordsLimit = 1 << 25;

    private readonly record struct Range(int First, int Count);
    private readonly int _expansionBuffers;
    private readonly WorldRenderGovernor? _reservation;

    private sealed class Arena(int start, int count)
    {
        private readonly List<Range> _free = [new(start, count)];

        public int Find(int size)
        {
            int best = -1;
            for (int i = 0; i < _free.Count; i++)
            {
                if (_free[i].Count == size) return i;
                if (_free[i].Count > size && (best < 0 || _free[i].Count < _free[best].Count)) best = i;
            }
            return best;
        }

        public int Take(int slot, int size)
        {
            var range = _free[slot];
            if (range.Count == size) _free.RemoveAt(slot);
            else _free[slot] = new(range.First + size, range.Count - size);
            return range.First;
        }

        public void Release(int first, int size)
        {
            int pos = 0;
            while (pos < _free.Count && _free[pos].First < first) pos++;
            if (pos < _free.Count && first + size == _free[pos].First)
            {
                size += _free[pos].Count;
                _free.RemoveAt(pos);
            }
            if (pos > 0 && _free[pos - 1].First + _free[pos - 1].Count == first)
                _free[pos - 1] = new(_free[pos - 1].First, _free[pos - 1].Count + size);
            else _free.Insert(pos, new(first, size));
        }
    }

    private struct Demand
    {
        public int Priority;
        public bool Drawn, Anticipated;
    }

    /// <summary>Reusable set of levels visible from one or more predicted cameras.</summary>
    public sealed class ViewPlan
    {
        internal readonly VirtualGeometryBatchStream Owner;
        internal readonly int[] Demands;

        internal ViewPlan(VirtualGeometryBatchStream owner, int count)
        {
            Owner = owner;
            Demands = new int[count];
        }
    }

    private readonly PageGroup[] _groups;
    private readonly WorldPageArchive? _archive;
    private readonly Arena _vertices, _indices;
    private readonly int _detailVertices, _detailIndices;
    private readonly GraphicsBuffer? _vertexBuffer, _indexBuffer;
    private readonly int _indexCapacity;
    // Arena capacities and offsets use 32-bit words. Level addresses always
    // use logical indices, including odd starts within a page group.
    private readonly bool _packed;
    private int IndexWords(int count) => _packed ? (count + 1) / 2 : count;
    private int IndexAddress(int word) => _packed ? word * 2 : word;
    private readonly Texture2D? _vertexTexture;
    private readonly uint[]? _sourceIndices;
    private readonly Float4[]? _texels;
    private const int MapWidth = 2048;
    private readonly List<int> _needed = [];
    private readonly Comparison<int> _order;
    private Demand[] _pending, _visible;
    private readonly int[] _prefetch;
    private readonly bool[]? _admitted;
    private bool _recut;
    private bool _disposed;
    public long MappedBytes { get; private set; }
    public long Evictions { get; private set; }
    public long UploadedBytes { get; private set; }
    public int PendingGroups { get; private set; }
    /// <summary>Requested detail still missing for the current view, excluding prefetch.</summary>
    public int MissingGroups { get; private set; }
    /// <summary>Visible requests kept on a coarser cut by the physical pool.</summary>
    public int BudgetLimitedGroups { get; private set; }
    public int ReadyGroups { get; private set; }
    // The allocation is fixed. Reclaiming an unused address does not release
    // VRAM. Prefer reuse until another visible level needs that space.
    public int IdleFrames { get; set; } = int.MaxValue;
    public int GroupCount => _groups.Length;
    public int PageCount => _archive?.Count ?? 0;
    public long CapacityBytes => (long)_detailVertices * VertexSize + _detailIndices * 4L;
    private int VertexSize => _vertexTexture == null ? 16 : 32;

    /// <summary>One stream per decoded batch. Read another copy of the directory for an
    /// independent stream. Use textureStorage for ES3/WebGL2 vertex pulling.</summary>
    public VirtualGeometryBatchStream(VirtualGeometryBatchData data, in WorldRenderBudget budget,
        bool textureStorage = false) : this(data, in budget, textureStorage, null, 0) { }

    /// <summary>Bind the primary geometry and material atlas to the same camera
    /// budget. On a mapped device, unused atlas capacity can hold the remaining
    /// hierarchy when both fit in full. Page IO is still demand driven. Dispose
    /// the stream before replacing it to return its reservation.</summary>
    public VirtualGeometryBatchStream(VirtualGeometryBatchData data, WorldRenderGovernor governor,
        WorldTextureAtlas atlas, bool textureStorage = false)
        : this(data, governor?.Current ?? throw new ArgumentNullException(nameof(governor)), textureStorage,
            governor, atlas?.FullDetailBytes ?? throw new ArgumentNullException(nameof(atlas))) { }

    private VirtualGeometryBatchStream(VirtualGeometryBatchData data, in WorldRenderBudget budget,
        bool textureStorage, WorldRenderGovernor? governor, long atlasBytes)
    {
        _expansionBuffers = budget.ExpansionBuffers;
        _groups = data.Groups;
        _archive = data.Archive;
        _pending = new Demand[_groups.Length];
        _visible = new Demand[_groups.Length];
        _prefetch = new int[_groups.Length];
        _order = (a, b) =>
        {
            int compare = Score(b).CompareTo(Score(a));
            return compare == 0 ? a.CompareTo(b) : compare;
        };

        // The compute path can expand two page-local ushort indices per
        // storage word. A short final word belongs to this group alone.
        _packed = data.HasHierarchy && _archive != null && !textureStorage && BitConverter.IsLittleEndian;
        long vertices = 0, indices = 0;
        foreach (var group in _groups)
        {
            if (group.VertexBase >= 0) throw new InvalidOperationException("The batch is already bound");
            vertices += group.Vertices;
            indices += IndexWords(group.Indices);
        }
        int rootV = data.Vertices.Length, rootI = IndexWords(data.Indices.Length);
        int maxWidth = Graphics.BackendDevice?.Capabilities.MaxTextureSize ?? 0;
        int limitV = textureStorage ? (int)Math.Min(VertexSlots, (long)maxWidth * MapWidth / 2) : VertexSlots;
        if (rootV > VertexSlots || rootI > IndexWordsLimit)
            throw new InvalidDataException("Pack the authoring hierarchy into streaming pages before GPU upload.");
        if (textureStorage && (maxWidth < MapWidth || rootV > limitV))
            throw new InvalidDataException("The permanent mesh cut exceeds this device's vertex texture limit");
        int stride = textureStorage ? 32 : 16;
        long desired = vertices * stride + indices * 4;
        long available = textureStorage ? budget.GeometryBytes : budget.BatchGeometryBytes;
        if (_packed && desired > available && vertices <= limitV - rootV && indices <= IndexWordsLimit - rootI &&
            governor?.TryReserveMappedGeometry(desired - available, atlasBytes) == true)
        {
            _reservation = governor;
            available = desired;
        }
        try
        {
            double ratio = Math.Clamp((double)available / Math.Max(1L, desired), 0, 1);
            _detailVertices = (int)Math.Min(limitV - rootV, vertices * ratio);
            _detailIndices = (int)Math.Min(IndexWordsLimit - rootI, indices * ratio);
            if (_detailVertices < vertices || _detailIndices < indices)
                _admitted = new bool[_groups.Length];
            _vertices = new Arena(rootV, _detailVertices);
            _indices = new Arena(rootI, _detailIndices);
            int vertexCapacity = rootV + _detailVertices;
            _indexCapacity = IndexAddress(rootI + _detailIndices);

            if (textureStorage)
            {
                _sourceIndices = _detailIndices == 0 ? data.Indices : new uint[_indexCapacity];
                if (_detailIndices != 0) data.Indices.CopyTo(_sourceIndices, 0);
                _texels = new Float4[MapWidth * 32];
                int rows = (vertexCapacity * 2 + MapWidth - 1) / MapWidth;
                _vertexTexture = new Texture2D(MapWidth, (uint)rows, false, TextureImageFormat.Float4);
                _vertexTexture.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
                _vertexTexture.SetWrapModes(TextureWrap.ClampToEdge, TextureWrap.ClampToEdge);
                WriteTexels(data.Vertices, 0);
            }
            else if (_archive == null)
            {
                _vertexBuffer = Graphics.CreateBuffer(BufferType.StructuredBuffer, data.Vertices);
                _indexBuffer = Graphics.CreateBuffer(BufferType.StructuredBuffer, data.Indices);
            }
            else
            {
                _vertexBuffer = Reserve<Vertex>(vertexCapacity, data.Vertices);
                if (_packed)
                {
                    var words = new uint[rootI];
                    var lanes = MemoryMarshal.Cast<uint, ushort>(words.AsSpan());
                    for (int i = 0; i < data.Indices.Length; i++) lanes[i] = checked((ushort)data.Indices[i]);
                    _indexBuffer = Reserve<uint>(rootI + _detailIndices, words);
                }
                else _indexBuffer = Reserve<uint>(_indexCapacity, data.Indices);
            }
        }
        catch
        {
            // A rejected native allocation must not strand the other pool.
            Dispose();
            throw;
        }
    }

    public VirtualGeometryBatch.Storage Bind(GraphicsBuffer instances, GraphicsBuffer surfaces)
        => new(_vertexBuffer ?? throw new InvalidOperationException("Using texture storage"), _indexBuffer!,
            instances, surfaces, _indexCapacity) { PackedIndices = _packed, ExpansionBuffers = _expansionBuffers };

    public VirtualGeometryBatch.TextureStorage Bind(Texture2D instances, Texture2D surfaces)
        => new(_vertexTexture ?? throw new InvalidOperationException("Using buffer storage"), _sourceIndices!,
            instances, surfaces);

    private static GraphicsBuffer Reserve<T>(int capacity, ReadOnlySpan<T> roots) where T : unmanaged
    {
        uint stride = (uint)Marshal.SizeOf<T>();
        var buffer = new GraphicsBuffer(BufferType.StructuredBuffer, checked((uint)capacity * stride), stride, Graphics.Device);
        try
        {
            using (var cmd = Graphics.GetCommandBuffer("VG.Batch.Reserve"))
            {
                cmd.EncodeCreateBuffer(buffer, false, ReadOnlySpan<byte>.Empty);
                Graphics.Submit(cmd);
            }
            var data = MemoryMarshal.AsBytes(roots);
            const int chunk = 2 << 20;
            for (int i = 0; i < data.Length; i += chunk)
            {
                using var cmd = Graphics.GetCommandBuffer("VG.Batch.Root");
                cmd.UpdateBuffer<byte>(buffer, data.Slice(i, Math.Min(chunk, data.Length - i)), (uint)i);
                Graphics.Submit(cmd);
            }
            return buffer;
        }
        catch
        {
            // The caller cannot release a partially populated buffer until
            // Reserve returns it. Keep allocation and root uploads atomic.
            buffer.Dispose();
            throw;
        }
    }

    public void BeginSelection() => Array.Clear(_pending);

    // While outside a refinement boundary, warm the incoming pages with
    // spare capacity. Neither current draws nor recorded camera plans change.
    internal bool CanAnticipate => _admitted != null || ReadyGroups < GroupCount;

    internal void Anticipate(Level level)
    {
        if (level.Group >= 0) _pending[level.Group].Anticipated = true;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal bool RequestGroup(Level level, int priority)
    {
        if (level.Page == null) return true;
        ref var request = ref _pending[level.Group];
        // Coarse dependencies precede their fine descendants under pressure.
        int rank = Math.Clamp(priority, 1, 1048575) + Math.Min(level.Depth, 1022) * 1048576;
        request.Priority = Math.Max(request.Priority, rank);
        return level.Ready && (_admitted == null || _admitted[level.Group]);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal void PinGroup(Level level)
    {
        if (level.Group >= 0) _pending[level.Group].Drawn = true;
    }

    /// <summary>Request a preferred cut and return a usable cut immediately. Higher
    /// priority wins. All instances and reflection views share one residency decision.</summary>
    public int ResolveLevel(Part part, int preferred, int priority)
    {
        if (part.HasHierarchy) throw new InvalidOperationException("Use VirtualGeometryClusterCut for hierarchical batches.");
        var level = part.Levels[preferred];
        if (level.Page == null) return preferred;
        ref var request = ref _pending[level.Group];
        request.Priority = Math.Max(request.Priority, Math.Clamp(priority, 1, int.MaxValue / 2));
        int selected = preferred;
        while (!part.Levels[selected].Ready || (_admitted != null && part.Levels[selected].Group >= 0 &&
            !_admitted[part.Levels[selected].Group])) selected++;
        int selectedGroup = part.Levels[selected].Group;
        if (selectedGroup >= 0) _pending[selectedGroup].Drawn = true;
        return selected;
    }

    /// <summary>Call after recording all draw lists. Set prefetchOnly for an upcoming
    /// view. That view never unpins the currently displayed one.</summary>
    public void PublishSelection(bool prefetchOnly = false)
    {
        if (prefetchOnly)
        {
            for (int i = 0; i < _pending.Length; i++) _prefetch[i] = _pending[i].Priority;
        }
        else (_pending, _visible) = (_visible, _pending);
        Prioritize();
    }

    /// <summary>Combine the latest selection with an optional prior prediction.
    /// This does not change either the visible draw list or resource residency.</summary>
    public ViewPlan RecordView(ViewPlan? append = null)
    {
        var plan = append ?? new ViewPlan(this, _groups.Length);
        if (plan.Owner != this) throw new ArgumentException("Plan belongs to another batch", nameof(append));
        for (int i = 0; i < _pending.Length; i++)
            plan.Demands[i] = Math.Max(plan.Demands[i], _pending[i].Priority);
        return plan;
    }

    /// <summary>Hint upcoming views. Active cuts always outrank predictions.</summary>
    public void Prefetch(ViewPlan first, ViewPlan? second = null)
    {
        if (first.Owner != this || (second != null && second.Owner != this))
            throw new ArgumentException("Plan belongs to another batch");
        for (int i = 0; i < _groups.Length; i++)
            _prefetch[i] = first.Demands[i] > 0 ? first.Demands[i] : Math.Min(second?.Demands[i] ?? 0, 1);
        Prioritize();
    }

    /// <summary>Combine predicted cuts for a continuous camera move when
    /// the GPU pool can keep them resident. Only demands present in the plans
    /// are requested. Live draws retain priority. If the stream can evict
    /// pages, leave the rolling prediction unchanged so the caller can keep
    /// advancing a two-view window without competing with distant shots.</summary>
    public bool TryPrefetchSequence(ReadOnlySpan<ViewPlan> views)
    {
        if (views.IsEmpty || _groups.Length == 0 || _admitted != null) return false;
        foreach (var view in views)
            if (view?.Owner != this) throw new ArgumentException("Plan belongs to another batch", nameof(views));
        Array.Clear(_prefetch);
        foreach (var view in views)
        {
            var ranks = view.Demands;
            for (int i = 0; i < _prefetch.Length; i++)
                _prefetch[i] = Math.Max(_prefetch[i], ranks[i]);
        }
        Prioritize();
        return true;
    }

    public void ClearPrefetch()
    {
        Array.Clear(_prefetch);
        Prioritize();
    }

    private int Priority(int i)
    {
        // Ranks are bounded by int.MaxValue / 2. Reserve 1 for speculative
        // requests so even the lowest explicit camera hint always wins.
        if (_visible[i].Priority > 0) return _visible[i].Priority + int.MaxValue / 2 + 1;
        if (_prefetch[i] > 0) return _prefetch[i] + 1;
        return _visible[i].Anticipated ? 1 : 0;
    }

    private long Score(int i)
    {
        if (_admitted == null) return Priority(i);
        // Keep already mapped addresses through small changes in screen area.
        // The residency margin must never put a prediction ahead of a live view.
        long rank = _visible[i].Priority;
        return rank == 0 ? Priority(i) : (1L << 34) + rank * (_groups[i].VertexBase >= 0 ? 9 : 8);
    }

    private void Prioritize()
    {
        _needed.Clear();
        MissingGroups = BudgetLimitedGroups = 0;
        for (int i = 0; i < _groups.Length; i++)
        {
            if (_admitted == null && _groups[i].Ready) continue;
            if (Priority(i) > 0) _needed.Add(i);
            else if (_admitted != null)
            {
                _admitted[i] = false;
                _recut |= _visible[i].Drawn;
            }
        }
        _needed.Sort(_order);

        // With an oversubscribed pool, rank ready and missing groups together.
        // Drawn addresses remain pinned until the caller publishes the new list.
        int vertices = _detailVertices, indices = _detailIndices, live = 0;
        for (int k = 0; k < _needed.Count; k++)
        {
            int id = _needed[k];
            var group = _groups[id];
            if (_admitted != null)
            {
                bool allow = group.Vertices <= vertices && IndexWords(group.Indices) <= indices;
                if (allow != _admitted[id] && group.Ready)
                    _recut |= allow ? _visible[id].Priority > 0 : _visible[id].Drawn;
                _admitted[id] = allow;
                if (!allow)
                {
                    if (_visible[id].Priority > 0) BudgetLimitedGroups++;
                    continue;
                }
                vertices -= group.Vertices;
                indices -= IndexWords(group.Indices);
                if (group.Ready) continue;
            }
            _needed[live++] = id;
            if (_visible[id].Priority > 0) MissingGroups++;
        }
        _needed.RemoveRange(live, _needed.Count - live);
        PendingGroups = live;
    }

    private bool Allocate(int index, long frame)
    {
        var group = _groups[index];
        if (group.VertexBase >= 0) return true;
        int words = IndexWords(group.Indices);
        if (group.Vertices > _detailVertices || words > _detailIndices) return false;
        for (;;)
        {
            int v = _vertices.Find(group.Vertices), id = _indices.Find(words);
            if (v >= 0 && id >= 0)
            {
                group.VertexBase = _vertices.Take(v, group.Vertices);
                group.IndexBase = IndexAddress(_indices.Take(id, words));
                group.Touched = frame;
                MappedBytes += group.Vertices * VertexSize + words * 4L;
                return true;
            }

            // Speculation may consume spare storage only. Never evict a
            // resident address just to get closer to a future threshold.
            if (Priority(index) == 1) return false;
            int victim = -1;
            for (int j = 0; j < _groups.Length; j++)
            {
                var other = _groups[j];
                if (other.VertexBase < 0 || _visible[j].Drawn) continue;
                // A warm, unreferenced page can fragment either arena even
                // when all admitted requests fit in total. Reclaim hints first.
                if (Priority(j) == 1) { victim = j; break; }
                if (other.Touched >= frame) continue;
                if (_admitted != null ? _admitted[j] : _visible[j].Priority > 0 || Priority(j) >= Priority(index))
                    continue;
                if (victim == -1 || other.Touched < _groups[victim].Touched) victim = j;
            }
            if (victim < 0) return false;
            if (_admitted != null) _admitted[victim] = false;
            Release(_groups[victim]);
        }
    }

    private void Release(PageGroup group)
    {
        _vertices.Release(group.VertexBase, group.Vertices);
        _indices.Release(_packed ? group.IndexBase / 2 : group.IndexBase, IndexWords(group.Indices));
        Evictions++;
        MappedBytes -= group.Vertices * VertexSize + IndexWords(group.Indices) * 4L;
        if (group.Ready) ReadyGroups--;
        group.VertexBase = group.IndexBase = -1;
        group.Offset = group.Progress = 0;
    }

    /// <summary>Poll asynchronous transfers and submit at most the available upload budget.
    /// True requests another selection even when the camera hasn't moved.</summary>
    public bool Advance(WorldPageCache cache)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_archive == null) return false;
        long now = cache.Frame;
        if (IdleFrames != int.MaxValue && (now & 31) == 0)
        {
            for (int i = 0; i < _groups.Length; i++)
            {
                var entry = _groups[i];
                if (entry.VertexBase < 0) continue;
                if (_visible[i].Drawn || Priority(i) > 0) entry.Touched = now;
                else if (now - entry.Touched > IdleFrames) Release(entry);
            }
        }
        bool refresh = _recut;
        _recut = false;
        if (_needed.Count == 0) return refresh;

        int bytes = 0, uploads = 0, live = 0;
        CommandBuffer? cmd = null;
        try
        {
            for (int i = 0; i < _needed.Count; i++)
            {
                int id = _needed[i];
                var group = _groups[id];
                // Try placement before IO on a constrained device. Fragmentation
                // can still prevent a contiguous reservation after admission.
                if (_admitted != null && !Allocate(id, now))
                {
                    if (refresh) _needed[live++] = id;
                    else
                    {
                        _admitted[id] = false;
                        if (_visible[id].Priority > 0)
                        {
                            MissingGroups--;
                            BudgetLimitedGroups++;
                        }
                    }
                    continue;
                }
                int end = Math.Min(group.Count, group.Progress + 4);
                for (int p = group.Progress; p < end; p++)
                {
                    if (!cache.TryGet(_archive, group.First + p, WorldPageKind.Geometry, out var data, Priority(id))
                        || p != group.Progress) continue;
                    int vertices = Math.Clamp(group.Vertices * 16 - group.Offset, 0, data.Length);
                    int indices = data.Length - vertices;
                    if (vertices % 16 != 0 || (indices & 1) != 0)
                        throw new InvalidDataException("Misaligned batch page");
                    int upload = vertices / 16 * VertexSize + IndexWords(indices / 2) * 4;
                    if (!Allocate(id, now) || !cache.TryReserveUpload(upload)) continue;
                    if (_vertexTexture == null) cmd ??= Graphics.GetCommandBuffer("VG.Batch.Upload");
                    if (vertices != 0)
                    {
                        int target = group.VertexBase + group.Offset / 16;
                        var source = data.Span[..vertices];
                        if (cmd != null) cmd.UpdateBuffer<byte>(_vertexBuffer!, source, checked((uint)target * 16));
                        else WriteTexels(MemoryMarshal.Cast<byte, Vertex>(source), target);
                    }
                    if (indices != 0)
                    {
                        int target = group.IndexBase + (group.Offset + vertices - group.Vertices * 16) / 2;
                        var source = MemoryMarshal.Cast<byte, ushort>(data.Span[vertices..]);
                        if (_packed)
                        {
                            if ((target & 1) != 0 || ((source.Length & 1) != 0 && p + 1 != group.Count))
                                throw new InvalidDataException("Unaligned interior page in packed index stream");
                            var words = cmd!.ReserveStructuredWords(_indexBuffer!, target / 2, IndexWords(source.Length));
                            words[^1] = 0;
                            source.CopyTo(MemoryMarshal.Cast<uint, ushort>(words));
                        }
                        else
                        {
                            Span<uint> dest = cmd == null
                                ? _sourceIndices.AsSpan(target, source.Length)
                                : cmd.ReserveStructuredWords(_indexBuffer!, target, source.Length);
                            for (int j = 0; j < source.Length; j++) dest[j] = source[j];
                        }
                    }
                    group.Offset += data.Length;
                    group.Progress++;
                    group.Touched = now;
                    bytes += upload;
                    uploads++;
                }
                if (group.Ready)
                {
                    ReadyGroups++;
                    if (_visible[id].Priority > 0)
                    {
                        MissingGroups--;
                        refresh = true;
                    }
                }
                else _needed[live++] = id;
            }
            if (cmd != null) Graphics.Submit(cmd);
        }
        finally { cmd?.Dispose(); }
        _needed.RemoveRange(live, _needed.Count - live);
        PendingGroups = live;
        UploadedBytes += bytes;
        if (uploads > 0) RenderStats.RecordVirtualGeometryPages(uploads, bytes);
        return refresh;
    }

    private void WriteTexels(ReadOnlySpan<Vertex> points, int first)
    {
        // Each vertex consumes two RGBA32F texels. Protect both ends of shared rows.
        const float a = 1f / 65535f, h = 1f / 511.5f;
        const int perRow = MapWidth / 2;
        var scratch = _texels!;
        while (!points.IsEmpty)
        {
            int x = first % perRow;
            int count = x == 0 ? Math.Min(points.Length, scratch.Length / 2) : Math.Min(perRow - x, points.Length);
            if (count > perRow) count -= count % perRow;
            for (int i = 0; i < count; i++)
            {
                ref readonly var p = ref points[i];
                uint n = p.Normal;
                scratch[i * 2] = new((p.XY & 65535) * a, (p.XY >> 16) * a, (p.Z & 65535) * a,
                    (float)BitConverter.UInt16BitsToHalf((ushort)p.UV));
                scratch[i * 2 + 1] = new((n & 1023) * h - 1, ((n >> 10) & 1023) * h - 1, (n >> 20) * h - 1,
                    (float)BitConverter.UInt16BitsToHalf((ushort)(p.UV >> 16)));
            }
            _vertexTexture!.SetData<Float4>(scratch.AsMemory(0, count * 2), 2 * x, first / perRow,
                (uint)Math.Min(count * 2, MapWidth), (uint)Math.Max(count / perRow, 1));
            points = points[count..];
            first += count;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _reservation?.ReleaseMappedGeometry();
        _vertexBuffer?.Dispose();
        _indexBuffer?.Dispose();
        _vertexTexture?.Dispose();
        foreach (var group in _groups)
            if (group.VertexBase >= 0) Release(group);
    }
}
