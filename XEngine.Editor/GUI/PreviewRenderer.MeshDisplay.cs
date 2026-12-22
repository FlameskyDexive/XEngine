using System;
using System.IO;

using XEngine.Runtime;
using XEngine.Runtime.AssetImporting;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.GUI;

public enum MeshPreviewDisplayMode { Shaded, VertexColor, Normals, Tangents, UVChecker, UVLayout, Blendshapes }

public partial class PreviewRenderer
{
    private MeshPreviewDisplayMode _meshDisplayMode;
    private Material? _meshDisplayMaterial;
    private Shader? _meshDisplayShader;

    public MeshPreviewDisplayMode MeshDisplayMode => _meshDisplayMode;

    public bool IsMeshDisplayModeAvailable(MeshPreviewDisplayMode mode)
    {
        var mesh = _meshWireframeSource;
        if (mesh == null || mesh.IsDisposed || _ownedMeshMaterial == null) return false;
        return mode switch
        {
            MeshPreviewDisplayMode.Shaded => true,
            MeshPreviewDisplayMode.VertexColor => mesh.HasColors || mesh.HasColors32,
            MeshPreviewDisplayMode.Normals => mesh.HasNormals,
            MeshPreviewDisplayMode.Tangents => mesh.HasTangents,
            MeshPreviewDisplayMode.UVChecker => mesh.HasUV || mesh.HasUV2,
            MeshPreviewDisplayMode.UVLayout => (mesh.HasUV || mesh.HasUV2) && _meshWireframe != null,
            MeshPreviewDisplayMode.Blendshapes => mesh.BlendShapeCount > 0 && mesh.BlendShapeCount <= MeshPreviewBlendShape.MaxShapes,
            _ => false,
        };
    }

    public bool TrySetMeshDisplayMode(MeshPreviewDisplayMode mode)
    {
        if (!IsMeshDisplayModeAvailable(mode)) return false;
        // A menu choice (even the current mode) resets Unity's zoom, pan, UV and shape
        // settings. Prepare the requested default geometry before committing that reset.
        int previousChannel = _meshUvChannel, previousShape = _meshBlendShapeIndex;
        _meshUvChannel = IsMeshUvChannelAvailable(0) ? 0 : IsMeshUvChannelAvailable(1) ? 1 : 0;
        _meshBlendShapeIndex = 0;
        if (!TryPrepareMeshDisplayMode(mode))
        {
            _meshUvChannel = previousChannel;
            _meshBlendShapeIndex = previousShape;
            return false;
        }
        SetMeshDisplayMaterial(mode);
        UpdateMeshUvProperties();
        FrameMeshUvLayout();
        if (!IsMeshUvLayout) FitToSubject(ActiveMeshFrameBounds());
        return true;
    }

    private bool TryPrepareMeshDisplayMode(MeshPreviewDisplayMode mode)
    {
        if (mode == MeshPreviewDisplayMode.Blendshapes)
        {
            if (!RefreshMeshBlendShape()) return false;
        }
        else if (mode == MeshPreviewDisplayMode.UVLayout)
        {
            RefreshMeshUvChannel();
            if (!RefreshMeshUvLayout()) return false;
        }
        else if (mode == MeshPreviewDisplayMode.UVChecker)
        {
            _meshUvShader ??= LoadMeshUvShader();
            _meshUvMaterial ??= new Material(_meshUvShader);
            RefreshMeshUvChannel();
            UpdateMeshUvProperties();
        }
        else if (mode != MeshPreviewDisplayMode.Shaded)
        {
            // One private material per subject. Switching modes never copies source streams.
            _meshDisplayShader ??= LoadMeshDisplayShader();
            _meshDisplayMaterial ??= new Material(_meshDisplayShader);
            _meshDisplayMaterial.SetFloat("_PreviewMode", (float)mode);
        }
        return true;
    }

    internal void RefreshMeshDisplayMode()
    {
        if (_meshDisplayMode is MeshPreviewDisplayMode.UVChecker or MeshPreviewDisplayMode.UVLayout)
            RefreshMeshUvChannel();
        if (_meshDisplayMode != MeshPreviewDisplayMode.Shaded && !IsMeshDisplayModeAvailable(_meshDisplayMode))
            SetMeshDisplayMaterial(MeshPreviewDisplayMode.Shaded);
        if (IsMeshUvLayout && !RefreshMeshUvLayout())
            SetMeshDisplayMaterial(MeshPreviewDisplayMode.Shaded);
        if (IsMeshBlendShape && !RefreshMeshBlendShape())
            SetMeshDisplayMaterial(MeshPreviewDisplayMode.Shaded);
    }

    private void SetMeshDisplayMaterial(MeshPreviewDisplayMode mode)
    {
        var renderer = _subjectGo?.GetComponent<MeshRenderer>();
        if (renderer != null && _ownedMeshMaterial != null)
            renderer.Material = mode switch
            {
                MeshPreviewDisplayMode.Shaded => _ownedMeshMaterial,
                MeshPreviewDisplayMode.UVChecker => _meshUvMaterial!,
                MeshPreviewDisplayMode.UVLayout => _ownedMeshMaterial,
                MeshPreviewDisplayMode.Blendshapes => _ownedMeshMaterial,
                _ => _meshDisplayMaterial!,
            };
        _meshDisplayMode = mode;
        ApplyMeshDisplayGeometry();
        SetMeshUvLayoutVisible(mode == MeshPreviewDisplayMode.UVLayout);
        MarkPreviewDirty();
    }

    private void ClearMeshDisplayMode()
    {
        ClearMeshUvPreview();
        ClearMeshUvLayout();
        ClearMeshBlendShapes();
        _meshDisplayMode = MeshPreviewDisplayMode.Shaded;
        _meshDisplayMaterial?.Dispose();
        _meshDisplayMaterial = null;
        _meshDisplayShader?.Dispose();
        _meshDisplayShader = null;
    }

    internal static Shader LoadMeshDisplayShader()
    {
        using var stream = typeof(PreviewRenderer).Assembly.GetManifestResourceStream(
            "XEngine.Editor.Resources.MeshPreviewAttributes.shader")!;
        using var reader = new StreamReader(stream);
        if (!ShaderParser.ParseShader("MeshPreviewAttributes.shader", reader.ReadToEnd(),
            static path => { try { return EmbeddedResources.ReadAllText(path); } catch { return null; } }, out var shader))
            throw new InvalidOperationException("Cannot load the Mesh preview attribute shader.");
        return shader!;
    }
}
