using System;
using System.Collections.Generic;
using XEngine.Editor.Inspector;
using XEngine.Runtime;
using XEngine.Runtime.Rendering.Shaders;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.GUI;

// Track authored references, ignoring indexed-reference cache warming and replacement instances.
internal sealed class MaterialPreviewTextureState
{
    private readonly Dictionary<string, MaterialTextureIdentity> _stored = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MaterialTextureIdentity> _defaults = new(StringComparer.Ordinal);
    private Shader? _shader;
    private Guid _shaderId;
    private bool _initialized;

    internal bool Changed(Material material)
    {
        var reference = material.ShaderRef;
        var shader = reference.ResWeak;
        var textures = material._properties._textures;
        if (!_initialized || _shaderId != reference.AssetID || !ReferenceEquals(_shader, shader)
            || textures.Count != _stored.Count) return true;
        foreach (var pair in textures)
            if (!_stored.TryGetValue(pair.Key, out var old) || !old.Matches(pair.Value)) return true;
        var declarations = shader?.PropertyArray;
        int count = 0;
        if (declarations != null)
            for (int i = 0; i < declarations.Length; i++)
            {
                var property = declarations[i];
                if (property.PropertyType != ShaderPropertyType.Texture2D) continue;
                count++;
                if (!_defaults.TryGetValue(property.Name, out var old)
                    || !old.Matches(new AssetRef<Texture2D>(property.Texture2DValue))) return true;
            }
        return count != _defaults.Count;
    }

    internal void Capture(Material material)
    {
        _initialized = true; _shaderId = material.ShaderRef.AssetID; _shader = material.ShaderRef.ResWeak;
        _stored.Clear();
        foreach (var pair in material._properties._textures) _stored.Add(pair.Key, MaterialTextureIdentity.Capture(pair.Value));
        _defaults.Clear();
        var declarations = _shader?.PropertyArray;
        if (declarations != null)
            for (int i = 0; i < declarations.Length; i++)
                if (declarations[i].PropertyType == ShaderPropertyType.Texture2D)
                    _defaults[declarations[i].Name] = MaterialTextureIdentity.Capture(new(declarations[i].Texture2DValue));
    }

    internal void Clear()
    { _stored.Clear(); _defaults.Clear(); _shader = null; _shaderId = default; _initialized = false; }
}

public partial class PreviewRenderer
{
    private readonly MaterialPreviewTextureState _materialTextures = new();

    internal bool RefreshMaterialPreviewTextures()
    {
        var material = _colorPreviewMaterial;
        if (material == null || material.IsDisposed || !_materialTextures.Changed(material)) return false;
        // Commit the snapshot only after successful dependency preparation, so a failure can retry.
        RefreshMaterialPreviewAssets(material);
        _materialTextures.Capture(material);
        MarkPreviewDirty();
        return true;
    }
}
