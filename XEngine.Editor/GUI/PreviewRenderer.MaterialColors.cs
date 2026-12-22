using System;
using System.Collections.Generic;

using XEngine.Runtime;
using XEngine.Runtime.Rendering.Shaders;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.GUI;

// Color-only editor invalidation. The batching hash is cached and does not observe
// direct PropertyState writes (including restoration of a stored, non-override color).
// Keep an exact, bounded snapshot; unchanged draws neither allocate nor load assets.
internal sealed class MaterialPreviewColorState
{
    private readonly Dictionary<string, Color> _stored = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Color> _defaults = new(StringComparer.Ordinal);
    private Shader? _shader;
    private Guid _shaderId;
    private bool _initialized;

    internal bool Refresh(Material material)
    {
        var reference = material.ShaderRef;
        Shader? shader = reference.ResWeak;
        var colors = material._properties._colors;
        bool changed = !_initialized || _shaderId != reference.AssetID
            || !ReferenceEquals(_shader, shader) || !Matches(_stored, colors);
        var declarations = shader?.PropertyArray;
        int count = 0;
        if (declarations != null)
            for (int i = 0; i < declarations.Length; i++)
            {
                var property = declarations[i];
                if (property.PropertyType != ShaderPropertyType.Color) continue;
                count++;
                if (!_defaults.TryGetValue(property.Name, out var value)
                    || !value.Equals((Color)property)) changed = true;
            }
        changed |= count != _defaults.Count;
        if (!changed) return false;

        _initialized = true;
        _shaderId = reference.AssetID;
        _shader = shader;
        _stored.Clear();
        foreach (var pair in colors) _stored.Add(pair.Key, pair.Value);
        _defaults.Clear();
        if (declarations != null)
            for (int i = 0; i < declarations.Length; i++)
                if (declarations[i].PropertyType == ShaderPropertyType.Color)
                    _defaults[declarations[i].Name] = (Color)declarations[i];
        return true;
    }

    private static bool Matches(Dictionary<string, Color> snapshot, Dictionary<string, Color> current)
    {
        if (snapshot.Count != current.Count) return false;
        foreach (var pair in current)
            if (!snapshot.TryGetValue(pair.Key, out var color) || !color.Equals(pair.Value)) return false;
        return true;
    }

    internal void Clear()
    {
        _stored.Clear(); _defaults.Clear(); _shader = null; _shaderId = default; _initialized = false;
    }
}

public partial class PreviewRenderer
{
    private Material? _colorPreviewMaterial;
    private readonly MaterialPreviewColorState _materialColors = new();

    // Reimport replaces the asset instance, not the logical preview subject. Rebind
    // the existing sphere without ClearSubject/FrameView so the user's view survives.
    internal bool TryRebindMaterial(Material material)
    {
        if (_colorPreviewMaterial == null || material.IsDisposed || _subjectGo == null) return false;
        var renderer = _subjectGo.GetComponent<MeshRenderer>();
        if (renderer == null) return false;
        RefreshMaterialPreviewAssets(material);
        renderer.Material = material;
        _colorPreviewMaterial = material;
        _materialColors.Refresh(material);
        _materialTextures.Capture(material);
        MarkPreviewDirty();
        return true;
    }

    private void RefreshMaterialPreviewAssets(Material material)
    {
        // Acquire the new families first. A shared GUID/family is still owned until
        // the new set is complete; release by the exact family captured previously.
        var previous = new HashSet<Guid>(_previewAssetLocks);
        _previewAssetLocks.Clear();
        try { PrepareMaterialAssets(material); }
        catch
        {
            // Keep every acquired family reachable for Dispose if loading fails.
            _previewAssetLocks.UnionWith(previous);
            throw;
        }
        foreach (Guid family in previous)
            if (!_previewAssetLocks.Contains(family)) AssetDatabase.ReleaseOwnerLock(family, _previewAssetOwner);
    }

    internal bool RefreshMaterialPreviewColors()
    {
        var material = _colorPreviewMaterial;
        if (material == null || material.IsDisposed || !_materialColors.Refresh(material)) return false;
        MarkPreviewDirty();
        return true;
    }
}
