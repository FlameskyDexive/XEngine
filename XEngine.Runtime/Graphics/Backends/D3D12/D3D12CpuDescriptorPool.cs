using System;
using System.Collections.Generic;
using Vortice.Direct3D12;

namespace XEngine.Runtime.Backends.D3D12;

/// <summary>
/// CPU-only RTV/DSV descriptors are copied into command lists by D3D12, so pages
/// can grow independently without rebinding a shader-visible heap. The device
/// gate serializes allocation/release; the device owns and retires the resources.
/// </summary>
internal sealed class D3D12CpuDescriptorPool : IDisposable
{
    // Grown from 16: a full 桃园-scene play session (~14k draws plus per-camera RTs) exhausted
    // 16 × pageSize (1552 RTVs) and hard-failed every frame afterwards. CPU descriptor heaps are
    // cheap, pages are created on demand and handles recycle through Release, so steady-state
    // cost stays at the peak the content actually needs; each extra page logs one warning.
    private const int MaxPages = 256;
    private readonly ID3D12Device _device;
    private readonly DescriptorHeapType _type;
    private readonly int _pageSize;
    private readonly int _stride;
    private readonly List<ID3D12DescriptorHeap> _pages = new(MaxPages);
    private readonly Stack<CpuDescriptorHandle> _free;
    private int _next;

    internal int PageCount => _pages.Count;

    internal D3D12CpuDescriptorPool(ID3D12Device device, DescriptorHeapType type, int pageSize)
    {
        _device = device;
        _type = type;
        _pageSize = pageSize;
        _stride = checked((int)device.GetDescriptorHandleIncrementSize(type));
        _free = new Stack<CpuDescriptorHandle>(pageSize);
        _next = pageSize;
    }

    internal CpuDescriptorHandle Allocate()
    {
        if (_free.TryPop(out CpuDescriptorHandle recycled)) return recycled;
        if (_next == _pageSize)
        {
            if (_pages.Count == MaxPages)
                throw new InvalidOperationException($"The D3D12 {_type} descriptor pool is full ({MaxPages * _pageSize} descriptors).");
            _pages.Add(_device.CreateDescriptorHeap(new DescriptorHeapDescription(_type, checked((uint)_pageSize))));
            _next = 0;
            if (_pages.Count > 4)
                Debug.Log($"[D3D12] {_type} descriptor pool grew to page {_pages.Count}/{MaxPages} ({_pages.Count * _pageSize} descriptors) — a scene is holding more live RTVs than the baseline; expected for large scenes, investigate if it keeps growing.");
        }
        return _pages[^1].GetCPUDescriptorHandleForHeapStart() + _next++ * _stride;
    }

    internal void Release(CpuDescriptorHandle handle)
    {
        if (handle.Ptr != 0) _free.Push(handle);
    }

    public void Dispose()
    {
        for (int i = 0; i < _pages.Count; i++) _pages[i].Dispose();
        _pages.Clear();
        _free.Clear();
        _next = _pageSize;
    }
}
