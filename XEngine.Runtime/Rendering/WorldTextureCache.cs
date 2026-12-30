// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.Rendering;

/// <summary>From the mandatory base resolution to the material artist's source resolution.</summary>
internal sealed class WorldTexturePages
{
    internal readonly record struct Level(int Width, int Height, int FirstPage, int Rows)
    {
        internal int PageCount => (Height + Rows - 1) / Rows;
        internal int Side => Math.Max(Width, Height);
        internal long Bytes => (long)Width * Height * 4;
    }

    internal readonly byte[] Directory;
    internal readonly WorldPageArchive Archive;
    internal readonly Level[] Levels;
    internal uint SourceWidth => (uint)Levels[^1].Width;
    internal uint SourceHeight => (uint)Levels[^1].Height;

    internal WorldTexturePages(byte[] bytes, Texture2D source)
    {
        Directory = bytes;
        Archive = new WorldPageArchive(bytes);
        ReadOnlySpan<byte> meta = Archive.Metadata.Span;
        if (meta.Length < 8 || !meta[..4].SequenceEqual("XWT1"u8)
            || source.ImageFormat is not (TextureImageFormat.Color4b or TextureImageFormat.Color4bSrgb))
            throw new InvalidDataException("Invalid streamed material map");
        int count = BinaryPrimitives.ReadInt32LittleEndian(meta[4..]);
        if (count is < 1 or > 16 || meta.Length != 8 + 16 * count)
            throw new InvalidDataException("Invalid texture detail levels");
        Levels = new Level[count + 1];
        Levels[0] = new((int)source.Width, (int)source.Height, -1, (int)source.Height);
        int index = 0;
        for (int i = 1; i <= count; i++)
        {
            var record = meta.Slice(8 + 16 * (i - 1), 16);
            var level = new Level(BinaryPrimitives.ReadInt32LittleEndian(record),
                BinaryPrimitives.ReadInt32LittleEndian(record[4..]),
                BinaryPrimitives.ReadInt32LittleEndian(record[8..]),
                BinaryPrimitives.ReadInt32LittleEndian(record[12..]));
            if (level.Width is <= 0 or > 32768 || level.Height is <= 0 or > 32768 ||
                level.Rows is <= 0 or > 131072 || level.FirstPage != index ||
                Math.Max(1, level.Width >> 1) != Levels[i - 1].Width ||
                Math.Max(1, level.Height >> 1) != Levels[i - 1].Height)
                throw new InvalidDataException("Invalid world texture dimensions");
            for (int y = 0; y < level.Height; y += level.Rows)
            {
                if (index >= Archive.Count || Archive[index++].DecodedBytes !=
                    (long)level.Width * Math.Min(level.Rows, level.Height - y) * 4)
                    throw new InvalidDataException("Incomplete world texture row coverage");
            }
            Levels[i] = level;
        }
        if (index != Archive.Count) throw new InvalidDataException("Unreferenced world texture pages");
    }

    internal int Target(float pixels, int limit)
    {
        int result = 0;
        while (result + 1 < Levels.Length && Levels[result + 1].Side <= limit && pixels > Levels[result].Side)
            result++;
        return result;
    }
}

/// <summary>Collect the highest request from every visible instance. Build a replacement off
/// screen, then switch complete textures only at frame boundaries. The permanent coarse map
/// remains valid even when the source vanishes or a request fails.</summary>
internal sealed class WorldTextureCache : IDisposable
{
    private sealed class Entry(Texture2D source)
    {
        internal readonly Texture2D Source = source;
        internal readonly int Id = source.InstanceID;
        private readonly bool _mips = source.IsMipmapped;
        internal readonly WorldTexturePages Pages = source.WorldPages!;
        internal Texture2D? Current, Incoming;
        internal int Resident, Demand, Loading, NextPage, Quiet;
        internal long LastSeen;
        internal long Bytes(int level) => level == 0 ? 0L :
            Pages.Levels[level].Bytes * (_mips ? 4 : 3) / 3;
    }

    private readonly Dictionary<int, Entry> _lookup = new();
    private readonly List<Entry> _entries = new();
    private long _frame;
    internal long ResidentBytes { get; private set; }
    internal long UploadedBytes { get; private set; }
    internal int Swaps { get; private set; }

    internal Texture2D Resolve(Texture2D source, float projectedPixels, int maxSize)
    {
        if (source.WorldPages == null) return source;
        int demand = source.WorldPages.Target(projectedPixels, maxSize);
        if (!_lookup.TryGetValue(source.InstanceID, out var e))
        {
            if (demand == 0) return source;
            e = new Entry(source);
            _lookup.Add(source.InstanceID, e);
            _entries.Add(e);
        }
        e.LastSeen = _frame;
        e.Demand = Math.Max(e.Demand, demand);
        return e.Current ?? source;
    }

    internal void BeginFrame(WorldPageCache pages, in WorldRenderBudget budget)
    {
        _frame++;
        for (int i = _entries.Count - 1; i >= 0; i--)
        {
            var entry = _entries[i];
            if (entry.Source.IsDisposed || _frame - entry.LastSeen > 120)
            {
                Remove(i);
                continue;
            }

            int desired = entry.Demand;
            entry.Demand = 0;
            if (desired < entry.Resident) entry.Quiet++;
            else entry.Quiet = 0;
            if (entry.Loading > desired && _frame - entry.LastSeen > 8)
                CancelIncoming(entry);

            if (entry.Quiet >= 90 && desired == 0)
            {
                Remove(i);
                continue;
            }
            if (desired == 0) continue;

            if (entry.Incoming == null)
            {
                if (desired == entry.Resident || (desired < entry.Resident && entry.Quiet < 90)) continue;
                int next = desired < entry.Resident ? desired : entry.Resident + 1;
                long capacity = Math.Min(budget.GpuTextureBytes, budget.TextureBytes);
                if (ResidentBytes + entry.Bytes(next) > capacity)
                {
                    EvictIdle(entry.Bytes(next), capacity);
                    if (ResidentBytes + entry.Bytes(next) > capacity) continue;
                }
                var mip = entry.Pages.Levels[next];
                entry.Incoming = new Texture2D((uint)mip.Width, (uint)mip.Height, false, entry.Source.ImageFormat)
                {
                    Srgb = entry.Source.Srgb
                };
                entry.Loading = next;
                entry.NextPage = 0;
                ResidentBytes += entry.Bytes(next);
            }
            Upload(entry, pages, budget.ConcurrentReads);
        }
    }

    private void Upload(Entry entry, WorldPageCache pages, int parallel)
    {
        var mip = entry.Pages.Levels[entry.Loading];
        var texture = entry.Incoming!;
        int end = Math.Min(mip.PageCount, entry.NextPage + parallel);
        for (int i = entry.NextPage; i < end; i++)
        {
            int priority = Math.Max(1, 24 - entry.Loading * 2 - (i - entry.NextPage));
            if (!pages.TryGet(entry.Pages.Archive, mip.FirstPage + i, WorldPageKind.Texture, out var block, priority)
                || i != entry.NextPage || !pages.TryReserveUpload(block.Length)) continue;
            int y = i * mip.Rows;
            texture.SetData(MemoryMarshal.AsMemory(block), 0, y, (uint)mip.Width, (uint)Math.Min(mip.Rows, mip.Height - y));
            UploadedBytes += block.Length;
            entry.NextPage++;
        }
        if (entry.NextPage != mip.PageCount) return;

        var source = entry.Source;
        if (source.IsMipmapped) texture.GenerateMipmaps();
        texture.SetWrapModes(source.WrapMode, source.WrapMode);
        texture.SetTextureFilters(source.MinFilter, source.MagFilter);
        texture.SetTextureSamplerParameters(source.MipBias, source.AnisoLevel);
        ReleaseCurrent(entry);
        entry.Current = texture;
        entry.Resident = entry.Loading;
        entry.Incoming = null;
        entry.Loading = entry.Quiet = 0;
        Swaps++;
    }

    private void EvictIdle(long required, long capacity)
    {
        for (int i = 0; i < _entries.Count && ResidentBytes + required > capacity; i++)
        {
            var e = _entries[i];
            if (_frame - e.LastSeen <= 1 && e.Quiet < 8) continue;
            CancelIncoming(e);
            ReleaseCurrent(e);
        }
    }

    private void CancelIncoming(Entry e)
    {
        if (e.Incoming == null) return;
        ResidentBytes -= e.Bytes(e.Loading);
        Graphics.DeferDispose(e.Incoming);
        e.Incoming = null;
        e.Loading = 0;
    }

    private void ReleaseCurrent(Entry e)
    {
        if (e.Current == null) return;
        ResidentBytes -= e.Bytes(e.Resident);
        Graphics.DeferDispose(e.Current);
        e.Current = null;
        e.Resident = 0;
    }

    private void Remove(int i)
    {
        var e = _entries[i];
        CancelIncoming(e);
        ReleaseCurrent(e);
        _lookup.Remove(e.Id);
        _entries[i] = _entries[^1];
        _entries.RemoveAt(_entries.Count - 1);
    }

    public void Dispose()
    {
        while (_entries.Count > 0) Remove(_entries.Count - 1);
    }
}