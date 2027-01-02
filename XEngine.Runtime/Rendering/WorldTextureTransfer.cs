// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.Threading.Tasks;

using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.Rendering;

/// <summary>Optional asynchronous image decoding by a platform graphics backend.</summary>
internal interface IWorldImageDevice
{
    IWorldImageJob? BeginImage(ReadOnlySpan<byte> encoded, int width, int height);
}

internal interface IWorldImageJob : IDisposable
{
    bool Pending { get; }
    bool Failed { get; }
    bool CopyTo(Texture2D destination, int firstRow, int rowCount);
}

/// <summary>One image in flight. All evaluation and uploads happen on the graphics
/// thread. CPU decoding is the only work handed off to a worker.</summary>
internal sealed class WorldTextureTransfer : IDisposable
{
    private readonly WorldPageArchive _archive;
    private readonly int _first, _count, _width, _height;
    private int _part, _offset, _row;
    private readonly TextureImageFormat? _compressed;
    private WorldTextureBlocks _blocks;
    private byte[]? _encoded;
    private Task<Texture2D.DecodedRgba>? _decode;
    private Texture2D.DecodedRgba? _pixels;
    private IWorldImageJob? _platform;
    private Texture2D? _incoming;

    internal WorldTextureTransfer(WorldPageArchive archive, int first, int count, int width, int height,
        TextureImageFormat? compressed = null)
    {
        _compressed = compressed;
        if (compressed is { } format) _blocks = new WorldTextureBlocks(format, width, height);
        _archive = archive;
        _first = first;
        _count = count;
        _width = width;
        _height = height;
    }

    private bool Gather(WorldPageCache cache, int priority, int parallel)
    {
        int end = Math.Min(_count, _part + parallel);
        for (int p = _part; p < end; p++)
        {
            if (!cache.TryGet(_archive, _first + p, WorldPageKind.Texture, out var bytes,
                priority - (p - _part)) || p != _part) continue;
            if (_encoded == null)
            {
                int size = 0;
                for (int i = 0; i < _count; i++) size = checked(size + _archive[_first + i].DecodedBytes);
                if (size is <= 0 or > 256 << 20) throw new InvalidDataException("Invalid encoded map size");
                _encoded = GC.AllocateUninitializedArray<byte>(size);
            }
            bytes.Span.CopyTo(_encoded.AsSpan(_offset));
            _offset += bytes.Length;
            _part++;
        }
        return _part == _count;
    }

    private static Texture2D.DecodedRgba Decode(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        return Texture2D.DecodeForUpload(stream);
    }

    private bool Ready()
    {
        if (_pixels != null) return true;
        if (_decode == null && _platform == null)
        {
            var encoded = _encoded!;
            if (Graphics.BackendDevice is IWorldImageDevice device)
                _platform = device.BeginImage(encoded, _width, _height);
            if (_platform == null)
            {
                _encoded = null;
                if (OperatingSystem.IsBrowser()) _pixels = Decode(encoded);
                else _decode = Task.Run(() => Decode(encoded));
            }
        }
        if (_platform != null)
        {
            if (_platform.Pending) return false;
            if (!_platform.Failed) return true;
            // Some browsers can decode JPEG but reject individual PNG profiles.
            _platform.Dispose();
            _platform = null;
            _pixels = Decode(_encoded!);
            _encoded = null;
        }
        if (_decode != null)
        {
            if (!_decode.IsCompleted) return false;
            _pixels = _decode.GetAwaiter().GetResult();
            _decode = null;
        }
        if (_pixels!.Width != _width || _pixels.Height != _height)
            throw new InvalidDataException("Atlas and decoded dimensions differ");
        return true;
    }

    // Use pages directly. No concatenated map, RGBA decode, or GPU mip
    // generation. Submit only the rows that fit this frame's shared quota.
    private Texture2D? AdvanceBlocks(WorldPageCache cache, Texture2D source, TextureImageFormat format,
        int priority, int parallel, int maxBytes)
    {
        int stop = Math.Min(_count, _part + parallel);
        for (int p = _part; p < stop; p++)
        {
            if (!cache.TryGet(_archive, _first + p, WorldPageKind.Texture, out var page,
                priority - (p - _part)) || p != _part) continue;
            while (_offset < page.Length)
            {
                int budget = Math.Min(maxBytes, cache.RemainingUploadBytes);
                if (!_blocks.TryTake(page.Length - _offset, budget, out var strip)) return null;
                if (!cache.TryReserveUpload(strip.Bytes))
                    throw new InvalidOperationException("The shared texture upload quota changed during a strip.");
                _incoming ??= new Texture2D((uint)_width, (uint)_height, format, (uint)_blocks.LevelCount)
                    { Srgb = source.Srgb };
                using var cmd = Graphics.GetCommandBuffer("WorldAtlas.BlockRows");
                cmd.EncodeUpdateTexture2D(_incoming.Handle, strip.Mip, 0, strip.Y, (uint)strip.Width, (uint)strip.Height,
                    page.Span.Slice(_offset, strip.Bytes));
                Graphics.Submit(cmd);
                _offset += strip.Bytes;
                maxBytes -= strip.Bytes;
            }
            _part++;
            _offset = 0;
        }
        if (_part != _count) return null;
        if (!_blocks.Complete) throw new InvalidDataException("Missing compressed mip rows");
        return Finish(source);
    }

    internal Texture2D? Advance(WorldPageCache cache, Texture2D source, int priority, int parallel, int maxBytes)
    {
        if (_compressed is { } format) return AdvanceBlocks(cache, source, format, priority, parallel, maxBytes);
        if (_part != _count && !Gather(cache, priority, parallel)) return null;
        if (!Ready()) return null;
        int rowBytes = _width * 4;
        int rows = Math.Min(_height - _row, Math.Min(cache.RemainingUploadBytes, maxBytes) / rowBytes);
        if (rows <= 0 || !cache.TryReserveUpload(rows * rowBytes)) return null;
        _incoming ??= new Texture2D((uint)_width, (uint)_height, false, source.ImageFormat) { Srgb = source.Srgb };
        if (_platform != null)
        {
            if (!_platform.CopyTo(_incoming, _row, rows))
            {
                _platform.Dispose();
                _platform = null;
                _pixels = Decode(_encoded!);
                if (_pixels.Width != _width || _pixels.Height != _height)
                    throw new InvalidDataException("Atlas fallback dimensions differ");
                _row = 0;
                return null;
            }
        }
        else
        {
            _incoming.SetData<byte>(_pixels!.Pixels.AsMemory(_row * rowBytes, rows * rowBytes),
                0, _row, (uint)_width, (uint)rows);
        }
        _row += rows;
        if (_row != _height) return null;
        if (source.IsMipmapped) _incoming.GenerateMipmaps();
        return Finish(source);
    }

    private Texture2D Finish(Texture2D source)
    {
        _incoming!.SetWrapModes(source.WrapMode, source.WrapMode);
        _incoming.SetTextureFilters(source.MinFilter, source.MagFilter);
        _incoming.SetTextureSamplerParameters(source.MipBias, source.AnisoLevel);
        var ready = _incoming;
        _incoming = null;
        return ready;
    }

    public void Dispose()
    {
        if (_incoming != null) Graphics.DeferDispose(_incoming);
        _platform?.Dispose();
        _encoded = null;
        _pixels = null;
        _decode = null;
        _incoming = null;
        _platform = null;
    }
}
