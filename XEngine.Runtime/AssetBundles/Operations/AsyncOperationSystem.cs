// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.
//
// AsyncOperationSystem - the scheduler that drives all AsyncOperationBase instances. Update() is
// called once per engine frame from XAssets.Tick and can also be pumped by synchronous loads.
// MaxTimeSlice is checked between operations. One update cannot be preempted.
//
// Independent rewrite informed by YooAsset's AsyncOperationSystem (Apache-2.0).

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;

namespace XEngine.Runtime.AssetBundles;

/// <summary>
/// Static scheduler for <see cref="AsyncOperationBase"/>. <see cref="Update"/> is called each frame
/// from <c>XAssets.Tick</c>; it pumps active ops until either all are done or the per-frame time
/// slice is exhausted, at which point remaining work is deferred to the next frame.
/// </summary>
public static class AsyncOperationSystem
{
    private static readonly List<AsyncOperationBase> _operations = new();
    private static readonly object _gate = new();

    private static AsyncOperationBase? _resume;
    // Sync asset loads can pump the scheduler recursively and on another thread.
    [ThreadStatic] private static bool _busy;

    /// <summary>True when the current frame's async time slice has been used up. AsyncOperationBase
    /// exposes this to subclasses via <c>IsBusy</c> so they can yield mid-op.</summary>
    public static bool IsBusy => _busy;

    /// <summary>Maximum wall-clock time spent on async ops per frame. Default 2 ms.</summary>
    public static TimeSpan MaxTimeSlice { get; set; } = TimeSpan.FromMilliseconds(2);

    /// <summary>Initialize the scheduler. Safe to call repeatedly.</summary>
    public static void Initialize() { }

    /// <summary>Enqueue an operation so the scheduler starts and drives it.</summary>
    public static void StartOperation(AsyncOperationBase operation)
    {
        if (operation == null) throw new ArgumentNullException(nameof(operation));
        operation.StartOperation();
        lock (_gate)
        {
            // A storage can start a handle before returning it to BundleLoader.
            if (operation.IsScheduled) return;
            operation.IsScheduled = true;
            _operations.Add(operation);
        }
    }

    /// <summary>Per-frame pump. Drains the operation queue, respecting the time slice.</summary>
    public static void Update()
    {
        long start = Stopwatch.GetTimestamp();
        TimeSpan budget = MaxTimeSlice;
        AsyncOperationBase[] buffer;
        int count, first;
        lock (_gate)
        {
            _operations.RemoveAll(static op => op.IsFinalized);
            count = _operations.Count;
            if (count == 0) { _resume = null; _busy = false; return; }
            if (_operations.Exists(static op => op.IsDirty))
            {
                _operations.Sort();
                foreach (var op in _operations) op.IsDirty = false;
                _resume = null;
            }
            first = _resume == null ? 0 : Math.Max(0, _operations.IndexOf(_resume));
            buffer = ArrayPool<AsyncOperationBase>.Shared.Rent(count);
            _operations.CopyTo(buffer);
        }
        _busy = false;
        AsyncOperationBase? next = null;
        try
        {
            // Take a snapshot so callbacks may schedule dependencies. Resume at the first
            // unvisited item next frame, even if the first provider is still waiting for it.
            for (int i = 0; i < count; i++)
            {
                int index = (first + i) % count;
                var op = buffer[index];
                if (op.IsFinalized) continue;
                op.UpdateOperation();
                if (Stopwatch.GetElapsedTime(start) >= budget)
                {
                    _busy = true;
                    if (i + 1 < count) next = buffer[(index + 1) % count];
                    break;
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                _operations.RemoveAll(static op => op.IsFinalized);
                _resume = next is { IsFinalized: false } ? next : null;
            }
            ArrayPool<AsyncOperationBase>.Shared.Return(buffer, clearArray: true);
        }
    }

    // A fast empty poll can exhaust a fixed iteration limit before worker I/O finishes.
    // Keep pumping dependencies, yielding CPU during longer waits.
    internal static void PumpUntilDone(AsyncOperationBase operation)
    {
        for (int i = 0; i < 100000 && !operation.IsDone; i++)
        {
            Update();
            if (AssetLoader.UsesBackgroundThread && (i & 15) == 15 && !operation.IsDone)
                System.Threading.Thread.Sleep(1);
        }
    }

    /// <summary>Number of operations currently being driven.</summary>
    public static int ActiveCount { get { lock (_gate) return _operations.Count; } }

    /// <summary>Clear all operations (used on teardown / package destroy).</summary>
    public static void Clear()
    {
        AsyncOperationBase[] pending;
        lock (_gate)
        {
            pending = _operations.ToArray();
            _operations.Clear();
            _resume = null;
            _busy = false;
        }
        foreach (var op in pending) op.AbortOperation();
    }

    /// <summary>
    /// Hot-reload: this static operation list long-outlives the script AssemblyLoadContext, and a
    /// pending op's Completed handlers can hold script-bound awaiter chains (op.AsXTask()). Strip
    /// those subscriptions (without aborting engine ops) so the context can unload.
    /// </summary>
    [XEngine.Runtime.OnAssemblyUnload]
    private static void RemoveCollectibleBoundHandlers()
    {
        lock (_gate)
            foreach (var op in _operations)
                op.RemoveCollectibleCompletedHandlers();
    }
}
