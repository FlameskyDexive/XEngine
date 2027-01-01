// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;

using XEngine.Async;

namespace XEngine.Runtime.Networking;

/// <summary>
/// Public WebSocket client for game scripts using <see cref="XTask"/>.
/// Supports text and binary messages, fragmented frame reassembly, active close, remote close/reset
/// notification, timeouts, cancellation, main-thread callback marshaling, and automatic shutdown on
/// <see cref="Application.Quitting"/> or owner <see cref="EngineObject"/> disposal.
/// </summary>
public sealed class GameWebSocket : IManagedNetworkClient, IDisposable
{
    private readonly NetworkConnectionOptions _options;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private ClientWebSocket? _socket;
    private long _sessionId;
    private int _state = (int)NetworkState.Disconnected;
    private int _disposed;
    private int _closeNotified;
    private int _receiveLoopStarted;
    private CancellationTokenSource? _receiveLoopCts;

    /// <summary>Raised when the connection transitions between lifecycle states.</summary>
    public event Action<NetworkState>? OnStateChanged;

    /// <summary>Raised when a complete UTF-8 text message arrives.</summary>
    public event Action<string>? OnTextMessage;

    /// <summary>Raised when a complete binary message arrives.</summary>
    public event Action<byte[]>? OnBinaryMessage;

    /// <summary>Raised once when the connection closes locally, remotely, on quit, or due to fault.</summary>
    public event Action<NetworkCloseInfo>? OnClosed;

    /// <summary>Raised when an asynchronous receive or protocol error occurs.</summary>
    public event Action<Exception>? OnError;

    public GameWebSocket(NetworkConnectionOptions? options = null)
    {
        _options = options ?? new NetworkConnectionOptions();
        _sessionId = NetworkLifecycle.Register(this);
    }

    public NetworkState State => (NetworkState)Volatile.Read(ref _state);
    public bool IsConnected => State == NetworkState.Connected && _socket is { State: WebSocketState.Open };
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;
    public long SessionId => _sessionId;
    public Uri? RemoteUri { get; private set; }
    public WebSocketCloseStatus? LastCloseStatus { get; private set; }
    public string? LastCloseDescription { get; private set; }

    /// <summary>Connects to a <c>ws://</c> or <c>wss://</c> endpoint asynchronously.</summary>
    public async XTask ConnectAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uri);
        NetworkCapabilities.ThrowIfUnsupported(NetworkProtocol.WebSocket);
        ThrowIfDisposed();

        if (uri.Scheme is not ("ws" or "wss"))
            throw new ArgumentException($"WebSocket URI must use ws:// or wss:// scheme (got '{uri.Scheme}').", nameof(uri));

        if (State != NetworkState.Disconnected)
            throw new NetworkException(NetworkErrorCode.InvalidState, $"Cannot connect while state is {State}.");

        SetState(NetworkState.Connecting);
        RemoteUri = uri;
        var socket = new ClientWebSocket();
        ConfigureSocketOptions(socket);
        _socket = socket;

        using CancellationTokenSource linked = NetworkLifecycle.CreateLinkedCts(
            cancellationToken, _disposeCts.Token, _options.ConnectTimeout, out CancellationTokenSource? timeoutCts);
        try
        {
            await socket.ConnectAsync(uri, linked.Token).ConfigureAwait(false);
            SetState(NetworkState.Connected);
        }
        catch (OperationCanceledException oce)
        {
            SetState(NetworkState.Faulted);
            DisposeSocket();
            throw NetworkLifecycle.TranslateCancellation(
                oce, cancellationToken, timeoutCts, _disposeCts.Token, "WebSocket.ConnectAsync", _options.ConnectTimeout);
        }
        catch (Exception ex)
        {
            SetState(NetworkState.Faulted);
            DisposeSocket();
            throw new NetworkException(NetworkErrorCode.ProtocolError, $"WebSocket connect failed: {ex.Message}", ex);
        }
        finally
        {
            timeoutCts?.Dispose();
        }
    }

    public XTask ConnectAsync(string url, CancellationToken cancellationToken = default)
        => ConnectAsync(new Uri(url), cancellationToken);

    /// <summary>Starts the background receive loop once connected (raises <see cref="OnTextMessage"/> / <see cref="OnBinaryMessage"/> / <see cref="OnClosed"/>).</summary>
    public void StartReceiveLoop(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (!IsConnected)
            throw new NetworkException(NetworkErrorCode.InvalidState, "WebSocket must be connected before starting receive loop.");
        if (Interlocked.Exchange(ref _receiveLoopStarted, 1) != 0)
            return;

        _receiveLoopCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);
        RunReceiveLoopAsync(_receiveLoopCts.Token).Forget();
    }

    /// <summary>Sends a UTF-8 text message.</summary>
    public async XTask SendTextAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        await SendCoreAsync(bytes, WebSocketMessageType.Text, cancellationToken);
    }

    /// <summary>Sends a binary message.</summary>
    public XTask SendBinaryAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
        => SendCoreAsync(payload, WebSocketMessageType.Binary, cancellationToken);

    private async XTask SendCoreAsync(
        ReadOnlyMemory<byte> payload,
        WebSocketMessageType messageType,
        CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        ClientWebSocket socket = _socket ?? throw new NetworkException(NetworkErrorCode.InvalidState, "WebSocket is not connected.");
        if (socket.State != WebSocketState.Open)
            throw new NetworkException(NetworkErrorCode.InvalidState, $"Cannot send while WebSocket state is {socket.State}.");
        if (payload.Length > _options.EffectiveMaxMessageBytes)
            throw new NetworkException(NetworkErrorCode.MessageTooLarge, $"Payload length {payload.Length} exceeds MaxMessageBytes ({_options.EffectiveMaxMessageBytes}).");

        using CancellationTokenSource linked = NetworkLifecycle.CreateLinkedCts(
            cancellationToken, _disposeCts.Token, _options.OperationTimeout, out CancellationTokenSource? timeoutCts);
        bool entered = false;
        try
        {
            await _sendLock.WaitAsync(linked.Token).ConfigureAwait(false);
            entered = true;
            await socket.SendAsync(payload, messageType, endOfMessage: true, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException oce)
        {
            throw NetworkLifecycle.TranslateCancellation(
                oce, cancellationToken, timeoutCts, _disposeCts.Token, "WebSocket.SendAsync", _options.OperationTimeout);
        }
        catch (WebSocketException ex)
        {
            throw new NetworkException(NetworkErrorCode.Disconnected, $"WebSocket send failed: {ex.Message}", ex);
        }
        finally
        {
            if (entered) _sendLock.Release();
            timeoutCts?.Dispose();
        }
    }

    /// <summary>Performs a graceful active close handshake.</summary>
    public async XTask CloseAsync(
        WebSocketCloseStatus status = WebSocketCloseStatus.NormalClosure,
        string? description = "Closed by client",
        CancellationToken cancellationToken = default)
    {
        if (IsDisposed) return;
        ClientWebSocket? socket = _socket;
        if (socket == null || socket.State is WebSocketState.Closed or WebSocketState.Aborted or WebSocketState.None)
        {
            NotifyClosedOnce(new NetworkCloseInfo(NetworkDisconnectReason.LocalClose, LastCloseStatus ?? status, LastCloseDescription ?? description));
            return;
        }

        SetState(NetworkState.Closing);
        using CancellationTokenSource linked = NetworkLifecycle.CreateLinkedCts(
            cancellationToken, _disposeCts.Token, _options.OperationTimeout, out CancellationTokenSource? timeoutCts);
        try
        {
            if (socket.State == WebSocketState.Open || socket.State == WebSocketState.CloseReceived)
                await socket.CloseAsync(status, description, linked.Token).ConfigureAwait(false);
            LastCloseStatus = status;
            LastCloseDescription = description;
            SetState(NetworkState.Closed);
            NotifyClosedOnce(new NetworkCloseInfo(NetworkDisconnectReason.LocalClose, status, description));
        }
        catch (OperationCanceledException)
        {
            socket.Abort();
            SetState(NetworkState.Closed);
            NotifyClosedOnce(new NetworkCloseInfo(NetworkDisconnectReason.LocalClose, status, description));
        }
        catch (WebSocketException ex)
        {
            socket.Abort();
            SetState(NetworkState.Closed);
            NotifyClosedOnce(new NetworkCloseInfo(NetworkDisconnectReason.RemoteReset, LastCloseStatus, ex.Message, ex));
        }
        finally
        {
            timeoutCts?.Dispose();
        }
    }

    private async XTaskVoid RunReceiveLoopAsync(CancellationToken ct)
    {
        ClientWebSocket? socket = _socket;
        if (socket == null) return;

        byte[] readBuffer = new byte[_options.EffectiveReceiveBufferSize];
        using var assembler = new MemoryStream();
        int maxBytes = _options.EffectiveMaxMessageBytes;

        try
        {
            while (!ct.IsCancellationRequested && !IsDisposed && socket.State == WebSocketState.Open)
            {
                assembler.SetLength(0);
                WebSocketMessageType messageType = WebSocketMessageType.Binary;
                bool receivedClose = false;
                ValueWebSocketReceiveResult result;

                do
                {
                    result = await socket.ReceiveAsync(readBuffer.AsMemory(), ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        receivedClose = true;
                        LastCloseStatus = socket.CloseStatus;
                        LastCloseDescription = socket.CloseStatusDescription;
                        break;
                    }

                    messageType = result.MessageType;
                    if (assembler.Length + result.Count > maxBytes)
                    {
                        var tooLarge = new NetworkException(
                            NetworkErrorCode.MessageTooLarge,
                            $"Incoming WebSocket message exceeded MaxMessageBytes ({maxBytes}).");
                        DispatchError(tooLarge);
                        socket.Abort();
                        SetState(NetworkState.Faulted);
                        NotifyClosedOnce(new NetworkCloseInfo(NetworkDisconnectReason.ProtocolError, WebSocketCloseStatus.MessageTooBig, tooLarge.Message, tooLarge));
                        return;
                    }

                    if (result.Count > 0)
                        assembler.Write(readBuffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                if (receivedClose)
                {
                    NetworkDisconnectReason closeReason = State == NetworkState.Closing
                        ? NetworkDisconnectReason.LocalClose
                        : NetworkDisconnectReason.RemoteClose;
                    if (socket.State == WebSocketState.CloseReceived && !ct.IsCancellationRequested)
                    {
                        try
                        {
                            await socket.CloseOutputAsync(
                                LastCloseStatus ?? WebSocketCloseStatus.NormalClosure,
                                LastCloseDescription,
                                CancellationToken.None).ConfigureAwait(false);
                        }
                        catch
                        {
                            // Best-effort close acknowledgment when remote already dropped.
                        }
                    }

                    SetState(NetworkState.Closed);
                    NotifyClosedOnce(new NetworkCloseInfo(closeReason, LastCloseStatus, LastCloseDescription));
                    return;
                }

                if (messageType == WebSocketMessageType.Text)
                {
                    string text = Encoding.UTF8.GetString(assembler.GetBuffer(), 0, (int)assembler.Length);
                    Action<string>? handler = OnTextMessage;
                    if (handler != null)
                        NetworkLifecycle.Dispatch(this, _options.Owner, _options.CallbackThread, () => handler(text));
                }
                else
                {
                    byte[] payload = assembler.ToArray();
                    Action<byte[]>? handler = OnBinaryMessage;
                    if (handler != null)
                        NetworkLifecycle.Dispatch(this, _options.Owner, _options.CallbackThread, () => handler(payload));
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (State != NetworkState.Closed && State != NetworkState.Disposed)
            {
                SetState(NetworkState.Closed);
                NotifyClosedOnce(new NetworkCloseInfo(NetworkDisconnectReason.Canceled, LastCloseStatus, "Receive loop canceled."));
            }
        }
        catch (WebSocketException ex)
        {
            if (!IsDisposed && State != NetworkState.Closing && State != NetworkState.Closed)
            {
                DispatchError(new NetworkException(NetworkErrorCode.Disconnected, ex.Message, ex));
                SetState(NetworkState.Faulted);
                NotifyClosedOnce(new NetworkCloseInfo(NetworkDisconnectReason.RemoteReset, LastCloseStatus, ex.Message, ex));
            }
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                DispatchError(ex);
                SetState(NetworkState.Faulted);
                NotifyClosedOnce(new NetworkCloseInfo(NetworkDisconnectReason.ProtocolError, LastCloseStatus, ex.Message, ex));
            }
        }
    }

    private void ConfigureSocketOptions(ClientWebSocket socket)
    {
        if (_options.WebSocketSubProtocols != null)
        {
            for (int i = 0; i < _options.WebSocketSubProtocols.Count; i++)
                socket.Options.AddSubProtocol(_options.WebSocketSubProtocols[i]);
        }

        if (_options.WebSocketHeaders != null && NetworkCapabilities.GetSupportInfo(NetworkProtocol.WebSocket).SupportsCustomHeaders)
        {
            foreach (var kv in _options.WebSocketHeaders)
                socket.Options.SetRequestHeader(kv.Key, kv.Value);
        }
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
        ClientWebSocket? socket = Interlocked.Exchange(ref _socket, null);
        if (socket == null) return;
        try { socket.Abort(); } catch { }
        try { socket.Dispose(); } catch { }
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

    private void NotifyClosedOnce(NetworkCloseInfo info)
    {
        if (Interlocked.Exchange(ref _closeNotified, 1) != 0)
            return;
        Action<NetworkCloseInfo>? handler = OnClosed;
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
            throw new ObjectDisposedException(nameof(GameWebSocket));
    }
}
