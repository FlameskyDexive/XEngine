using System;
using System.Collections.Generic;
using Vortice.Direct3D12;

namespace XEngine.Runtime.Backends.D3D12;

public sealed partial class D3D12GraphicsDevice
{
    private const int MaxSrvDescriptors = 65536;
    private int _cbvSrvUavCapacity = CbvSrvUavHeapSize;
    private GpuDescriptorHandle _srvGpuStart;
    private bool[] _srvDescriptorWritten = new bool[CbvSrvUavHeapSize];
    // CPU pages never move. Shader-visible heaps cannot be descriptor-copy sources.
    private readonly List<ID3D12DescriptorHeap> _srvCpuPages = new();
    private readonly List<(ulong FenceValue, ID3D12DescriptorHeap Heap)> _pendingSrvHeaps = new();
    private D3D12SubmissionResources? _immediateSubmissionResources;

    // Compact descriptor-table transient SRV staging (activated lazily on first multi-texture draw).
    // Persistent SRVs grow upward from [0 .. cap/2); each in-flight frame owns an isolated
    // transient slice in the upper half [cap/2 .. cap) so multi-texture shaders bind ALL SRVs
    // via a single 1-DWORD RootDescriptorTable without hitting the 64-DWORD root signature ceiling.
    private struct SrvTableCacheEntry
    {
        public ulong Hash;
        public int PoolOffset;
        public int Count;
        public GpuDescriptorHandle Gpu;
        public int Next;
    }

    private bool _transientSrvEnabled;
    private readonly int[] _frameTransientSrvCursor = new int[MaxFramesInFlight];
    private readonly List<SrvTableCacheEntry>[] _frameSrvTableCaches = [new(), new()];
    private readonly Dictionary<ulong, int>[] _frameSrvTableBuckets = [new(), new()];
    private readonly int[][] _frameSrvIndexPools = [new int[4096], new int[4096]];
    private readonly int[] _frameSrvIndexPoolCursors = new int[MaxFramesInFlight];

    internal int SrvDescriptorCapacity => _cbvSrvUavCapacity;

    internal GpuDescriptorHandle GetSrvGpuHandle(int index)
        => _srvGpuStart + index * _cbvSrvUavDescriptorSize;

    internal void ResetFrameTransientSrvTables(int frameSlot)
    {
        int slot = (uint)frameSlot < (uint)MaxFramesInFlight ? frameSlot : 0;
        _frameTransientSrvCursor[slot] = 0;
        _frameSrvTableCaches[slot].Clear();
        _frameSrvTableBuckets[slot].Clear();
        _frameSrvIndexPoolCursors[slot] = 0;
    }

    internal GpuDescriptorHandle GetOrAllocateTransientSrvTable(ReadOnlySpan<int> srvIndices)
    {
        int count = srvIndices.Length;
        int slot = _frameBegun ? _frameIndex : 0;
        ulong hash = HashDescriptorIndices(srvIndices);
        List<SrvTableCacheEntry> cache = _frameSrvTableCaches[slot];
        Dictionary<ulong, int> buckets = _frameSrvTableBuckets[slot];
        int[] indexPool = _frameSrvIndexPools[slot];

        if (buckets.TryGetValue(hash, out int idx))
        {
            while (idx >= 0)
            {
                SrvTableCacheEntry entry = cache[idx];
                if (entry.Hash == hash && entry.Count == count
                    && indexPool.AsSpan(entry.PoolOffset, count).SequenceEqual(srvIndices))
                {
                    return entry.Gpu;
                }
                idx = entry.Next;
            }
        }

        if (!_transientSrvEnabled)
        {
            while (_cbvSrvUavCapacity < 4096 || _nextSrvDescriptor >= _cbvSrvUavCapacity / 2)
                GrowSrvDescriptorHeap();
            _transientSrvEnabled = true;
        }

        int perFrameCap = _cbvSrvUavCapacity / (2 * MaxFramesInFlight);
        while (_frameTransientSrvCursor[slot] + count > perFrameCap)
        {
            GrowSrvDescriptorHeap();
            perFrameCap = _cbvSrvUavCapacity / (2 * MaxFramesInFlight);
            // GrowSrvDescriptorHeap cleared caches/buckets; refresh local refs.
            indexPool = _frameSrvIndexPools[slot];
        }

        int regionBase = (_cbvSrvUavCapacity / 2) + slot * perFrameCap;
        int dstStart = regionBase + _frameTransientSrvCursor[slot];
        _frameTransientSrvCursor[slot] += count;

        CpuDescriptorHandle dstHeapStart = _cbvSrvUavHeap!.GetCPUDescriptorHandleForHeapStart();
        for (int i = 0; i < count; i++)
        {
            int srcIdx = srvIndices[i];
            CpuDescriptorHandle srcCpu = _srvCpuPages[srcIdx / CbvSrvUavHeapSize].GetCPUDescriptorHandleForHeapStart()
                + (srcIdx % CbvSrvUavHeapSize) * _cbvSrvUavDescriptorSize;
            CpuDescriptorHandle dstCpu = dstHeapStart + (dstStart + i) * _cbvSrvUavDescriptorSize;
            _device!.CopyDescriptorsSimple(
                1,
                dstCpu,
                srcCpu,
                DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);
        }

        GpuDescriptorHandle tableGpu = _srvGpuStart + dstStart * _cbvSrvUavDescriptorSize;
        int poolOff = _frameSrvIndexPoolCursors[slot];
        if (poolOff + count > indexPool.Length)
        {
            int newSize = Math.Max(indexPool.Length * 2, poolOff + count);
            Array.Resize(ref _frameSrvIndexPools[slot], newSize);
            indexPool = _frameSrvIndexPools[slot];
        }
        srvIndices.CopyTo(indexPool.AsSpan(poolOff, count));
        _frameSrvIndexPoolCursors[slot] = poolOff + count;

        int prevHead = buckets.TryGetValue(hash, out int existingHead) ? existingHead : -1;
        int newIdx = cache.Count;
        cache.Add(new SrvTableCacheEntry
        {
            Hash = hash,
            PoolOffset = poolOff,
            Count = count,
            Gpu = tableGpu,
            Next = prevHead,
        });
        buckets[hash] = newIdx;
        return tableGpu;
    }

    internal static ulong HashDescriptorIndices(ReadOnlySpan<int> indices)
    {
        ulong h = 14695981039346656037UL ^ (ulong)(uint)indices.Length;
        for (int i = 0; i < indices.Length; i++)
        {
            h ^= (uint)indices[i];
            h *= 1099511628211UL;
        }
        return h;
    }

    private D3D12DescriptorAllocation AllocateNewSrvDescriptor()
    {
        int persistentLimit = _transientSrvEnabled ? _cbvSrvUavCapacity / 2 : _cbvSrvUavCapacity;
        if (_nextSrvDescriptor >= persistentLimit) GrowSrvDescriptorHeap();
        int index = _nextSrvDescriptor;
        int page = index / CbvSrvUavHeapSize;
        if (page == _srvCpuPages.Count)
            _srvCpuPages.Add(_device!.CreateDescriptorHeap(new DescriptorHeapDescription(
                DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView,
                CbvSrvUavHeapSize)));
        CpuDescriptorHandle cpu = _srvCpuPages[page].GetCPUDescriptorHandleForHeapStart()
            + (index % CbvSrvUavHeapSize) * _cbvSrvUavDescriptorSize;
        _nextSrvDescriptor++;
        return new D3D12DescriptorAllocation(this, cpu, index);
    }

    internal void WriteSrvDescriptor(ID3D12Resource resource, ShaderResourceViewDescription description,
        D3D12DescriptorAllocation allocation)
    {
        _device!.CreateShaderResourceView(resource, description, allocation.Cpu);
        _device.CopyDescriptorsSimple(1,
            _cbvSrvUavHeap!.GetCPUDescriptorHandleForHeapStart() + allocation.Index * _cbvSrvUavDescriptorSize,
            allocation.Cpu, DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);
        _srvDescriptorWritten[allocation.Index] = true;
    }

    internal void WriteUavDescriptor(ID3D12Resource resource, UnorderedAccessViewDescription description,
        D3D12DescriptorAllocation allocation)
    {
        _device!.CreateUnorderedAccessView(resource, null, description, allocation.Cpu);
        _device.CopyDescriptorsSimple(1,
            _cbvSrvUavHeap!.GetCPUDescriptorHandleForHeapStart() + allocation.Index * _cbvSrvUavDescriptorSize,
            allocation.Cpu, DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);
        _srvDescriptorWritten[allocation.Index] = true;
    }

    private void GrowSrvDescriptorHeap()
    {
        if (_cbvSrvUavCapacity == MaxSrvDescriptors)
            throw new InvalidOperationException($"The D3D12 shader-visible CBV/SRV/UAV descriptor heap is full ({MaxSrvDescriptors} descriptors).");
        int capacity = checked(_cbvSrvUavCapacity * 2);
        ID3D12DescriptorHeap replacement = _device!.CreateDescriptorHeap(new DescriptorHeapDescription(
            DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView,
            checked((uint)capacity), DescriptorHeapFlags.ShaderVisible));
        try
        {
            CpuDescriptorHandle destination = replacement.GetCPUDescriptorHandleForHeapStart();
            // Never copy holes or freed views: their descriptors can refer to dead resources.
            // This cold path runs only once per geometric capacity boundary.
            for (int i = 0; i < _nextSrvDescriptor; i++)
                if (_srvDescriptorWritten[i])
                    _device.CopyDescriptorsSimple(1, destination + i * _cbvSrvUavDescriptorSize,
                        _srvCpuPages[i / CbvSrvUavHeapSize].GetCPUDescriptorHandleForHeapStart()
                            + (i % CbvSrvUavHeapSize) * _cbvSrvUavDescriptorSize,
                        DescriptorHeapType.ConstantBufferViewShaderResourceViewUnorderedAccessView);
            Array.Resize(ref _srvDescriptorWritten, capacity);
            ID3D12DescriptorHeap previous = _cbvSrvUavHeap!;
            if (_frameBegun)
                _frameTransientResources[_frameIndex].DescriptorHeaps.Add(previous);
            else if (_immediateSubmissionResources != null)
                _immediateSubmissionResources.DescriptorHeaps.Add(previous);
            else
                _pendingSrvHeaps.Add((_fenceValue, previous));
            _cbvSrvUavHeap = replacement;
            _srvGpuStart = replacement.GetGPUDescriptorHandleForHeapStart();
            _cbvSrvUavCapacity = capacity;
            // Any cached transient SRV table GPU handles pointed into the previous heap.
            for (int f = 0; f < MaxFramesInFlight; f++)
            {
                _frameTransientSrvCursor[f] = 0;
                _frameSrvTableCaches[f].Clear();
                _frameSrvTableBuckets[f].Clear();
                _frameSrvIndexPoolCursors[f] = 0;
            }
        }
        catch
        {
            replacement.Dispose();
            throw;
        }
    }

    private void RetireCompletedSrvHeaps(ulong completedValue)
    {
        for (int i = _pendingSrvHeaps.Count - 1; i >= 0; i--)
            if (_pendingSrvHeaps[i].FenceValue <= completedValue)
            {
                _pendingSrvHeaps[i].Heap.Dispose();
                _pendingSrvHeaps.RemoveAt(i);
            }
    }

    private void DisposeSrvDescriptorStorage()
    {
        for (int i = 0; i < _pendingSrvHeaps.Count; i++) _pendingSrvHeaps[i].Heap.Dispose();
        _pendingSrvHeaps.Clear();
        for (int i = 0; i < _srvCpuPages.Count; i++) _srvCpuPages[i].Dispose();
        _srvCpuPages.Clear();
        _freeSrvDescriptors.Clear();
        Array.Clear(_srvDescriptorWritten);
        _transientSrvEnabled = false;
        for (int f = 0; f < MaxFramesInFlight; f++)
        {
            _frameTransientSrvCursor[f] = 0;
            _frameSrvTableCaches[f].Clear();
            _frameSrvTableBuckets[f].Clear();
            _frameSrvIndexPoolCursors[f] = 0;
        }
    }
}
