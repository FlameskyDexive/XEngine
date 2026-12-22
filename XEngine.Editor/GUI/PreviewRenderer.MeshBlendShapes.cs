using System;
using System.Collections.Generic;

using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.GUI;

public partial class PreviewRenderer
{
    private Mesh? _meshBlendShapeMesh, _meshBlendShapeEdges;
    private BlendShape[]? _meshBlendShapeArray;
    private BlendShape? _meshBlendShape;
    private BlendShapeFrame[]? _meshBlendShapeFrames;
    private uint _meshBlendShapeVersion;
    private int _meshBlendCachedIndex = -1;
    private int _meshBlendShapeIndex;
    private BlendShape[]? _meshBlendChoicesArray;
    private uint _meshBlendChoicesVersion;
    private int[] _meshBlendChoices = Array.Empty<int>();
    private string[] _meshBlendLabels = Array.Empty<string>();

    public bool IsMeshBlendShape => _meshDisplayMode == MeshPreviewDisplayMode.Blendshapes;
    public int MeshBlendShapeIndex => _meshBlendShapeIndex;
    public string MeshBlendShapeUnavailable { get; private set; } = "";
    public IReadOnlyList<int> MeshBlendShapeChoices { get { EnsureMeshBlendChoices(); return _meshBlendChoices; } }
    public string MeshBlendShapeLabel(int index)
    { EnsureMeshBlendChoices(); return index >= 0 && index < _meshBlendLabels.Length ? _meshBlendLabels[index] : ""; }

    private void EnsureMeshBlendChoices()
    {
        var source = _meshWireframeSource;
        if (source == null || source.IsDisposed) return;
        var shapes = source.BlendShapesForEngine;
        if (ReferenceEquals(shapes, _meshBlendChoicesArray) && _meshBlendChoicesVersion == source.Version) return;
        _meshBlendChoicesArray = shapes; _meshBlendChoicesVersion = source.Version;
        int count = shapes.Length <= MeshPreviewBlendShape.MaxShapes ? shapes.Length : 0;
        _meshBlendChoices = new int[count]; _meshBlendLabels = new string[count];
        for (int i = 0; i < count; i++)
        { _meshBlendChoices[i] = i; _meshBlendLabels[i] = $"{i}: {shapes[i]?.Name ?? ""}"; }
        _meshBlendShapeIndex = Math.Clamp(_meshBlendShapeIndex, 0, Math.Max(0, count - 1));
    }

    public bool TrySetMeshBlendShape(int index)
    {
        EnsureMeshBlendChoices();
        if (index < 0 || index >= _meshBlendChoices.Length) return false;
        if (_meshBlendShapeIndex == index) return true;
        _meshBlendShapeIndex = index;
        if (IsMeshBlendShape && !RefreshMeshBlendShape()) SetMeshDisplayMaterial(MeshPreviewDisplayMode.Shaded);
        return true;
    }

    /// <summary>Explicitly refresh after in-place edits to public shape/frame/delta arrays or names.</summary>
    public void RefreshMeshBlendShapes()
    {
        _meshBlendChoicesArray = null; _meshBlendCachedIndex = -1;
        EnsureMeshBlendChoices();
        if (IsMeshBlendShape && !RefreshMeshBlendShape()) SetMeshDisplayMaterial(MeshPreviewDisplayMode.Shaded);
    }

    private bool RefreshMeshBlendShape()
    {
        var source = _meshWireframeSource;
        if (source == null || source.IsDisposed || _subjectGo == null) return false;
        EnsureMeshBlendChoices();
        if (_meshBlendShapeIndex >= source.BlendShapeCount) return false;
        var shapes = source.BlendShapesForEngine;
        var shape = shapes[_meshBlendShapeIndex];
        if (_meshBlendCachedIndex == _meshBlendShapeIndex && _meshBlendShapeVersion == source.Version
            && ReferenceEquals(_meshBlendShapeArray, shapes) && ReferenceEquals(_meshBlendShape, shape)
            && ReferenceEquals(_meshBlendShapeFrames, shape?.Frames))
            return _meshBlendShapeMesh != null && MeshBlendShapeUnavailable.Length == 0;
        var mesh = MeshPreviewBlendShape.Bake(source, _meshBlendShapeIndex, out string reason);
        _meshBlendCachedIndex = _meshBlendShapeIndex; _meshBlendShapeVersion = source.Version;
        _meshBlendShapeArray = shapes; _meshBlendShape = shape; _meshBlendShapeFrames = shape?.Frames;
        MeshBlendShapeUnavailable = reason;
        if (mesh == null) return false;
        Mesh? edges;
        try { edges = MeshPreviewWireframe.BuildEdges(mesh, out _); }
        catch { mesh.Dispose(); throw; }
        var previousMesh = _meshBlendShapeMesh; var previousEdges = _meshBlendShapeEdges;
        _meshBlendShapeMesh = mesh; _meshBlendShapeEdges = edges;
        if (IsMeshBlendShape) ApplyMeshDisplayGeometry();
        previousMesh?.Dispose(); previousEdges?.Dispose();
        MarkPreviewDirty();
        return true;
    }

    private void ApplyMeshDisplayGeometry()
    {
        var renderer = _subjectGo?.GetComponent<MeshRenderer>();
        if (_meshWireframeSource == null)
        {
            if (renderer != null) renderer.Mesh = default;
            return;
        }
        if (renderer != null) renderer.Mesh = IsMeshBlendShape ? _meshBlendShapeMesh! : _meshWireframeSource;
        if (_meshWireframe != null)
        {
            _meshWireframe.Object.GetComponent<MeshRenderer>()!.Mesh = IsMeshBlendShape && _meshBlendShapeEdges != null
                ? _meshBlendShapeEdges : _meshWireframe.Mesh;
            _meshWireframe.Object.Enabled = !IsMeshUvLayout && _showMeshWireframe && CanShowMeshWireframe;
        }
        // Unity derives its preview distance and center from the displayed mesh bounds.
        // Preserve the user's direction, pan offset and relative zoom when a shape changes.
        var bounds = SanitizeFrameBounds(ActiveMeshFrameBounds());
        if (!_frameBounds.Equals(bounds))
        {
            float aspect = (float)Width / Math.Max(1, Height);
            float previousFit = CalculateFrameDistance(_frameBounds, _orbitYaw, _orbitPitch, _camera.FieldOfView, aspect);
            float nextFit = CalculateFrameDistance(bounds, _orbitYaw, _orbitPitch, _camera.FieldOfView, aspect);
            var pan = _orbitTarget - _frameBounds.Center;
            _frameBounds = bounds;
            _orbitTarget = bounds.Center + pan;
            _orbitDistance *= nextFit / previousFit;
            UpdateCameraPosition();
        }
    }

    private AABB ActiveMeshFrameBounds()
    {
        var mesh = IsMeshBlendShape ? _meshBlendShapeMesh : _meshWireframeSource;
        return mesh != null && !mesh.IsDisposed && _subjectGo != null
            ? mesh.bounds.TransformBy(_subjectGo.Transform.LocalToWorldMatrix) : _frameBounds;
    }

    private void ClearMeshBlendShapes()
    {
        _meshBlendShapeMesh?.Dispose(); _meshBlendShapeEdges?.Dispose();
        _meshBlendShapeMesh = null; _meshBlendShapeEdges = null;
        _meshBlendShapeArray = null; _meshBlendShape = null; _meshBlendShapeFrames = null;
        _meshBlendShapeVersion = 0; _meshBlendCachedIndex = -1; _meshBlendShapeIndex = 0;
        _meshBlendChoicesArray = null; _meshBlendChoicesVersion = 0;
        _meshBlendChoices = Array.Empty<int>(); _meshBlendLabels = Array.Empty<string>();
        MeshBlendShapeUnavailable = "";
    }
}
