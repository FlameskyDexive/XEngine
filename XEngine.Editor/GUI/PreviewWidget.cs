// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.GUI;

/// <summary>Manages a lazy PreviewRenderer and invalidates it when the displayed subject changes.</summary>
public sealed class PreviewWidget : IDisposable
{
    private PreviewRenderer? _renderer;
    private EngineObject? _last;
    private AssetBackendBase? _lastBackend;
    private readonly int _width;
    private readonly int _height;
    private readonly bool _showGrid;
    internal PreviewRenderer? Current => _renderer;

    public PreviewWidget(int width = 256, int height = 256, bool showGrid = false)
    {
        _width = width;
        _height = height;
        _showGrid = showGrid;
    }

    public PreviewRenderer Get(EngineObject subject, Action<PreviewRenderer> setup)
    {
        if (_renderer == null)
        {
            _renderer = new PreviewRenderer(_width, _height);
            _renderer.ShowGrid = _showGrid;
        }
        if (_last != subject || !ReferenceEquals(_lastBackend, AssetDatabase.Current))
        {
            bool rebind = ReferenceEquals(_lastBackend, AssetDatabase.Current)
                && _last is Material oldMaterial && subject is Material material
                && material.AssetID != Guid.Empty && oldMaterial.AssetID == material.AssetID
                && _renderer.TryRebindMaterial(material);
            _last = subject;
            _lastBackend = AssetDatabase.Current;
            if (!rebind) setup(_renderer);
        }
        return _renderer;
    }

    public void Invalidate() => _last = null;

    /// <summary>Disposes the underlying PreviewRenderer (releases its Scene, RT, and any instantiated subject GameObjects).
    /// Must be called during hot-reload cleanup so user-script component types referenced by the preview scene don't pin the script ALC.</summary>
    public void Dispose()
    {
        _renderer?.Dispose();
        _renderer = null;
        _last = null;
        _lastBackend = null;
    }
}
