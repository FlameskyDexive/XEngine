using System;

using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.GUI;

public partial class PreviewRenderer
{
    private MeshPreviewUvLayout? _meshUvLayout;
    private uint _meshUvLayoutVersion;
    private int _meshUvLayoutChannel = -1;
    private Float2 _meshUvLayoutCenter = new(.5f, .5f);
    private float _meshUvLayoutHalfSpan = 1f;
    public Float2 MeshUvLayoutCenter => _meshUvLayoutCenter;
    public float MeshUvLayoutHalfSpan => _meshUvLayoutHalfSpan;
    public bool IsMeshUvLayout => _meshDisplayMode == MeshPreviewDisplayMode.UVLayout;
    public string MeshUvLayoutUnavailable { get; private set; } = "";

    private bool RefreshMeshUvLayout()
    {
        var source = _meshWireframeSource;
        if (source == null || source.IsDisposed || _meshWireframe == null || _subjectGo == null) return false;
        if (_meshUvLayoutChannel == _meshUvChannel && _meshUvLayoutVersion == source.Version)
            return _meshUvLayout != null && MeshUvLayoutUnavailable.Length == 0;
        var mesh = MeshPreviewUvLayout.BuildMesh(source, _meshWireframe.Mesh, _meshUvChannel, out string reason);
        _meshUvLayoutVersion = source.Version;
        _meshUvLayoutChannel = _meshUvChannel;
        MeshUvLayoutUnavailable = reason;
        if (mesh == null) return false;
        if (_meshUvLayout == null)
        {
            try { _meshUvLayout = new MeshPreviewUvLayout(_subjectGo, mesh); }
            catch { mesh.Dispose(); throw; }
        }
        else _meshUvLayout.ReplaceMesh(mesh);
        UpdateMeshUvLayoutProjection();
        SetMeshUvLayoutVisible(IsMeshUvLayout);
        MarkPreviewDirty();
        return true;
    }

    private void SetMeshUvLayoutVisible(bool visible)
    {
        var renderer = _subjectGo?.GetComponent<MeshRenderer>();
        if (renderer != null) renderer.Enabled = !visible;
        if (_meshUvLayout != null) _meshUvLayout.Object.Enabled = visible;
        if (_meshWireframe != null) _meshWireframe.Object.Enabled = !visible && _showMeshWireframe && CanShowMeshWireframe;
    }

    private void UpdateMeshUvLayoutProjection()
    {
        _meshUvLayout?.Material.SetVector("_LayoutView", new Float4(_meshUvLayoutCenter.X,
            _meshUvLayoutCenter.Y, _meshUvLayoutHalfSpan * Width / Math.Max(1f, Height), _meshUvLayoutHalfSpan));
    }

    private void FrameMeshUvLayout()
    {
        _meshUvLayoutCenter = new Float2(.5f, .5f);
        _meshUvLayoutHalfSpan = 1f;
        UpdateMeshUvLayoutProjection();
        MarkPreviewDirty();
    }

    private void PanMeshUvLayout(Float2 delta)
    {
        float units = 2f * _meshUvLayoutHalfSpan / Math.Max(1, Height);
        _meshUvLayoutCenter = new Float2(
            Math.Clamp(_meshUvLayoutCenter.X - Math.Clamp(delta.X, -10000f, 10000f) * units, -10000f, 10000f),
            Math.Clamp(_meshUvLayoutCenter.Y + Math.Clamp(delta.Y, -10000f, 10000f) * units, -10000f, 10000f));
        UpdateMeshUvLayoutProjection();
        MarkPreviewDirty();
    }

    private void ZoomMeshUvLayout(float delta)
    {
        _meshUvLayoutHalfSpan = Math.Clamp(_meshUvLayoutHalfSpan * MathF.Pow(.9f, Math.Clamp(delta, -100f, 100f)), .1f, 10f);
        UpdateMeshUvLayoutProjection();
        MarkPreviewDirty();
    }

    private void ClearMeshUvLayout()
    {
        _meshUvLayout?.Dispose(); _meshUvLayout = null;
        _meshUvLayoutVersion = 0; _meshUvLayoutChannel = -1;
        _meshUvLayoutCenter = new Float2(.5f, .5f); _meshUvLayoutHalfSpan = 1f;
        MeshUvLayoutUnavailable = "";
    }
}
