using System;
using System.Collections.Generic;
using XEngine.Runtime;

namespace XEngine.Editor.GUI.Panels;

/// <summary>Invalidate retained row styles after source publication, without loading model assets.
/// Callbacks only advance a revision; classification runs later, after index mutation completes.</summary>
internal sealed class HierarchyAssetStyleObserver : IDisposable
{
    internal EditorAssetBackend? Source { get; private set; }
    internal long Revision { get; private set; }

    internal void Bind(EditorAssetBackend? source)
    {
        if (ReferenceEquals(Source, source)) return;
        if (Source != null)
        {
            Source.AssetsPublished -= Published;
            Source.OnAssetsImported -= Changed;
            Source.OnAssetsDeleted -= Changed;
            Source.OnAssetMoved -= Moved;
        }
        Source = source;
        unchecked { Revision++; }
        if (source != null)
        {
            source.AssetsPublished += Published;
            source.OnAssetsImported += Changed;
            source.OnAssetsDeleted += Changed;
            source.OnAssetMoved += Moved;
        }
    }

    private void Published(IReadOnlyDictionary<Guid, EngineObject?> _) { unchecked { Revision++; } }
    private void Changed(string[] _) { unchecked { Revision++; } }
    private void Moved(string _, string __) { unchecked { Revision++; } }
    public void Dispose() => Bind(null);
}
