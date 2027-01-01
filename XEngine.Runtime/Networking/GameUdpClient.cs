// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Net;
using System.Threading;

using XEngine.Async;

#if !XENGINE_WEB
using System.Net.Sockets;
#endif

namespace XEngine.Runtime.Networking;

/// <summary>A single UDP datagram paired with its source endpoint.</summary>
public readonly record struct UdpDatagram(byte[] Data, IPEndPoint RemoteEndPoint);

/// <summary>
/// Public async UDP datagram socket for game scripts using <see cref="XTask"/>.
/// Raw UDP is unavailable on browser/WASM targets and throws <see cref="PlatformNotSupportedException"/>.
/// </summary>
public sealed class GameUdpClient : IManagedNetworkClient, IDisposable
{
    private readonly NetworkConnectionOptions _options;
    private readonly CancellationTokenSource _disposeCts = new();
#if !XENGINE_WEB
    private UdpClient? _client;
#endif
    private long _sessionId;
    private int _disposed;
    private int _receiveLoopStarted;
    private CancellationTokenSource? _receiveLoopCts;

    public event Action<UdpDatagram>? OnDatagramReceived;
    public event Action<Exception>? OnError;

    public GameUdpClient(NetworkConnectionOptions? options = null)
    {
        _options = options ?? new NetworkConnectionOptions();
        _sessionId = NetworkLifecycle.Register(this);
    }

    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;
    public bool IsBound { get; private set; }
    public long SessionId => _sessionId;
    public IPEndPoint? LocalEndPoint { get; private set; }
    public IPEndPoint? RemoteEndPoint { get; private set; }

    /// <summary>Binds the socket to a local endpoint (port 0 picks an ephemeral OS port).</summary>
    public void Bind(IPEndPoint localEndPoint)
    {
        ArgumentNullException.ThrowIfNull(localEndPoint);
        NetworkCapabilities.ThrowIfUnsupported(NetworkProtocol.Udp);
        ThrowIfDisposed();

#if !XENGINE_WEB
        DisposeSocket();
        var client = new UdpClient(localEndPoint.AddressFamily);
        if (_options.ReuseAddress)
            client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        if (_options.UdpEnableBroadcast)
            client.EnableBroadcast = true;
        client.Client.Bind(localEndPoint);
        _client = client;
        LocalEndPoint = client.Client.LocalEndPoint as IPEndPoint;
        IsBound = true;
#endif
    }

    public void Bind(int port = 0, bool ipv6 = false)
        => Bind(new IPEndPoint(ipv6 ? IPAddress.IPv6Any : IPAddress.Any, port));

    /// <summary>Sets a default remote endpoint for <see cref="SendAsync"/>.</summary>
    public void Connect(IPEndPoint remoteEndPoint)
    {
        ArgumentNullException.ThrowIfNull(remoteEndPoint);
        NetworkCapabilities.ThrowIfUnsupported(NetworkProtocol.Udp);
        ThrowIfDisposed();

#if !XENGINE_WEB
        EnsureBound(remoteEndPoint.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6);
        _client!.Connect(remoteEndPoint);
        RemoteEndPoint = remoteEndPoint;
#endif
    }

    public async XTask<int> SendToAsync(
        ReadOnlyMemory<byte> datagram,
        IPEndPoint remoteEndPoint,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(remoteEndPoint);
        NetworkCapabilities.ThrowIfUnsupported(NetworkProtocol.Udp);
        ThrowIfDisposed();

        if (datagram.Length > _options.EffectiveMaxMessageBytes)
            throw new NetworkException(NetworkErrorCode.MessageTooLarge, $"Datagram length {datagram.Length} exceeds MaxMessageBytes ({_options.EffectiveMaxMessageBytes}).");

#if !XENGINE_WEB
        EnsureBound(remoteEndPoint.AddressFamily == AddressFamily.InterNetworkV6);
        using CancellationTokenSource linked = NetworkLifecycle.CreateLinkedCts(
            cancellationToken, _disposeCts.Token, _options.OperationTimeout, out CancellationTokenSource? timeoutCts);
        try
        {
            return await _client!.SendAsync(datagram, remoteEndPoint, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException oce)
        {
            throw NetworkLifecycle.TranslateCancellation(
                oce, cancellationToken, timeoutCts, _disposeCts.Token, "UdpClient.SendToAsync", _options.OperationTimeout);
        }
        catch (SocketException ex)
        {
            throw new NetworkException(NetworkErrorCode.Disconnected, $"UDP send failed: {ex.Message}", ex);
        }
        finally
        {
            timeoutCts?.Dispose();
        }
#else
        return await XTask.FromResult(0);
#endif
    }

    public async XTask<int> SendAsync(ReadOnlyMemory<byte> datagram, CancellationToken cancellationToken = default)
    {
        NetworkCapabilities.ThrowIfUnsupported(NetworkProtocol.Udp);
        ThrowIfDisposed();

#if !XENGINE_WEB
        if (RemoteEndPoint == null || _client == null)
            throw new NetworkException(NetworkErrorCode.InvalidState, "Call Connect() before SendAsync(), or use SendToAsync().");

        using CancellationTokenSource linked = NetworkLifecycle.CreateLinkedCts(
            cancellationToken, _disposeCts.Token, _options.OperationTimeout, out CancellationTokenSource? timeoutCts);
        try
        {
            return await _client.SendAsync(datagram, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException oce)
        {
            throw NetworkLifecycle.TranslateCancellation(
                oce, cancellationToken, timeoutCts, _disposeCts.Token, "UdpClient.SendAsync", _options.OperationTimeout);
        }
        catch (SocketException ex)
        {
            throw new NetworkException(NetworkErrorCode.Disconnected, $"UDP send failed: {ex.Message}", ex);
        }
        finally
        {
            timeoutCts?.Dispose();
        }
#else
        return await XTask.FromResult(0);
#endif
    }

    public async XTask<UdpDatagram> ReceiveFromAsync(CancellationToken cancellationToken = default)
    {
        NetworkCapabilities.ThrowIfUnsupported(NetworkProtocol.Udp);
        ThrowIfDisposed();

#if !XENGINE_WEB
        if (_client == null)
            throw new NetworkException(NetworkErrorCode.InvalidState, "Call Bind() before receiving UDP datagrams.");

        using CancellationTokenSource linked = NetworkLifecycle.CreateLinkedCts(
            cancellationToken, _disposeCts.Token, _options.OperationTimeout, out CancellationTokenSource? timeoutCts);
        try
        {
            UdpReceiveResult result = await _client.ReceiveAsync(linked.Token).ConfigureAwait(false);
            return new UdpDatagram(result.Buffer, result.RemoteEndPoint);
        }
        catch (OperationCanceledException oce)
        {
            throw NetworkLifecycle.TranslateCancellation(
                oce, cancellationToken, timeoutCts, _disposeCts.Token, "UdpClient.ReceiveFromAsync", _options.OperationTimeout);
        }
        catch (SocketException ex)
        {
            throw new NetworkException(NetworkErrorCode.Disconnected, $"UDP receive failed: {ex.Message}", ex);
        }
        finally
        {
            timeoutCts?.Dispose();
        }
#else
        return await XTask.FromResult(default(UdpDatagram));
#endif
    }

    public void StartReceiveLoop(CancellationToken cancellationToken = default)
    {
        NetworkCapabilities.ThrowIfUnsupported(NetworkProtocol.Udp);
        ThrowIfDisposed();
        if (!IsBound)
            throw new NetworkException(NetworkErrorCode.InvalidState, "Call Bind() before starting UDP receive loop.");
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
        UdpClient? client = _client;
        if (client == null) return;

        try
        {
            while (!ct.IsCancellationRequested && !IsDisposed)
            {
                UdpReceiveResult result = await client.ReceiveAsync(ct).ConfigureAwait(false);
                var packet = new UdpDatagram(result.Buffer, result.RemoteEndPoint);
                Action<UdpDatagram>? handler = OnDatagramReceived;
                if (handler != null)
                    NetworkLifecycle.Dispatch(this, _options.Owner, _options.CallbackThread, () => handler(packet));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            if (!IsDisposed)
                DispatchError(new NetworkException(NetworkErrorCode.Disconnected, ex.Message, ex));
        }
    }

    private void EnsureBound(bool ipv6)
    {
        if (_client == null)
            Bind(port: 0, ipv6: ipv6);
    }
#endif

    public void ShutdownForSessionEnd(NetworkDisconnectReason reason)
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _receiveLoopCts?.Cancel();
        _disposeCts.Cancel();
        DisposeSocket();
        IsBound = false;
        _receiveLoopCts?.Dispose();
        _disposeCts.Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        NetworkLifecycle.Unregister(this);
        _receiveLoopCts?.Cancel();
        _disposeCts.Cancel();
        DisposeSocket();
        IsBound = false;
        _receiveLoopCts?.Dispose();
        _disposeCts.Dispose();
    }

    private void DisposeSocket()
    {
#if !XENGINE_WEB
        UdpClient? client = Interlocked.Exchange(ref _client, null);
        try { client?.Close(); } catch { }
        try { client?.Dispose(); } catch { }
#endif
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
            throw new ObjectDisposedException(nameof(GameUdpClient));
    }
}
