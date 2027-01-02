using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace XEngine.Ecs;

[Flags]
public enum ComponentTypeFlags : byte
{
    None = 0,
    ZeroSized = 1 << 0,
    Buffer = 1 << 1,
    Shared = 1 << 2,
    Enableable = 1 << 3,
    Cleanup = 1 << 4,
    ChunkComponent = 1 << 5,
}

public enum ComponentAccessMode : byte
{
    ReadWrite = 0,
    ReadOnly = 1,
}

/// <summary>Immutable runtime metadata for one registered ECS component type.</summary>
public readonly struct ComponentTypeInfo
{
    public ComponentTypeInfo(
        Type type,
        int typeIndex,
        int elementSize,
        int alignment,
        int bufferInlineCapacity,
        int storageSizeInChunk,
        ComponentTypeFlags flags)
    {
        Type = type;
        TypeIndex = typeIndex;
        ElementSize = elementSize;
        Alignment = alignment;
        BufferInlineCapacity = bufferInlineCapacity;
        StorageSizeInChunk = storageSizeInChunk;
        Flags = flags;
    }

    public Type Type { get; }
    public int TypeIndex { get; }
    public int ElementSize { get; }
    public int Alignment { get; }
    public int BufferInlineCapacity { get; }
    public int StorageSizeInChunk { get; }
    public ComponentTypeFlags Flags { get; }

    public bool IsZeroSized => (Flags & ComponentTypeFlags.ZeroSized) != 0;
    public bool IsBuffer => (Flags & ComponentTypeFlags.Buffer) != 0;
    public bool IsShared => (Flags & ComponentTypeFlags.Shared) != 0;
    public bool IsEnableable => (Flags & ComponentTypeFlags.Enableable) != 0;
    public bool IsCleanup => (Flags & ComponentTypeFlags.Cleanup) != 0;
    public bool IsChunkComponent => (Flags & ComponentTypeFlags.ChunkComponent) != 0;
}

/// <summary>
/// Dense integer component-type registry. Generic lookups resolve through static generic field
/// <see cref="TypeIndexCache{T}"/> in a single JIT-folded load with zero locks and full NativeAOT safety.
/// </summary>
public static class TypeManager
{
    public const int MaxInlineBitsetTypes = 512;

    private static readonly object s_gate = new();
    private static readonly Dictionary<Type, int> s_typeToIndex = new();
    private static ComponentTypeInfo[] s_infos = new ComponentTypeInfo[64];
    private static int s_count;

    public static int TypeCount => System.Threading.Volatile.Read(ref s_count);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetTypeIndex<T>() where T : struct, IComponentData => TypeIndexCache<T>.Index;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref readonly ComponentTypeInfo GetTypeInfo(int typeIndex)
    {
        if ((uint)typeIndex >= (uint)s_count) ThrowUnknownTypeIndex(typeIndex);
        return ref s_infos[typeIndex];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref readonly ComponentTypeInfo GetTypeInfo<T>() where T : struct, IComponentData
        => ref s_infos[TypeIndexCache<T>.Index];

    public static int GetTypeIndex(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        lock (s_gate)
        {
            if (s_typeToIndex.TryGetValue(type, out int existing))
                return existing;
        }
        return RegisterDynamic(type);
    }

    public static bool TryGetTypeIndex(Type type, out int typeIndex)
    {
        lock (s_gate) return s_typeToIndex.TryGetValue(type, out typeIndex);
    }

    internal static int RegisterGeneric<T>() where T : struct, IComponentData
    {
        Type type = typeof(T);
        lock (s_gate)
        {
            if (s_typeToIndex.TryGetValue(type, out int existing))
                return existing;

            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>() && !typeof(ISharedComponentData).IsAssignableFrom(type))
                throw new InvalidOperationException($"ECS component {type.FullName} must be an unmanaged struct without managed references.");

            ComponentTypeFlags flags = ResolveFlags(type);
            int elemSize = Unsafe.SizeOf<T>();
            // Under NativeAOT trimming, reflection GetFields() may be stripped for structs whose fields
            // are only accessed directly. Any struct with Unsafe.SizeOf<T>() > 1 cannot be zero-sized,
            // so skip reflection completely; for 1-byte structs only strip storage when dynamic reflection
            // metadata is guaranteed intact.
            bool isEmptyStruct = elemSize <= 1
                && RuntimeFeature.IsDynamicCodeSupported
                && IsZeroSizedStruct(type);
            if (isEmptyStruct && (flags & (ComponentTypeFlags.Buffer | ComponentTypeFlags.Shared)) == 0)
            {
                flags |= ComponentTypeFlags.ZeroSized;
                elemSize = 0;
            }

            return AddInfoLocked(type, elemSize, flags);
        }
    }

    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Dynamic registration is only invoked by explicit Type[] APIs; generic RegisterGeneric<T>() is the NativeAOT path.")]
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Dynamic registration is only invoked by explicit Type[] APIs.")]
    private static int RegisterDynamic(Type type)
    {
        if (!typeof(IComponentData).IsAssignableFrom(type) || !type.IsValueType)
            throw new ArgumentException($"{type} must be a value type implementing IComponentData.", nameof(type));

        lock (s_gate)
        {
            if (s_typeToIndex.TryGetValue(type, out int existing))
                return existing;

            ComponentTypeFlags flags = ResolveFlags(type);
            bool isEmptyStruct = IsZeroSizedStruct(type);
            int elemSize;
            if (isEmptyStruct && (flags & (ComponentTypeFlags.Buffer | ComponentTypeFlags.Shared)) == 0)
            {
                flags |= ComponentTypeFlags.ZeroSized;
                elemSize = 0;
            }
            else
            {
                elemSize = Marshal.SizeOf(type);
            }
            return AddInfoLocked(type, elemSize, flags);
        }
    }

    private static ComponentTypeFlags ResolveFlags(Type type)
    {
        ComponentTypeFlags flags = ComponentTypeFlags.None;
        if (typeof(IBufferElementData).IsAssignableFrom(type)) flags |= ComponentTypeFlags.Buffer;
        if (typeof(ISharedComponentData).IsAssignableFrom(type)) flags |= ComponentTypeFlags.Shared;
        if (typeof(IEnableableComponent).IsAssignableFrom(type)) flags |= ComponentTypeFlags.Enableable;
        if (typeof(ICleanupComponentData).IsAssignableFrom(type)) flags |= ComponentTypeFlags.Cleanup;
        if (typeof(IChunkComponentData).IsAssignableFrom(type)) flags |= ComponentTypeFlags.ChunkComponent;
        return flags;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Inspecting instance fields of value-type structs to detect zero-sized tags.")]
    private static bool IsZeroSizedStruct(Type type)
        => type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Length == 0;

    private static int AddInfoLocked(Type type, int elemSize, ComponentTypeFlags flags)
    {
        int index = s_count;
        int inlineCap = 0;
        int storageSize;

        if ((flags & ComponentTypeFlags.Shared) != 0)
        {
            storageSize = 0;
        }
        else if ((flags & ComponentTypeFlags.Buffer) != 0)
        {
            var attr = type.GetCustomAttribute<InternalBufferCapacityAttribute>();
            int safeElem = Math.Max(1, elemSize);
            inlineCap = attr != null ? attr.Capacity : Math.Clamp(128 / safeElem, 1, 16);
            // BufferHeader (16 bytes) + inline elements aligned to 8 bytes.
            int raw = 16 + inlineCap * safeElem;
            storageSize = (raw + 7) & ~7;
        }
        else if ((flags & ComponentTypeFlags.ZeroSized) != 0)
        {
            storageSize = 0;
        }
        else
        {
            storageSize = elemSize;
        }

        int align = storageSize == 0 ? 1 : (storageSize >= 16 ? 16 : (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(1, Math.Min(storageSize, 16))));

        if (index >= s_infos.Length)
        {
            var next = new ComponentTypeInfo[s_infos.Length * 2];
            Array.Copy(s_infos, next, s_infos.Length);
            s_infos = next;
        }

        s_infos[index] = new ComponentTypeInfo(type, index, elemSize, align, inlineCap, storageSize, flags);
        s_typeToIndex[type] = index;
        System.Threading.Volatile.Write(ref s_count, index + 1);
        return index;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowUnknownTypeIndex(int index)
        => throw new ArgumentOutOfRangeException(nameof(index), $"Unknown ECS component type index {index}.");

    private static class TypeIndexCache<T> where T : struct, IComponentData
    {
        public static readonly int Index = RegisterGeneric<T>();
    }
}

/// <summary>Compact 8-byte descriptor for a component type and its access mode.</summary>
[StructLayout(LayoutKind.Sequential, Size = 8)]
public readonly struct ComponentType : IEquatable<ComponentType>, IComparable<ComponentType>
{
    public readonly int TypeIndex;
    public readonly ComponentAccessMode AccessMode;

    public ComponentType(int typeIndex, ComponentAccessMode accessMode = ComponentAccessMode.ReadWrite)
    {
        TypeIndex = typeIndex;
        AccessMode = accessMode;
    }

    public Type Type => TypeManager.GetTypeInfo(TypeIndex).Type;
    public int SizeInBytes => TypeManager.GetTypeInfo(TypeIndex).ElementSize;
    public bool IsZeroSized => TypeManager.GetTypeInfo(TypeIndex).IsZeroSized;
    public bool IsBuffer => TypeManager.GetTypeInfo(TypeIndex).IsBuffer;
    public bool IsShared => TypeManager.GetTypeInfo(TypeIndex).IsShared;
    public bool IsEnableable => TypeManager.GetTypeInfo(TypeIndex).IsEnableable;
    public bool IsCleanup => TypeManager.GetTypeInfo(TypeIndex).IsCleanup;
    public bool IsReadOnly => AccessMode == ComponentAccessMode.ReadOnly;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ComponentType Of<T>() where T : struct, IComponentData
        => new(TypeManager.GetTypeIndex<T>(), ComponentAccessMode.ReadWrite);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ComponentType ReadWrite<T>() where T : struct, IComponentData
        => new(TypeManager.GetTypeIndex<T>(), ComponentAccessMode.ReadWrite);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ComponentType ReadOnly<T>() where T : struct, IComponentData
        => new(TypeManager.GetTypeIndex<T>(), ComponentAccessMode.ReadOnly);

    public static ComponentType Of(Type type)
        => new(TypeManager.GetTypeIndex(type), ComponentAccessMode.ReadWrite);

    public bool Equals(ComponentType other) => TypeIndex == other.TypeIndex;
    public override bool Equals(object? obj) => obj is ComponentType other && Equals(other);
    public override int GetHashCode() => TypeIndex;
    public int CompareTo(ComponentType other) => TypeIndex.CompareTo(other.TypeIndex);
    public override string ToString() => TypeManager.GetTypeInfo(TypeIndex).Type.Name;
    public static bool operator ==(ComponentType left, ComponentType right) => left.TypeIndex == right.TypeIndex;
    public static bool operator !=(ComponentType left, ComponentType right) => left.TypeIndex != right.TypeIndex;
}

/// <summary>
/// 512-bit inline component membership bitset for O(1) Archetype signature matching.
/// Covers up to 512 distinct component types in 8 ulong register operations with zero heap allocations.
/// </summary>
[StructLayout(LayoutKind.Sequential, Size = 64)]
public unsafe struct ComponentBitset
{
    public const int WordCount = 8;
    private fixed ulong _words[WordCount];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set(int typeIndex)
    {
        if ((uint)typeIndex < WordCount * 64)
            _words[typeIndex >> 6] |= 1UL << (typeIndex & 63);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Clear(int typeIndex)
    {
        if ((uint)typeIndex < WordCount * 64)
            _words[typeIndex >> 6] &= ~(1UL << (typeIndex & 63));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool Contains(int typeIndex)
        => (uint)typeIndex < WordCount * 64 && (_words[typeIndex >> 6] & (1UL << (typeIndex & 63))) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool ContainsAll(in ComponentBitset required)
    {
        for (int i = 0; i < WordCount; i++)
            if ((_words[i] & required._words[i]) != required._words[i])
                return false;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool ContainsAny(in ComponentBitset mask)
    {
        for (int i = 0; i < WordCount; i++)
            if ((_words[i] & mask._words[i]) != 0)
                return true;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool ContainsNone(in ComponentBitset excluded)
    {
        for (int i = 0; i < WordCount; i++)
            if ((_words[i] & excluded._words[i]) != 0)
                return false;
        return true;
    }
}

/// <summary>
/// Unmanaged O(1) column accessor cached inside <see cref="IJobChunk"/> structs.
/// Caches the most recent (ArchetypeId -> ColumnIndex) lookup so tight chunk loops resolve
/// raw column pointers in 2 instructions with zero dictionary lookups.
/// </summary>
public unsafe struct ComponentTypeHandle<T> where T : struct, IComponentData
{
    internal readonly int TypeIndex;
    internal readonly bool IsReadOnly;
    internal uint GlobalSystemVersion;
    internal int LastArchetypeId;
    internal int LastColumnIndex;

    internal ComponentTypeHandle(bool isReadOnly, uint globalSystemVersion)
    {
        TypeIndex = TypeManager.GetTypeIndex<T>();
        IsReadOnly = isReadOnly;
        GlobalSystemVersion = globalSystemVersion;
        LastArchetypeId = -1;
        LastColumnIndex = -1;
    }

    public readonly bool ReadOnly => IsReadOnly;
}

/// <summary>Unmanaged O(1) dynamic-buffer column accessor for <see cref="IJobChunk"/> structs.</summary>
public unsafe struct BufferTypeHandle<T> where T : struct, IBufferElementData
{
    internal readonly int TypeIndex;
    internal readonly bool IsReadOnly;
    internal uint GlobalSystemVersion;
    internal int LastArchetypeId;
    internal int LastColumnIndex;

    internal BufferTypeHandle(bool isReadOnly, uint globalSystemVersion)
    {
        TypeIndex = TypeManager.GetTypeIndex<T>();
        IsReadOnly = isReadOnly;
        GlobalSystemVersion = globalSystemVersion;
        LastArchetypeId = -1;
        LastColumnIndex = -1;
    }

    public readonly bool ReadOnly => IsReadOnly;
}

/// <summary>Unmanaged entity column handle for <see cref="IJobChunk"/> structs.</summary>
public readonly struct EntityTypeHandle
{
}

/// <summary>
/// World-owned deduplicating table for <see cref="ISharedComponentData"/> values.
/// Assigns each distinct value a dense integer index so entities sharing the same value
/// (e.g. Mesh + Material + Layer) automatically co-locate in the same Archetype chunks.
/// </summary>
internal sealed class SharedComponentStore
{
    private sealed class TypeBucket
    {
        public readonly List<object> Values = new();
        public readonly Dictionary<object, int> Lookup = new();
    }

    private readonly Dictionary<int, TypeBucket> _buckets = new();

    public int Intern<T>(T value) where T : struct, ISharedComponentData
    {
        int typeIndex = TypeManager.GetTypeIndex<T>();
        if (!_buckets.TryGetValue(typeIndex, out TypeBucket? bucket))
            _buckets[typeIndex] = bucket = new TypeBucket();

        object boxed = value;
        if (bucket.Lookup.TryGetValue(boxed, out int existing))
            return existing;

        int id = bucket.Values.Count + 1; // 0 is reserved for default/unset
        bucket.Values.Add(boxed);
        bucket.Lookup[boxed] = id;
        return id;
    }

    public T Get<T>(int sharedValueIndex) where T : struct, ISharedComponentData
    {
        if (sharedValueIndex <= 0) return default;
        int typeIndex = TypeManager.GetTypeIndex<T>();
        if (_buckets.TryGetValue(typeIndex, out TypeBucket? bucket) && (uint)(sharedValueIndex - 1) < (uint)bucket.Values.Count)
            return (T)bucket.Values[sharedValueIndex - 1];
        return default;
    }

    public void Clear() => _buckets.Clear();
}
