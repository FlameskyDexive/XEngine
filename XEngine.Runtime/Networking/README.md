# XEngine Game Networking API (`XEngine.Runtime.Networking`)

Lightweight, `XTask`-based **WebSocket**, **TCP**, and **UDP** APIs for game scripts, independent of Profiler transports and asset downloaders.

For the higher-level `GameObject` multiplayer runtime design (`NetworkManager`, `NetworkObject`, `NetworkBehaviour`, Wicked reuse evaluation, AOT checklist, RPC vs state replication, and 1-server / 2-client verification steps), see [NETCODE_DESIGN.md](NETCODE_DESIGN.md).

## Platform Support Matrix

Query availability at runtime via `NetworkCapabilities.IsSupported(NetworkProtocol.*)` or `NetworkCapabilities.GetSupportInfo(...)`.

| Platform | WebSocket (`GameWebSocket`) | TCP (`GameTcpClient`) | UDP (`GameUdpClient`) | Notes |
| :--- | :---: | :---: | :---: | :--- |
| Windows | ✅ | ✅ | ✅ | Full `ws://`/`wss://`, TCP, UDP |
| Linux | ✅ | ✅ | ✅ | Full `ws://`/`wss://`, TCP, UDP |
| macOS | ✅ | ✅ | ✅ | Full `ws://`/`wss://`, TCP, UDP |
| Android | ✅ | ✅ | ✅ | Requires `INTERNET` permission |
| iOS | ✅ | ✅ | ✅ | ATS restricts cleartext `ws://`; local network may require plist |
| HarmonyOS | ✅ | ✅ | ✅ | Requires `ohos.permission.INTERNET` |
| Web (WASM) | ✅ | ❌ | ❌ | Browser WebSocket only (`SupportsCustomHeaders = false`, prefer `wss://`); raw TCP/UDP throw `PlatformNotSupportedException` |

## Contract: Cancellation, Timeout, Exceptions, Threading & Lifecycle

- **Async type**: All async operations return `XEngine.Async.XTask` / `XTask<T>`.
- **Cancellation**: Canceling the caller's `CancellationToken` throws `OperationCanceledException`.
- **Timeout**: Exceeding `ConnectTimeout` (default 10 s) or `OperationTimeout` (default 30 s) throws `TimeoutException`.
- **Invalid state / size limit / disconnect**: Raises `NetworkException` with `NetworkErrorCode` (`InvalidState`, `MessageTooLarge`, `Disconnected`, `ProtocolError`). Unsupported protocols throw `PlatformNotSupportedException`.
- **Callback thread**: Defaults to `NetworkCallbackThread.MainThread` — when `XTaskLoopHelper.IsInitialized` is true, events are queued via `XTask.Post(..., FrameTiming.Update)` on the main thread (with byte slices copied before queuing so background reads cannot alias them). When no frame loop is initialized (or `CallbackThread = Background`), events fire inline on the completing thread.
- **Disposal & quit safety**:
  - Pass `Owner = gameObject` (or any `EngineObject`) in `NetworkConnectionOptions`. Callbacks are suppressed immediately once `Owner.IsDisposed` is true — even if already queued for the next main-thread frame.
  - All live clients register per session and are canceled and disposed automatically on `Application.Quitting` and hot-reload `[OnAssemblyUnload]`.

## Loopback Examples

### WebSocket (text, binary, active close & remote close)

```csharp
using System;
using System.Net.WebSockets;
using XEngine.Async;
using XEngine.Runtime.Networking;

if (!NetworkCapabilities.IsSupported(NetworkProtocol.WebSocket))
    return;

using var ws = new GameWebSocket(new NetworkConnectionOptions { Owner = gameObject });
ws.OnTextMessage += msg => Debug.Log($"WS text: {msg}");
ws.OnBinaryMessage += data => Debug.Log($"WS bin: {data.Length} bytes");
ws.OnClosed += info => Debug.Log($"WS closed: {info.Reason} ({info.CloseStatus})");

await ws.ConnectAsync("ws://127.0.0.1:8080/echo");
ws.StartReceiveLoop();
await ws.SendTextAsync("hello");
await ws.SendBinaryAsync(new byte[] { 1, 2, 3, 4 });
await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye");
```

### TCP (stream read/write + 4-byte length-prefixed framing)

```csharp
using System.Text;
using XEngine.Runtime.Networking;

if (!NetworkCapabilities.IsSupported(NetworkProtocol.Tcp))
    return;

var reader = new LengthPrefixedFrameReader();
using var tcp = new GameTcpClient(new NetworkConnectionOptions { Owner = gameObject });
tcp.OnDataReceived += chunk =>
{
    reader.Append(chunk);
    while (reader.TryReadFrame(out byte[] frame))
        Debug.Log($"TCP message: {Encoding.UTF8.GetString(frame)}");
};

await tcp.ConnectAsync("127.0.0.1", 9000);
tcp.StartReceiveLoop();
await tcp.SendAsync(LengthPrefixedFrameWriter.Encode(Encoding.UTF8.GetBytes("hello")));
```

### UDP (endpoint datagrams)

```csharp
using System.Net;
using System.Text;
using XEngine.Runtime.Networking;

if (!NetworkCapabilities.IsSupported(NetworkProtocol.Udp))
    return;

using var server = new GameUdpClient();
using var client = new GameUdpClient(new NetworkConnectionOptions { Owner = gameObject });
server.Bind(port: 0);
client.Bind(port: 0);

var payload = Encoding.UTF8.GetBytes("ping");
await client.SendToAsync(payload, new IPEndPoint(IPAddress.Loopback, server.LocalEndPoint!.Port));
UdpDatagram packet = await server.ReceiveFromAsync();
await server.SendToAsync(packet.Data, packet.RemoteEndPoint);
UdpDatagram reply = await client.ReceiveFromAsync();
```
