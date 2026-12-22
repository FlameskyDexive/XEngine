using System;
using System.Collections.Generic;
using XEngine.Runtime;

namespace XEngine.Editor.GUI.Panels;

/// <summary>Metadata changes invalidate cached footer presentation even when the folder index
/// is already dirty. Weak source ownership keeps hidden panels from retaining old databases.</summary>
internal sealed class ProjectAssetRevisionObserver : IDisposable
{
    private WeakReference<EditorAssetBackend>? _source;
    internal long Revision { get; private set; }
    internal bool Matches(EditorAssetBackend? source) => source == null ? _source == null
        : _source != null && _source.TryGetTarget(out var previous) && ReferenceEquals(previous, source);

    internal void Bind(EditorAssetBackend? source)
    {
        if (Matches(source)) return;
        if (_source != null && _source.TryGetTarget(out var previous))
        {
            previous.AssetsPublished -= Published;
            previous.OnAssetsImported -= Changed;
            previous.OnAssetsDeleted -= Changed;
            previous.OnAssetMoved -= Moved;
        }
        _source = source != null ? new(source) : null;
        unchecked { Revision++; }
        if (source == null) return;
        source.AssetsPublished += Published;
        source.OnAssetsImported += Changed;
        source.OnAssetsDeleted += Changed;
        source.OnAssetMoved += Moved;
    }
    private void Published(IReadOnlyDictionary<Guid, EngineObject?> _) { unchecked { Revision++; } }
    private void Changed(string[] _) { unchecked { Revision++; } }
    private void Moved(string _, string __) { unchecked { Revision++; } }
    public void Dispose() => Bind(null);
}
