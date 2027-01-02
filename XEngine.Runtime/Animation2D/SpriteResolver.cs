// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Echo;

namespace XEngine.Runtime;

/// <summary>Apply a costume on selection changes, not on every frame of a sprite animation.</summary>
[RequireComponent(typeof(SpriteRenderer))]
[AddComponentMenu("2D/Sprite Resolver")]
[ComponentIcon("\uf03e")]
public sealed class SpriteResolver : MonoBehaviour
{
    [SerializeField, FormerlySerializedAs("Library")] private AssetRef<SpriteLibrary> _library;
    public SpriteLibrary? Library { get => _library.Res; set => _library = value; }
    public string Category = string.Empty;
    public string Label = string.Empty;
    public string? ResolvedId => Library?.Get(Category, Label);

    [NonSerialized] private SpriteRenderer? _renderer;
    [NonSerialized] private SpriteLibrary? _applied;
    [NonSerialized] private uint _version;
    [NonSerialized] private string? _category, _label;

    public override void OnEnable() => Resolve();
    public override void OnDisable() { _applied = null; _renderer = null; }

    public override void LateUpdate()
    {
        var library = Library;
        if (library != null && (_applied != library || library.Version != _version || _category != Category || _label != Label))
            Resolve();
    }

    public bool Resolve()
    {
        var library = Library;
        if (library == null) return false;
        if (_renderer == null || _renderer.IsDisposed) _renderer = GetComponent<SpriteRenderer>();
        if (_renderer == null) return false;
        _applied = library; _version = library.Version;
        _category = Category; _label = Label;
        if (!library.TryResolve(Category, Label, out var sprite)) return false;
        _renderer.Sprite = sprite;
        return true;
    }
}
