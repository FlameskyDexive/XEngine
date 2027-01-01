using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace XEngine.Ecs.SourceGen;

/// <summary>Static function shape that can be rooted by a NativeAOT generated registry.</summary>
public delegate void AotStaticEntry(ReadOnlySpan<byte> payload);

/// <summary>
/// Reflection-free static entry registry. Generated code registers direct method groups during
/// startup, and runtime code dispatches by a stable integer id. Registration is initialization
/// work. Invocation performs a linear lookup over the compact registry and allocates nothing.
/// </summary>
public static class AotStaticEntryRegistry
{
    private readonly struct Entry
    {
        public Entry(int id, AotStaticEntry callback) { Id = id; Callback = callback; }
        public int Id { get; }
        public AotStaticEntry Callback { get; }
    }

    private static Entry[] s_entries = new Entry[16];
    private static int s_count;

    public static bool IsDynamicCodeSupported => RuntimeFeature.IsDynamicCodeSupported;
    public static int Count => s_count;

    public static void Register(int id, AotStaticEntry callback)
    {
        if (id < 0) throw new ArgumentOutOfRangeException(nameof(id));
        ArgumentNullException.ThrowIfNull(callback);
        for (int i = 0; i < s_count; i++)
            if (s_entries[i].Id == id) throw new InvalidOperationException($"AOT static entry {id} is already registered.");
        if (s_count == s_entries.Length) Array.Resize(ref s_entries, checked(s_entries.Length * 2));
        s_entries[s_count++] = new Entry(id, callback);
    }

    public static bool TryInvoke(int id, ReadOnlySpan<byte> payload)
    {
        for (int i = 0; i < s_count; i++)
            if (s_entries[i].Id == id)
            {
                s_entries[i].Callback(payload);
                return true;
            }
        return false;
    }

    public static void Invoke(int id, ReadOnlySpan<byte> payload)
    {
        if (!TryInvoke(id, payload)) throw new KeyNotFoundException($"AOT static entry {id} is not registered.");
    }

    internal static void ClearForTests()
    {
        Array.Clear(s_entries, 0, s_count);
        s_count = 0;
    }
}
