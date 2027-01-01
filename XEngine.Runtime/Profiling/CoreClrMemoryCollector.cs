// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using XEngine.Runtime.Resources;
using XEngine.Runtime.RHI;
using XEngine.Runtime.SceneManagement;

namespace XEngine.Runtime.Profiling;

/// <summary>
/// Live CoreCLR <c>GCAllocationTick</c> EventPipe listener built directly on .NET's
/// <see cref="EventListener"/> (zero external dependencies). When enabled, tracks real
/// Small/Large Object Heap allocation ticks (~100 KB quanta) with type names and optional
/// stack samples for allocation flamegraph analysis.
/// </summary>
public sealed class CoreClrAllocationTracker : EventListener
{
    private const EventKeywords GcKeyword = (EventKeywords)0x1;
    private const int GcAllocationTickEventId = 10;

    private sealed class Bucket
    {
        public string TypeName = string.Empty;
        public string SampleStack = string.Empty;
        public long SampledBytes;
        public long TickCount;
        public bool IsLargeObject;
    }

    private readonly ConcurrentDictionary<string, Bucket> _buckets = new(StringComparer.Ordinal);
    private volatile bool _enabled;
    private volatile bool _captureStacks;
    private EventSource? _dotnetRuntimeSource;

    public bool IsEnabled => _enabled;
    public bool CaptureCallStacks { get => _captureStacks; set => _captureStacks = value; }

    protected override void OnEventSourceCreated(EventSource eventSource)
    {
        if (string.Equals(eventSource.Name, "Microsoft-Windows-DotNETRuntime", StringComparison.Ordinal))
        {
            _dotnetRuntimeSource = eventSource;
            if (_enabled)
                EnableEvents(eventSource, EventLevel.Verbose, GcKeyword);
        }
    }

    public void Start(bool captureCallStacks = false)
    {
        _captureStacks = captureCallStacks;
        _enabled = true;
        if (_dotnetRuntimeSource != null)
            EnableEvents(_dotnetRuntimeSource, EventLevel.Verbose, GcKeyword);
    }

    public void Stop()
    {
        _enabled = false;
        if (_dotnetRuntimeSource != null)
            DisableEvents(_dotnetRuntimeSource);
    }

    public void Clear() => _buckets.Clear();

    protected override void OnEventWritten(EventWrittenEventArgs eventData)
    {
        if (!_enabled || eventData.EventId != GcAllocationTickEventId || eventData.Payload == null)
            return;

        // GCAllocationTick_V4 payload:
        // [0] AllocationAmount (u32), [1] AllocationKind (u32: 0=Small, 1=Large, 2=Pinned),
        // [2] ClrInstanceID (u16), [3] AllocationAmount64 (u64), [4] TypeID (ptr), [5] TypeName (string)
        long amount = 0;
        bool isLarge = false;
        string typeName = "Unknown";

        var payload = eventData.Payload;
        if (payload.Count >= 6)
        {
            if (payload[3] is ulong u64) amount = (long)u64;
            else if (payload[0] is uint u32) amount = u32;
            if (payload[1] is uint kind) isLarge = kind == 1;
            if (payload[5] is string tn && !string.IsNullOrEmpty(tn)) typeName = tn;
        }
        else if (payload.Count >= 1 && payload[0] is uint u32Fallback)
        {
            amount = u32Fallback;
        }

        if (amount <= 0) return;

        Bucket b = _buckets.GetOrAdd(typeName, static key => new Bucket { TypeName = key });
        System.Threading.Interlocked.Add(ref b.SampledBytes, amount);
        System.Threading.Interlocked.Increment(ref b.TickCount);
        if (isLarge) b.IsLargeObject = true;
        if (_captureStacks && string.IsNullOrEmpty(b.SampleStack))
            b.SampleStack = CaptureCompactStack();
    }

    public AllocationHotspotEntry[] SnapshotHotspots(int maxEntries = 128)
    {
        var list = new List<AllocationHotspotEntry>(_buckets.Count);
        foreach (var kv in _buckets)
        {
            Bucket b = kv.Value;
            list.Add(new AllocationHotspotEntry(
                b.TypeName,
                b.SampleStack,
                System.Threading.Volatile.Read(ref b.SampledBytes),
                System.Threading.Volatile.Read(ref b.TickCount),
                b.IsLargeObject));
        }
        list.Sort(static (a, b) => b.SampledBytes.CompareTo(a.SampledBytes));
        if (list.Count > maxEntries)
            list.RemoveRange(maxEntries, list.Count - maxEntries);
        return list.ToArray();
    }

    private static string CaptureCompactStack()
    {
        try
        {
            var st = new StackTrace(skipFrames: 4, fNeedFileInfo: false);
            int count = Math.Min(st.FrameCount, 5);
            if (count <= 0) return string.Empty;
            var parts = new string[count];
            int w = 0;
            for (int i = 0; i < count; i++)
            {
                var m = st.GetFrame(i)?.GetMethod();
                if (m == null) continue;
                string decl = m.DeclaringType?.Name ?? "";
                parts[w++] = string.IsNullOrEmpty(decl) ? m.Name : $"{decl}.{m.Name}";
            }
            return w > 0 ? string.Join(" <- ", parts, 0, w) : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }
}

/// <summary>
/// Captures a comprehensive <see cref="MemorySnapshot"/> of the live CoreCLR process,
/// RHI GPU/VRAM allocations, <see cref="EngineObject"/> live &amp; zombie registry,
/// Dominator-analyzed reachable managed object graph, and automated memory audit findings.
/// </summary>
public static class CoreClrMemoryCollector
{
    private const int DefaultMaxGraphNodes = 12_000;
    private static readonly CoreClrAllocationTracker s_allocationTracker = new();

    public static CoreClrAllocationTracker AllocationTracker => s_allocationTracker;

    public static MemorySnapshot CaptureLiveSnapshot(
        string label = "Live Snapshot",
        bool includeManagedGraph = true,
        bool forceGcBeforeCapture = false,
        int maxGraphNodes = DefaultMaxGraphNodes)
    {
        if (forceGcBeforeCapture)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: false);
            GC.WaitForPendingFinalizers();
        }

        var snapshot = new MemorySnapshot
        {
            Label = string.IsNullOrWhiteSpace(label) ? "Live Snapshot" : label,
            CapturedUtcUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            PlatformName = $"{RuntimeInformation.OSDescription} ({RuntimeInformation.FrameworkDescription})",
        };

        // 1. OS Process metrics
        try
        {
            using Process proc = Process.GetCurrentProcess();
            proc.Refresh();
            snapshot.WorkingSetBytes = Math.Max(0, proc.WorkingSet64);
            snapshot.PrivateMemoryBytes = Math.Max(0, proc.PrivateMemorySize64);
        }
        catch { }

        // 2. CoreCLR GC Memory Info (Gen0, Gen1, Gen2, LOH, POH, Fragmentation, Pinned)
        GCMemoryInfo gcInfo = GC.GetGCMemoryInfo(GCKind.Any);
        snapshot.ManagedHeapBytes = GC.GetTotalMemory(forceFullCollection: false);
        snapshot.ManagedCommittedBytes = gcInfo.TotalCommittedBytes;
        snapshot.ManagedFragmentedBytes = gcInfo.FragmentedBytes;
        snapshot.PinnedObjectCount = gcInfo.PinnedObjectsCount;
        snapshot.FinalizationPendingCount = gcInfo.FinalizationPendingCount;
        snapshot.HighMemoryLoadThresholdBytes = gcInfo.HighMemoryLoadThresholdBytes;
        snapshot.TotalAvailableMemoryBytes = gcInfo.TotalAvailableMemoryBytes;
        snapshot.Gen0Collections = GC.CollectionCount(0);
        snapshot.Gen1Collections = GC.CollectionCount(1);
        snapshot.Gen2Collections = GC.CollectionCount(2);

        ReadOnlySpan<GCGenerationInfo> gens = gcInfo.GenerationInfo;
        if (gens.Length > 0) snapshot.Gen0SizeBytes = gens[0].SizeAfterBytes;
        if (gens.Length > 1) snapshot.Gen1SizeBytes = gens[1].SizeAfterBytes;
        if (gens.Length > 2) snapshot.Gen2SizeBytes = gens[2].SizeAfterBytes;
        if (gens.Length > 3) snapshot.LohSizeBytes = gens[3].SizeAfterBytes;
        if (gens.Length > 4) snapshot.PohSizeBytes = gens[4].SizeAfterBytes;

        // 3. RHI / GPU VRAM Snapshot
        IGraphicsDevice? device = Graphics.Device;
        if (device != null && device.TryCaptureMemorySnapshot(out RhiMemorySnapshot rhiSnap))
        {
            snapshot.HasRhiSnapshot = true;
            snapshot.Rhi = rhiSnap;
        }

        // 4. EngineObject Live Registry (incl. zombies & untracked runtime GPU objects)
        snapshot.EngineObjects = EngineObjectRegistry.CaptureSnapshot();

        // 5. Managed Heap Graph + Lengauer-Tarjan Dominator Tree + Shortest GC Root Path
        if (includeManagedGraph)
            snapshot.ManagedTypes = CaptureDominatorManagedSummary(maxGraphNodes);

        // 6. Live CoreCLR GCAllocationTick Hotspots
        snapshot.AllocationHotspots = s_allocationTracker.SnapshotHotspots();

        // 7. Automated Memory Audits
        snapshot.AuditFindings = MemoryAuditAnalyzer.Analyze(snapshot);
        return snapshot;
    }

    private static ManagedTypeMemoryEntry[] CaptureDominatorManagedSummary(int maxNodes)
    {
        var nodes = new List<ManagedGraphNode>(Math.Min(maxNodes, 1024));
        var edges = new List<ManagedGraphEdge>(Math.Min(maxNodes * 2, 2048));
        var visited = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        var bfs = new Queue<object>(256);

        int AddNode(object obj, bool isRoot, string rootKind)
        {
            if (visited.TryGetValue(obj, out int existing))
            {
                if (isRoot && !nodes[existing].IsRoot)
                {
                    var n = nodes[existing];
                    nodes[existing] = n with { IsRoot = true, RootKind = rootKind };
                }
                return existing;
            }
            if (nodes.Count >= maxNodes) return -1;
            int idx = nodes.Count;
            Type t = obj.GetType();
            string label = obj is EngineObject eo ? (eo.Name ?? string.Empty)
                : obj is string s ? (s.Length <= 24 ? s : s.Substring(0, 24) + "…")
                : string.Empty;
            nodes.Add(new ManagedGraphNode(idx, FormatTypeName(t), label, EstimateManagedShallowBytes(obj, t), isRoot, rootKind));
            visited[obj] = idx;
            bfs.Enqueue(obj);
            return idx;
        }

        // Seed roots: active scenes, AssetDatabase, Graphics device
        var scenes = new List<Scene>();
        SceneManager.CopyTickableScenes(scenes);
        for (int i = 0; i < scenes.Count; i++)
            AddNode(scenes[i], isRoot: true, "SceneManager");
        if (Scene.Current != null)
            AddNode(Scene.Current, isRoot: true, "Scene.Current");
        if (AssetDatabase.Current != null)
            AddNode(AssetDatabase.Current, isRoot: true, "AssetDatabase");
        if (Graphics.Device != null)
            AddNode(Graphics.Device, isRoot: true, "Graphics.Device");

        // Bounded breadth-first reference walk
        var fieldCache = new Dictionary<Type, FieldInfo[]>(64);
        while (bfs.Count > 0 && nodes.Count < maxNodes)
        {
            object current = bfs.Dequeue();
            int fromIdx = visited[current];
            Type t = current.GetType();

            if (current is string || t.IsPrimitive || t.IsEnum)
                continue;

            if (current is Array arr)
            {
                if (!t.GetElementType()!.IsValueType)
                {
                    if (arr.Rank == 1)
                    {
                        int limit = Math.Min(arr.Length, 256);
                        for (int i = 0; i < limit && nodes.Count < maxNodes; i++)
                        {
                            object? elem = arr.GetValue(i);
                            if (elem == null || elem.GetType().IsValueType) continue;
                            int toIdx = AddNode(elem, false, string.Empty);
                            if (toIdx >= 0) edges.Add(new ManagedGraphEdge(fromIdx, toIdx, $"[{i}]"));
                        }
                    }
                    else
                    {
                        int seen = 0;
                        foreach (object? elem in arr)
                        {
                            if (seen >= 256 || nodes.Count >= maxNodes) break;
                            seen++;
                            if (elem == null || elem.GetType().IsValueType) continue;
                            int toIdx = AddNode(elem, false, string.Empty);
                            if (toIdx >= 0) edges.Add(new ManagedGraphEdge(fromIdx, toIdx, $"[{seen - 1}]"));
                        }
                    }
                }
                continue;
            }

            if (!fieldCache.TryGetValue(t, out FieldInfo[]? fields))
            {
                fields = CollectReferenceFields(t);
                fieldCache[t] = fields;
            }

            for (int i = 0; i < fields.Length && nodes.Count < maxNodes; i++)
            {
                FieldInfo f = fields[i];
                object? val;
                try { val = f.GetValue(current); }
                catch { continue; }
                if (val == null || val is WeakReference || val.GetType().IsValueType)
                    continue;
                int toIdx = AddNode(val, false, string.Empty);
                if (toIdx >= 0)
                    edges.Add(new ManagedGraphEdge(fromIdx, toIdx, f.Name));
            }
        }

        DominatorAnalysisResult dom = MemoryDominatorAnalyzer.Analyze(nodes, edges);

        var byType = new Dictionary<string, (int Count, long Shallow, long Retained, long BestRetained, string SamplePath)>(StringComparer.Ordinal);
        for (int i = 0; i < nodes.Count; i++)
        {
            var n = nodes[i];
            long ret = dom.RetainedBytes[i];
            string path = dom.ShortestRootPath[i];
            if (byType.TryGetValue(n.TypeName, out var agg))
            {
                bool better = ret > agg.BestRetained;
                byType[n.TypeName] = (
                    agg.Count + 1,
                    agg.Shallow + n.ShallowBytes,
                    agg.Retained + ret,
                    better ? ret : agg.BestRetained,
                    better ? path : agg.SamplePath);
            }
            else
            {
                byType[n.TypeName] = (1, n.ShallowBytes, ret, ret, path);
            }
        }

        var summary = new List<ManagedTypeMemoryEntry>(byType.Count);
        foreach (var kv in byType)
            summary.Add(new ManagedTypeMemoryEntry(kv.Key, kv.Value.Count, kv.Value.Shallow, kv.Value.Retained, kv.Value.SamplePath));
        summary.Sort(static (a, b) => b.RetainedBytes.CompareTo(a.RetainedBytes));
        return summary.ToArray();
    }

    private static FieldInfo[] CollectReferenceFields(Type t)
    {
        var list = new List<FieldInfo>(8);
        Type? cur = t;
        while (cur != null && cur != typeof(object))
        {
            FieldInfo[] declared = cur.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            for (int i = 0; i < declared.Length; i++)
            {
                Type ft = declared[i].FieldType;
                if (!ft.IsValueType && !ft.IsPointer && ft != typeof(Type) && !typeof(Delegate).IsAssignableFrom(ft))
                    list.Add(declared[i]);
            }
            cur = cur.BaseType;
        }
        return list.ToArray();
    }

    private static long EstimateManagedShallowBytes(object obj, Type t)
    {
        int ptrSize = IntPtr.Size;
        int header = ptrSize * 2;
        if (obj is string s)
            return header + 4 + (long)(s.Length + 1) * 2;
        if (obj is Array arr)
        {
            Type elem = t.GetElementType()!;
            int elemSize = elem.IsValueType ? EstimateValueTypeSize(elem) : ptrSize;
            return header + ptrSize + (long)arr.Length * elemSize;
        }
        int fieldCount = 0;
        Type? cur = t;
        while (cur != null && cur != typeof(object))
        {
            fieldCount += cur.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Length;
            cur = cur.BaseType;
        }
        return Math.Max(header + ptrSize, header + fieldCount * ptrSize);
    }

    private static int EstimateValueTypeSize(Type t)
    {
        if (t == typeof(byte) || t == typeof(sbyte) || t == typeof(bool)) return 1;
        if (t == typeof(short) || t == typeof(ushort) || t == typeof(char)) return 2;
        if (t == typeof(int) || t == typeof(uint) || t == typeof(float)) return 4;
        if (t == typeof(long) || t == typeof(ulong) || t == typeof(double)) return 8;
        if (t == typeof(Guid) || t == typeof(decimal)) return 16;
        try { return Math.Max(4, Marshal.SizeOf(t)); }
        catch { return 16; }
    }

    private static string FormatTypeName(Type t)
    {
        if (!t.IsGenericType) return t.Name;
        int tick = t.Name.IndexOf('`');
        string baseName = tick > 0 ? t.Name.Substring(0, tick) : t.Name;
        Type[] args = t.GetGenericArguments();
        var argNames = new string[args.Length];
        for (int i = 0; i < args.Length; i++) argNames[i] = args[i].Name;
        return $"{baseName}<{string.Join(",", argNames)}>";
    }
}
