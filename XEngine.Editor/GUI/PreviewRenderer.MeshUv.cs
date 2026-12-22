using System;
using System.IO;

using XEngine.Runtime;
using XEngine.Runtime.AssetImporting;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.GUI;

public partial class PreviewRenderer
{
    private Material? _meshUvMaterial;
    private Shader? _meshUvShader;
    private int _meshUvChannel;
    private int _meshCheckerDensity = 10;

    public int MeshUvChannel => _meshUvChannel;
    public int MeshCheckerDensity => _meshCheckerDensity;

    public bool IsMeshUvChannelAvailable(int channel)
    {
        var mesh = _meshWireframeSource;
        if (mesh == null || mesh.IsDisposed || _ownedMeshMaterial == null) return false;
        return channel switch { 0 => mesh.HasUV, 1 => mesh.HasUV2, _ => false };
    }

    public bool TrySetMeshUvChannel(int channel)
    {
        if (!IsMeshUvChannelAvailable(channel)) return false;
        if (_meshUvChannel == channel) return true;
        _meshUvChannel = channel;
        if (IsMeshUvLayout && !RefreshMeshUvLayout())
            SetMeshDisplayMaterial(MeshPreviewDisplayMode.Shaded);
        UpdateMeshUvProperties();
        return true;
    }

    public void SetMeshCheckerDensity(int density)
    {
        density = Math.Clamp(density, 1, 30);
        if (_meshCheckerDensity == density) return;
        _meshCheckerDensity = density;
        UpdateMeshUvProperties();
    }

    private void RefreshMeshUvChannel()
    {
        if (IsMeshUvChannelAvailable(_meshUvChannel)) return;
        _meshUvChannel = IsMeshUvChannelAvailable(0) ? 0 : 1;
        UpdateMeshUvProperties();
    }

    private void UpdateMeshUvProperties()
    {
        if (_meshUvMaterial == null) return;
        _meshUvMaterial.SetFloat("_UVChannel", _meshUvChannel);
        _meshUvMaterial.SetFloat("_CheckerDensity", _meshCheckerDensity);
        MarkPreviewDirty();
    }

    private void ClearMeshUvPreview()
    {
        _meshUvMaterial?.Dispose(); _meshUvMaterial = null;
        _meshUvShader?.Dispose(); _meshUvShader = null;
        _meshUvChannel = 0;
        _meshCheckerDensity = 10;
    }

    internal static Shader LoadMeshUvShader()
    {
        using var stream = typeof(PreviewRenderer).Assembly.GetManifestResourceStream(
            "XEngine.Editor.Resources.MeshPreviewUv.shader")!;
        using var reader = new StreamReader(stream);
        if (!ShaderParser.ParseShader("MeshPreviewUv.shader", reader.ReadToEnd(),
            static path => { try { return EmbeddedResources.ReadAllText(path); } catch { return null; } }, out var shader))
            throw new InvalidOperationException("Cannot load the Mesh UV preview shader.");
        return shader!;
    }
}
