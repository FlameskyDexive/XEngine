// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Net.WebSockets;

namespace XEngine.Runtime.Networking;

/// <summary>Lifecycle state shared by <see cref="GameWebSocket"/>, <see cref="GameTcpClient"/>, and <see cref="GameUdpClient"/>.</summary>
public enum NetworkState : byte
{
    Disconnected = 0,
    Connecting = 1,
    Connected = 2,
    Closing = 3,
    Closed = 4,
    Faulted = 5,
    Disposed = 6,
}

/// <summary>Reason why a connection terminated.</summary>
public enum NetworkDisconnectReason : byte
{
    None = 0,
    LocalClose = 1,
    RemoteClose = 2,
    RemoteReset = 3,
    Timeout = 4,
    Canceled = 5,
    ApplicationQuit = 6,
    Disposed = 7,
    ProtocolError = 8,
}

/// <summary>Structured error categories raised by <see cref="NetworkException"/>.</summary>
public enum NetworkErrorCode : byte
{
    Unknown = 0,
    InvalidState = 1,
    UnsupportedPlatform = 2,
    Timeout = 3,
    Canceled = 4,
    Disconnected = 5,
    MessageTooLarge = 6,
    ProtocolError = 7,
}

/// <summary>Thread on which event callbacks are delivered.</summary>
public enum NetworkCallbackThread : byte
{
    /// <summary>
    /// Marshals callbacks onto the main thread during <c>FrameTiming.Update</c> when <c>XTaskLoopHelper</c>
    /// is initialized; falls back to the completing thread when no engine frame loop is running.
    /// </summary>
    MainThread = 0,
    /// <summary>Invokes callbacks directly on the completing I/O or thread-pool thread.</summary>
    Background = 1,
}

/// <summary>Close metadata reported when a connection ends.</summary>
public readonly record struct NetworkCloseInfo(
    NetworkDisconnectReason Reason,
    WebSocketCloseStatus? CloseStatus,
    string? Description,
    Exception? Error = null);

/// <summary>Exception thrown by game networking operations for structured error handling.</summary>
public sealed class NetworkException : Exception
{
    public NetworkErrorCode Code { get; }

    public NetworkException(NetworkErrorCode code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }
}

/// <summary>Configuration shared across game networking clients.</summary>
public sealed class NetworkConnectionOptions
{
    /// <summary>Timeout applied to connection establishment. Zero or negative disables the timeout.</summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Default timeout applied to send/receive/close calls when no explicit cancellation triggers first. Zero or negative disables.</summary>
    public TimeSpan OperationTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Maximum allowed single message/frame size in bytes (protects against unbounded allocations).</summary>
    public int MaxMessageBytes { get; set; } = 4 * 1024 * 1024;

    /// <summary>Internal read buffer size in bytes.</summary>
    public int ReceiveBufferSize { get; set; } = 16 * 1024;

    /// <summary>Controls whether event callbacks marshal to the main thread.</summary>
    public NetworkCallbackThread CallbackThread { get; set; } = NetworkCallbackThread.MainThread;

    /// <summary>
    /// Optional owner <see cref="EngineObject"/> (such as a <see cref="GameObject"/> or <see cref="MonoBehaviour"/>).
    /// Once disposed, no further event callbacks will be invoked for this client.
    /// </summary>
    public EngineObject? Owner { get; set; }

    /// <summary>TCP <c>NoDelay</c> (disables Nagle's algorithm when true).</summary>
    public bool TcpNoDelay { get; set; } = true;

    /// <summary>Enables UDP broadcast send/receive when true.</summary>
    public bool UdpEnableBroadcast { get; set; }

    /// <summary>Allows UDP/TCP local address reuse when true.</summary>
    public bool ReuseAddress { get; set; }

    /// <summary>Optional WebSocket sub-protocols requested during the handshake.</summary>
    public List<string>? WebSocketSubProtocols { get; set; }

    /// <summary>Optional WebSocket HTTP handshake headers (ignored on Web/WASM where browsers forbid custom headers).</summary>
    public Dictionary<string, string>? WebSocketHeaders { get; set; }

    internal int EffectiveReceiveBufferSize => Math.Clamp(ReceiveBufferSize, 256, 4 * 1024 * 1024);
    internal int EffectiveMaxMessageBytes => Math.Max(1, MaxMessageBytes);
}
