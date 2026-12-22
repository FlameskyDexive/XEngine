using System;
using System.Collections.Generic;

using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Scene-scoped palette atlas for eligible skinned renderables. Each row is one renderer's
/// matrices; the existing GPU-instancing custom-data row selects it in the vertex shader. This
/// removes one texture update per character sub-renderer while preserving each mesh's own bind
/// poses and bone count.
/// </summary>
internal sealed class SkinnedPaletteAtlas : IDisposable
{
    private readonly List<SkinnedMeshRenderable> _candidates = new(32);
    private Texture2D? _texture;
    private Float4x4[] _staging = [];
    private int _boneCount;
    private int _rowCount;
    private bool _uploadPending;

    // Standard and any custom shader opting in via Tags { "SkinnedInstancing" = "True" }
    // implement the model and palette-row instance payload in their skinned passes.
    internal static bool SupportsMaterial(Material material)
    {
        Shader? shader = material.Shader;
        if (shader == null || shader.IsDisposed)
            return false;
        return shader == Shader.LoadDefault(DefaultShader.Standard) || shader.SupportsSkinnedPaletteAtlas;
    }

    internal void Prepare(List<IRenderable> renderables)
    {
        _candidates.Clear();
        int maxBones = 0;
        for (int i = 0; i < renderables.Count; i++)
        {
            if (renderables[i] is not SkinnedMeshRenderable skin || skin.SkinMatrices is not { Length: > 0 } matrices)
                continue;
            skin.GetRenderingData(default, out _, out Mesh mesh, out _, out _);
            if (mesh.HasBlendShapes || !SupportsMaterial(skin.GetMaterial())) continue;
            _candidates.Add(skin);
            if (matrices.Length > maxBones) maxBones = matrices.Length;
        }

        _rowCount = _candidates.Count;
        _boneCount = maxBones;
        RenderStats.RecordSkinnedPaletteRows(_rowCount);
        if (_rowCount == 0 || _boneCount == 0)
        {
            _uploadPending = false;
            return;
        }

        uint width = checked((uint)(_boneCount * 4));
        uint height = checked((uint)_rowCount);
        if (_texture == null || _texture.Width < width || _texture.Height < height)
        {
            _texture?.Dispose();
            _texture = new Texture2D(width, height, false, TextureImageFormat.Float4);
            _texture.SetTextureFilters(TextureMin.Nearest, TextureMag.Nearest);
        }

        int total = checked(_rowCount * _boneCount);
        if (_staging.Length < total) _staging = new Float4x4[total];
        for (int row = 0; row < _rowCount; row++)
        {
            SkinnedMeshRenderable skin = _candidates[row];
            Float4x4[] matrices = skin.SkinMatrices!;
            Span<Float4x4> dst = _staging.AsSpan(row * _boneCount, _boneCount);
            dst.Fill(Float4x4.Identity);
            matrices.AsSpan().CopyTo(dst);
            skin.AssignPalette(_texture, row, matrices.Length, this);
        }
        _uploadPending = true;
    }

    internal void EncodeUpload(CommandBuffer cmd)
    {
        if (!_uploadPending || _texture == null || _rowCount == 0 || _boneCount == 0)
            return;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        cmd.UpdateTexture<Float4x4>(_texture, 0, 0, (uint)(_boneCount * 4), (uint)_rowCount,
            _staging.AsSpan(0, _rowCount * _boneCount));
        RenderStats.RecordSkinnedPaletteUpload();
        RenderStats.RecordBoneTextureUpload((float)((System.Diagnostics.Stopwatch.GetTimestamp() - start)
            * 1000.0 / System.Diagnostics.Stopwatch.Frequency));
        _uploadPending = false;
    }

    public void Dispose()
    {
        _texture?.Dispose();
        _texture = null;
        _staging = [];
        _candidates.Clear();
        _boneCount = 0;
        _rowCount = 0;
        _uploadPending = false;
    }
}
