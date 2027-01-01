// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using Microsoft.Win32.SafeHandles;

namespace XEngine.Runtime.AssetStreaming;

/// <summary>
/// Read-only, seekable, thread-safe <see cref="Stream"/> over a fixed byte slice of an OS file handle.
/// Uses <see cref="RandomAccess.Read(SafeFileHandle, Span{byte}, long)"/> (<c>pread64</c> on POSIX /
/// Android) so multiple slices sharing a <c>dup()</c>'d APK descriptor never contend on the kernel
/// file offset, while avoiding full-asset heap copies and cache materialization.
/// </summary>
public sealed class BoundedFileHandleStream : Stream
{
    private const int DefaultBufferSize = 16 * 1024;

    private readonly SafeFileHandle _handle;
    private readonly long _startOffset;
    private readonly long _length;
    private readonly bool _ownsHandle;
    private readonly int _bufferSize;

    private byte[]? _buffer;
    private long _bufferOffset;
    private int _bufferCount;
    private long _position;
    private bool _disposed;

    public BoundedFileHandleStream(
        SafeFileHandle handle,
        long startOffset,
        long length,
        bool ownsHandle = true,
        int bufferSize = DefaultBufferSize)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (handle.IsInvalid)
            throw new ArgumentException("File handle is invalid.", nameof(handle));
        if (startOffset < 0)
            throw new ArgumentOutOfRangeException(nameof(startOffset));
        if (length < 0)
            throw new ArgumentOutOfRangeException(nameof(length));
        if (bufferSize < 0)
            throw new ArgumentOutOfRangeException(nameof(bufferSize));

        _handle = handle;
        _startOffset = startOffset;
        _length = length;
        _ownsHandle = ownsHandle;
        _bufferSize = bufferSize;
    }

    public override bool CanRead => !_disposed;
    public override bool CanSeek => !_disposed;
    public override bool CanWrite => false;

    public override long Length
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _length;
        }
    }

    public override long Position
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _position;
        }
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (value < 0)
                throw new ArgumentOutOfRangeException(nameof(value));
            _position = value;
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.Length == 0 || _position >= _length)
            return 0;

        int remaining = (int)Math.Min(buffer.Length, _length - _position);

        // Serve directly from the read-ahead window when the current position falls inside it.
        if (_buffer != null && _bufferCount > 0 &&
            _position >= _bufferOffset && _position < _bufferOffset + _bufferCount)
        {
            int idx = (int)(_position - _bufferOffset);
            int available = Math.Min(remaining, _bufferCount - idx);
            _buffer.AsSpan(idx, available).CopyTo(buffer);
            _position += available;
            return available;
        }

        // Bypass the small read-ahead buffer for large reads to avoid an extra copy.
        if (_bufferSize == 0 || remaining >= _bufferSize)
        {
            int direct = RandomAccess.Read(_handle, buffer.Slice(0, remaining), _startOffset + _position);
            _position += direct;
            return direct;
        }

        _buffer ??= new byte[_bufferSize];
        int fillSize = (int)Math.Min(_bufferSize, _length - _position);
        int filled = RandomAccess.Read(_handle, _buffer.AsSpan(0, fillSize), _startOffset + _position);
        _bufferOffset = _position;
        _bufferCount = filled;
        if (filled == 0)
            return 0;

        int toCopy = Math.Min(remaining, filled);
        _buffer.AsSpan(0, toCopy).CopyTo(buffer);
        _position += toCopy;
        return toCopy;
    }

    public override int ReadByte()
    {
        Span<byte> single = stackalloc byte[1];
        return Read(single) == 1 ? single[0] : -1;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        long target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        if (target < 0)
            throw new IOException("Attempted to seek before the beginning of the asset slice.");
        _position = target;
        return _position;
    }

    public override void Flush() { }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            _disposed = true;
            _buffer = null;
            _bufferCount = 0;
            if (disposing && _ownsHandle)
                _handle.Dispose();
        }
        base.Dispose(disposing);
    }
}
