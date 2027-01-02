// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Echo;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>Linear blend skinning in the owning sprite's local space. Each vertex has up to four influences.</summary>
[ExecuteAlways]
[RequireComponent(typeof(SpriteRenderer))]
[AddComponentMenu("2D/Sprite Skin")]
[ComponentIcon("\uf1b3")]
public sealed partial class SpriteSkin : MonoBehaviour
{
    public Bone2D[] Bones = [];
    [HideInInspector] public Float4x4[] BindPoses = [];
    [HideInInspector] public Float3[] Vertices = [];
    [HideInInspector] public Float4[] Weights = [];
    [HideInInspector] public UInt4[] BoneIndices = [];
    // Relative to the SpriteRect, never the source texture or atlas page.
    [HideInInspector] public Float2[] UV = [];
    [HideInInspector] public uint[] Triangles = [];
    [SerializeField, HideInInspector] private Float3[] _restPositions = [], _restScales = [];
    [SerializeField, HideInInspector] private Quaternion[] _restRotations = [];

    [NonSerialized] private SpriteRenderer? _renderer;
    [NonSerialized] private Float4x4[] _boneMatrices = [];
    [NonSerialized] private Float3[] _deformed = [];
    [NonSerialized] private bool _dirty = true, _flipX, _flipY;
    [NonSerialized] private Float3[]? _source;
    [NonSerialized] private Float4[]? _weights;
    [NonSerialized] private UInt4[]? _indices;
    [NonSerialized] private Float2[]? _uv;
    [NonSerialized] private uint[]? _triangles;
    [NonSerialized] private AABB _bounds;
    [NonSerialized] private uint _revision;
    [NonSerialized] private uint _poseVersion;

    public override void OnValidate() => MarkDirty();

    public override void OnEnable()
    {
        _renderer = GetComponent<SpriteRenderer>();
        if (_renderer != null) _renderer.Skin = this;
        MarkDirty();
    }

    public override void OnDisable()
    {
        if (_renderer is { IsDisposed: false } && ReferenceEquals(_renderer.Skin, this)) _renderer.Skin = null;
        _renderer = null;
    }

    public override void OnDispose() { OnDisable(); base.OnDispose(); }

    /// <summary>Call after editing an element of a mesh or weight array in place.</summary>
    public void MarkDirty() { _dirty = true; _revision++; }
    internal uint Revision => _revision;
    internal uint PoseVersion => _poseVersion;
    internal Float3[] Positions => _deformed;
    internal AABB LocalBounds => _bounds;

    public void CaptureBindPoses()
    {
        int count = Bones.Length;
        BindPoses = new Float4x4[count];
        _restPositions = new Float3[count];
        _restRotations = new Quaternion[count];
        _restScales = new Float3[count];
        Float4x4 root = Transform.LocalToWorldMatrix;
        for (int i = 0; i < count; i++)
        {
            if (Bones[i] is not { IsDisposed: false } bone) { BindPoses[i] = Float4x4.Identity; continue; }
            var t = bone.Transform;
            BindPoses[i] = t.WorldToLocalMatrix * root;
            _restPositions[i] = t.LocalPosition;
            _restRotations[i] = t.LocalRotation;
            _restScales[i] = t.LocalScale;
        }
        MarkDirty();
    }

    public bool RestoreBindPose()
    {
        if (_restPositions.Length != Bones.Length || _restRotations.Length != Bones.Length ||
            _restScales.Length != Bones.Length || !HasBones()) return false;
        for (int i = 0; i < Bones.Length; i++)
        {
            var t = Bones[i].Transform;
            t.LocalPosition = _restPositions[i];
            t.LocalRotation = _restRotations[i];
            t.LocalScale = _restScales[i];
        }
        return true;
    }

    private bool HasBones()
    {
        for (int i = 0; i < Bones.Length; i++)
            if (Bones[i] is not { IsDisposed: false }) return false;
        return Bones.Length > 0;
    }

    private bool UpdateMatrices()
    {
        bool changed = _boneMatrices.Length != Bones.Length;
        if (changed) _boneMatrices = new Float4x4[Bones.Length];
        var inverse = Transform.WorldToLocalMatrix;
        for (int i = 0; i < Bones.Length; i++)
        {
            var matrix = Bones[i] is { IsDisposed: false } bone
                ? inverse * bone.Transform.LocalToWorldMatrix * BindPoses[i] : Float4x4.Identity;
            if (!_boneMatrices[i].Equals(matrix)) changed = true;
            _boneMatrices[i] = matrix;
        }
        return changed;
    }

    public void Deform(Span<Float3> destination)
    {
        if (BindPoses.Length != Bones.Length) CaptureBindPoses();
        // This method and the renderer share the matrix scratch space. Do not lose a pose change.
        if (UpdateMatrices()) _dirty = true;
        BatchMath.SkinPositions(Vertices, Weights, BoneIndices, _boneMatrices, destination);
    }

    private bool ValidateMesh()
    {
        if (Triangles.Length < 3 || Triangles.Length % 3 != 0) return false;
        for (int i = 0; i < Triangles.Length; i++) if (Triangles[i] >= Vertices.Length) return false;
        for (int i = 0; i < Vertices.Length; i++)
        {
            var ids = BoneIndices[i];
            var w = Weights[i];
            if (ids.X >= Bones.Length || ids.Y >= Bones.Length || ids.Z >= Bones.Length || ids.W >= Bones.Length ||
                w.X < 0 || w.Y < 0 || w.Z < 0 || w.W < 0 || !(MathF.Abs(w.X + w.Y + w.Z + w.W - 1) < .001f)) return false;
        }
        return true;
    }

    internal bool Prepare(bool flipX, bool flipY)
    {
        int n = Vertices.Length;
        if (n < 3 || UV.Length != n || Weights.Length != n || BoneIndices.Length != n ||
            Bones.Length != BindPoses.Length || !HasBones()) return false;
        if (_source != Vertices || _weights != Weights || _indices != BoneIndices || _uv != UV || _triangles != Triangles)
        {
            _source = Vertices; _weights = Weights; _indices = BoneIndices; _uv = UV; _triangles = Triangles;
            MarkDirty();
        }
        if (_dirty && !ValidateMesh()) return false;
        if (!UpdateMatrices() && !_dirty && _flipX == flipX && _flipY == flipY) return true;
        if (_deformed.Length != n) _deformed = new Float3[n];
        BatchMath.SkinPositions(Vertices, Weights, BoneIndices, _boneMatrices, _deformed);
        Float3 min = new(float.MaxValue), max = new(float.MinValue);
        for (int i = 0; i < n; i++)
        {
            ref var p = ref _deformed[i];
            if (flipX) p.X = -p.X;
            if (flipY) p.Y = -p.Y;
            min = Maths.Min(min, p); max = Maths.Max(max, p);
        }
        _bounds = new(min, max);
        _flipX = flipX; _flipY = flipY;
        _dirty = false;
        _poseVersion++;
        return true;
    }
}
