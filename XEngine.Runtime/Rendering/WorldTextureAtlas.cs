// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;

using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Atlas sets with arbitrary channels (for example base color, normal and roughness).
/// Each compiled set has permanent previews. All high-resolution channels of a set
/// become visible in the same frame. A worker may accumulate a cut between
/// BeginSelection and PublishSelection. Only the rendering thread calls Advance.
/// </summary>
public sealed class WorldTextureAtlas : IDisposable
{
    public static ReadOnlySpan<byte> Signature => "XWATLAS1"u8;
    public static ReadOnlySpan<byte> PagedSignature => "XWATLOD1"u8;

    // v2 retains the original encoded image next to an optional precomputed
    // block chain. Only one range is ever requested by a running player.
    internal static ReadOnlySpan<byte> VariantSignature => "XWATLOD2"u8;

    private readonly record struct Map(int First, int Count, int Width, int Height, TextureImageFormat? Blocks);

    internal static TextureImageFormat Etc2Format(byte kind, bool srgb) => kind switch
    {
        1 => srgb ? TextureImageFormat.Etc2Rgb8Srgb : TextureImageFormat.Etc2Rgb8,
        2 => srgb ? TextureImageFormat.Etc2Rgba8Srgb : TextureImageFormat.Etc2Rgba8,
        _ => throw new InvalidDataException("Unknown ETC2 atlas channel")
    };

    private sealed class Set
    {
        public int Width, Height, PreviewSize;
        public long Footprint, LastUse, Retry;
        public bool Claimed;
        public WorldTextureTransfer? Transfer;
        public bool Complete;
        public int NextLayer;
    }

    // Eligibility and impact are deliberately independent. A very small
    // region needs a larger virtual atlas to reach a given pixel density,
    // but cannot contribute more detail than its source texels contain.
    internal readonly record struct Demand(float Pixels, float Impact)
    {
        public Demand Union(Demand other) =>
            new(Math.Max(Pixels, other.Pixels), Math.Max(Impact, other.Impact));
    }

    public sealed class ViewPlan
    {
        internal readonly WorldTextureAtlas Owner;
        internal readonly Demand[] Coverage;

        internal ViewPlan(WorldTextureAtlas owner)
        {
            Owner = owner;
            Coverage = new Demand[owner.Count];
        }
    }

    private readonly Set[] _sets;
    private readonly Map[] _maps;
    private readonly WorldPageArchive? _archive;
    private readonly Texture2D[] _base;
    private readonly Texture2D?[] _high;
    private readonly ReadOnlyMemory<byte> _payload;
    private readonly Demand[] _prediction;
    private readonly int[] _priorities;
    private readonly long[] _rank;
    private const int Foreground = 100000;
    private long _lastBudget = -1;
    private float _lastErrorScale;
    private Demand[] _pending, _visible;
    private WorldRenderGovernor? _governor;
    private long _frame;
    private bool _disposed;
    private int _cursor;

    public int Count => _sets.Length;
    public int Channels { get; }
    public int PageCount => _archive?.Count ?? 0;
    /// <summary>Map count selected for block streaming on this device.</summary>
    public int BlockCompressedMaps { get; }
    public int ResidentSets { get; private set; }
    public int PendingSets { get; private set; }
    /// <summary>Foreground sets admitted for detail but still loading.</summary>
    public int MissingSets { get; private set; }
    /// <summary>Visible sets kept on previews by memory or dimension limits.</summary>
    public int BudgetLimitedSets { get; private set; }
    /// <summary>GPU bytes including full mip chains for all optional details.</summary>
    public long FullDetailBytes { get; }
    public long ResidentBytes { get; private set; }
    public int Evictions { get; private set; }
    public string? LastError { get; private set; }

    internal static void Validate(int count, int channels, int color)
    {
        if (count is <= 0 or > 4096 || channels is <= 0 or > 16 || (color >> channels) != 0)
            throw new InvalidDataException("Invalid atlas layout");
    }

    internal static void ValidateMap(int width, int height)
    {
        if (width is <= 0 or > 16384 || height is <= 0 or > 16384 || width * (long)height > (1 << 26))
            throw new InvalidDataException("Invalid atlas dimensions");
    }

    private static MemoryStream Open(ReadOnlyMemory<byte> memory)
    {
        if (!MemoryMarshal.TryGetArray(memory, out var segment)) throw new InvalidDataException();
        return new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false);
    }

    public BinaryReader OpenPayload() => new(Open(_payload));

    /// <summary>Use the editor's cached page artifact or the player's packed directory.</summary>
    public static WorldTextureAtlas FromAsset(TextAsset asset)
    {
        var preview = WorldPageArchive.Preview(asset);
        return new WorldTextureAtlas(asset.Bytes, null, preview);
    }

    public WorldTextureAtlas(byte[] source, IAssetStreamProvider? provider = null)
        : this(source, provider, null) { }

    private WorldTextureAtlas(byte[] source, IAssetStreamProvider? provider, WorldPageArchive? artifact)
    {
        ArgumentNullException.ThrowIfNull(source);
        _archive = artifact ?? (WorldPageArchive.HasSignature(source) ? new WorldPageArchive(source, provider) : null);
        ReadOnlyMemory<byte> data = _archive?.Metadata ?? source;
        using var r = new BinaryReader(Open(data));
        var signature = r.ReadBytes(8).AsSpan();
        bool variants = _archive != null && signature.SequenceEqual(VariantSignature);
        // Only the WebGPU translator currently accepts sub-mip block rows.
        bool allowBlocks = variants && Graphics.BackendDevice is
            { Backend: RHI.GraphicsBackend.WebGPU, Capabilities.SupportsEtc2: true };
        if (!variants && !signature.SequenceEqual(_archive == null ? Signature : PagedSignature))
            throw new InvalidDataException("Unknown atlas signature");
        int count = r.ReadInt32();
        Channels = r.ReadInt32();
        int colors = r.ReadInt32();
        Validate(count, Channels, colors);
        _sets = new Set[count];
        _maps = new Map[count * Channels];
        _base = new Texture2D[_maps.Length];
        _high = new Texture2D?[_maps.Length];
        _pending = new Demand[count];
        _visible = new Demand[count];
        _prediction = new Demand[count];
        _priorities = new int[count];
        _rank = new long[count];
        int first = 0;
        try
        {
            for (int i = 0; i < count; i++)
            {
                var set = _sets[i] = new Set();
                for (int c = 0; c < Channels; c++)
                {
                    int index = i * Channels + c;
                    int width = 0, height = 0, w = 0, h = 0, pages = 0, packed = 0;
                    TextureImageFormat? blocks = null;
                    if (_archive != null)
                    {
                        width = r.ReadInt32();
                        height = r.ReadInt32();
                        w = r.ReadInt32();
                        h = r.ReadInt32();
                        pages = r.ReadInt32();
                        ValidateMap(width, height);
                        ValidateMap(w, h);
                        if (w > width || h > height || pages < 0 || pages > _archive.Count - first ||
                            ((width == w && height == h) != (pages == 0)))
                            throw new InvalidDataException("Invalid atlas page range");
                        if (variants)
                        {
                            packed = r.ReadInt32();
                            byte variant = r.ReadByte();
                            if (packed < 0 || packed > _archive.Count - first - pages ||
                                (packed == 0) != (variant == 0) || (packed != 0 && pages == 0))
                                throw new InvalidDataException("Invalid compressed atlas range");
                            if (packed != 0)
                            {
                                var format = Etc2Format(variant, (colors & (1 << c)) != 0);
                                if (((width | height) & 3) != 0)
                                    throw new InvalidDataException("ETC2 base image must align to a 4x4 block");
                                long bytes = 0;
                                for (int j = 0; j < packed; j++) bytes += _archive[first + pages + j].DecodedBytes;
                                if (bytes != MipBytes(width, height, format))
                                    throw new InvalidDataException("Invalid size for compressed atlas chain");
                                if (allowBlocks) blocks = format;
                            }
                        }
                    }
                    int n = r.ReadInt32();
                    if (n <= 0 || n > data.Length - r.BaseStream.Position)
                        throw new InvalidDataException("Truncated atlas map");
                    using var image = Open(data.Slice((int)r.BaseStream.Position, n));
                    r.BaseStream.Position += n;
                    Texture2D.DecodedRgba pixels;
                    if (_archive != null)
                    {
                        byte[] preview = GC.AllocateUninitializedArray<byte>(checked(w * h * 4));
                        using var zip = new ZLibStream(image, CompressionMode.Decompress);
                        zip.ReadExactly(preview);
                        if (zip.ReadByte() != -1) throw new InvalidDataException("Invalid preview size");
                        pixels = new Texture2D.DecodedRgba(preview, (uint)w, (uint)h);
                    }
                    else
                    {
                        pixels = Texture2D.DecodeForUpload(image);
                        width = w = (int)pixels.Width;
                        height = h = (int)pixels.Height;
                        ValidateMap(width, height);
                    }
                    if (c != 0 && (width != set.Width || height != set.Height || Math.Max(w, h) != set.PreviewSize))
                        throw new InvalidDataException("Channels in one material set must have matching dimensions");
                    set.Width = width;
                    set.Height = height;
                    set.PreviewSize = Math.Max(w, h);
                    if (blocks != null)
                    {
                        _maps[index] = new(first + pages, packed, width, height, blocks);
                        BlockCompressedMaps++;
                    }
                    else _maps[index] = new(first, pages, width, height, null);
                    first += pages + packed;
                    if (pages != 0) set.Footprint += MipBytes(width, height, blocks);
                    var tex = _base[index] = pixels.Upload(true, (colors & (1 << c)) != 0);
                    tex.SetWrapModes(TextureWrap.ClampToEdge, TextureWrap.ClampToEdge);
                }
                FullDetailBytes += set.Footprint;
            }
            if (first != PageCount) throw new InvalidDataException("Unreferenced atlas pages");
            _payload = data[(int)r.BaseStream.Position..];
        }
        catch
        {
            foreach (var tex in _base) tex?.Dispose();
            throw;
        }
    }

    internal static long MipBytes(int width, int height, TextureImageFormat? blocks)
    {
        long bytes = 0;
        for (;;)
        {
            bytes += blocks is { } format ? Texture.GetDataSize(format, (uint)width, (uint)height)
                : width * (long)height * 4;
            if (width == 1 && height == 1) return bytes;
            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
        }
    }

    public Texture2D this[int set, int channel]
    {
        get
        {
            if ((uint)channel >= Channels) throw new ArgumentOutOfRangeException(nameof(channel));
            int i = set * Channels + channel;
            return _sets[set].Complete ? _high[i]! : _base[i];
        }
    }

    public void BeginSelection() => Array.Clear(_pending);

    /// <summary>Largest projected pixel diameter of the full atlas. For a single
    /// region, divide object coverage by the fraction occupied by that region.</summary>
    public void Request(int set, float projectedPixels)
    {
        if ((uint)set >= Count) throw new ArgumentOutOfRangeException(nameof(set));
        if (projectedPixels > 0)
            _pending[set] = _pending[set].Union(new(projectedPixels, projectedPixels));
    }

    /// <summary>Request a region by its projected diameter and linear share of the
    /// atlas. View weight (0 to 1) affects priority under contention, never the
    /// threshold at which additional resolution becomes necessary.</summary>
    public void RequestRegion(int set, float diameterPixels, float regionFraction, float viewWeight = 1)
    {
        if ((uint)set >= Count) throw new ArgumentOutOfRangeException(nameof(set));
        if (!(regionFraction > 0 && regionFraction <= 1)) throw new ArgumentOutOfRangeException(nameof(regionFraction));
        if (!(viewWeight >= 0 && viewWeight <= 1)) throw new ArgumentOutOfRangeException(nameof(viewWeight));
        if (!(diameterPixels > 0)) return;
        var entry = _sets[set];
        float pixels = diameterPixels / regionFraction;
        if (pixels <= entry.PreviewSize) return;
        float useful = Math.Min(diameterPixels, Math.Max(entry.Width, entry.Height) * regionFraction);
        _pending[set] = _pending[set].Union(new(pixels, useful * viewWeight));
    }

    /// <summary>Estimate the importance of a bounding sphere in camera space.
    /// Pass the tangents of the horizontal and vertical half angles. A focus
    /// distance of zero disables depth weighting. Uses no per-object allocation.</summary>
    public static float ViewWeight(float x, float y, float depth, float radius,
        float tanHalfX, float tanHalfY, float focusDistance = 0)
    {
        if (depth <= 0 || radius <= 0) return .025f;
        // Taper the guard band. A broad sphere enclosing the eye should not
        // outrank a sharply focused subject simply because it crosses the lens.
        float angular = .25f * Math.Min(radius, depth * .5f);
        float u = x / Math.Max(.0001f, depth * tanHalfX + angular);
        float v = y / Math.Max(.0001f, depth * tanHalfY + angular);
        float weight = Math.Min(1, depth / radius) / (1 + 3 * (u * u + v * v));
        if (focusDistance > 0)
        {
            float tolerance = .22f * focusDistance + Math.Min(.5f * radius, .25f * focusDistance);
            float error = (depth - focusDistance) / Math.Max(.0001f, tolerance);
            weight /= 1 + error * error;
        }
        return Math.Max(.025f, weight);
    }

    public void PublishSelection()
    {
        (_pending, _visible) = (_visible, _pending);
        _lastBudget = -1;
    }

    public ViewPlan RecordView(ViewPlan? append = null)
    {
        var plan = append ?? new ViewPlan(this);
        if (plan.Owner != this) throw new ArgumentException("Wrong atlas", nameof(append));
        for (int i = 0; i < Count; i++) plan.Coverage[i] = plan.Coverage[i].Union(_pending[i]);
        return plan;
    }

    public void Prefetch(ViewPlan first, ViewPlan? second = null)
    {
        if (first.Owner != this || (second != null && second.Owner != this))
            throw new ArgumentException("Wrong atlas");
        for (int i = 0; i < Count; i++) _prediction[i] = first.Coverage[i].Union(second?.Coverage[i] ?? default);
        _lastBudget = -1;
    }

    /// <summary>Predict the visible material sets for a bounded sequence of views.
    /// Returns false without changing the prediction when the combined working
    /// set would exceed this camera's remaining budget. A caller can fall back
    /// to its normal two-view window. This is a hint, never a pin or a read.
    /// Actual requests retain priority and Advance still enforces all limits.</summary>
    public bool TryPrefetchSequence(WorldRenderGovernor governor, ReadOnlySpan<ViewPlan> views)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(governor);
        if (_archive == null || views.IsEmpty) return false;
        foreach (var view in views)
            if (view?.Owner != this) throw new ArgumentException("Wrong atlas", nameof(views));

        var budget = governor.Current;
        int limit = governor.Device.MaxTextureSize;
        long available = governor.TextureCapacityBytes - governor.DetailTextureBytes;
        if (_governor == governor) available += ResidentBytes;
        var plan = new ViewPlan(this);
        for (int i = 0; i < Count; i++)
        {
            var set = _sets[i];
            if (set.Footprint == 0) continue;
            Demand request = default;
            foreach (var view in views) request = request.Union(view.Coverage[i]);
            if (request.Pixels <= set.PreviewSize * budget.PixelErrorScale) continue;
            if (set.Width > limit || set.Height > limit || set.Footprint > available) return false;
            available -= set.Footprint;
            plan.Coverage[i] = request;
        }
        Prefetch(plan);
        return true;
    }

    public void ClearPrefetch()
    {
        Array.Clear(_prediction);
        _lastBudget = -1;
    }

    private int Priority(int i) => _priorities[i];

    // Plan against the space left by other atlas and material caches. When
    // oversubscribed, keep the most detailed view that can actually converge.
    // In-flight and resident sets get a small margin to prevent boundary churn.
    private void Admit(WorldRenderGovernor governor)
    {
        var budget = governor.Current;
        long available = Math.Max(0, governor.TextureCapacityBytes - (governor.DetailTextureBytes - ResidentBytes));
        if (available == _lastBudget && budget.PixelErrorScale == _lastErrorScale) return;
        _lastBudget = available;
        _lastErrorScale = budget.PixelErrorScale;
        BudgetLimitedSets = 0;
        int count = 0;
        long demand = 0;
        int limit = governor.Device.MaxTextureSize;
        for (int i = 0; i < Count; i++)
        {
            _priorities[i] = 0;
            var set = _sets[i];
            if (set.Footprint == 0) continue;
            float threshold = set.PreviewSize * budget.PixelErrorScale;
            bool visible = _visible[i].Pixels > threshold;
            var request = visible ? _visible[i] : _prediction[i];
            if (request.Pixels <= threshold) continue;
            if (set.Width > limit || set.Height > limit || set.Footprint > available)
            {
                if (visible) BudgetLimitedSets++;
                continue;
            }
            demand += set.Footprint;
            float impact = Math.Max(1, request.Impact);
            _priorities[i] = (visible ? Foreground : 0) + (int)Math.Min(65535, impact);
            // Preserve a useful upload through a small change in focus. A
            // span of a few texels on a background tile should not restart
            // both channels. Bound the margin for very small contributions.
            if (set.Claimed)
                impact += Math.Clamp(set.PreviewSize * .1f, impact * .125f, impact * .75f);
            // Pack a descending score and a deterministic ascending tie breaker.
            int score = (visible ? 1 << 29 : 0) + (int)Math.Min(1 << 28, impact);
            _rank[count++] = (-(long)score << 32) | (uint)i;
        }
        if (demand <= available) return;
        Array.Sort(_rank, 0, count);
        for (int k = 0; k < count; k++)
        {
            int i = unchecked((int)_rank[k]);
            long size = _sets[i].Footprint;
            if (size <= available) available -= size;
            else
            {
                if (Priority(i) >= Foreground) BudgetLimitedSets++;
                _priorities[i] = 0;
            }
        }
    }

    private bool Claim(int id)
    {
        var set = _sets[id];
        while (!_governor!.ClaimAtlas(set.Footprint))
        {
            int victim = -1;
            for (int i = 0; i < Count; i++)
            {
                if (!_sets[i].Claimed || Priority(i) != 0) continue;
                if (victim < 0 || _sets[i].LastUse < _sets[victim].LastUse) victim = i;
            }
            if (victim < 0) return false;
            Release(victim);
        }
        ResidentBytes += set.Footprint;
        set.Claimed = true;
        return true;
    }

    private void Release(int i)
    {
        var set = _sets[i];
        if (!set.Claimed) return;
        set.Transfer?.Dispose();
        set.Transfer = null;
        for (int c = 0; c < Channels; c++)
        {
            int index = i * Channels + c;
            if (_high[index] is { } texture) Graphics.DeferDispose(texture);
            _high[index] = null;
        }
        if (set.Complete) ResidentSets--;
        _governor!.ReleaseAtlas(set.Footprint);
        ResidentBytes -= set.Footprint;
        set.Claimed = set.Complete = false;
        set.NextLayer = 0;
        Evictions++;
    }

    /// <summary>Maximum number of frames to keep an inactive set without memory
    /// pressure. The oldest inactive set can always be reclaimed immediately.</summary>
    public int IdleFrames { get; set; } = 3600;

    /// <summary>Advance on the graphics thread before binding any material. Rebind
    /// all channels if true. Otherwise all previously returned bindings are valid.</summary>
    public bool Advance(WorldRenderGovernor governor)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_archive == null) return false;
        int evicted = Evictions;
        bool changed = false;
        if (_governor != governor)
        {
            if (_governor != null)
                for (int i = 0; i < Count; i++) Release(i);
            _governor = governor;
            _lastBudget = -1;
        }
        _frame++;
        var budget = governor.Current;
        var cache = governor.Pages;
        int active = 0;
        long decoding = 0;
        Admit(governor);
        PendingSets = MissingSets = 0;
        for (int i = 0; i < Count; i++)
        {
            var set = _sets[i];
            int priority = Priority(i);
            if (priority != 0)
            {
                set.LastUse = _frame;
                if (!set.Complete)
                {
                    PendingSets++;
                    if (priority >= Foreground) MissingSets++;
                }
            }
            else if (set.Claimed && (!set.Complete || _frame - set.LastUse > IdleFrames))
                Release(i);
            if (set.Claimed && !set.Complete)
            {
                active++;
                decoding += set.Width * (long)set.Height * 4;
            }
        }

        // Keep staging bounded even when every atlas is visible in the first frame.
        // A single large image can exceed a small device's target staging size.
        int workers = Math.Min(budget.ConcurrentReads, governor.Device.IsHandheld ? 1 : governor.Device.IsBrowser ? 3 : 4);
        while (active < workers)
        {
            int next = -1, best = 0;
            for (int i = 0; i < Count; i++)
            {
                var set = _sets[i];
                if (set.Claimed || set.Retry > _frame) continue;
                int priority = Priority(i);
                if (priority <= best) continue;
                if (active > 0 && decoding + set.Width * (long)set.Height * 4 > budget.StagingBytes) continue;
                next = i;
                best = priority;
            }
            if (next < 0) break;
            if (!Claim(next))
            {
                _sets[next].Retry = _frame + 8;
                continue;
            }
            decoding += _sets[next].Width * (long)_sets[next].Height * 4;
            active++;
        }
        if (active == 0) return Evictions != evicted;

        // Round-robin over active channels. Complete at most one mip pyramid per
        // frame to avoid stacking the cost of several 4K mip builds.
        for (int n = 0; n < Count; n++)
        {
            int i = (_cursor + n) % Count;
            var set = _sets[i];
            if (!set.Claimed || set.Complete || Priority(i) == 0) continue;
            int index = i * Channels + set.NextLayer;
            var map = _maps[index];
            set.Transfer ??= new WorldTextureTransfer(_archive, map.First, map.Count, map.Width, map.Height, map.Blocks);
            try
            {
                var tex = set.Transfer.Advance(cache, _base[index], Priority(i), budget.ConcurrentReads,
                    Math.Min(budget.UploadBytesPerFrame, governor.Device.IsBrowser ? 8 << 20 : 12 << 20));
                if (tex == null) continue;
                set.Transfer.Dispose();
                set.Transfer = null;
                _high[index] = tex;
                if (++set.NextLayer == Channels)
                {
                    set.Complete = true;
                    ResidentSets++;
                    PendingSets--;
                    if (Priority(i) >= Foreground) MissingSets--;
                    changed = true;
                }
                _cursor = (i + 1) % Count;
                break;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LastError = $"Atlas {i}, channel {set.NextLayer}: {ex.Message}";
                Debug.LogWarning(LastError);
                Release(i);
                set.Retry = _frame + 300;
            }
        }
        return changed || Evictions != evicted;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        for (int i = 0; i < Count; i++) Release(i);
        foreach (var texture in _base) texture.Dispose();
    }
}
