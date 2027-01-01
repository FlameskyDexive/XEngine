// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.CompilerServices;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.Rendering;

/// <summary>Imported camera textures CopyColor / CopyDepth write and later passes sample.</summary>
public enum RenderGraphImportedTexture : byte
{
    CameraOpaqueColor = 0,
    CameraDepth = 1,
}

/// <summary>Index of a texture node in a <see cref="RenderGraph"/>.</summary>
public readonly struct RenderGraphResource
{
    public readonly int Index;

    internal RenderGraphResource(int index) => Index = index;
}

/// <summary>
/// Descriptor for a RenderGraph-managed transient texture.
/// Transient textures with identical descriptors and non-overlapping pass lifetimes are automatically
/// aliased onto the same physical render-target slot during <see cref="RenderGraph.Compile"/>.
/// </summary>
public readonly struct RenderGraphTransientTextureDesc : IEquatable<RenderGraphTransientTextureDesc>
{
    public readonly int Width;
    public readonly int Height;
    public readonly TextureImageFormat Format;
    public readonly bool HasDepth;
    public readonly int MsaaSamples;
    public readonly bool EnableRandomWrite;

    public RenderGraphTransientTextureDesc(
        int width,
        int height,
        TextureImageFormat format,
        bool hasDepth = false,
        int msaaSamples = 1,
        bool enableRandomWrite = false)
    {
        Width = width > 0 ? width : 1;
        Height = height > 0 ? height : 1;
        Format = format;
        HasDepth = hasDepth;
        MsaaSamples = msaaSamples > 0 ? msaaSamples : 1;
        EnableRandomWrite = enableRandomWrite;
    }

    public bool Equals(RenderGraphTransientTextureDesc other)
        => Width == other.Width
        && Height == other.Height
        && Format == other.Format
        && HasDepth == other.HasDepth
        && MsaaSamples == other.MsaaSamples
        && EnableRandomWrite == other.EnableRandomWrite;

    public override bool Equals(object? obj)
        => obj is RenderGraphTransientTextureDesc other && Equals(other);

    public override int GetHashCode()
        => HashCode.Combine(Width, Height, Format, HasDepth, MsaaSamples, EnableRandomWrite);

    public static bool operator ==(RenderGraphTransientTextureDesc left, RenderGraphTransientTextureDesc right)
        => left.Equals(right);

    public static bool operator !=(RenderGraphTransientTextureDesc left, RenderGraphTransientTextureDesc right)
        => !left.Equals(right);
}

/// <summary>
/// Render graph pass kinds. Raster is the default CommandBuffer draw path; Compute marks a
/// dispatch; Unsafe is an unmerged native pass (recorded, not a Graphite compiler).
/// </summary>
public enum RenderGraphPassKind : byte
{
    Raster = 0,
    Compute = 1,
    Unsafe = 2,
}

/// <summary>
/// CommandBuffer DAG over <see cref="RenderPass"/> + imported RTHandles + transient aliased textures.
/// Writers with no live readers are culled; transient textures with disjoint live lifetimes
/// and matching descriptors share physical GPU slots. Reused per camera with zero
/// per-frame allocation in steady state.
/// </summary>
public sealed class RenderGraph
{
    private const int InitialPassCapacity = 32;
    private const int EdgesPerPass = 4;
    private const int InitialResourceCapacity = 16;
    private const int ImportedReservedCount = 2; // CameraOpaqueColor = 0, CameraDepth = 1

    private RenderPass?[] _passes = new RenderPass?[InitialPassCapacity];
    private bool[] _allowCulling = new bool[InitialPassCapacity];
    private bool[] _live = new bool[InitialPassCapacity];
    private byte[] _kinds = new byte[InitialPassCapacity];
    private byte[] _readCount = new byte[InitialPassCapacity];
    private byte[] _writeCount = new byte[InitialPassCapacity];
    private int[] _reads = new int[InitialPassCapacity * EdgesPerPass];
    private int[] _writes = new int[InitialPassCapacity * EdgesPerPass];

    private int[] _liveReaders = new int[InitialResourceCapacity];
    private int[] _forcedReaders = new int[InitialResourceCapacity];
    private bool[] _isTransient = new bool[InitialResourceCapacity];
    private RenderGraphTransientTextureDesc[] _transientDescs = new RenderGraphTransientTextureDesc[InitialResourceCapacity];
    private int[] _firstUsePass = new int[InitialResourceCapacity];
    private int[] _lastUsePass = new int[InitialResourceCapacity];
    private int[] _aliasSlot = new int[InitialResourceCapacity];
    private int[] _activeTransients = new int[InitialResourceCapacity];
    private RenderGraphTransientTextureDesc[] _slotDescs = new RenderGraphTransientTextureDesc[InitialResourceCapacity];
    private int[] _slotLastPass = new int[InitialResourceCapacity];

    private int _passCount;
    private int _resourceCount;
    private int _currentPass = -1;
    private int _culledCount;
    private int _transientResourceCount;
    private int _physicalSlotCount;
    private int _aliasedResourceCount;
    private bool _compiled;

    public int PassCount => _passCount;
    public int CulledCount => _culledCount;
    public int ExecutedCount => _passCount - _culledCount;
    /// <summary>Active (non-culled) transient texture nodes compiled into this graph.</summary>
    public int TransientResourceCount => _transientResourceCount;
    /// <summary>Distinct physical render-target slots required after lifetime aliasing.</summary>
    public int PhysicalSlotCount => _physicalSlotCount;
    /// <summary>Number of transient textures saved by memory aliasing (<c>TransientResourceCount - PhysicalSlotCount</c>).</summary>
    public int AliasedResourceCount => _aliasedResourceCount;

    public RenderGraphResource Import(RenderGraphImportedTexture texture)
    {
        int index = (int)texture;
        EnsureResourceCapacity(index + 1);
        if (index >= _resourceCount)
            _resourceCount = index + 1;
        _isTransient[index] = false;
        _aliasSlot[index] = -1;
        return new RenderGraphResource(index);
    }

    /// <summary>
    /// Declares a graph-managed transient texture. During <see cref="Compile"/>, active transient
    /// textures with matching descriptors and disjoint <c>[firstPass, lastPass]</c> lifetimes are
    /// aliased onto the same physical render-target slot.
    /// </summary>
    public RenderGraphResource CreateTransientTexture(in RenderGraphTransientTextureDesc desc)
    {
        if (_resourceCount < ImportedReservedCount)
            _resourceCount = ImportedReservedCount;

        int index = _resourceCount++;
        EnsureResourceCapacity(_resourceCount);
        _isTransient[index] = true;
        _transientDescs[index] = desc;
        _firstUsePass[index] = int.MaxValue;
        _lastUsePass[index] = -1;
        _aliasSlot[index] = -1;
        _compiled = false;
        return new RenderGraphResource(index);
    }

    public void Reset()
    {
        _passCount = 0;
        _resourceCount = 0;
        _currentPass = -1;
        _culledCount = 0;
        _transientResourceCount = 0;
        _physicalSlotCount = 0;
        _aliasedResourceCount = 0;
        _compiled = false;
        for (int r = 0; r < _forcedReaders.Length; r++)
        {
            _forcedReaders[r] = 0;
            _isTransient[r] = false;
            _aliasSlot[r] = -1;
            _firstUsePass[r] = int.MaxValue;
            _lastUsePass[r] = -1;
        }
    }

    public void ForceRead(RenderGraphResource resource)
    {
        int index = resource.Index;
        if (index < 0)
            return;
        EnsureResourceCapacity(index + 1);
        _forcedReaders[index] = 1;
    }

    public void BeginPass(RenderPass pass, bool allowCulling)
        => BeginPass(pass, allowCulling, RenderGraphPassKind.Raster);

    public void BeginPass(RenderPass pass, bool allowCulling, RenderGraphPassKind kind)
    {
        if (_passCount >= _passes.Length)
            GrowPasses();

        int i = _passCount++;
        _passes[i] = pass;
        _allowCulling[i] = allowCulling;
        _live[i] = false;
        _kinds[i] = (byte)kind;
        _readCount[i] = 0;
        _writeCount[i] = 0;
        _currentPass = i;
        _compiled = false;
    }

    public RenderGraphPassKind GetPassKind(int passIndex)
        => (uint)passIndex < (uint)_passCount ? (RenderGraphPassKind)_kinds[passIndex] : RenderGraphPassKind.Raster;

    public void Read(RenderGraphResource resource)
    {
        AddEdge(_reads, _readCount, resource.Index);
    }

    public void Write(RenderGraphResource resource)
    {
        AddEdge(_writes, _writeCount, resource.Index);
    }

    public void EndPass() => _currentPass = -1;

    /// <summary>Returns the physical alias slot assigned to a transient resource, or -1 if imported or culled.</summary>
    public int GetAliasSlot(RenderGraphResource resource)
        => (uint)resource.Index < (uint)_resourceCount ? _aliasSlot[resource.Index] : -1;

    /// <summary>Outputs the inclusive <c>[firstPass, lastPass]</c> live pass lifetime of <paramref name="resource"/>.</summary>
    public bool TryGetLifetime(RenderGraphResource resource, out int firstPass, out int lastPass)
    {
        int index = resource.Index;
        if ((uint)index < (uint)_resourceCount && _lastUsePass[index] >= _firstUsePass[index])
        {
            firstPass = _firstUsePass[index];
            lastPass = _lastUsePass[index];
            return true;
        }
        firstPass = -1;
        lastPass = -1;
        return false;
    }

    public int Compile()
    {
        for (int i = 0; i < _passCount; i++)
            _live[i] = !_allowCulling[i];

        bool changed = true;
        int guard = _passCount + 1;
        while (changed && guard-- > 0)
        {
            changed = false;
            for (int r = 0; r < _resourceCount; r++)
                _liveReaders[r] = _forcedReaders[r];

            for (int i = 0; i < _passCount; i++)
            {
                if (!_live[i])
                    continue;
                int readCount = _readCount[i];
                int baseIndex = i * EdgesPerPass;
                for (int k = 0; k < readCount; k++)
                {
                    int resource = _reads[baseIndex + k];
                    if ((uint)resource < (uint)_resourceCount)
                        _liveReaders[resource]++;
                }
            }

            for (int i = 0; i < _passCount; i++)
            {
                if (_live[i])
                    continue;
                int writeCount = _writeCount[i];
                int baseIndex = i * EdgesPerPass;
                for (int k = 0; k < writeCount; k++)
                {
                    int resource = _writes[baseIndex + k];
                    if ((uint)resource < (uint)_resourceCount && _liveReaders[resource] > 0)
                    {
                        _live[i] = true;
                        changed = true;
                        break;
                    }
                }
            }
        }

        _culledCount = 0;
        for (int i = 0; i < _passCount; i++)
        {
            if (!_live[i])
                _culledCount++;
        }

        CompileTransientAliases();

        _compiled = true;
        return _culledCount;
    }

    private void CompileTransientAliases()
    {
        for (int r = 0; r < _resourceCount; r++)
        {
            _firstUsePass[r] = int.MaxValue;
            _lastUsePass[r] = -1;
            _aliasSlot[r] = -1;
        }

        for (int i = 0; i < _passCount; i++)
        {
            if (!_live[i])
                continue;

            int baseIndex = i * EdgesPerPass;
            int readCount = _readCount[i];
            for (int k = 0; k < readCount; k++)
            {
                int r = _reads[baseIndex + k];
                if ((uint)r < (uint)_resourceCount)
                {
                    if (i < _firstUsePass[r]) _firstUsePass[r] = i;
                    if (i > _lastUsePass[r]) _lastUsePass[r] = i;
                }
            }

            int writeCount = _writeCount[i];
            for (int k = 0; k < writeCount; k++)
            {
                int r = _writes[baseIndex + k];
                if ((uint)r < (uint)_resourceCount)
                {
                    if (i < _firstUsePass[r]) _firstUsePass[r] = i;
                    if (i > _lastUsePass[r]) _lastUsePass[r] = i;
                }
            }
        }

        // Gather active transient resources and sort by first-use pass index (in-place insertion sort, 0 alloc).
        int activeCount = 0;
        for (int r = 0; r < _resourceCount; r++)
        {
            if (_isTransient[r] && _lastUsePass[r] >= _firstUsePass[r])
                _activeTransients[activeCount++] = r;
        }

        for (int i = 1; i < activeCount; i++)
        {
            int key = _activeTransients[i];
            int keyStart = _firstUsePass[key];
            int j = i - 1;
            while (j >= 0 && _firstUsePass[_activeTransients[j]] > keyStart)
            {
                _activeTransients[j + 1] = _activeTransients[j];
                j--;
            }
            _activeTransients[j + 1] = key;
        }

        // Greedy linear-scan interval coloring: reuse any physical slot with an identical descriptor
        // whose previous tenant finished strictly before this resource's first live pass.
        int slotCount = 0;
        for (int i = 0; i < activeCount; i++)
        {
            int r = _activeTransients[i];
            RenderGraphTransientTextureDesc desc = _transientDescs[r];
            int first = _firstUsePass[r];
            int last = _lastUsePass[r];

            int assigned = -1;
            for (int s = 0; s < slotCount; s++)
            {
                if (_slotLastPass[s] < first && _slotDescs[s].Equals(desc))
                {
                    assigned = s;
                    _slotLastPass[s] = last;
                    break;
                }
            }

            if (assigned < 0)
            {
                assigned = slotCount++;
                _slotDescs[assigned] = desc;
                _slotLastPass[assigned] = last;
            }

            _aliasSlot[r] = assigned;
        }

        _transientResourceCount = activeCount;
        _physicalSlotCount = slotCount;
        _aliasedResourceCount = activeCount > slotCount ? activeCount - slotCount : 0;
    }

    private static readonly Profiling.ProfilerMarker s_renderGraphExecuteMarker = new(Profiling.ProfilerCategory.Render, "RenderGraph.Execute");

    [HotPath]
    public void Execute(ScriptableRenderContext context)
    {
        using var _rgScope = s_renderGraphExecuteMarker.Auto();
        if (!_compiled)
            Compile();

        RenderStats.RecordRenderGraphAliasedTargets(_aliasedResourceCount);

        for (int i = 0; i < _passCount; i++)
        {
            RenderPass? pass = _passes[i];
            if (pass == null)
                continue;
            if (_live[i])
            {
                if (FrameDebugger.IsCapturing)
                    FrameDebugger.BeginPassGroup(pass);
                pass.Execute(context);
                if (FrameDebugger.IsCapturing)
                    FrameDebugger.EndGroup();
                RenderStats.RecordPassExecuted();
            }
            else
            {
                RenderStats.RecordCulledGraphPass();
            }
        }
    }

    public bool IsLive(int passIndex)
        => (uint)passIndex < (uint)_passCount && _live[passIndex];

    private void AddEdge(int[] edges, byte[] counts, int resourceIndex)
    {
        int pass = _currentPass;
        if ((uint)pass >= (uint)_passCount || resourceIndex < 0)
            return;
        int count = counts[pass];
        if (count >= EdgesPerPass)
            return;
        EnsureResourceCapacity(resourceIndex + 1);
        edges[pass * EdgesPerPass + count] = resourceIndex;
        counts[pass] = (byte)(count + 1);
        if (resourceIndex >= _resourceCount)
            _resourceCount = resourceIndex + 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void GrowPasses()
    {
        int next = _passes.Length * 2;
        Array.Resize(ref _passes, next);
        Array.Resize(ref _allowCulling, next);
        Array.Resize(ref _live, next);
        Array.Resize(ref _kinds, next);
        Array.Resize(ref _readCount, next);
        Array.Resize(ref _writeCount, next);
        Array.Resize(ref _reads, next * EdgesPerPass);
        Array.Resize(ref _writes, next * EdgesPerPass);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void EnsureResourceCapacity(int required)
    {
        if (required <= _liveReaders.Length)
            return;
        int next = _liveReaders.Length * 2;
        while (next < required)
            next *= 2;
        Array.Resize(ref _liveReaders, next);
        Array.Resize(ref _forcedReaders, next);
        Array.Resize(ref _isTransient, next);
        Array.Resize(ref _transientDescs, next);
        Array.Resize(ref _firstUsePass, next);
        Array.Resize(ref _lastUsePass, next);
        Array.Resize(ref _aliasSlot, next);
        Array.Resize(ref _activeTransients, next);
        Array.Resize(ref _slotDescs, next);
        Array.Resize(ref _slotLastPass, next);
    }
}
