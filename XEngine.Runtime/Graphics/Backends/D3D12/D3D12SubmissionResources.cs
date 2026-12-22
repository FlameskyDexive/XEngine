using System.Collections.Generic;
using Vortice.Direct3D12;

namespace XEngine.Runtime.Backends.D3D12;

/// <summary>Resource and shader-visible descriptor ownership for one recorded
/// submission. Both retire only after that submission's fence has completed.</summary>
internal sealed class D3D12SubmissionResources
{
    internal readonly List<ID3D12Resource> Resources = new();
    internal readonly List<D3D12DescriptorAllocation> SrvDescriptors = new();
    internal readonly List<D3D12SamplerKey> SamplerKeys = new();
    internal readonly List<ID3D12DescriptorHeap> DescriptorHeaps = new();

    internal void Add(ID3D12Resource resource) => Resources.Add(resource);

    internal void Clear()
    {
        Resources.Clear();
        SrvDescriptors.Clear();
        SamplerKeys.Clear();
        DescriptorHeaps.Clear();
    }
}
