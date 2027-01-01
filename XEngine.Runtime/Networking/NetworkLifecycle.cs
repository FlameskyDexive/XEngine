// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Threading;

using XEngine.Async;

namespace XEngine.Runtime.Networking;

internal interface IManagedNetworkClient
{
    long SessionId { get; }
    bool IsDisposed { get; }
    void ShutdownForSessionEnd(NetworkDisconnectReason reason);
}

/// <summary>
/// Tracks active game networking clients per play session so <see cref="Application.Quitting"/> and
/// hot-reload assembly unloads cancel I/O, close sockets, and suppress stale callbacks cleanly.
/// </summary>
internal static class NetworkLifecycle
{
    private static readonly object s_gate = new();
    private static readonly List<IManagedNetworkClient> s_clients = new();
    private static long s_currentSessionId = 1;

    internal static long CurrentSessionId => Volatile.Read(ref s_currentSessionId);

    internal static long Register(IManagedNetworkClient client)
    {
        lock (s_gate)
        {
            s_clients.Add(client);
            return s_currentSessionId;
        }
    }

    internal static void Unregister(IManagedNetworkClient client)
    {
        lock (s_gate)
        {
            s_clients.Remove(client);
        }
    }

    internal static void OnApplicationQuitting() => ShutdownAll(NetworkDisconnectReason.ApplicationQuit);

    [OnAssemblyUnload]
    internal static void OnAssemblyUnload()
    {
        ShutdownAll(NetworkDisconnectReason.Disposed);
    }

    internal static void ShutdownAll(NetworkDisconnectReason reason)
    {
        IManagedNetworkClient[] snapshot;
        lock (s_gate)
        {
            Interlocked.Increment(ref s_currentSessionId);
            if (s_clients.Count == 0)
                return;
            snapshot = s_clients.ToArray();
            s_clients.Clear();
        }

        for (int i = 0; i < snapshot.Length; i++)
        {
            try
            {
                snapshot[i].ShutdownForSessionEnd(reason);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Networking] Error shutting down client: {ex.Message}");
            }
        }
    }

    internal static bool CanDeliver(IManagedNetworkClient client, EngineObject? owner)
    {
        if (client.IsDisposed || client.SessionId != CurrentSessionId)
            return false;
        if (owner is not null && owner.IsDisposed)
            return false;
        return true;
    }

    internal static void Dispatch(
        IManagedNetworkClient client,
        EngineObject? owner,
        NetworkCallbackThread threadMode,
        Action callback)
    {
        if (!CanDeliver(client, owner))
            return;

        if (threadMode == NetworkCallbackThread.MainThread && XTaskLoopHelper.IsInitialized)
        {
            XTask.Post(() =>
            {
                if (!CanDeliver(client, owner))
                    return;
                SafeInvoke(callback);
            }, FrameTiming.Update);
            return;
        }

        SafeInvoke(callback);
    }

    internal static CancellationTokenSource CreateLinkedCts(
        CancellationToken callerToken,
        CancellationToken disposeToken,
        TimeSpan timeout,
        out CancellationTokenSource? timeoutCts)
    {
        timeoutCts = timeout > TimeSpan.Zero ? new CancellationTokenSource(timeout) : null;
        if (timeoutCts != null)
            return CancellationTokenSource.CreateLinkedTokenSource(callerToken, disposeToken, timeoutCts.Token);
        return CancellationTokenSource.CreateLinkedTokenSource(callerToken, disposeToken);
    }

    internal static Exception TranslateCancellation(
        OperationCanceledException oce,
        CancellationToken callerToken,
        CancellationTokenSource? timeoutCts,
        CancellationToken disposeToken,
        string operationName,
        TimeSpan timeout)
    {
        if (timeoutCts != null && timeoutCts.IsCancellationRequested && !callerToken.IsCancellationRequested && !disposeToken.IsCancellationRequested)
            return new TimeoutException($"{operationName} timed out after {timeout.TotalSeconds:0.###}s.", oce);
        if (disposeToken.IsCancellationRequested && !callerToken.IsCancellationRequested)
            return new ObjectDisposedException(operationName, "The network client was closed or disposed.");
        return oce;
    }

    internal static void SafeInvoke(Action callback)
    {
        try
        {
            callback();
        }
        catch (Exception ex)
        {
            Debug.LogError($"[Networking] Callback threw: {ex.Message}\n{ex.StackTrace}");
        }
    }
}
