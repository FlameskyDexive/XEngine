// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Threading;

using XEngine.Async;

#if !XENGINE_WEB
using System.Net.Sockets;
#endif

namespace XEngine.Runtime.Networking;

/// <summary>
/// Public async TCP stream client for game scripts using <see cref="XTask"/>.
/// Raw TCP is unavailable on browser/WASM targets and throws <see cref="PlatformNotSupportedException"/>.
/// Use <see cref="LengthPrefixedFrameReader"/> / <see cref="LengthPrefixedFrameWriter"/> to delimit
/// discrete messages across TCP stream boundaries.
/// </summary>
public sealed class GameTcpClient : IManagedNetworkClient, IDisposable
{
    private readonly NetworkConnectionOptions _options;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
#if !XENGINE_WEB
    private TcpClient? _client;
    private NetworkStream? _stream;
#endif
    private long _sessionId;
    private int _state = (int)NetworkState.Disconnected;
    private int _disposed;
    private int _disconnectNotified;
    private int _receiveLoopStarted;
    private CancellationTokenSource? _receiveLoopCts;

    public event Action<NetworkState>? OnStateChanged;
    public event Action<byte[]>? OnDataReceived;
    public event Action<NetworkCloseInfo>? OnDisconnected;
    public event Action<Exception>? OnError;

    public GameTcpClient(NetworkConnectionOptions? options = null)
    {
        _options = options ?? new NetworkConnectionOptions();
        _sessionId = NetworkLifecycle.Register(this);
    }

    public NetworkState State => (NetworkState)Volatile.Read(ref _state);
    public bool IsConnected
    {
        get
        {
#if !XENGINE_WEB
            return State == NetworkState.Connected && _client is { Connected: true };
#else
            return false;
#endif
        }
    }
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;
    public long SessionId => _sessionId;
    public EndPoint? RemoteEndPoint { get; private set; }

    public async XTask ConnectAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        if (port is <= 0 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), "Port must be between 1 and 65535.");
        NetworkCapabilities.ThrowIfUnsupported(NetworkProtocol.Tcp);
        ThrowIfDisposed();

        if (State != NetworkState.Disconnected)
            throw new NetworkException(NetworkErrorCode.InvalidState, $"Cannot connect while state is {State}.");

#if !XENGINE_WEB
        SetState(NetworkState.Connecting);
        var client = new TcpClient { NoDelay = _options.TcpNoDelay };
        if (_options.ReuseAddress)
            client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _client = client;

        using CancellationTokenSource linked = NetworkLifecycle.CreateLinkedCts(
            cancellationToken, _disposeCts.Token, _options.ConnectTimeout, out CancellationTokenSource? timeoutCts);
        try
        {
            await client.ConnectAsync(host, port, linked.Token).ConfigureAwait(false);
            _stream = client.GetStream();
            RemoteEndPoint = client.Client.RemoteEndPoint;
            SetState(NetworkState.Connected);
        }
        catch (OperationCanceledException oce)
        {
            SetState(NetworkState.Faulted);
            DisposeSocket();
            throw NetworkLifecycle.TranslateCancellation(
                oce, cancellationToken, timeoutCts, _disposeCts.Token, "TcpClient.ConnectAsync", _options.ConnectTimeout);
        }
        catch (Exception ex)
        {
            SetState(NetworkState.Faulted);
            DisposeSocket();
            throw new NetworkException(NetworkErrorCode.Disconnected, $"TCP connect failed: {ex.Message}", ex);
        }
        finally
        {
            timeoutCts?.Dispose();
        }
#else
        await XTask.CompletedTask;
#endif
    }

    public XTask ConnectAsync(IPEndPoint endPoint, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(endPoint);
        return ConnectAsync(endPoint.Address.ToString(), endPoint.Port, cancellationToken);
    }

    public async XTask SendAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
    {
        NetworkCapabilities.ThrowIfUnsupported(NetworkProtocol.Tcp);
        ThrowIfDisposed();

#if !XENGINE_WEB
        NetworkStream stream = _stream ?? throw new NetworkException(NetworkErrorCode.InvalidState, "TCP client is not connected.");
        if (!IsConnected)
            throw new NetworkException(NetworkErrorCode.InvalidState, $"Cannot send while TCP state is {State}.");

        using CancellationTokenSource linked = NetworkLifecycle.CreateLinkedCts(
            cancellationToken, _disposeCts.Token, _options.OperationTimeout, out CancellationTokenSource? timeoutCts);
        bool entered = false;
        try
        {
            await _sendLock.WaitAsync(linked.Token).ConfigureAwait(false);
            entered = true;
            await stream.WriteAsync(payload, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException oce)
        {
            throw NetworkLifecycle.TranslateCancellation(
                oce, cancellationToken, timeoutCts, _disposeCts.Token, "TcpClient.SendAsync", _options.OperationTimeout);
        }
        catch (IOException ex)
        {
            NotifyDisconnectedOnce(new NetworkCloseInfo(NetworkDisconnectReason.RemoteReset, null, ex.Message, ex));
            throw new NetworkException(NetworkErrorCode.Disconnected, $"TCP send failed: {ex.Message}", ex);
        }
        catch (SocketException ex)
        {
            NotifyDisconnectedOnce(new NetworkCloseInfo(NetworkDisconnectReason.RemoteReset, null, ex.Message, ex));
            throw new NetworkException(NetworkErrorCode.Disconnected, $"TCP send failed: {ex.Message}", ex);
        }
        finally
        {
            if (entered) _sendLock.Release();
            timeoutCts?.Dispose();
        }
#else
        await XTask.CompletedTask;
#endif
    }

    /// <summary>Reads a raw chunk from the TCP stream. Returns <c>0</c> when the remote peer closes cleanly (EOF).</summary>
    public async XTask<int> ReceiveAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        NetworkCapabilities.ThrowIfUnsupported(NetworkProtocol.Tcp);
        ThrowIfDisposed();

#if !XENGINE_WEB
        NetworkStream stream = _stream ?? throw new NetworkException(NetworkErrorCode.InvalidState, "TCP client is not connected.");
        using CancellationTokenSource linked = NetworkLifecycle.CreateLinkedCts(
            cancellationToken, _disposeCts.Token, _options.OperationTimeout, out CancellationTokenSource? timeoutCts);
        try
        {
            int bytesRead = await stream.ReadAsync(destination, linked.Token).ConfigureAwait(false);
            if (bytesRead == 0)
            {
                SetState(NetworkState.Closed);
                NotifyDisconnectedOnce(new NetworkCloseInfo(NetworkDisconnectReason.RemoteClose, null, "Remote closed TCP stream (EOF)."));
            }
            return bytesRead;
        }
        catch (OperationCanceledException oce)
        {
            throw NetworkLifecycle.TranslateCancellation(
                oce, cancellationToken, timeoutCts, _disposeCts.Token, "TcpClient.ReceiveAsync", _options.OperationTimeout);
        }
        catch (IOException ex)
        {
            SetState(NetworkState.Faulted);
            NotifyDisconnectedOnce(new NetworkCloseInfo(NetworkDisconnectReason.RemoteReset, null, ex.Message, ex));
            throw new NetworkException(NetworkErrorCode.Disconnected, $"TCP receive failed: {ex.Message}", ex);
        }
        catch (SocketException ex)
        {
            SetState(NetworkState.Faulted);
            NotifyDisconnectedOnce(new NetworkCloseInfo(NetworkDisconnectReason.RemoteReset, null, ex.Message, ex));
            throw new NetworkException(NetworkErrorCode.Disconnected, $"TCP receive failed: {ex.Message}", ex);
        }
        finally
        {
            timeoutCts?.Dispose();
        }
#else
        return await XTask.FromResult(0);
#endif
    }

    /// <summary>Starts the background stream read loop emitting copied byte chunks via <see cref="OnDataReceived"/>.</summary>
    public void StartReceiveLoop(CancellationToken cancellationToken = default)
    {
        NetworkCapabilities.ThrowIfUnsupported(NetworkProtocol.Tcp);
        ThrowIfDisposed();
        if (!IsConnected)
            throw new NetworkException(NetworkErrorCode.InvalidState, "TCP client must be connected before starting receive loop.");
        if (Interlocked.Exchange(ref _receiveLoopStarted, 1) != 0)
            return;

        _receiveLoopCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);
#if !XENGINE_WEB
        RunReceiveLoopAsync(_receiveLoopCts.Token).Forget();
#endif
    }

#if !XENGINE_WEB
    private async XTaskVoid RunReceiveLoopAsync(CancellationToken ct)
    {
        NetworkStream? stream = _stream;
        if (stream == null) return;
        byte[] buffer = new byte[_options.EffectiveReceiveBufferSize];

        try
        {
            while (!ct.IsCancellationRequested && !IsDisposed)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
                if (read == 0)
                {
                    SetState(NetworkState.Closed);
                    NotifyDisconnectedOnce(new NetworkCloseInfo(NetworkDisconnectReason.RemoteClose, null, "Remote closed TCP stream (EOF)."));
                    return;
                }

                byte[] copy = new byte[read];
                Buffer.BlockCopy(buffer, 0, copy, 0, read);
                Action<byte[]>? handler = OnDataReceived;
                if (handler != null)
                    NetworkLifecycle.Dispatch(this, _options.Owner, _options.CallbackThread, () => handler(copy));
            }
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed && State != NetworkState.Closed)
            {
                SetState(NetworkState.Closed);
                NotifyDisconnectedOnce(new NetworkCloseInfo(NetworkDisconnectReason.Canceled, null, "TCP receive loop canceled."));
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            if (!IsDisposed && State != NetworkState.Closed)
            {
                DispatchError(new NetworkException(NetworkErrorCode.Disconnected, ex.Message, ex));
                SetState(NetworkState.Faulted);
                NotifyDisconnectedOnce(new NetworkCloseInfo(NetworkDisconnectReason.RemoteReset, null, ex.Message, ex));
            }
        }
    }
#endif

    public void Close()
    {
        if (IsDisposed) return;
        SetState(NetworkState.Closing);
        DisposeSocket();
        SetState(NetworkState.Closed);
        NotifyDisconnectedOnce(new NetworkCloseInfo(NetworkDisconnectReason.LocalClose, null, "Closed by client."));
    }

    public void ShutdownForSessionEnd(NetworkDisconnectReason reason)
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _receiveLoopCts?.Cancel();
        _disposeCts.Cancel();
        DisposeSocket();
        Volatile.Write(ref _state, (int)NetworkState.Disposed);
        _receiveLoopCts?.Dispose();
        _disposeCts.Dispose();
        _sendLock.Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        NetworkLifecycle.Unregister(this);
        _receiveLoopCts?.Cancel();
        _disposeCts.Cancel();
        DisposeSocket();
        Volatile.Write(ref _state, (int)NetworkState.Disposed);
        _receiveLoopCts?.Dispose();
        _disposeCts.Dispose();
        _sendLock.Dispose();
    }

    private void DisposeSocket()
    {
#if !XENGINE_WEB
        NetworkStream? stream = Interlocked.Exchange(ref _stream, null);
        TcpClient? client = Interlocked.Exchange(ref _client, null);
        try { stream?.Dispose(); } catch { }
        try { client?.Close(); } catch { }
        try { client?.Dispose(); } catch { }
#endif
    }

    private void SetState(NetworkState next)
    {
        if (IsDisposed) return;
        int prev = Interlocked.Exchange(ref _state, (int)next);
        if (prev == (int)next) return;
        Action<NetworkState>? handler = OnStateChanged;
        if (handler != null)
            NetworkLifecycle.Dispatch(this, _options.Owner, _options.CallbackThread, () => handler(next));
    }

    private void NotifyDisconnectedOnce(NetworkCloseInfo info)
    {
        if (Interlocked.Exchange(ref _disconnectNotified, 1) != 0)
            return;
        Action<NetworkCloseInfo>? handler = OnDisconnected;
        if (handler != null)
            NetworkLifecycle.Dispatch(this, _options.Owner, _options.CallbackThread, () => handler(info));
    }

    private void DispatchError(Exception ex)
    {
        Action<Exception>? handler = OnError;
        if (handler != null)
            NetworkLifecycle.Dispatch(this, _options.Owner, _options.CallbackThread, () => handler(ex));
    }

    private void ThrowIfDisposed()
    {
        if (IsDisposed)
            throw new ObjectDisposedException(nameof(GameTcpClient));
    }
}

/// <summary>Encodes discrete messages with a 4-byte big-endian length prefix for TCP streams.</summary>
public static class LengthPrefixedFrameWriter
{
    public const int HeaderSize = 4;

    public static byte[] Encode(ReadOnlySpan<byte> payload, int maxFrameBytes = 4 * 1024 * 1024)
    {
        if (payload.Length > maxFrameBytes)
            throw new NetworkException(NetworkErrorCode.MessageTooLarge, $"Frame length {payload.Length} exceeds maxFrameBytes ({maxFrameBytes}).");

        byte[] frame = new byte[HeaderSize + payload.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(0, HeaderSize), payload.Length);
        payload.CopyTo(frame.AsSpan(HeaderSize));
        return frame;
    }
}

/// <summary>
/// Reassembles 4-byte big-endian length-prefixed messages from arbitrary TCP stream chunks
/// (handles partial headers, split payloads, and multiple coalesced messages per read).
/// </summary>
public sealed class LengthPrefixedFrameReader
{
    private readonly int _maxFrameBytes;
    private byte[] _buffer;
    private int _count;

    public LengthPrefixedFrameReader(int maxFrameBytes = 4 * 1024 * 1024, int initialCapacity = 4096)
    {
        _maxFrameBytes = Math.Max(1, maxFrameBytes);
        _buffer = new byte[Math.Max(LengthPrefixedFrameWriter.HeaderSize, initialCapacity)];
    }

    /// <summary>Appends newly received stream bytes into the internal accumulation buffer.</summary>
    public void Append(ReadOnlySpan<byte> chunk)
    {
        if (chunk.IsEmpty) return;
        EnsureCapacity(_count + chunk.Length);
        chunk.CopyTo(_buffer.AsSpan(_count));
        _count += chunk.Length;
    }

    /// <summary>Attempts to extract one complete frame payload. Call in a loop until it returns <c>false</c>.</summary>
    public bool TryReadFrame(out byte[] payload)
    {
        payload = Array.Empty<byte>();
        if (_count < LengthPrefixedFrameWriter.HeaderSize)
            return false;

        int length = BinaryPrimitives.ReadInt32BigEndian(_buffer.AsSpan(0, LengthPrefixedFrameWriter.HeaderSize));
        if (length < 0 || length > _maxFrameBytes)
            throw new NetworkException(NetworkErrorCode.MessageTooLarge, $"Invalid or oversized TCP frame length: {length} (max {_maxFrameBytes}).");

        int total = LengthPrefixedFrameWriter.HeaderSize + length;
        if (_count < total)
            return false;

        payload = length == 0 ? Array.Empty<byte>() : new byte[length];
        if (length > 0)
            Buffer.BlockCopy(_buffer, LengthPrefixedFrameWriter.HeaderSize, payload, 0, length);

        int remaining = _count - total;
        if (remaining > 0)
            Buffer.BlockCopy(_buffer, total, _buffer, 0, remaining);
        _count = remaining;
        return true;
    }

    public void Clear() => _count = 0;

    private void EnsureCapacity(int required)
    {
        if (required <= _buffer.Length) return;
        int next = _buffer.Length;
        while (next < required)
            next = checked(next * 2);
        Array.Resize(ref _buffer, next);
    }
}
