using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace XEngine.Ai.Server;

/// <summary>
/// Process-owned stdin for replaceable MCP transports. Windows standard-input reads may keep
/// running after a caller cancels its wait. Retain that one read and its private buffer, so the
/// next transport receives its bytes instead of an abandoned reader consuming the first request.
/// No host owns this stream's lifetime; disposing a session reader must not close process stdin.
/// </summary>
internal sealed class RestartableStdinStream(Stream input) : Stream
{
    private static readonly Lazy<RestartableStdinStream> ProcessInput = new(
        static () => new RestartableStdinStream(Console.OpenStandardInput()));

    internal static Stream StandardInput => ProcessInput.Value;

    private readonly byte[] _buffer = new byte[4096];
    private readonly SemaphoreSlim _readerGate = new(1, 1);
    private Task<int>? _pendingRead;
    private int _offset;
    private int _buffered;
    private bool _endOfStream;

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.Length == 0) return 0;
        await _readerGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_buffered == 0 && !_endOfStream)
            {
                // Never read into the session's memory: cancellation lets its StreamReader
                // release/reuse that memory while an uncancellable native read is still pending.
                _pendingRead ??= input.ReadAsync(_buffer, 0, _buffer.Length, CancellationToken.None);
                int count = await _pendingRead.WaitAsync(cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                _pendingRead = null;
                _offset = 0;
                _buffered = count;
                _endOfStream = count == 0;
            }

            int copied = Math.Min(buffer.Length, _buffered);
            _buffer.AsMemory(_offset, copied).CopyTo(buffer);
            _offset += copied;
            _buffered -= copied;
            return copied;
        }
        finally
        {
            _readerGate.Release();
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    // The OS handle, the one pending read and the 4 KiB buffer belong to the process, not an
    // individual server/StreamReader. Tests supplying another input retain ownership of it too.
    protected override void Dispose(bool disposing) { }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
