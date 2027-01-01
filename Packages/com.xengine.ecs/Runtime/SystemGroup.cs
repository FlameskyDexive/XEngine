using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using XEngine.Jobs;

namespace XEngine.Ecs;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = true, Inherited = false)]
public sealed class UpdateBeforeAttribute : Attribute
{
    public UpdateBeforeAttribute(Type systemType) => SystemType = systemType;
    public Type SystemType { get; }
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = true, Inherited = false)]
public sealed class UpdateAfterAttribute : Attribute
{
    public UpdateAfterAttribute(Type systemType) => SystemType = systemType;
    public Type SystemType { get; }
}

/// <summary>
/// Deterministic system scheduler with cached topological ordering, cached conflict-free batching,
/// and per-component automatic <see cref="JobHandle"/> dependency tracking.
/// Zero reflection, zero LINQ, and zero steady-state allocations during <see cref="Update"/> and <see cref="UpdateParallel"/>.
/// </summary>
public sealed class SystemGroup : IDisposable
{
    private sealed class SystemSlot
    {
        public readonly ISystem Instance;
        public readonly Type Type;
        public bool Enabled = true;
        public uint LastSystemVersion;

        public SystemSlot(ISystem instance)
        {
            Instance = instance;
            Type = instance.GetType();
        }
    }

    private readonly World _world;
    private readonly List<SystemSlot> _slots = new();
    private readonly Dictionary<Type, SystemSlot> _byType = new();
    private SystemSlot[]? _sortedSlots;
    private ISystem[]? _sortedSystems;
    private SystemExecutionPlan? _cachedPlan;

    // Reusable per-frame parallel batch scratch (0 B steady-state allocation).
    private ISystem[] _parallelSystemsScratch = Array.Empty<ISystem>();
    private JobHandle[] _parallelDependenciesScratch = Array.Empty<JobHandle>();

    // Per-component automatic JobHandle dependency tracking (indexed by dense TypeIndex).
    private JobHandle[] _lastWriteDeps = new JobHandle[64];
    private JobHandle[] _lastReadDeps = new JobHandle[64];

    private bool _disposed;
    private bool _groupEnabled = true;

    public SystemGroup(World world, string name = "Simulation")
    {
        _world = world ?? throw new ArgumentNullException(nameof(world));
        Name = name;
        _world.RegisterSystemGroup(this);
    }

    public string Name { get; }

    public bool Enabled
    {
        get => _groupEnabled;
        set
        {
            ThrowIfDisposed();
            _groupEnabled = value;
        }
    }

    public int ParallelScratchCapacity => _parallelSystemsScratch.Length;

    public IReadOnlyList<ISystem> Systems
    {
        get
        {
            if (_sortedSystems != null) return _sortedSystems;
            var arr = new ISystem[_slots.Count];
            for (int i = 0; i < _slots.Count; i++) arr[i] = _slots[i].Instance;
            return arr;
        }
    }

    /// <summary>Returns the cached deterministic execution plan (rebuilt only when systems are added/removed).</summary>
    public SystemExecutionPlan BuildExecutionPlan()
    {
        if (_cachedPlan != null) return _cachedPlan;

        SystemSlot[] orderedSlots = BuildOrderSlots();
        ISystem[] ordered = _sortedSystems!;
        var access = new Dictionary<Type, SystemAccessDescriptor>(ordered.Length);
        var orderedAccess = new SystemAccessDescriptor[ordered.Length];

        for (int i = 0; i < ordered.Length; i++)
        {
            var builder = new SystemAccessBuilder();
            SystemAccessDescriptor desc = ordered[i] is ISystemAccess describer
                ? Describe(describer, builder)
                : SystemAccessDescriptor.Unknown();
            access[ordered[i].GetType()] = desc;
            orderedAccess[i] = desc;
        }

        var batches = new List<SystemExecutionBatch>();
        var batchSystems = new List<ISystem>();
        var batchAccess = new List<SystemAccessDescriptor>();

        for (int i = 0; i < ordered.Length; i++)
        {
            ISystem system = ordered[i];
            SystemAccessDescriptor descriptor = orderedAccess[i];
            bool conflicts = false;
            for (int j = 0; j < batchAccess.Count; j++)
            {
                if (descriptor.ConflictsWith(batchAccess[j]) || HasExplicitOrdering(system.GetType(), batchSystems[j].GetType()))
                {
                    conflicts = true;
                    break;
                }
            }
            if (conflicts)
            {
                batches.Add(new SystemExecutionBatch(batches.Count, batchSystems.ToArray()));
                batchSystems.Clear();
                batchAccess.Clear();
            }
            batchSystems.Add(system);
            batchAccess.Add(descriptor);
        }
        if (batchSystems.Count != 0)
            batches.Add(new SystemExecutionBatch(batches.Count, batchSystems.ToArray()));

        _cachedPlan = new SystemExecutionPlan(ordered, batches.ToArray(), access, orderedAccess);
        return _cachedPlan;
    }

    private static SystemAccessDescriptor Describe(ISystemAccess describer, SystemAccessBuilder builder)
    {
        describer.DescribeAccess(builder);
        return builder.Build();
    }

    public T AddSystem<T>() where T : ISystem, new()
    {
        var system = new T();
        AddSystem(system);
        return system;
    }

    public void AddSystem(ISystem system)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(system);
        Type type = system.GetType();
        if (_byType.ContainsKey(type))
            throw new InvalidOperationException($"System {type.Name} is already in {Name}.");
        var state = new SystemState(_world);
        system.OnCreate(ref state);
        var slot = new SystemSlot(system);
        _slots.Add(slot);
        _byType.Add(type, slot);
        InvalidatePlan();
    }

    public bool IsEnabled<T>() where T : ISystem => IsEnabled(typeof(T));
    public bool IsEnabled(ISystem system)
    {
        ArgumentNullException.ThrowIfNull(system);
        return IsEnabled(system.GetType());
    }
    public void SetEnabled<T>(bool enabled) where T : ISystem => SetEnabled(typeof(T), enabled);
    public void SetEnabled(ISystem system, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(system);
        SetEnabled(system.GetType(), enabled);
    }

    /// <summary>Runs enabled systems sequentially in topological order with automatic per-component JobHandle chaining.</summary>
    public void Update()
    {
        ThrowIfDisposed();
        if (!Enabled) return;
        SystemExecutionPlan plan = BuildExecutionPlan();
        SystemSlot[] ordered = _sortedSlots!;
        ResetDependencyTracker();

        JobHandle fallbackDep = JobHandle.Completed;
        for (int i = 0; i < ordered.Length; i++)
        {
            SystemSlot slot = ordered[i];
            if (!slot.Enabled) continue;

            SystemAccessDescriptor desc = plan.OrderedAccess[i];
            JobHandle inputDep = desc.IsKnown
                ? GatherComponentDependencies(desc, fallbackDep)
                : GatherAllDependencies(fallbackDep);

            var state = new SystemState(_world)
            {
                Dependency = inputDep,
                LastSystemVersion = slot.LastSystemVersion,
            };
            slot.Instance.OnUpdate(ref state);
            slot.LastSystemVersion = _world.EntityManager.GlobalSystemVersion;

            if (desc.IsKnown)
                RecordComponentDependencies(desc, state.Dependency);
            else
                fallbackDep = state.Dependency;
        }
        JobScheduler.ScheduleBatchedJobs();
    }

    /// <summary>
    /// Runs conflict-free batches through the zero-allocation work-stealing JobSystem using the
    /// cached execution plan (0 reflection, 0 LINQ, 0 steady-state allocation).
    /// </summary>
    public void UpdateParallel()
    {
        ThrowIfDisposed();
        if (!Enabled) return;
        SystemExecutionPlan plan = BuildExecutionPlan();
        SystemExecutionBatch[] batches = plan.RawBatches;
        JobHandle dependency = JobHandle.Completed;

        for (int batchIndex = 0; batchIndex < batches.Length; batchIndex++)
        {
            ISystem[] systems = batches[batchIndex].RawSystems;
            EnsureParallelScratchCapacity(systems.Length);
            int activeCount = 0;
            bool allParallel = true;
            for (int i = 0; i < systems.Length; i++)
            {
                ISystem sys = systems[i];
                if (!IsEnabled(sys)) continue;
                _parallelSystemsScratch[activeCount++] = sys;
                if (sys is not IParallelSystem) allParallel = false;
            }
            if (activeCount == 0) continue;

            if (activeCount == 1 || !allParallel)
            {
                for (int i = 0; i < activeCount; i++)
                    dependency = RunSystem(_parallelSystemsScratch[i], dependency);
                continue;
            }

            Array.Clear(_parallelDependenciesScratch, 0, activeCount);
            var job = new ParallelSystemJob
            {
                Systems = _parallelSystemsScratch,
                World = _world,
                Dependency = dependency,
                Outputs = _parallelDependenciesScratch,
            };
            JobHandle scheduled = JobScheduler.ScheduleParallelFor(ref job, activeCount, 1, dependency);
            scheduled.Complete();
            dependency = JobScheduler.CombineDependencies(_parallelDependenciesScratch.AsSpan(0, activeCount));
        }
    }

    private JobHandle RunSystem(ISystem system, JobHandle dependency)
    {
        SystemSlot slot = _byType[system.GetType()];
        if (!slot.Enabled) return dependency;
        var state = new SystemState(_world)
        {
            Dependency = dependency,
            LastSystemVersion = slot.LastSystemVersion,
        };
        system.OnUpdate(ref state);
        slot.LastSystemVersion = _world.EntityManager.GlobalSystemVersion;
        return state.Dependency;
    }

    private void ResetDependencyTracker()
    {
        int typeCount = TypeManager.TypeCount;
        if (_lastWriteDeps.Length < typeCount)
        {
            int next = Math.Max(typeCount, _lastWriteDeps.Length * 2);
            _lastWriteDeps = new JobHandle[next];
            _lastReadDeps = new JobHandle[next];
        }
        else
        {
            Array.Clear(_lastWriteDeps, 0, typeCount);
            Array.Clear(_lastReadDeps, 0, typeCount);
        }
    }

    private JobHandle GatherComponentDependencies(SystemAccessDescriptor desc, JobHandle fallbackDep)
    {
        JobHandle dep = fallbackDep;
        for (int i = 0; i < desc.ReadOnlyIndices.Length; i++)
        {
            int t = desc.ReadOnlyIndices[i];
            if ((uint)t < (uint)_lastWriteDeps.Length)
                dep = JobHandle.CombineDependencies(dep, _lastWriteDeps[t]);
        }
        for (int i = 0; i < desc.ReadWriteIndices.Length; i++)
        {
            int t = desc.ReadWriteIndices[i];
            if ((uint)t < (uint)_lastWriteDeps.Length)
            {
                dep = JobHandle.CombineDependencies(dep, _lastWriteDeps[t]);
                dep = JobHandle.CombineDependencies(dep, _lastReadDeps[t]);
            }
        }
        return dep;
    }

    private JobHandle GatherAllDependencies(JobHandle fallbackDep)
    {
        JobHandle dep = fallbackDep;
        int len = Math.Min(TypeManager.TypeCount, _lastWriteDeps.Length);
        for (int i = 0; i < len; i++)
        {
            dep = JobHandle.CombineDependencies(dep, _lastWriteDeps[i]);
            dep = JobHandle.CombineDependencies(dep, _lastReadDeps[i]);
        }
        return dep;
    }

    private void RecordComponentDependencies(SystemAccessDescriptor desc, JobHandle outputDep)
    {
        for (int i = 0; i < desc.ReadOnlyIndices.Length; i++)
        {
            int t = desc.ReadOnlyIndices[i];
            if ((uint)t < (uint)_lastReadDeps.Length)
                _lastReadDeps[t] = JobHandle.CombineDependencies(_lastReadDeps[t], outputDep);
        }
        for (int i = 0; i < desc.ReadWriteIndices.Length; i++)
        {
            int t = desc.ReadWriteIndices[i];
            if ((uint)t < (uint)_lastWriteDeps.Length)
            {
                _lastWriteDeps[t] = outputDep;
                _lastReadDeps[t] = JobHandle.Completed;
            }
        }
    }

    private struct ParallelSystemJob : IJobParallelFor
    {
        public ISystem[] Systems;
        public World World;
        public JobHandle Dependency;
        public JobHandle[] Outputs;
        public void Execute(int index)
        {
            var state = new SystemState(World) { Dependency = Dependency };
            Systems[index].OnUpdate(ref state);
            Outputs[index] = state.Dependency;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        var state = new SystemState(_world);
        for (int i = _slots.Count - 1; i >= 0; i--) _slots[i].Instance.OnDestroy(ref state);
        _slots.Clear();
        _byType.Clear();
        _sortedSlots = Array.Empty<SystemSlot>();
        _sortedSystems = Array.Empty<ISystem>();
        _cachedPlan = null;
        _groupEnabled = false;
        _disposed = true;
        _world.UnregisterSystemGroup(this);
    }

    private void InvalidatePlan()
    {
        _sortedSlots = null;
        _sortedSystems = null;
        _cachedPlan = null;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(Name);
    }

    private bool IsEnabled(Type type) => _byType.TryGetValue(type, out SystemSlot? slot) && slot.Enabled;

    private void SetEnabled(Type type, bool enabled)
    {
        ThrowIfDisposed();
        if (!_byType.TryGetValue(type, out SystemSlot? slot))
            throw new InvalidOperationException($"System {type.Name} is not registered in {Name}.");
        slot.Enabled = enabled;
    }

    private void EnsureParallelScratchCapacity(int count)
    {
        if (_parallelSystemsScratch.Length >= count) return;
        int capacity = Math.Max(4, _parallelSystemsScratch.Length * 2);
        while (capacity < count) capacity *= 2;
        _parallelSystemsScratch = new ISystem[capacity];
        _parallelDependenciesScratch = new JobHandle[capacity];
    }

    private SystemSlot[] BuildOrderSlots()
    {
        if (_sortedSlots != null) return _sortedSlots;
        var edges = new Dictionary<Type, HashSet<Type>>();
        var indegree = new Dictionary<Type, int>();
        for (int i = 0; i < _slots.Count; i++)
        {
            Type t = _slots[i].Type;
            edges[t] = new HashSet<Type>();
            indegree[t] = 0;
        }
        for (int i = 0; i < _slots.Count; i++)
        {
            Type type = _slots[i].Type;
            foreach (UpdateBeforeAttribute before in type.GetCustomAttributes<UpdateBeforeAttribute>())
                AddEdge(type, before.SystemType, edges, indegree);
            foreach (UpdateAfterAttribute after in type.GetCustomAttributes<UpdateAfterAttribute>())
                AddEdge(after.SystemType, type, edges, indegree);
        }
        var ready = new SortedSet<Type>(Comparer<Type>.Create((a, b) => string.CompareOrdinal(a.FullName, b.FullName)));
        foreach (var pair in indegree) if (pair.Value == 0) ready.Add(pair.Key);

        var orderedSlots = new SystemSlot[_slots.Count];
        var orderedSystems = new ISystem[_slots.Count];
        int cursor = 0;
        while (ready.Count != 0)
        {
            Type type = ready.Min!;
            ready.Remove(type);
            SystemSlot slot = _byType[type];
            orderedSlots[cursor] = slot;
            orderedSystems[cursor] = slot.Instance;
            cursor++;
            foreach (Type next in edges[type])
                if (--indegree[next] == 0) ready.Add(next);
        }
        if (cursor != _slots.Count)
            throw new InvalidOperationException($"System dependency cycle detected in {Name}.");

        _sortedSlots = orderedSlots;
        _sortedSystems = orderedSystems;
        return orderedSlots;
    }

    private static void AddEdge(Type from, Type to, Dictionary<Type, HashSet<Type>> edges, Dictionary<Type, int> indegree)
    {
        if (from == to) throw new InvalidOperationException($"System {from.Name} cannot update before itself.");
        if (!edges.ContainsKey(from) || !edges.ContainsKey(to)) return;
        if (edges[from].Add(to)) indegree[to]++;
    }

    private static bool HasExplicitOrdering(Type left, Type right)
    {
        return left.GetCustomAttributes<UpdateBeforeAttribute>().Any(attribute => attribute.SystemType == right)
            || left.GetCustomAttributes<UpdateAfterAttribute>().Any(attribute => attribute.SystemType == right)
            || right.GetCustomAttributes<UpdateBeforeAttribute>().Any(attribute => attribute.SystemType == left)
            || right.GetCustomAttributes<UpdateAfterAttribute>().Any(attribute => attribute.SystemType == left);
    }
}
