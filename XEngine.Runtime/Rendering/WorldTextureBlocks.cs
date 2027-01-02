// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.Rendering;

/// <summary>Walk tightly packed mips in whole compressed block rows. The logical
/// height of a tail can be smaller than a block. A row may never span two pages.</summary>
internal struct WorldTextureBlocks
{
    private readonly TextureImageFormat _format;
    private readonly int _blockHeight;
    private int _width, _height, _mip, _row, _rowBytes;

    internal readonly record struct Strip(int Mip, int Width, int Y, int Height, int Bytes);

    public WorldTextureBlocks(TextureImageFormat format, int width, int height)
    {
        _format = format;
        var (bw, bh) = Texture.GetCompressedBlockDimensions(format);
        if (width <= 0 || height <= 0 || width % bw != 0 || height % bh != 0)
            throw new InvalidDataException("Invalid block-aligned texture dimensions");
        _blockHeight = (int)bh;
        _width = width;
        _height = height;
        _rowBytes = Texture.GetDataSize(format, (uint)width, 1);
        LevelCount = 1 + System.Numerics.BitOperations.Log2((uint)Math.Max(width, height));
    }

    public readonly int LevelCount { get; }
    public readonly bool Complete => _mip == LevelCount;

    public bool TryTake(int pageBytes, int uploadBudget, out Strip strip)
    {
        if (Complete || pageBytes < _rowBytes)
            throw new InvalidDataException("Compressed page has trailing bytes or a split block row");
        int rows = Math.Min((_height - _row + _blockHeight - 1) / _blockHeight,
            Math.Min(pageBytes, uploadBudget) / _rowBytes);
        if (rows <= 0) { strip = default; return false; }
        int lines = Math.Min(_height - _row, rows * _blockHeight);
        strip = new Strip(_mip, _width, _row, lines, rows * _rowBytes);
        _row += lines;
        if (_row == _height)
        {
            _row = 0;
            _mip++;
            _width = Math.Max(1, _width >> 1);
            _height = Math.Max(1, _height >> 1);
            _rowBytes = Texture.GetDataSize(_format, (uint)_width, 1);
        }
        return true;
    }
}
