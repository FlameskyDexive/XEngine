// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using XEngine.Runtime.RHI;

namespace XEngine.Runtime.Profiling;

/// <summary>Severity of an automated finding produced by <see cref="MemoryAuditAnalyzer"/>.</summary>
public enum MemoryAuditSeverity : byte
{
    Info = 0,
    Warning = 1,
    Critical = 2,
}

/// <summary>Actionable diagnostic finding identified inside a <see cref="MemorySnapshot"/>.</summary>
public readonly record struct MemoryAuditFinding(
    MemoryAuditSeverity Severity,
    string Category,
    string Title,
    string Description,
    long EstimatedWasteBytes,
    int AffectedCount);

/// <summary>Aggregated managed heap usage per CLR type (Shallow + Dominator Retained + sample GC Root Path).</summary>
public readonly record struct ManagedTypeMemoryEntry(
    string TypeName,
    int InstanceCount,
    long ShallowBytes,
    long RetainedBytes,
    string SampleRootPath);

/// <summary>Live CoreCLR <c>GCAllocationTick</c> allocation hotspot aggregated by type and callstack leaf.</summary>
public readonly record struct AllocationHotspotEntry(
    string TypeName,
    string SampleStack,
    long SampledBytes,
    long TickCount,
    bool IsLargeObject);

/// <summary>One node in a captured managed object reference graph.</summary>
public readonly record struct ManagedGraphNode(
    int Index,
    string TypeName,
    string Label,
    long ShallowBytes,
    bool IsRoot,
    string RootKind);

/// <summary>Directed reference edge (<c>From -> To</c>) with field/collection label.</summary>
public readonly record struct ManagedGraphEdge(int FromIndex, int ToIndex, string FieldName);

/// <summary>Result of running Lengauer-Tarjan Dominator analysis + shortest GC root BFS on a managed graph.</summary>
public sealed class DominatorAnalysisResult
{
    public int[] ImmediateDominator { get; init; } = Array.Empty<int>();
    public long[] RetainedBytes { get; init; } = Array.Empty<long>();
    public string[] ShortestRootPath { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Full point-in-time memory snapshot combining OS Process memory, CoreCLR GC generations,
/// live RHI GPU/VRAM allocations &amp; adapter budget, <see cref="EngineObject"/> live &amp; zombie registry,
/// Dominator-analyzed managed heap types, live allocation hotspots, and automated audit findings.
/// </summary>
public sealed class MemorySnapshot
{
    public string Label { get; set; } = "Snapshot";
    public long CapturedUtcUnixMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public string PlatformName { get; set; } = Environment.OSVersion.ToString();

    // OS Process
    public long WorkingSetBytes { get; set; }
    public long PrivateMemoryBytes { get; set; }

    // CoreCLR GC Memory Info
    public long ManagedHeapBytes { get; set; }
    public long ManagedCommittedBytes { get; set; }
    public long ManagedFragmentedBytes { get; set; }
    public long Gen0SizeBytes { get; set; }
    public long Gen1SizeBytes { get; set; }
    public long Gen2SizeBytes { get; set; }
    public long LohSizeBytes { get; set; }
    public long PohSizeBytes { get; set; }
    public long PinnedObjectCount { get; set; }
    public long FinalizationPendingCount { get; set; }
    public int Gen0Collections { get; set; }
    public int Gen1Collections { get; set; }
    public int Gen2Collections { get; set; }
    public long HighMemoryLoadThresholdBytes { get; set; }
    public long TotalAvailableMemoryBytes { get; set; }

    // RHI / GPU VRAM
    public bool HasRhiSnapshot { get; set; }
    public RhiMemorySnapshot Rhi { get; set; }

    // Live EngineObject Table (incl. disposed-but-rooted zombies & untracked runtime allocations)
    public MemoryEngineObjectEntry[] EngineObjects { get; set; } = Array.Empty<MemoryEngineObjectEntry>();

    // Managed Heap Type Breakdown (Shallow + Retained + Shortest GC Root Path)
    public ManagedTypeMemoryEntry[] ManagedTypes { get; set; } = Array.Empty<ManagedTypeMemoryEntry>();

    // Live CoreCLR GCAllocationTick Hotspots
    public AllocationHotspotEntry[] AllocationHotspots { get; set; } = Array.Empty<AllocationHotspotEntry>();

    // Automated Audit Findings
    public MemoryAuditFinding[] AuditFindings { get; set; } = Array.Empty<MemoryAuditFinding>();

    public long TotalEngineObjectBytes
    {
        get
        {
            long sum = 0;
            for (int i = 0; i < EngineObjects.Length; i++) sum += EngineObjects[i].EstimatedBytes;
            return sum;
        }
    }

    public int DisposedZombieCount
    {
        get
        {
            int c = 0;
            for (int i = 0; i < EngineObjects.Length; i++) if (EngineObjects[i].IsDisposedZombie) c++;
            return c;
        }
    }
}

/// <summary>
/// Implements the exact Lengauer-Tarjan Dominator Tree algorithm (with path compression)
/// and breadth-first shortest GC root path extraction over any directed managed object graph.
/// Virtual super-root sits at index <c>N</c> with edges to every root node.
/// </summary>
public static class MemoryDominatorAnalyzer
{
    public static DominatorAnalysisResult Analyze(
        IReadOnlyList<ManagedGraphNode> nodes,
        IReadOnlyList<ManagedGraphEdge> edges)
    {
        int n = nodes.Count;
        if (n == 0)
            return new DominatorAnalysisResult();

        int superRoot = n;
        int totalV = n + 1;

        var adj = new List<int>[totalV];
        var adjLabels = new List<string>[totalV];
        for (int i = 0; i < totalV; i++)
        {
            adj[i] = new List<int>();
            adjLabels[i] = new List<string>();
        }

        for (int i = 0; i < n; i++)
        {
            if (nodes[i].IsRoot)
            {
                adj[superRoot].Add(i);
                adjLabels[superRoot].Add(string.IsNullOrEmpty(nodes[i].RootKind) ? "Root" : nodes[i].RootKind);
            }
        }
        for (int i = 0; i < edges.Count; i++)
        {
            ManagedGraphEdge e = edges[i];
            if ((uint)e.FromIndex < (uint)n && (uint)e.ToIndex < (uint)n && e.FromIndex != e.ToIndex)
            {
                adj[e.FromIndex].Add(e.ToIndex);
                adjLabels[e.FromIndex].Add(e.FieldName ?? string.Empty);
            }
        }

        // 1. BFS from superRoot to compute shortest GC root path for every reachable node.
        int[] bfsParent = new int[totalV];
        string[] bfsEdgeLabel = new string[totalV];
        Array.Fill(bfsParent, -1);
        var queue = new Queue<int>(totalV);
        bfsParent[superRoot] = superRoot;
        queue.Enqueue(superRoot);
        while (queue.Count > 0)
        {
            int u = queue.Dequeue();
            List<int> outs = adj[u];
            List<string> lbls = adjLabels[u];
            for (int k = 0; k < outs.Count; k++)
            {
                int v = outs[k];
                if (bfsParent[v] == -1)
                {
                    bfsParent[v] = u;
                    bfsEdgeLabel[v] = lbls[k];
                    queue.Enqueue(v);
                }
            }
        }

        var shortestPaths = new string[n];
        var pathParts = new List<string>(16);
        for (int i = 0; i < n; i++)
        {
            if (bfsParent[i] == -1)
            {
                shortestPaths[i] = "(unreachable)";
                continue;
            }
            pathParts.Clear();
            int cur = i;
            int guard = 0;
            while (cur != superRoot && cur >= 0 && guard++ < 24)
            {
                int p = bfsParent[cur];
                string edgeName = bfsEdgeLabel[cur];
                string nodeLabel = string.IsNullOrEmpty(nodes[cur].Label) ? nodes[cur].TypeName : $"{nodes[cur].TypeName}({nodes[cur].Label})";
                pathParts.Add(string.IsNullOrEmpty(edgeName) ? nodeLabel : $"{edgeName} -> {nodeLabel}");
                cur = p;
            }
            pathParts.Reverse();
            shortestPaths[i] = string.Join(" / ", pathParts);
        }

        // 2. Iterative DFS numbering from superRoot (1-based discovery numbers).
        int[] dfn = new int[totalV];
        int[] vertex = new int[totalV + 1];
        int[] parent = new int[totalV];
        var pred = new List<int>[totalV];
        for (int i = 0; i < totalV; i++) pred[i] = new List<int>();

        int timer = 0;
        var dfsStack = new Stack<(int Node, int EdgeIdx)>(totalV);
        dfn[superRoot] = ++timer;
        vertex[timer] = superRoot;
        parent[superRoot] = -1;
        dfsStack.Push((superRoot, 0));

        while (dfsStack.Count > 0)
        {
            var (u, ei) = dfsStack.Pop();
            List<int> outs = adj[u];
            if (ei < outs.Count)
            {
                dfsStack.Push((u, ei + 1));
                int v = outs[ei];
                if (dfn[v] == 0)
                {
                    dfn[v] = ++timer;
                    vertex[timer] = v;
                    parent[v] = u;
                    pred[v].Add(u);
                    dfsStack.Push((v, 0));
                }
                else
                {
                    pred[v].Add(u);
                }
            }
        }

        // 3. Lengauer-Tarjan semidominators & immediate dominators.
        int[] semi = new int[totalV];
        int[] idom = new int[totalV];
        int[] ancestor = new int[totalV];
        int[] label = new int[totalV];
        var bucket = new List<int>[totalV];
        for (int i = 0; i < totalV; i++)
        {
            semi[i] = i;
            idom[i] = -1;
            ancestor[i] = -1;
            label[i] = i;
            bucket[i] = new List<int>();
        }

        int Eval(int v)
        {
            if (ancestor[v] == -1) return v;
            Compress(v);
            return label[v];
        }

        void Compress(int v)
        {
            // Iterative path compression to avoid stack overflow on deep object chains.
            var chain = new Stack<int>();
            int cur = v;
            while (ancestor[cur] != -1 && ancestor[ancestor[cur]] != -1)
            {
                chain.Push(cur);
                cur = ancestor[cur];
            }
            while (chain.Count > 0)
            {
                int x = chain.Pop();
                int a = ancestor[x];
                if (dfn[semi[label[a]]] < dfn[semi[label[x]]])
                    label[x] = label[a];
                ancestor[x] = ancestor[a];
            }
        }

        for (int i = timer; i >= 2; i--)
        {
            int w = vertex[i];
            List<int> preds = pred[w];
            for (int k = 0; k < preds.Count; k++)
            {
                int v = preds[k];
                if (dfn[v] == 0) continue;
                int u = Eval(v);
                if (dfn[semi[u]] < dfn[semi[w]])
                    semi[w] = semi[u];
            }
            bucket[semi[w]].Add(w);
            int p = parent[w];
            ancestor[w] = p;

            List<int> pBucket = bucket[p];
            for (int k = 0; k < pBucket.Count; k++)
            {
                int v = pBucket[k];
                int u = Eval(v);
                idom[v] = dfn[semi[u]] < dfn[semi[v]] ? u : p;
            }
            pBucket.Clear();
        }

        for (int i = 2; i <= timer; i++)
        {
            int w = vertex[i];
            if (idom[w] != semi[w])
                idom[w] = idom[idom[w]];
        }
        idom[superRoot] = superRoot;

        // 4. Bottom-up retained size aggregation in reverse DFS order (every node's dominator has smaller dfn).
        long[] retained = new long[totalV];
        for (int i = 0; i < n; i++)
            retained[i] = Math.Max(0, nodes[i].ShallowBytes);

        for (int i = timer; i >= 2; i--)
        {
            int w = vertex[i];
            int dom = idom[w];
            if (dom >= 0 && dom != w)
                retained[dom] += retained[w];
        }

        var outIdom = new int[n];
        var outRetained = new long[n];
        for (int i = 0; i < n; i++)
        {
            outIdom[i] = idom[i] == superRoot ? -1 : idom[i];
            outRetained[i] = retained[i];
        }

        return new DominatorAnalysisResult
        {
            ImmediateDominator = outIdom,
            RetainedBytes = outRetained,
            ShortestRootPath = shortestPaths,
        };
    }
}

/// <summary>Per-type memory delta between Snapshot A (baseline) and Snapshot B (target).</summary>
public readonly record struct ManagedTypeDelta(
    string TypeName,
    int BaselineCount,
    int TargetCount,
    long BaselineShallowBytes,
    long TargetShallowBytes,
    long BaselineRetainedBytes,
    long TargetRetainedBytes)
{
    public int DeltaCount => TargetCount - BaselineCount;
    public long DeltaShallowBytes => TargetShallowBytes - BaselineShallowBytes;
    public long DeltaRetainedBytes => TargetRetainedBytes - BaselineRetainedBytes;
}

/// <summary>Structured comparison between two <see cref="MemorySnapshot"/> captures (A vs B).</summary>
public sealed class MemorySnapshotDiff
{
    public string BaselineLabel { get; init; } = string.Empty;
    public string TargetLabel { get; init; } = string.Empty;
    public long DeltaWorkingSetBytes { get; init; }
    public long DeltaManagedHeapBytes { get; init; }
    public long DeltaRhiAllocatedBytes { get; init; }
    public long DeltaEngineObjectBytes { get; init; }
    public int DeltaZombieCount { get; init; }
    public ManagedTypeDelta[] TypeDeltas { get; init; } = Array.Empty<ManagedTypeDelta>();
    public MemoryEngineObjectEntry[] AddedObjects { get; init; } = Array.Empty<MemoryEngineObjectEntry>();
    public MemoryEngineObjectEntry[] RemovedObjects { get; init; } = Array.Empty<MemoryEngineObjectEntry>();
    public MemoryEngineObjectEntry[] NewZombies { get; init; } = Array.Empty<MemoryEngineObjectEntry>();

    public static MemorySnapshotDiff Compare(MemorySnapshot baseline, MemorySnapshot target)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(target);

        var baseTypes = new Dictionary<string, ManagedTypeMemoryEntry>(baseline.ManagedTypes.Length, StringComparer.Ordinal);
        for (int i = 0; i < baseline.ManagedTypes.Length; i++)
            baseTypes[baseline.ManagedTypes[i].TypeName] = baseline.ManagedTypes[i];

        var seenTypes = new HashSet<string>(StringComparer.Ordinal);
        var deltas = new List<ManagedTypeDelta>(target.ManagedTypes.Length + 16);
        for (int i = 0; i < target.ManagedTypes.Length; i++)
        {
            var t = target.ManagedTypes[i];
            seenTypes.Add(t.TypeName);
            baseTypes.TryGetValue(t.TypeName, out var b);
            if (b.InstanceCount != t.InstanceCount || b.ShallowBytes != t.ShallowBytes || b.RetainedBytes != t.RetainedBytes)
            {
                deltas.Add(new ManagedTypeDelta(t.TypeName, b.InstanceCount, t.InstanceCount,
                    b.ShallowBytes, t.ShallowBytes, b.RetainedBytes, t.RetainedBytes));
            }
        }
        for (int i = 0; i < baseline.ManagedTypes.Length; i++)
        {
            var b = baseline.ManagedTypes[i];
            if (!seenTypes.Contains(b.TypeName))
                deltas.Add(new ManagedTypeDelta(b.TypeName, b.InstanceCount, 0, b.ShallowBytes, 0, b.RetainedBytes, 0));
        }
        deltas.Sort(static (x, y) => Math.Abs(y.DeltaRetainedBytes).CompareTo(Math.Abs(x.DeltaRetainedBytes)));

        var baseObjIds = new Dictionary<int, MemoryEngineObjectEntry>(baseline.EngineObjects.Length);
        for (int i = 0; i < baseline.EngineObjects.Length; i++)
            baseObjIds[baseline.EngineObjects[i].InstanceId] = baseline.EngineObjects[i];

        var targetObjIds = new HashSet<int>(target.EngineObjects.Length);
        var added = new List<MemoryEngineObjectEntry>();
        var newZombies = new List<MemoryEngineObjectEntry>();
        for (int i = 0; i < target.EngineObjects.Length; i++)
        {
            var o = target.EngineObjects[i];
            targetObjIds.Add(o.InstanceId);
            if (!baseObjIds.TryGetValue(o.InstanceId, out var prev))
            {
                added.Add(o);
                if (o.IsDisposedZombie) newZombies.Add(o);
            }
            else if (o.IsDisposedZombie && !prev.IsDisposedZombie)
            {
                newZombies.Add(o);
            }
        }
        var removed = new List<MemoryEngineObjectEntry>();
        for (int i = 0; i < baseline.EngineObjects.Length; i++)
        {
            if (!targetObjIds.Contains(baseline.EngineObjects[i].InstanceId))
                removed.Add(baseline.EngineObjects[i]);
        }

        added.Sort(static (x, y) => y.EstimatedBytes.CompareTo(x.EstimatedBytes));
        removed.Sort(static (x, y) => y.EstimatedBytes.CompareTo(x.EstimatedBytes));

        return new MemorySnapshotDiff
        {
            BaselineLabel = baseline.Label,
            TargetLabel = target.Label,
            DeltaWorkingSetBytes = target.WorkingSetBytes - baseline.WorkingSetBytes,
            DeltaManagedHeapBytes = target.ManagedHeapBytes - baseline.ManagedHeapBytes,
            DeltaRhiAllocatedBytes = (target.HasRhiSnapshot ? target.Rhi.TotalAllocatedBytes : 0)
                - (baseline.HasRhiSnapshot ? baseline.Rhi.TotalAllocatedBytes : 0),
            DeltaEngineObjectBytes = target.TotalEngineObjectBytes - baseline.TotalEngineObjectBytes,
            DeltaZombieCount = target.DisposedZombieCount - baseline.DisposedZombieCount,
            TypeDeltas = deltas.ToArray(),
            AddedObjects = added.ToArray(),
            RemovedObjects = removed.ToArray(),
            NewZombies = newZombies.ToArray(),
        };
    }
}

/// <summary>Automated memory hygiene &amp; leak auditor for <see cref="MemorySnapshot"/> captures.</summary>
public static class MemoryAuditAnalyzer
{
    public static MemoryAuditFinding[] Analyze(MemorySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var findings = new List<MemoryAuditFinding>();

        // 1. Disposed-but-still-rooted EngineObject zombies
        int zombies = 0;
        long zombieBytes = 0;
        int untrackedGpu = 0;
        long untrackedGpuBytes = 0;
        int noMipLargeTex = 0;
        long noMipBytes = 0;
        var dupMap = new Dictionary<string, (int Count, long Bytes)>(StringComparer.Ordinal);

        for (int i = 0; i < snapshot.EngineObjects.Length; i++)
        {
            ref readonly var o = ref snapshot.EngineObjects[i];
            if (o.IsDisposedZombie)
            {
                zombies++;
                zombieBytes += o.EstimatedBytes;
            }
            if (o.IsUntrackedRuntime)
            {
                untrackedGpu++;
                untrackedGpuBytes += o.EstimatedBytes;
            }
            if (!o.IsDisposedZombie && o.TextureWidth >= 256 && o.TextureHeight >= 256 && !o.HasMipmaps
                && string.Equals(o.TypeName, "Texture2D", StringComparison.Ordinal))
            {
                noMipLargeTex++;
                noMipBytes += o.EstimatedBytes;
            }
            if (!o.IsDisposedZombie && o.TextureWidth > 0 && o.TextureHeight > 0 && !string.IsNullOrEmpty(o.Name))
            {
                string key = $"{o.TypeName}|{o.Name}|{o.TextureWidth}x{o.TextureHeight}|{o.TextureFormat}";
                if (dupMap.TryGetValue(key, out var cur))
                    dupMap[key] = (cur.Count + 1, cur.Bytes + o.EstimatedBytes);
                else
                    dupMap[key] = (1, o.EstimatedBytes);
            }
        }

        if (zombies > 0)
        {
            findings.Add(new MemoryAuditFinding(
                MemoryAuditSeverity.Critical,
                "Leak",
                $"{zombies} disposed EngineObject zombie(s) still rooted",
                "Objects were Dispose()/Destroy()ed but remain strongly referenced by managed roots (events, static caches, or component fields).",
                zombieBytes,
                zombies));
        }

        if (untrackedGpu > 0)
        {
            findings.Add(new MemoryAuditFinding(
                MemoryAuditSeverity.Warning,
                "GPU",
                $"{untrackedGpu} runtime GPU resource(s) outside AssetDatabase",
                "Dynamically constructed Texture/RenderTexture/Mesh/AudioClip instances with empty AssetID must be explicitly disposed.",
                untrackedGpuBytes,
                untrackedGpu));
        }

        if (noMipLargeTex > 0)
        {
            findings.Add(new MemoryAuditFinding(
                MemoryAuditSeverity.Warning,
                "Texture",
                $"{noMipLargeTex} large Texture2D asset(s) (>=256px) without mipmaps",
                "Missing mipmaps hurt GPU texture cache locality and bandwidth when rendered at smaller screen coverage.",
                noMipBytes,
                noMipLargeTex));
        }

        int dupGroups = 0;
        long dupWaste = 0;
        foreach (var kv in dupMap)
        {
            if (kv.Value.Count > 1)
            {
                dupGroups++;
                dupWaste += kv.Value.Bytes - (kv.Value.Bytes / kv.Value.Count);
            }
        }
        if (dupGroups > 0)
        {
            findings.Add(new MemoryAuditFinding(
                MemoryAuditSeverity.Info,
                "Duplication",
                $"{dupGroups} duplicate texture signature group(s)",
                "Multiple live textures share identical name, dimensions, and pixel format — verify they are not duplicated in memory.",
                dupWaste,
                dupGroups));
        }

        // 5. Managed Heap Fragmentation
        if (snapshot.ManagedHeapBytes > 16L * 1024 * 1024 && snapshot.ManagedFragmentedBytes > snapshot.ManagedHeapBytes / 4)
        {
            double pct = snapshot.ManagedFragmentedBytes * 100.0 / Math.Max(1, snapshot.ManagedHeapBytes);
            findings.Add(new MemoryAuditFinding(
                MemoryAuditSeverity.Warning,
                "GC",
                $"High CoreCLR heap fragmentation ({pct:F1}%)",
                "More than 25% of the managed heap is fragmented; check pinned buffers and Large Object Heap churn.",
                snapshot.ManagedFragmentedBytes,
                (int)Math.Min(int.MaxValue, snapshot.PinnedObjectCount)));
        }

        // 6. VRAM Budget Pressure
        if (snapshot.HasRhiSnapshot && snapshot.Rhi.AdapterBudgetBytes > 0
            && snapshot.Rhi.AdapterCurrentUsageBytes > (snapshot.Rhi.AdapterBudgetBytes * 8) / 10)
        {
            double pct = snapshot.Rhi.AdapterCurrentUsageBytes * 100.0 / snapshot.Rhi.AdapterBudgetBytes;
            findings.Add(new MemoryAuditFinding(
                MemoryAuditSeverity.Critical,
                "VRAM",
                $"VRAM usage exceeds 80% of OS adapter budget ({pct:F1}%)",
                "Driver paging to system RAM is imminent. Reduce shadow atlas size, texture resolutions, or transient RenderTargets.",
                snapshot.Rhi.AdapterCurrentUsageBytes - (snapshot.Rhi.AdapterBudgetBytes * 7) / 10,
                snapshot.Rhi.TextureCount + snapshot.Rhi.RenderTextureCount));
        }

        findings.Sort(static (a, b) =>
        {
            int sev = ((int)b.Severity).CompareTo((int)a.Severity);
            return sev != 0 ? sev : b.EstimatedWasteBytes.CompareTo(a.EstimatedWasteBytes);
        });
        return findings.ToArray();
    }
}

/// <summary>Versioned binary persistence for <c>.xmem</c> memory snapshots.</summary>
public static class MemorySnapshotArchive
{
    private const uint Magic = 0x4D454D58u; // "XMEM"
    public const ushort CurrentVersion = 1;

    public static void Save(string path, MemorySnapshot snapshot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(snapshot);
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 65536);
        Save(fs, snapshot);
    }

    public static void Save(Stream stream, MemorySnapshot s)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(s);
        using var w = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        w.Write(Magic);
        w.Write(CurrentVersion);
        w.Write((ushort)0);
        w.Write(s.Label ?? string.Empty);
        w.Write(s.CapturedUtcUnixMs);
        w.Write(s.PlatformName ?? string.Empty);

        w.Write(s.WorkingSetBytes);
        w.Write(s.PrivateMemoryBytes);
        w.Write(s.ManagedHeapBytes);
        w.Write(s.ManagedCommittedBytes);
        w.Write(s.ManagedFragmentedBytes);
        w.Write(s.Gen0SizeBytes);
        w.Write(s.Gen1SizeBytes);
        w.Write(s.Gen2SizeBytes);
        w.Write(s.LohSizeBytes);
        w.Write(s.PohSizeBytes);
        w.Write(s.PinnedObjectCount);
        w.Write(s.FinalizationPendingCount);
        w.Write(s.Gen0Collections);
        w.Write(s.Gen1Collections);
        w.Write(s.Gen2Collections);
        w.Write(s.HighMemoryLoadThresholdBytes);
        w.Write(s.TotalAvailableMemoryBytes);

        // RHI Snapshot
        w.Write(s.HasRhiSnapshot);
        if (s.HasRhiSnapshot)
        {
            w.Write((byte)s.Rhi.Backend);
            w.Write(s.Rhi.AdapterName ?? string.Empty);
            w.Write(s.Rhi.TotalAllocatedBytes);
            w.Write(s.Rhi.AdapterBudgetBytes);
            w.Write(s.Rhi.AdapterCurrentUsageBytes);
            w.Write(s.Rhi.TextureBytes);
            w.Write(s.Rhi.RenderTextureBytes);
            w.Write(s.Rhi.BufferBytes);
            w.Write(s.Rhi.AccelStructBytes);
            w.Write(s.Rhi.TextureCount);
            w.Write(s.Rhi.RenderTextureCount);
            w.Write(s.Rhi.BufferCount);
            w.Write(s.Rhi.PipelineCount);
            w.Write(s.Rhi.AccelStructCount);
            int rc = s.Rhi.Resources?.Length ?? 0;
            w.Write(rc);
            for (int i = 0; i < rc; i++)
            {
                var r = s.Rhi.Resources![i];
                w.Write(r.Handle);
                w.Write(r.Name ?? string.Empty);
                w.Write((byte)r.Category);
                w.Write(r.SizeBytes);
                w.Write(r.Width);
                w.Write(r.Height);
                w.Write(r.DepthOrLayers);
                w.Write(r.MipLevels);
                w.Write(r.SampleCount);
                w.Write(r.Format ?? string.Empty);
            }
        }

        // EngineObjects
        w.Write(s.EngineObjects.Length);
        for (int i = 0; i < s.EngineObjects.Length; i++)
        {
            ref readonly var o = ref s.EngineObjects[i];
            w.Write(o.InstanceId);
            w.Write(o.TypeName ?? string.Empty);
            w.Write(o.Name ?? string.Empty);
            w.Write(o.AssetPath ?? string.Empty);
            w.Write(o.AssetId.ToByteArray());
            w.Write(o.EstimatedBytes);
            w.Write(o.IsDisposedZombie);
            w.Write(o.IsUntrackedRuntime);
            w.Write(o.TextureWidth);
            w.Write(o.TextureHeight);
            w.Write(o.HasMipmaps);
            w.Write(o.TextureFormat ?? string.Empty);
        }

        // ManagedTypes
        w.Write(s.ManagedTypes.Length);
        for (int i = 0; i < s.ManagedTypes.Length; i++)
        {
            ref readonly var m = ref s.ManagedTypes[i];
            w.Write(m.TypeName ?? string.Empty);
            w.Write(m.InstanceCount);
            w.Write(m.ShallowBytes);
            w.Write(m.RetainedBytes);
            w.Write(m.SampleRootPath ?? string.Empty);
        }

        // AllocationHotspots
        w.Write(s.AllocationHotspots.Length);
        for (int i = 0; i < s.AllocationHotspots.Length; i++)
        {
            ref readonly var a = ref s.AllocationHotspots[i];
            w.Write(a.TypeName ?? string.Empty);
            w.Write(a.SampleStack ?? string.Empty);
            w.Write(a.SampledBytes);
            w.Write(a.TickCount);
            w.Write(a.IsLargeObject);
        }

        // AuditFindings
        w.Write(s.AuditFindings.Length);
        for (int i = 0; i < s.AuditFindings.Length; i++)
        {
            ref readonly var f = ref s.AuditFindings[i];
            w.Write((byte)f.Severity);
            w.Write(f.Category ?? string.Empty);
            w.Write(f.Title ?? string.Empty);
            w.Write(f.Description ?? string.Empty);
            w.Write(f.EstimatedWasteBytes);
            w.Write(f.AffectedCount);
        }

        w.Flush();
    }

    public static MemorySnapshot Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
        return Load(fs);
    }

    public static MemorySnapshot Load(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var r = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        uint magic = r.ReadUInt32();
        if (magic != Magic) throw new InvalidDataException($"Invalid memory snapshot header (0x{magic:X8}).");
        ushort ver = r.ReadUInt16();
        if (ver != CurrentVersion) throw new InvalidDataException($"Unsupported memory snapshot version {ver}.");
        _ = r.ReadUInt16();

        var s = new MemorySnapshot
        {
            Label = r.ReadString(),
            CapturedUtcUnixMs = r.ReadInt64(),
            PlatformName = r.ReadString(),
            WorkingSetBytes = r.ReadInt64(),
            PrivateMemoryBytes = r.ReadInt64(),
            ManagedHeapBytes = r.ReadInt64(),
            ManagedCommittedBytes = r.ReadInt64(),
            ManagedFragmentedBytes = r.ReadInt64(),
            Gen0SizeBytes = r.ReadInt64(),
            Gen1SizeBytes = r.ReadInt64(),
            Gen2SizeBytes = r.ReadInt64(),
            LohSizeBytes = r.ReadInt64(),
            PohSizeBytes = r.ReadInt64(),
            PinnedObjectCount = r.ReadInt64(),
            FinalizationPendingCount = r.ReadInt64(),
            Gen0Collections = r.ReadInt32(),
            Gen1Collections = r.ReadInt32(),
            Gen2Collections = r.ReadInt32(),
            HighMemoryLoadThresholdBytes = r.ReadInt64(),
            TotalAvailableMemoryBytes = r.ReadInt64(),
            HasRhiSnapshot = r.ReadBoolean(),
        };

        if (s.HasRhiSnapshot)
        {
            var backend = (GraphicsBackend)r.ReadByte();
            string adapter = r.ReadString();
            long totalAlloc = r.ReadInt64();
            long budget = r.ReadInt64();
            long usage = r.ReadInt64();
            long texB = r.ReadInt64();
            long rtB = r.ReadInt64();
            long bufB = r.ReadInt64();
            long asB = r.ReadInt64();
            int texC = r.ReadInt32();
            int rtC = r.ReadInt32();
            int bufC = r.ReadInt32();
            int pipeC = r.ReadInt32();
            int asC = r.ReadInt32();
            int rc = r.ReadInt32();
            var res = rc > 0 ? new RhiResourceEntry[rc] : Array.Empty<RhiResourceEntry>();
            for (int i = 0; i < rc; i++)
            {
                res[i] = new RhiResourceEntry(
                    r.ReadUInt32(), r.ReadString(), (RhiResourceCategory)r.ReadByte(),
                    r.ReadInt64(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(),
                    r.ReadInt32(), r.ReadString());
            }
            s.Rhi = new RhiMemorySnapshot(backend, adapter, totalAlloc, budget, usage,
                texB, rtB, bufB, asB, texC, rtC, bufC, pipeC, asC, res);
        }

        int ec = r.ReadInt32();
        s.EngineObjects = ec > 0 ? new MemoryEngineObjectEntry[ec] : Array.Empty<MemoryEngineObjectEntry>();
        for (int i = 0; i < ec; i++)
        {
            int id = r.ReadInt32();
            string typeName = r.ReadString();
            string name = r.ReadString();
            string assetPath = r.ReadString();
            Guid guid = new Guid(r.ReadBytes(16));
            long est = r.ReadInt64();
            bool zombie = r.ReadBoolean();
            bool untracked = r.ReadBoolean();
            int tw = r.ReadInt32();
            int th = r.ReadInt32();
            bool mips = r.ReadBoolean();
            string fmt = r.ReadString();
            s.EngineObjects[i] = new MemoryEngineObjectEntry(id, typeName, name, assetPath, guid, est, zombie, untracked, tw, th, mips, fmt);
        }

        int mc = r.ReadInt32();
        s.ManagedTypes = mc > 0 ? new ManagedTypeMemoryEntry[mc] : Array.Empty<ManagedTypeMemoryEntry>();
        for (int i = 0; i < mc; i++)
            s.ManagedTypes[i] = new ManagedTypeMemoryEntry(r.ReadString(), r.ReadInt32(), r.ReadInt64(), r.ReadInt64(), r.ReadString());

        int ac = r.ReadInt32();
        s.AllocationHotspots = ac > 0 ? new AllocationHotspotEntry[ac] : Array.Empty<AllocationHotspotEntry>();
        for (int i = 0; i < ac; i++)
            s.AllocationHotspots[i] = new AllocationHotspotEntry(r.ReadString(), r.ReadString(), r.ReadInt64(), r.ReadInt64(), r.ReadBoolean());

        int fc = r.ReadInt32();
        s.AuditFindings = fc > 0 ? new MemoryAuditFinding[fc] : Array.Empty<MemoryAuditFinding>();
        for (int i = 0; i < fc; i++)
            s.AuditFindings[i] = new MemoryAuditFinding((MemoryAuditSeverity)r.ReadByte(), r.ReadString(), r.ReadString(), r.ReadString(), r.ReadInt64(), r.ReadInt32());

        return s;
    }
}
