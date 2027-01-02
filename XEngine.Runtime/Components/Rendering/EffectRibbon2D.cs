// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Source of the two edges of an XY effect strip.</summary>
public enum RibbonMode2D
{
    /// <summary>Age a history of positions, newest first.</summary>
    Trail,
    /// <summary>Record both ends of a moving blade.</summary>
    Slash,
    /// <summary>Join authored local-space points.</summary>
    Path,
    /// <summary>Displace interior samples between two fixed endpoints.</summary>
    Lightning
}

/// <summary>World-space XY ribbon, independent of camera orientation. Samples after bone IK.</summary>
[ExecuteAlways, ExecutionOrder(310), AddComponentMenu("2D/Effects/Effect Ribbon 2D")]
public sealed class EffectRibbon2D : MonoBehaviour
{
    /// <summary>Switching modes discards the previous history.</summary>
    public RibbonMode2D Mode;
    /// <summary>Optional position source for trails, blade base or bolt start.</summary>
    public GameObject? StartSocket;
    /// <summary>Optional blade tip or bolt target. Defaults to this object.</summary>
    public GameObject? EndSocket;
    /// <summary>Local offset on the start socket.</summary>
    public Float2 StartOffset;
    /// <summary>Local offset on the end socket.</summary>
    public Float2 EndOffset = new(1, 0);
    /// <summary>Path vertices relative to this object.</summary>
    public Float2[] Points = [];
    /// <summary>Stop sampling while keeping the existing trail until expiry.</summary>
    public bool Emitting = true;
    /// <summary>History lifetime in seconds.</summary>
    public float Lifetime = .25f;
    /// <summary>Minimum world distance between history samples.</summary>
    public float Spacing = .02f;
    /// <summary>Maximum history length, or sample count for lightning.</summary>
    public int Samples = 32;
    /// <summary>Maximum lateral bolt displacement in world units.</summary>
    public float Jitter = .12f;
    /// <summary>Lightning reshuffles per second. Zero freezes the shape.</summary>
    public float Frequency = 16;
    /// <summary>Deterministic lightning seed.</summary>
    public uint Seed = 1;
    /// <summary>Full width at each end. Slash uses the two sockets instead.</summary>
    public Float2 Width = new(.12f, .02f);
    /// <summary>Tint at the head or start.</summary>
    public Color StartColor = Color.White;
    /// <summary>Tint at the tail or end.</summary>
    public Color EndColor = new(.1f, .7f, 1, .3f);
    /// <summary>Optional sprite-compatible material. Defaults to unlit white.</summary>
    public AssetRef<Material> Material;
    /// <summary>Sprite sorting layer ID.</summary>
    public int SortingLayer;
    /// <summary>Order within the sprite layer.</summary>
    public int SortingOrder;
    /// <summary>Stencil interaction with SpriteMask.</summary>
    public SpriteMaskInteraction MaskInteraction;
    /// <summary>Number of current cross sections.</summary>
    public int PointCount => _count;

    /// <summary>Optional action clock shared by animation and particles.</summary>
    public ActionClock2D? Clock;
    /// <summary>Independent multiplier for lifetime, sampling and lightning.</summary>
    public float SimulationSpeed = 1;
    /// <summary>World-space target spacing for interpolated samples. Zero preserves frame sampling.</summary>
    public float MaxSegmentLength;
    /// <summary>Reset history across larger jumps. Zero disables this threshold.</summary>
    public float TeleportDistance;
    [NonSerialized] internal bool PreviewControlled;
    private GameObject? _previousStart, _previousEnd;
    private bool _held;

    private struct Sample { public Float3 A, B; public float Age; }
    private Sample[] _samples = [];
    private Float3[] _vertices = [];
    private Float2[] _uv = [];
    private Color[] _colors = [];
    private uint[] _indices = [];
    private readonly PropertyState _properties = new();
    private Mesh? _mesh;
    private MeshRenderable? _proxy;
    private int _count, _head;
    private float _phase;
    private uint _tick;
    private RibbonMode2D _mode;
    private bool _dirty;
    private Color _lastStart, _lastEnd;
    private Float2 _lastWidth;

    /// <summary>Reset history and lightning phase.</summary>
    public void Clear()
    {
        _head = _count = 0;
        _phase = 0;
        _tick = 0;
        _dirty = true;
    }

    public override void OnDisable()
    {
        Clear();
        _mesh?.Dispose();
        _mesh = null;
        _proxy = null;
    }

    public override void OnDispose()
    {
        OnDisable();
        base.OnDispose();
    }
    public override void LateUpdate()
    {
        if (!PreviewControlled) Step(Time.DeltaTime);
    }

    private void Reserve(int capacity)
    {
        if (_samples.Length >= capacity) return;
        var next = new Sample[Math.Max(capacity, _samples.Length * 2)];
        for (int i = 0; i < _count; ++i) next[i] = At(i);
        _head = 0;
        _samples = next;
    }

    private ref Sample At(int i) => ref _samples[(_head + i) % _samples.Length];
    private Float3 Socket(GameObject? obj, Float2 offset) =>
        (obj is { IsDisposed: false } ? obj.Transform : Transform).TransformPoint(new Float3(offset.X, offset.Y, 0));

    /// <summary>Sample sockets or path and advance the lifetime clock. Zero resamples without aging.</summary>
    [HotPath]
    public void Step(float seconds)
    {
        if (!float.IsFinite(seconds) || seconds < 0) return;
        float rate = SimulationSpeed * ActionClock2D.Rate(Clock);
        if (!(rate > 0) || !float.IsFinite(rate)) { _held = true; return; }
        seconds *= rate;
        if (!float.IsFinite(seconds)) return;
        if (Mode != _mode || !ReferenceEquals(StartSocket, _previousStart) || !ReferenceEquals(EndSocket, _previousEnd))
        {
            Clear();
            _mode = Mode;
            _previousStart = StartSocket;
            _previousEnd = EndSocket;
        }
        int limit = Math.Clamp(Mode == RibbonMode2D.Path ? Points.Length : Samples, 2, 4096);
        Reserve(limit);
        if (Mode is RibbonMode2D.Path or RibbonMode2D.Lightning)
        {
            int n = Mode == RibbonMode2D.Path ? Math.Min(Points.Length, limit) : limit;
            if (!Emitting) n = 0;
            _dirty |= n != _count;
            _count = n;
            Float3 a = Socket(StartSocket, StartOffset), b = Socket(EndSocket, EndOffset);
            Float3 side = Perpendicular(b - a);
            _phase += seconds * MathF.Max(0, Frequency);
            _tick += (uint)_phase;
            _phase -= MathF.Floor(_phase);
            for (int i = 0; i < n; i++)
            {
                Float3 point;
                if (Mode == RibbonMode2D.Path) point = Socket(null, Points[i]);
                else if (i == 0 || i == n - 1) point = i == 0 ? a : b;
                else
                {
                    uint h = unchecked(Seed + _tick * 0x9e3779b9u + (uint)i * 0x85ebca6bu);
                    h = unchecked((h ^ (h >> 16)) * 0x7feb352du);
                    float noise = ((h ^ (h >> 15)) & 65535) / 32767.5f - 1;
                    point = a + (b - a) * (i / (float)(n - 1)) + side * (noise * Jitter);
                }
                _dirty |= At(i).A != point;
                At(i).A = point;
            }
            return;
        }

        if (_count > limit) { _count = limit; _dirty = true; }
        for (int i = 0; i < _count; ++i)
        {
            At(i).Age += seconds;
            _dirty |= seconds > 0;
            if (At(i).Age >= MathF.Max(.001f, Lifetime)) { _count = i; _dirty = true; break; }
        }
        if (!Emitting) return;
        Float3 start = Socket(StartSocket, StartOffset);
        Float3 end = Mode == RibbonMode2D.Slash ? Socket(EndSocket, EndOffset) : start;
        if (_count > 0)
        {
            Sample head = At(0);
            float distance = MathF.Sqrt(MathF.Max(Float3.DistanceSquared(start, head.A), Float3.DistanceSquared(end, head.B)));
            bool discontinuity = (_held && distance > Spacing) || (TeleportDistance > 0 && distance > TeleportDistance);
            _held = false;
            if (discontinuity) Clear();
            else
            {
                if (distance < MathF.Max(1e-5f, Spacing)) return;
                if (MaxSegmentLength > 0)
                {
                    int steps = (int)Math.Clamp(MathF.Ceiling(distance / MaxSegmentLength), 1, Math.Min(32, limit));
                    Sample prior = _count > 1 ? At(1) : head;
                    Float3 u = head.B - head.A, v = end - start;
                    float angle = MathF.Atan2(u.X * v.Y - u.Y * v.X, u.X * v.X + u.Y * v.Y);
                    for (int j = 1; j < steps; j++)
                    {
                        float t = j / (float)steps;
                        Float3 a = Smooth(prior.A, head.A, start, t);
                        Float3 b = a;
                        if (Mode == RibbonMode2D.Slash)
                        {
                            // Rotate the whole blade about the hilt, retaining the blade length.
                            float c = MathF.Cos(angle * t), d = MathF.Sin(angle * t);
                            float len = MathF.Sqrt(u.X * u.X + u.Y * u.Y);
                            float scale = len > 1e-6f ? Maths.Lerp(len, MathF.Sqrt(v.X * v.X + v.Y * v.Y), t) / len : 0;
                            b = scale == 0 ? Smooth(prior.B, head.B, end, t) :
                                a + new Float3((u.X*c - u.Y*d)*scale, (u.Y*c + u.X*d)*scale, Maths.Lerp(u.Z, v.Z, t));
                        }
                        Push(a, b, head.Age * (1 - t), limit);
                    }
                }
            }
        }
        _held = false;
        Push(start, end, 0, limit);
    }

    // Cubic Hermite with a centered incoming tangent and a one-sided outgoing tangent.
    private static Float3 Smooth(Float3 p, Float3 a, Float3 b, float t) =>
        a + (b - a) * t + ((b - p) * .5f - (b - a)) * (t * (1 - t) * (1 - t));

    private void Push(Float3 start, Float3 end, float age, int limit)
    {
        _head = (_head + _samples.Length - 1) % _samples.Length;
        At(0) = new Sample { A = start, B = end, Age = age };
        _count = Math.Min(_count + 1, limit);
        _dirty = true;
    }

    private static Float3 Perpendicular(Float3 d)
    {
        float length = MathF.Sqrt(d.X * d.X + d.Y * d.Y);
        return length > 1e-6f ? new Float3(-d.Y / length, d.X / length, 0) : Float3.UnitY;
    }

    internal ReadOnlySpan<Float3> BuildStrip()
    {
        if (_count < 2) return [];
        if (_vertices.Length < _count * 2)
        {
            int capacity = Math.Max(_count, _vertices.Length);
            _vertices = new Float3[2 * capacity];
            _uv = new Float2[2 * capacity];
            _colors = new Color[2 * capacity];
            _indices = new uint[6 * (capacity - 1)];
            for (uint i = 0; i < capacity - 1; i++)
            {
                uint v = i * 2, j = i * 6;
                _indices[j] = v; _indices[j + 1] = v + 1; _indices[j + 2] = v + 2;
                _indices[j + 3] = v + 1; _indices[j + 4] = v + 3; _indices[j + 5] = v + 2;
            }
        }
        Float3 low = At(0).A, high = low;
        for (int i = 0; i < _count; ++i)
        {
            ref Sample s = ref At(i);
            float t = i / (float)(_count - 1);
            Float3 a = s.A, b = s.B;
            if (Mode != RibbonMode2D.Slash)
            {
                Float3 side = Perpendicular(At(Math.Min(i + 1, _count - 1)).A - At(Math.Max(i - 1, 0)).A);
                side *= .5f * MathF.Max(0, Maths.Lerp(Width.X, Width.Y, t));
                a = s.A - side;
                b = s.A + side;
            }
            int v = 2 * i;
            _vertices[v] = a; _vertices[v + 1] = b;
            _uv[v] = new(t, 0); _uv[v + 1] = new(t, 1);
            Color tint = Color.Lerp(StartColor, EndColor, t);
            if (Mode is RibbonMode2D.Trail or RibbonMode2D.Slash)
                tint.A *= 1 - Math.Clamp(s.Age / MathF.Max(.001f, Lifetime), 0, 1);
            _colors[v] = _colors[v + 1] = tint;
            low = Maths.Min(low, Maths.Min(a, b));
            high = Maths.Max(high, Maths.Max(a, b));
        }
        // Collapse spare capacity into degenerate triangles as the tail expires.
        _vertices.AsSpan(2 * _count).Fill(_vertices[2 * _count - 1]);
        _mesh ??= new Mesh { Name = "Effect Ribbon 2D" };
        _mesh.AssignDynamicStreams(_vertices, _uv, _colors, _indices, new AABB(low, high));
        _lastStart = StartColor;
        _lastEnd = EndColor;
        _lastWidth = Width;
        _dirty = false;
        return _vertices.AsSpan(0, 2 * _count);
    }

    public override void OnRenderCollect(Camera camera, List<IRenderable> renderables, List<IRenderableLight> lights)
    {
        if (_count < 2) return;
        var mat = Material.IsExplicitNull ? SpriteRenderer.DefaultSpriteMaterial : Material.Res;
        if (mat == null) return;
        if (_dirty || Width != _lastWidth || !StartColor.Equals(_lastStart) || !EndColor.Equals(_lastEnd))
            BuildStrip();
        _proxy ??= new MeshRenderable(_mesh!, mat, Float4x4.Identity, GameObject.LayerIndex, _properties);
        _proxy.SetOwner(GameObject);
        _proxy.Reset(_mesh!, mat, Float4x4.Identity, GameObject.LayerIndex, _properties, -1, false, 0,
            RenderingLayerMask.Everything.Mask, false, ShadowCastingMode.Off, false,
            SpriteSorting.ResolveSortKey(this, SortingLayer, SortingOrder), MaskInteraction);
        renderables.Add(_proxy);
        RenderStats.RecordRibbon2D(_count * 2);
    }
}
