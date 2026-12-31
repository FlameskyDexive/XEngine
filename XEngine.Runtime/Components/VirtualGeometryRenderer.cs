// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Async;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Rendering.VirtualGeometry;
using XEngine.Runtime.Resources;
using XEngine.Runtime.VirtualGeometry;
using XEngine.Runtime.VirtualGeometry.Generation;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>
/// Renders a mesh through its baked <see cref="VirtualGeometryData"/> sub-asset: per-view
/// cluster selection by screen-space error (no manual LODs), one packed scratch index buffer
/// update and one draw per submesh per frame. Works on every graphics backend.
/// </summary>
/// <remarks>
/// The feature is generated at import when the mesh importer's "Virtual Geometry" settings
/// are enabled. Model prefabs reference the baked feature directly. For a standalone
/// mesh this renderer derives the <c>{meshName}_virtualGeometry</c> sub-asset.
/// </remarks>
[AddComponentMenu("Rendering/Virtual Geometry Renderer")]
[ComponentIcon("\uf1b2")] // Cube
public class VirtualGeometryRenderer : MonoBehaviour
{
    /// <summary>Direct feature binding used by imported models. Takes precedence over Mesh.
    /// The serialized reference also keeps the feature in player dependency manifests.</summary>
    public AssetRef<VirtualGeometryData> Geometry;

    /// <summary>Standalone mesh fallback when no explicit feature has been assigned.</summary>
    public AssetRef<Mesh> Mesh;

    /// <summary>Materials array, one per submesh (index 0 fallback like MeshRenderer).</summary>
    public List<AssetRef<Material>> Materials = new();

    /// <summary>Which rendering layers this renderer belongs to.</summary>
    public RenderingLayerMask RenderingLayers = RenderingLayerMask.Everything;

    /// <summary>Zero selects the same screen-space error as paged world
    /// batches. A positive value preserves an authored per-renderer override.</summary>
    [Tooltip("Zero uses the camera's automatic geometry budget. Set a positive pixel error to override it.")]
    [Range(0f, 8f)]
    public float PixelError;

    /// <summary>Shadow passes relax the error threshold by this factor (coarse shadow proxy).</summary>
    [Range(1f, 32f)]
    public float ShadowPixelErrorScale = 4f;

    /// <summary>Prefer GPU cluster selection on devices with both compute and indirect draws.</summary>
    public bool UseGpuCulling = true;

    /// <summary>
    /// Zero shares a full mesh vertex buffer. Positive limits stream selected clusters
    /// into per-instance GPU pages via CPU selection. Space for all roots is guaranteed.
    /// </summary>
    public int ResidentClusterLimit;
    private VirtualGeometryPageCache? _pages;
    private VirtualGeometrySelector.History? _history;
    private int _appliedLimit;
    private long _geometryBudget = 64L << 20;
    private WorldPageCache? _detail;
    internal WorldRenderGovernor? ViewBudget { get; private set; }
    private long _selectionFrame = -1;

    // ── Runtime state (all cached across frames; steady path is allocation-free) ──
    private Guid _meshGuid;
    private AssetRef<VirtualGeometryData> _dataRef;
    private VirtualGeometryData? _data;
    private VirtualGeometryData? _runtimeData;
    private VirtualGeometryGpuResources? _resources;
    private GraphicsBuffer? _scratchIndex;
    private GraphicsVertexArray? _scratchVao;
    private uint[] _staging = Array.Empty<uint>();
    private readonly List<int> _visibleClusters = new(256);
    private VgSubMeshRange[] _ranges = Array.Empty<VgSubMeshRange>();
    private VirtualGeometryRenderable[]? _renderables;
    private PropertyState[]? _propCache;
    private bool _acquired;
    private XTask<VirtualGeometryGpuResources>? _acquireTask;

    // ── GPU culling state (per renderer: output indices double as the draw VAO's index buffer) ──
    private GraphicsBuffer? _gpuOutIndices;
    private GraphicsBuffer? _gpuCounters;
    private GraphicsBuffer? _gpuArgs;
    private GraphicsBuffer? _gpuParams;
    private GraphicsVertexArray? _gpuVao;
    private bool _gpuCullReady;

    // Selection fingerprint: reselect only when the view, error threshold, or pose changed.
    private Float3 _selCamPos;
    private Float3 _selCamFwd;
    private Float3 _selCamRight;
    private uint _selPixelHeight;
    private float _selProj11;
    private float _selProj00;
    private float _selProj33;
    private float _selThreshold;
    private ulong _selTransformVersion = ulong.MaxValue;
    private bool _hasSelection;

    /// <summary>Resolved feature data (null until the sub-asset loads).</summary>
    public VirtualGeometryData? Data => _data;

    /// <summary>
    /// Bake a runtime triangle mesh once at load time. For repeated instances, share
    /// the resulting Data using SetRuntimeData instead of simplifying each instance.
    /// This binding is transient, and survives disabling and re-enabling the component.
    /// </summary>
    public void SetRuntimeMesh(Mesh mesh, int maxLodLevels = 8)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        var options = VirtualGeometryBakeOptions.Default;
        options.MaxLodLevels = Math.Clamp(maxLodLevels, 1, 16);
        SetRuntimeData(VirtualGeometryBaker.Generate(mesh, options));
    }

    /// <summary>Bind immutable, shared runtime data, or pass null to restore the imported mesh.</summary>
    public void SetRuntimeData(VirtualGeometryData? data)
    {
        if (data != null && !data.HasRenderableHierarchy)
            throw new ArgumentException("A baked triangle hierarchy is required.", nameof(data));
        if (ReferenceEquals(data, _runtimeData)) return;
        ReleaseGpuResources();
        _runtimeData = _data = data;
        Scene?.BumpStructureVersion();
    }

    /// <summary>Clusters selected by the most recent selection (debug/stats).</summary>
    public int LastVisibleClusters { get; private set; }

    /// <summary>Triangles selected by the most recent selection (debug/stats).</summary>
    public int LastVisibleTriangles { get; private set; }

    public override void OnDisable()
    {
        ViewBudget = null;
        _detail = null;
        ReleaseGpuResources();
        base.OnDisable();
    }

    public override void OnDispose()
    {
        ReleaseGpuResources();
        _runtimeData = null;
        _renderables = null;
        _propCache = null;
        base.OnDispose();
    }

    internal static Guid DeriveVirtualGeometryGuid(Guid meshGuid, string meshName)
        => DeriveSubAssetGuid(meshGuid, $"{meshName}_virtualGeometry");

    // Mirrors the editor's AssetEntry.DeriveSubAssetGuid so players resolve the feature
    // sub-asset from the mesh reference without editor assemblies.
    internal static Guid DeriveSubAssetGuid(Guid parentGuid, string subAssetName)
    {
        byte[] parentBytes = parentGuid.ToByteArray();
        byte[] nameBytes = System.Text.Encoding.UTF8.GetBytes(subAssetName);
        byte[] combined = new byte[parentBytes.Length + nameBytes.Length];
        parentBytes.CopyTo(combined, 0);
        nameBytes.CopyTo(combined, parentBytes.Length);
        byte[] hash = PortableSha256.HashData(combined);
        return new Guid(hash.AsSpan(0, 16));
    }

    internal bool ResolveData()
    {
        if (_runtimeData != null)
        {
            if (!_runtimeData.HasRenderableHierarchy)
            {
                ReleaseGpuResources();
                _runtimeData = null;
                return false;
            }
            _data = _runtimeData;
            return true;
        }
        if (!Geometry.IsExplicitNull)
        {
            // A model's mesh and geometry are siblings. Avoid loading the source mesh,
            // especially when several instances share one large baked hierarchy.
            var baked = Geometry.Res;
            if (!ReferenceEquals(_data, baked))
            {
                ReleaseGpuResources();
                _data = baked;
                _meshGuid = Guid.Empty;
            }
            return _data is { HasRenderableHierarchy: true };
        }

        var mesh = Mesh.Res;
        if (mesh == null || Mesh.AssetID == Guid.Empty) return false;

        Guid meshGuid = Mesh.AssetID;
        if (meshGuid != _meshGuid)
        {
            ReleaseGpuResources();
            _meshGuid = meshGuid;
            _dataRef = new AssetRef<VirtualGeometryData>(DeriveVirtualGeometryGuid(meshGuid, mesh.Name ?? "Mesh"));
            _data = null;
        }

        // Legacy mesh references can keep the same GUID across a reimport.
        // Drop stale GPU bindings as soon as the old feature is retired.
        if (_data is { IsDisposed: true }) ReleaseGpuResources();
        _data ??= _dataRef.Res;
        return _data is { HasRenderableHierarchy: true };
    }

    internal bool EnsureGpuResources()
    {
        int limit = _data?.Stream is { } stream
            ? stream.SlotLimit(_geometryBudget, _data.Hierarchy.Roots.Length, ResidentClusterLimit)
            : ResidentClusterLimit;
        bool useGpu = limit <= 0 && UseGpuCulling && VirtualGeometryGpuCulling.IsSupported;
        if (((_acquired || _acquireTask.HasValue) && _appliedLimit != limit)
            || (_acquired && _gpuCullReady != useGpu))
        {
            var data = _data;
            ReleaseGpuResources();
            _data = data;
        }
        if (_data == null || !_acquired)
        {
            if (_data == null) return false;

            // Browser builds may run without worker threads. Procedural meshes are already
            // CPU-resident and sharing a synchronous upload avoids a missing first frame.
            _appliedLimit = limit;
            if (_appliedLimit > 0)
            {
                _resources = VirtualGeometrySystem.DescribeResources(_data);
                _pages = new VirtualGeometryPageCache(_data, _appliedLimit, _resources.Layout.Size);
                _resources.VertexCount = _pages.VertexCapacity;
                _resources.VertexBuffer = Graphics.CreateBuffer(BufferType.VertexBuffer,
                    new byte[checked((int)_resources.SizeBytes)], dynamic: true);
                VirtualGeometrySystem.TrackPageBytes(_resources.SizeBytes);
            }
            else if (OperatingSystem.IsBrowser() || _runtimeData != null)
            {
                _resources = VirtualGeometrySystem.Acquire(_data);
            }
            else
            {
                XTask<VirtualGeometryGpuResources> task = _acquireTask ??= VirtualGeometrySystem.AcquireAsync(_data);
                if (!task.IsCompleted)
                    return false;
                _acquireTask = null;
                _resources = task.GetAwaiter().GetResult();
            }
            _acquired = true;
            _hasSelection = false;
            // Newly resident geometry must enter the GI ray scene even if no transforms moved.
            Scene?.BumpStructureVersion();

            // CPU staging and GPU indirect output are mutually exclusive. Allocating
            // both tripled the per-instance index memory for the full hierarchy.
            if (!useGpu)
            {
                if (_pages == null) _history = new VirtualGeometrySelector.History(_data.Clusters.Length);
                int indexCapacity = _pages?.IndexCapacity ?? _data.Indices.Length;
                _staging = new uint[indexCapacity];
                _ranges = new VgSubMeshRange[Math.Max(1, _data.SubMeshCount)];
                _scratchIndex = Graphics.CreateBuffer(BufferType.ElementsBuffer,
                    new byte[checked(indexCapacity * sizeof(uint))], dynamic: true);
                _scratchVao = Graphics.CreateVertexArray(_resources.Layout, _resources.VertexBuffer, _scratchIndex);
            }
            else
            {
                VirtualGeometryGpuCulling.EnsureDataBuffers(_data, _resources);
                if (_gpuOutIndices == null)
                {
                    VirtualGeometryGpuCulling.CreateRendererBuffers(_data, Math.Max(1, _data.SubMeshCount),
                        out _gpuOutIndices, out _gpuCounters, out _gpuArgs);
                    _gpuParams = Graphics.CreateBuffer(BufferType.StructuredBuffer,
                        new byte[System.Runtime.InteropServices.Marshal.SizeOf<VirtualGeometryGpuCulling.VgParamsGpu>()], dynamic: true);
                    _gpuVao = Graphics.CreateVertexArray(_resources.Layout, _resources.VertexBuffer, _gpuOutIndices);
                    _gpuCullReady = true;
                }
            }
        }
        return _resources != null;
    }

    internal void ReleaseGpuResources()
    {
        if (_acquired && _pages != null)
        {
            VirtualGeometrySystem.TrackPageBytes(-_resources!.SizeBytes);
            Graphics.DeferDispose(_resources.VertexBuffer);
        }
        else if ((_acquired || _acquireTask.HasValue) && _data != null)
            VirtualGeometrySystem.Release(_data);
        _pages = null;
        _history = null;
        _acquireTask = null;
        _acquired = false;
        _resources = null;
        _data = null;
        _staging = [];
        _ranges = [];
        LastVisibleClusters = LastVisibleTriangles = 0;
        _hasSelection = false;
        if (_scratchIndex != null)
        {
            Graphics.DeferDispose(_scratchIndex);
            Graphics.DeferDispose(_scratchVao!);
            _scratchIndex = null;
            _scratchVao = null;
        }
        if (_gpuOutIndices != null)
        {
            Graphics.DeferDispose(_gpuOutIndices);
            Graphics.DeferDispose(_gpuCounters!);
            Graphics.DeferDispose(_gpuArgs!);
            Graphics.DeferDispose(_gpuParams!);
            Graphics.DeferDispose(_gpuVao!);
            _gpuOutIndices = null;
            _gpuCounters = null;
            _gpuArgs = null;
            _gpuParams = null;
            _gpuVao = null;
            _gpuCullReady = false;
        }
    }

    /// <summary>True when this renderer draws through the compute cull this frame.</summary>
    internal bool GpuCullingActive => _gpuCullReady;
    internal bool HasCpuSelection => _hasSelection && !_gpuCullReady;

    internal GraphicsBuffer? GpuOutIndices => _gpuOutIndices;
    internal GraphicsBuffer? GpuCounters => _gpuCounters;
    internal GraphicsBuffer? GpuArgs => _gpuArgs;
    internal GraphicsBuffer? GpuParams => _gpuParams;
    internal GraphicsVertexArray? GpuVao => _gpuVao;

    public override void OnRenderCollect(Camera camera, List<IRenderable> renderables, List<IRenderableLight> lights)
    {
        if (!ResolveData()) return;
        var budget = ViewBudget = camera.WorldBudget;
        _geometryBudget = budget.Current.GeometryBytes / 4;
        var pages = _data!.Stream == null ? null : budget.Pages;
        if (!ReferenceEquals(_detail, pages))
        {
            _detail = pages;
            _hasSelection = false;
        }
        if (!EnsureGpuResources()) return;
        if (Materials.Count == 0) return;

        VirtualGeometryData data = _data!;
        int subCount = Math.Max(1, data.SubMeshCount);

        if (_renderables == null || _renderables.Length != subCount || _propCache == null || _propCache.Length != subCount)
        {
            _renderables = new VirtualGeometryRenderable[subCount];
            _propCache = new PropertyState[subCount];
            for (int i = 0; i < subCount; i++)
            {
                _renderables[i] = new VirtualGeometryRenderable(this, i);
                _propCache[i] = new PropertyState();
            }
        }

        for (int s = 0; s < subCount; s++)
        {
            Material? mat = s < Materials.Count ? Materials[s].Res : (Materials.Count > 0 ? Materials[^1].Res : null);
            if (mat == null) continue;

            PropertyState props = _propCache[s];
            props.Clear();
            props.SetInt("_ObjectID", InstanceID);

            _renderables[s].Update(mat, Transform.LocalToWorldMatrix, GameObject.LayerIndex,
                GameObject.IsStatic, Transform.WorldVersion, RenderingLayers.Mask);
            renderables.Add(_renderables[s]);
        }
    }

    /// <summary>
    /// Run (or reuse) cluster selection for the given view and threshold; called lazily by
    /// the pipeline's virtual-geometry draw branch at encode time so every pass (color,
    /// gbuffer, shadow cascades) selects against its actual view.
    /// </summary>
    internal void EnsureSelection(in ViewerData viewer, float threshold)
    {
        if (_data == null) return;

        ulong transformVersion = Transform.WorldVersion;
        if (_hasSelection
            && (_detail == null || _selectionFrame == _detail.Frame)
            && _selTransformVersion == transformVersion
            && _selThreshold == threshold
            && _selPixelHeight == viewer.PixelHeight
            && _selProj11 == viewer.ProjectionMatrix[1, 1]
            && _selProj00 == viewer.ProjectionMatrix[0, 0]
            && _selProj33 == viewer.ProjectionMatrix[3, 3]
            && Float3.LengthSquared(_selCamRight - viewer.Right) < 1e-8f
            && Float3.LengthSquared(_selCamPos - viewer.Position) < 1e-8f
            && Float3.LengthSquared(_selCamFwd - viewer.Forward) < 1e-8f)
            return;

        Float4x4 world = Transform.LocalToWorldMatrix;
        float maxScale = Math.Max(
            Math.Max(Float3.Length(new Float3(world[0, 0], world[1, 0], world[2, 0])),
                     Float3.Length(new Float3(world[0, 1], world[1, 1], world[2, 1]))),
            Float3.Length(new Float3(world[0, 2], world[1, 2], world[2, 2])));

        int used;
        if (_pages != null)
            used = _pages.Select(_data, world, maxScale, viewer, threshold, _staging, _visibleClusters, _ranges, _detail);
        else
        {
            VirtualGeometrySelector.SelectVisible(_data, world, maxScale, viewer, threshold,
                _visibleClusters, history: _history);
            used = VirtualGeometrySelector.Pack(_data, _staging, _visibleClusters, _ranges, Math.Max(1, _data.SubMeshCount));
        }

        int visibleTris = used / 3;
        LastVisibleClusters = _visibleClusters.Count;
        LastVisibleTriangles = visibleTris;
        RenderStats.RecordVirtualGeometry(LastVisibleClusters, visibleTris);

        _selCamPos = viewer.Position;
        _selCamFwd = viewer.Forward;
        _selCamRight = viewer.Right;
        _selPixelHeight = viewer.PixelHeight;
        _selProj11 = viewer.ProjectionMatrix[1, 1];
        _selProj00 = viewer.ProjectionMatrix[0, 0];
        _selProj33 = viewer.ProjectionMatrix[3, 3];
        _selThreshold = threshold;
        _selTransformVersion = transformVersion;
        _hasSelection = true;
        _selectionUsedIndices = used;
        _selectionFrame = _detail?.Frame ?? -1;
    }

    internal int _selectionUsedIndices;
    internal void UploadVisiblePages(CommandBuffer cmd) => _pages?.Upload(cmd, _data!, _resources!, _detail);

    internal GraphicsVertexArray? ScratchVao => _scratchVao;
    internal GraphicsBuffer? ScratchIndex => _scratchIndex;
    internal VirtualGeometryGpuResources? Resources => _resources;
    internal uint[] Staging => _staging;
    internal VgSubMeshRange[] Ranges => _ranges;
    internal PropertyState GetProperties(int subMesh) => _propCache![subMesh];
    internal bool IndexFormat32 => true; // scratch indices are always uint32

    /// <summary>Threshold for this pass: shadow passes relax by <see cref="ShadowPixelErrorScale"/>.</summary>
    internal float ThresholdFor(string? tagValue)
    {
        float pixels = ResolvePixelError(PixelError, ViewBudget);
        return tagValue == "ShadowCaster" ? pixels * ShadowPixelErrorScale : pixels;
    }

    // GeometryPixelError already incorporates handheld pressure. Apply the
    // relative scale only to legacy authored values, never twice to auto.
    internal static float ResolvePixelError(float pixels, WorldRenderGovernor? budget)
        => pixels > 0 && float.IsFinite(pixels)
            ? pixels * (budget?.Current.PixelErrorScale ?? 1f)
            : budget?.Current.GeometryPixelError ?? WorldRenderBudget.DesktopGeometryPixelError;
}
