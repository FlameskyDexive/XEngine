using System;
using System.Collections.Generic;
using System.Linq;

namespace XEngine.Ecs;

/// <summary>How an ECS system uses a component type during one update.</summary>
public enum SystemAccessMode : byte
{
    Read,
    Write,
}

/// <summary>One component access declared by an ECS system.</summary>
public readonly record struct ComponentAccess(Type ComponentType, SystemAccessMode Mode)
{
    public override string ToString() => $"{Mode}:{ComponentType.Name}";
}

/// <summary>Immutable read/write contract produced by <see cref="SystemAccessBuilder"/>.</summary>
public sealed class SystemAccessDescriptor
{
    internal readonly int[] ReadOnlyIndices;
    internal readonly int[] ReadWriteIndices;

    internal SystemAccessDescriptor(IEnumerable<Type> reads, IEnumerable<Type> writes, bool isKnown = true)
    {
        ReadOnly = reads.OrderBy(static type => type.FullName, StringComparer.Ordinal).ToArray();
        ReadWrite = writes.OrderBy(static type => type.FullName, StringComparer.Ordinal).ToArray();
        IsKnown = isKnown;

        ReadOnlyIndices = new int[ReadOnly.Count];
        for (int i = 0; i < ReadOnly.Count; i++) ReadOnlyIndices[i] = TypeManager.GetTypeIndex(ReadOnly[i]);
        ReadWriteIndices = new int[ReadWrite.Count];
        for (int i = 0; i < ReadWrite.Count; i++) ReadWriteIndices[i] = TypeManager.GetTypeIndex(ReadWrite[i]);
    }

    public IReadOnlyList<Type> ReadOnly { get; }
    public IReadOnlyList<Type> ReadWrite { get; }
    public bool IsKnown { get; }
    public bool IsEmpty => ReadOnly.Count == 0 && ReadWrite.Count == 0;

    internal bool ConflictsWith(SystemAccessDescriptor other)
    {
        if (!IsKnown || !other.IsKnown) return true;
        if (ReadWriteIndices.Length == 0 && other.ReadWriteIndices.Length == 0) return false;
        for (int i = 0; i < ReadWriteIndices.Length; i++)
        {
            int write = ReadWriteIndices[i];
            if (Contains(other.ReadWriteIndices, write) || Contains(other.ReadOnlyIndices, write)) return true;
        }
        for (int i = 0; i < other.ReadWriteIndices.Length; i++)
        {
            int write = other.ReadWriteIndices[i];
            if (Contains(ReadOnlyIndices, write)) return true;
        }
        return false;
    }

    private static bool Contains(int[] array, int target)
    {
        for (int i = 0; i < array.Length; i++)
            if (array[i] == target) return true;
        return false;
    }

    internal static SystemAccessDescriptor Unknown() => new(Array.Empty<Type>(), Array.Empty<Type>(), false);
}

/// <summary>Builder used by systems to declare the components they read and write.</summary>
public sealed class SystemAccessBuilder
{
    private readonly HashSet<Type> _reads = new();
    private readonly HashSet<Type> _writes = new();

    public SystemAccessBuilder Read<T>() where T : struct, IComponentData
    {
        TypeManager.GetTypeIndex<T>();
        return Read(typeof(T));
    }

    public SystemAccessBuilder Write<T>() where T : struct, IComponentData
    {
        TypeManager.GetTypeIndex<T>();
        return Write(typeof(T));
    }

    public SystemAccessBuilder Read(Type componentType)
    {
        Validate(componentType);
        if (!_writes.Contains(componentType)) _reads.Add(componentType);
        return this;
    }

    public SystemAccessBuilder Write(Type componentType)
    {
        Validate(componentType);
        _reads.Remove(componentType);
        _writes.Add(componentType);
        return this;
    }

    public SystemAccessDescriptor Build() => new(_reads, _writes);

    private static void Validate(Type componentType)
    {
        ArgumentNullException.ThrowIfNull(componentType);
        if (!typeof(IComponentData).IsAssignableFrom(componentType))
            throw new ArgumentException($"{componentType} must implement {nameof(IComponentData)}.", nameof(componentType));
    }
}

/// <summary>Optional contract for systems that participate in ECS access analysis and automatic dependency chaining.</summary>
public interface ISystemAccess
{
    void DescribeAccess(SystemAccessBuilder builder);
}

/// <summary>One deterministic execution batch. Systems in a batch have no declared conflicts.</summary>
public sealed class SystemExecutionBatch
{
    internal readonly ISystem[] RawSystems;
    internal readonly bool AllParallel;

    internal SystemExecutionBatch(int index, ISystem[] systems)
    {
        Index = index;
        RawSystems = systems;
        bool parallel = systems.Length > 1;
        for (int i = 0; parallel && i < systems.Length; i++)
            parallel = systems[i] is IParallelSystem;
        AllParallel = parallel;
    }

    public int Index { get; }
    public IReadOnlyList<ISystem> Systems => RawSystems;
}

/// <summary>Cached dependency graph snapshot used by schedulers and editor tooling.</summary>
public sealed class SystemExecutionPlan
{
    internal readonly SystemExecutionBatch[] RawBatches;
    internal readonly SystemAccessDescriptor[] OrderedAccess;

    internal SystemExecutionPlan(
        ISystem[] ordered,
        SystemExecutionBatch[] batches,
        IReadOnlyDictionary<Type, SystemAccessDescriptor> access,
        SystemAccessDescriptor[] orderedAccess)
    {
        OrderedSystems = ordered;
        RawBatches = batches;
        Batches = batches;
        Access = access;
        OrderedAccess = orderedAccess;
    }

    public IReadOnlyList<ISystem> OrderedSystems { get; }
    public IReadOnlyList<SystemExecutionBatch> Batches { get; }
    public IReadOnlyDictionary<Type, SystemAccessDescriptor> Access { get; }
}
