// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>
/// Dual-socket melee weapon slash ribbon (ARPG blade trail): tracks a blade base (hilt) and tip
/// socket each frame and builds a Catmull-Rom subdivided world-space crescent ribbon with smooth
/// head-to-tail color/alpha fade, independent of camera billboard orientation.
/// </summary>
[AddComponentMenu("Effects/Weapon Trail Renderer")]
public sealed class WeaponTrailRenderer : MonoBehaviour
{
    public Transform? BaseSocket;
    public Transform? TipSocket;

    /// <summary>Fallback local offset for the blade base when <see cref="BaseSocket"/> is null.</summary>
    [SerializeField] public Float3 BaseLocalOffset = Float3.Zero;
    /// <summary>Fallback local offset for the blade tip when <see cref="TipSocket"/> is null.</summary>
    [SerializeField] public Float3 TipLocalOffset = new(0f, 1.5f, 0f);

    [SerializeField] public AssetRef<Material>? Material;
    [SerializeField] public float Duration = 0.22f;
    [SerializeField] public float MinSampleDistance = 0.03f;
    [SerializeField] public int MaxSamples = 64;
    /// <summary>Catmull-Rom interpolation subdivisions per recorded segment (1 = linear, 3-4 = silky ARPG arc).</summary>
    [SerializeField] public int Subdivisions = 3;
    [SerializeField] public Color StartColor = new(1f, 0.92f, 0.65f, 1f);
    [SerializeField] public Color EndColor = new(1f, 0.45f, 0.10f, 0f);
    [SerializeField] public bool Emitting = false;
    /// <summary>Playback speed multiplier (0 = HitStop freeze, 1 = normal, &lt;1 = slow-mo).</summary>
    [SerializeField] public float SimulationSpeed = 1.0f;

    public int SortingLayer;
    public int SortingOrder;

    private struct BladeSample
    {
        public Float3 BasePos;
        public Float3 TipPos;
        public float Age;
    }

    private readonly List<BladeSample> _samples = new(64);
    private Float3[] _vertices = Array.Empty<Float3>();
    private Float2[] _uvs = Array.Empty<Float2>();
    private Color[] _colors = Array.Empty<Color>();
    private uint[] _indices = Array.Empty<uint>();
    private Mesh? _mesh;
    private bool _meshDirty = true;

    public int SampleCount => _samples.Count;
    public int LastVertexCount { get; private set; }

    public void Clear()
    {
        _samples.Clear();
        _meshDirty = true;
        LastVertexCount = 0;
    }

    public override void OnEnable() => Clear();

    public override void OnRemovedFromScene()
    {
        _mesh?.Dispose();
        _mesh = null;
    }

    public override void OnDispose()
    {
        _mesh?.Dispose();
        _mesh = null;
        base.OnDispose();
    }

    public override void LateUpdate()
    {
        Step(Time.DeltaTime);
    }

    public void Step(float dt)
    {
        float speed = float.IsFinite(SimulationSpeed) ? MathF.Max(0f, SimulationSpeed) : 1f;
        if (speed <= 0f)
            return;
        float scaledDt = dt * speed;
        float life = MathF.Max(Duration, 0.01f);
        if (scaledDt > 0f && _samples.Count > 0)
        {
            for (int i = _samples.Count - 1; i >= 0; i--)
            {
                BladeSample s = _samples[i];
                s.Age += scaledDt;
                if (s.Age > life)
                    _samples.RemoveAt(i);
                else
                    _samples[i] = s;
            }
            _meshDirty = true;
        }

        if (!Emitting)
            return;

        GetBladeWorldEndpoints(out Float3 basePos, out Float3 tipPos);
        bool moved = _samples.Count == 0
            || Float3.Length(tipPos - _samples[0].TipPos) >= MinSampleDistance
            || Float3.Length(basePos - _samples[0].BasePos) >= MinSampleDistance;

        if (moved)
        {
            _samples.Insert(0, new BladeSample { BasePos = basePos, TipPos = tipPos, Age = 0f });
            int max = Math.Max(MaxSamples, 2);
            if (_samples.Count > max)
                _samples.RemoveAt(_samples.Count - 1);
            _meshDirty = true;
        }
    }

    private void GetBladeWorldEndpoints(out Float3 basePos, out Float3 tipPos)
    {
        if (BaseSocket != null && BaseSocket.GameObject != null)
            basePos = BaseSocket.Position;
        else
            basePos = Transform.Position + Transform.Rotation * BaseLocalOffset;

        if (TipSocket != null && TipSocket.GameObject != null)
            tipPos = TipSocket.Position;
        else
            tipPos = Transform.Position + Transform.Rotation * TipLocalOffset;
    }

    public override void OnRenderCollect(Camera camera, List<IRenderable> renderables, List<IRenderableLight>? lights = null)
    {
        Material? mat = Material?.Res;
        if (_samples.Count < 2 || mat == null) return;

        _mesh ??= new Mesh { Name = "WeaponTrailRibbon" };
        if (_meshDirty)
        {
            RebuildMesh();
            _meshDirty = false;
        }
        if (_mesh.Vertices.Length == 0) return;

        RenderableSortKey sortKey = SpriteSorting.ResolveSortKey(this, SortingLayer, SortingOrder);
        var renderable = new MeshRenderable(_mesh, mat, Float4x4.Identity,
            GameObject?.LayerIndex ?? 0, null, sortKey: sortKey);
        renderable.SetOwner(GameObject);
        renderables.Add(renderable);
    }

    public Mesh RebuildMeshForTest()
    {
        _mesh ??= new Mesh { Name = "WeaponTrailRibbon" };
        RebuildMesh();
        _meshDirty = false;
        return _mesh;
    }

    private void RebuildMesh()
    {
        int rawSegments = _samples.Count - 1;
        if (rawSegments <= 0)
        {
            LastVertexCount = 0;
            return;
        }

        int sub = Math.Clamp(Subdivisions, 1, 8);
        int totalColumns = rawSegments * sub + 1;
        int vertexCount = totalColumns * 2;
        int indexCount = (totalColumns - 1) * 6;
        bool countChanged = _vertices.Length != vertexCount || _indices.Length != indexCount;
        if (countChanged)
        {
            _vertices = new Float3[vertexCount];
            _uvs = new Float2[vertexCount];
            _colors = new Color[vertexCount];
            _indices = new uint[indexCount];
            for (int s = 0; s < totalColumns - 1; s++)
            {
                uint b = (uint)(s * 2);
                int o = s * 6;
                _indices[o] = b; _indices[o + 1] = b + 1; _indices[o + 2] = b + 2;
                _indices[o + 3] = b + 1; _indices[o + 4] = b + 3; _indices[o + 5] = b + 2;
            }
        }

        float life = MathF.Max(Duration, 0.01f);
        Float3 minBound = new(float.MaxValue);
        Float3 maxBound = new(float.MinValue);

        int col = 0;
        for (int seg = 0; seg < rawSegments; seg++)
        {
            int i0 = Math.Max(0, seg - 1);
            int i1 = seg;
            int i2 = seg + 1;
            int i3 = Math.Min(rawSegments, seg + 2);

            int steps = seg == rawSegments - 1 ? sub + 1 : sub;
            for (int k = 0; k < steps; k++)
            {
                float u = (float)k / sub;
                Float3 bPos = CatmullRom(_samples[i0].BasePos, _samples[i1].BasePos, _samples[i2].BasePos, _samples[i3].BasePos, u);
                Float3 tPos = CatmullRom(_samples[i0].TipPos, _samples[i1].TipPos, _samples[i2].TipPos, _samples[i3].TipPos, u);
                float age = Maths.Lerp(_samples[i1].Age, _samples[i2].Age, u);
                float tNorm = totalColumns > 1 ? (float)col / (totalColumns - 1) : 0f;
                float ageFade = 1f - Maths.Clamp(age / life, 0f, 1f);

                Color c = new(
                    Maths.Lerp(StartColor.R, EndColor.R, tNorm),
                    Maths.Lerp(StartColor.G, EndColor.G, tNorm),
                    Maths.Lerp(StartColor.B, EndColor.B, tNorm),
                    Maths.Lerp(StartColor.A, EndColor.A, tNorm) * ageFade);

                int vIdx = col * 2;
                _vertices[vIdx] = bPos;
                _vertices[vIdx + 1] = tPos;
                _uvs[vIdx] = new Float2(tNorm, 0f);
                _uvs[vIdx + 1] = new Float2(tNorm, 1f);
                _colors[vIdx] = c;
                _colors[vIdx + 1] = c;
                minBound = Maths.Min(minBound, Maths.Min(bPos, tPos));
                maxBound = Maths.Max(maxBound, Maths.Max(bPos, tPos));
                col++;
            }
        }

        _mesh!.AssignDynamicStreams(_vertices, _uvs, _colors, _indices, new AABB(minBound, maxBound));
        LastVertexCount = vertexCount;
    }

    private static Float3 CatmullRom(Float3 p0, Float3 p1, Float3 p2, Float3 p3, float t)
    {
        float t2 = t * t;
        float t3 = t2 * t;
        return 0.5f * (
            (2f * p1)
            + (-p0 + p2) * t
            + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2
            + (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
    }
}
