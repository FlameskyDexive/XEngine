using System;
using XEngine.Editor.Projects;
using XEngine.Editor.Core;
using XEngine.OrigamiUI;

namespace XEngine.Editor.Inspector;

/// <summary>Panel-owned adapter. Implementations own source identity, invalidation and formatting;
/// GetCaption runs each frame on the UI thread and must never perform synchronous source I/O.</summary>
internal interface IModelSourceUnitCaptionProvider : IDisposable
{
    string? GetCaption(Project project, AssetEntry entry);
    void Clear();
}

/// <summary>
/// Per-panel transient draw binding. A provider is called only for a model root actually drawn in
/// this frame. Leaving that context clears its pending work; panel reload/close disposes the provider.
/// No source caption or provider is stored on the shared ModelAssetEditor instance.
/// </summary>
internal sealed class ModelSourceUnitCaptionBinding
{
    private readonly DockPanel? _owner;
    private IModelSourceUnitCaptionProvider? _provider;
    private EditorApplication? _automaticOwner;
    private bool _used;
    private bool _tracking;

    internal ModelSourceUnitCaptionBinding(DockPanel? owner = null) => _owner = owner;

    internal void SetProvider(IModelSourceUnitCaptionProvider? provider)
    {
        if (ReferenceEquals(_provider, provider)) return;
        Release();
        _automaticOwner = null;
        _provider = provider;
    }

    internal FrameScope BeginFrame()
    {
        _used = false;
        return new FrameScope(this);
    }

    internal string? Caption(Project? project, AssetEntry entry)
    {
        if (project == null) return null;
        if (_automaticOwner != null && !ReferenceEquals(_automaticOwner, EditorApplication.Instance)) Release();
        if (_provider == null && _owner != null && EditorApplication.Instance is { } app)
        {
            _provider = new ModelSourceUnitCaptionProvider(_owner, new EditorModelSourceUnitUiHost(app));
            _automaticOwner = app;
        }
        if (_provider == null) return null;
        _tracking = true;
        var value = _provider.GetCaption(project, entry);
        _used = true;
        return value;
    }

    private Func<Project?, AssetEntry, string?>? _captionDelegate;

    /// <summary>The caption lookup as the delegate the asset editors receive in their Inspector
    /// context (<see cref="AssetInspectorContext.UnitCaption"/>).</summary>
    internal Func<Project?, AssetEntry, string?> CaptionDelegate => _captionDelegate ??= Caption;

    private void EndFrame()
    {
        if (!_used && _tracking)
        {
            _provider?.Clear();
            _tracking = false;
        }
    }

    internal void Release()
    {
        var previous = _provider;
        _provider = null;
        _automaticOwner = null;
        _used = false;
        _tracking = false;
        previous?.Dispose();
    }

    internal readonly struct FrameScope : IDisposable
    {
        private readonly ModelSourceUnitCaptionBinding _owner;
        internal FrameScope(ModelSourceUnitCaptionBinding owner) => _owner = owner;
        public void Dispose() => _owner.EndFrame();
    }
}
