// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Threading;

namespace XEngine.Runtime;

/// <summary>
/// Bounded thread-safe FIFO pool for <see cref="CommandBuffer"/> instances so byte-stream and
/// object-list buffers are reused across frames without <c>ConcurrentBag</c> cross-thread
/// work-stealing queue overflow or cross-thread <c>Dispose</c> ABA races.
/// </summary>
internal static class CommandBufferPool
{
    public const int MaxPoolSize = 64;

    private static readonly Lock s_lock = new();
    private static readonly CommandBuffer?[] s_free = new CommandBuffer?[MaxPoolSize];
    private static int s_head;
    private static int s_tail;
    private static int s_count;

    internal static int PooledCount
    {
        get { lock (s_lock) return s_count; }
    }

    public static CommandBuffer Rent(string? name)
    {
        int callerThreadId = Environment.CurrentManagedThreadId;
        CommandBuffer? cmd = null;
        lock (s_lock)
        {
            if (s_count > 0)
            {
                cmd = s_free[s_head];
                s_free[s_head] = null;
                s_head = (s_head + 1) % MaxPoolSize;
                s_count--;
            }

            cmd ??= new CommandBuffer();
            cmd.OnRent(name, callerThreadId);
            return cmd;
        }
    }

    /// <summary>
    /// Atomically transfers ownership from the recording thread to the graphics execution pipeline
    /// prior to enqueueing. Prevents a stale <c>using</c>-block <see cref="CommandBuffer.Dispose"/>
    /// from reclaiming the buffer after it has been executed and re-rented by another thread.
    /// </summary>
    public static void ReleaseOwner(CommandBuffer cmd)
    {
        if (cmd == null) return;

        lock (s_lock)
        {
            if (cmd._inPool)
                throw new InvalidOperationException("CommandBuffer has already been submitted (it's in the pool).");
            cmd._submitted = true;
            cmd._ownerReleased = true;
            cmd._ownerThreadId = 0;
        }
    }

    /// <summary>
    /// Returns an unsubmitted buffer from its owning recording thread's <see cref="CommandBuffer.Dispose"/>.
    /// If ownership was already released by <see cref="ReleaseOwner"/>, or the buffer was already returned
    /// and re-rented by a different thread, this is a safe no-op.
    /// </summary>
    public static void TryReturnFromOwner(CommandBuffer cmd, int callerThreadId)
    {
        if (cmd == null) return;

        bool acquiredReturnOwnership = false;
        lock (s_lock)
        {
            if (!cmd._inPool && !cmd._ownerReleased && cmd._ownerThreadId == callerThreadId)
            {
                cmd._ownerReleased = true;
                cmd._inPool = true;
                cmd._ownerThreadId = 0;
                acquiredReturnOwnership = true;
            }
        }
        if (!acquiredReturnOwnership) return;

        FinishReturn(cmd);
    }

    /// <summary>Returns the buffer to the pool after execution or abandonment. Thread-safe and idempotent.</summary>
    public static void Return(CommandBuffer cmd)
    {
        if (cmd == null) return;

        bool acquiredReturnOwnership = false;
        lock (s_lock)
        {
            if (!cmd._inPool)
            {
                cmd._inPool = true;
                cmd._ownerReleased = true;
                cmd._ownerThreadId = 0;
                acquiredReturnOwnership = true;
            }
        }
        if (!acquiredReturnOwnership) return;

        FinishReturn(cmd);
    }

    private static void FinishReturn(CommandBuffer cmd)
    {
        cmd.OnReturn();

        bool pooled = false;
        lock (s_lock)
        {
            if (s_count < MaxPoolSize)
            {
                s_free[s_tail] = cmd;
                s_tail = (s_tail + 1) % MaxPoolSize;
                s_count++;
                pooled = true;
            }
        }

        if (!pooled)
            cmd.OnDestroy();
    }
}
