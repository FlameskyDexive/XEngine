// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Runtime.Rendering;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>
/// Unity TrailRenderer port: a camera-facing ribbon dragged behind the GameObject.
/// Supports <see cref="Emitting"/> toggle, <see cref="StartColor"/> to <see cref="EndColor"/>
/// gradient, smooth per-frame age fading, and camera-facing re-alignment on camera orbit.
/// </summary>
[AddComponentMenu("Effects/Trail Renderer")]
public sealed class TrailRenderer : MonoBehaviour
{
    [SerializeField] private AssetRef<Material>? _material;
    [SerializeField] private float _time = 1f;
    [SerializeField] private float _startWidth = 0.1f;
    [SerializeField] private float _endWidth = 0f;
    [SerializeField] private float _minVertexDistance = 0.1f;
    [SerializeField] private int _maxPoints = 128;
    [SerializeField] private Color _startColor = Color.White;
    [SerializeField] private Color _endColor = new(1f, 1f, 1f, 0f);
    [SerializeField] private bool _emitting = true;

    private readonly List<TrailPoint> _points = new();
    private Mesh? _mesh;
    private bool _meshDirty = true;
    private Float3 _lastCameraPos;
    private bool _hasLastCameraPos;

    private struct TrailPoint
    {
        public Float3 Position;
        public float Age;
    }

    public AssetRef<Material>? Material
    {
        get => _material;
        set => _material = value;
    }

    /// <summary>Lifetime of a trail point in seconds (Unity trail time).</summary>
    public float Time
    {
        get => _time;
        set => _time = MathF.Max(0.01f, value);
    }

    public float StartWidth
    {
        get => _startWidth;
        set => _startWidth = value;
    }

    public float EndWidth
    {
        get => _endWidth;
        set => _endWidth = value;
    }

    public Color StartColor
    {
        get => _startColor;
        set { _startColor = value; _meshDirty = true; }
    }

    public Color EndColor
    {
        get => _endColor;
        set { _endColor = value; _meshDirty = true; }
    }

    /// <summary>When false, existing points continue aging and fading out without emitting new points.</summary>
    public bool Emitting
    {
        get => _emitting;
        set => _emitting = value;
    }

    /// <summary>Minimum transform movement before a new point is recorded.</summary>
    public float MinVertexDistance
    {
        get => _minVertexDistance;
        set => _minVertexDistance = value;
    }

    public int PointCount => _points.Count;

    public override void OnEnable()
    {
        _points.Clear();
        _meshDirty = true;
        _hasLastCameraPos = false;
    }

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

    public override void Update()
    {
        Step(XEngine.Runtime.Time.DeltaTime);
    }

    /// <summary>Advances point ages and records new vertices when <see cref="Emitting"/> is true.</summary>
    public void Step(float dt)
    {
        Float3 position = Transform.Position;

        // Age out old points; mark dirty so vertex alpha fades smoothly every frame.
        if (dt > 0f && _points.Count > 0)
        {
            for (int i = _points.Count - 1; i >= 0; i--)
            {
                TrailPoint point = _points[i];
                point.Age += dt;
                if (point.Age > _time)
                    _points.RemoveAt(i);
                else
                    _points[i] = point;
            }
            _meshDirty = true;
        }

        if (!_emitting)
            return;

        bool headMoved = _points.Count == 0
            || Float3.Length(position - _points[0].Position) >= _minVertexDistance;
        if (headMoved)
        {
            _points.Insert(0, new TrailPoint { Position = position, Age = 0f });
            if (_points.Count > _maxPoints)
                _points.RemoveAt(_points.Count - 1);
            _meshDirty = true;
        }
    }

    public int SortingLayer;
    public int SortingOrder;

    public string SortingLayerName
    {
        get => Rendering.SortingLayer.IDToName(SortingLayer);
        set => SortingLayer = Rendering.SortingLayer.NameToID(value);
    }

    public SpriteMaskInteraction MaskInteraction = SpriteMaskInteraction.None;

    [System.NonSerialized] private PropertyState? _propertyBlock;

    public void SetPropertyBlock(MaterialPropertyBlock? properties)
    {
        _propertyBlock = properties == null || properties.IsEmpty
            ? null
            : MaterialPropertyBlock.CloneDeep(properties.State);
    }

    public void GetPropertyBlock(MaterialPropertyBlock properties)
    {
        ArgumentNullException.ThrowIfNull(properties);
        properties.CopyFrom(_propertyBlock);
    }

    public bool HasPropertyBlock() => _propertyBlock != null && !_propertyBlock.IsEmpty;

    public void Clear()
    {
        _points.Clear();
        _meshDirty = true;
    }

    public override void OnRenderCollect(Camera camera, List<IRenderable> renderables, List<IRenderableLight>? lights = null)
    {
        Material? material = _material?.Res;
        if (_points.Count < 2 || material == null) return;

        Float3 camPos = camera.Transform.Position;
        if (!_hasLastCameraPos || Float3.LengthSquared(camPos - _lastCameraPos) > 1e-6f)
        {
            _lastCameraPos = camPos;
            _hasLastCameraPos = true;
            _meshDirty = true;
        }

        _mesh ??= CreateStripMesh();
        if (_meshDirty)
        {
            RebuildMesh(camera);
            _meshDirty = false;
        }
        if (_mesh.Vertices.Length == 0) return;

        RenderableSortKey sortKey = SpriteSorting.ResolveSortKey(this, SortingLayer, SortingOrder);
        var trailRenderable = new MeshRenderable(_mesh, material, Float4x4.Identity,
            GameObject?.LayerIndex ?? 0, _propertyBlock,
            sortKey: sortKey, maskInteraction: MaskInteraction);
        trailRenderable.SetOwner(GameObject);
        renderables.Add(trailRenderable);
    }

    private void RebuildMesh(Camera camera)
    {
        int segments = _points.Count - 1;
        var vertices = new Float3[(segments + 1) * 2];
        var colors = new Color[vertices.Length];
        var uvs = new Float2[vertices.Length];
        var indices = new uint[segments * 6];

        Float3 cameraPosition = camera.Transform.Position;
        Float3 cameraForward = camera.Transform.Forward;
        for (int i = 0; i <= segments; i++)
        {
            Float3 position = _points[i].Position;
            Float3 tangent = i == 0
                ? _points[1].Position - _points[0].Position
                : i == segments
                    ? _points[segments].Position - _points[segments - 1].Position
                    : _points[i + 1].Position - _points[i - 1].Position;
            Float3 toCamera = cameraPosition - position;
            Float3 crossVec = Float3.Cross(toCamera, tangent);
            Float3 right = Float3.LengthSquared(crossVec) > 1e-6f
                ? Float3.Normalize(crossVec)
                : Float3.LengthSquared(Float3.Cross(cameraForward, tangent)) > 1e-6f
                    ? Float3.Normalize(Float3.Cross(cameraForward, tangent))
                    : Float3.UnitX;

            float t = segments > 0 ? (float)i / segments : 0f;
            float width = Maths.Lerp(_startWidth, _endWidth, t) * 0.5f;
            float age01 = Maths.Clamp(_points[i].Age / _time, 0f, 1f);
            float alphaFade = 1f - age01;
            Color grad = new(
                Maths.Lerp(_startColor.R, _endColor.R, t),
                Maths.Lerp(_startColor.G, _endColor.G, t),
                Maths.Lerp(_startColor.B, _endColor.B, t),
                Maths.Lerp(_startColor.A, _endColor.A, t) * alphaFade);

            vertices[i * 2] = position - right * width;
            vertices[i * 2 + 1] = position + right * width;
            colors[i * 2] = grad;
            colors[i * 2 + 1] = grad;
            uvs[i * 2] = new Float2(t, 0f);
            uvs[i * 2 + 1] = new Float2(t, 1f);
        }

        for (int s = 0; s < segments; s++)
        {
            uint b = (uint)(s * 2);
            int o = s * 6;
            indices[o] = b; indices[o + 1] = (uint)(b + 1); indices[o + 2] = (uint)(b + 2);
            indices[o + 3] = (uint)(b + 1); indices[o + 4] = (uint)(b + 3); indices[o + 5] = (uint)(b + 2);
        }

        _mesh!.Vertices = vertices;
        _mesh.UV = uvs;
        _mesh.Colors = colors;
        _mesh.Indices = indices;
        _mesh.RecalculateBounds();
    }

    private static Mesh CreateStripMesh() => new() { Name = "TrailStrip" };
}
