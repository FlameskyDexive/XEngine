// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Threading;

using XEngine.Runtime.Rendering;

namespace XEngine.Runtime;

/// <summary>
/// Bounded thread-safe pool for the <see cref="PropertyState"/> snapshots that
/// <see cref="CommandBuffer"/> rents at encode time and returns on the render thread.
/// Uses a fixed-capacity array stack under a <see cref="Lock"/> instead of
/// <see cref="System.Collections.Concurrent.ConcurrentBag{T}"/> because cross-thread
/// producer/consumer patterns (main thread rents, render thread returns) caused unbounded
/// growth and <c>WorkStealingQueue.LocalPush</c> <see cref="System.OverflowException"/>
/// crashes during long editor sessions.
/// </summary>
internal static class PropertyStatePool
{
    public const int MaxPoolSize = 2048;

    private static readonly Lock s_lock = new();
    private static readonly PropertyState?[] s_free = new PropertyState?[MaxPoolSize];
    private static int s_count;

    internal static int PooledCount
    {
        get { lock (s_lock) return s_count; }
    }

    /// <summary>Rent a fresh PropertyState, pre-populated with a copy of
    /// <paramref name="source"/>'s entries. Caller owns until <see cref="Return"/>.</summary>
    public static PropertyState RentSnapshot(PropertyState source)
    {
        PropertyState ps = RentCore(source);
        ps.CaptureTextureHandles();
        return ps;
    }

    public static PropertyState RentMaterialSnapshot(PropertyState source, Resources.Shader shader)
    {
        PropertyState ps = RentCore(source);
        ps.ApplyMaterialColorEncoding(shader);
        ps.ApplyTextureDefaults(shader);
        ps.CaptureTextureHandles();
        return ps;
    }

    private static PropertyState RentCore(PropertyState source)
    {
        PropertyState? ps = null;
        lock (s_lock)
        {
            if (s_count > 0)
            {
                s_count--;
                ps = s_free[s_count];
                s_free[s_count] = null;
            }
        }

        if (ps == null)
            ps = new PropertyState();
        else
            ps.Clear();
        ps.ApplyOverride(source);
        return ps;
    }

    public static void Return(PropertyState ps)
    {
        if (ps == null) return;
        ps.Clear();
        lock (s_lock)
        {
            if (s_count >= MaxPoolSize) return;
            s_free[s_count++] = ps;
        }
    }
}
