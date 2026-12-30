// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;

using XEngine.Editor.Build.PlatformCache;
using XEngine.Runtime.AssetStreaming;
using XEngine.Runtime.Resources;

namespace XEngine.Editor;

public partial class EditorAssetBackend : IWorldPagePreview
{
    WorldPageArchive? IWorldPagePreview.PreviewWorldAsset(TextAsset asset)
    {
        if (asset.AssetID == Guid.Empty || !WorldPageArtifacts.Recognizes(asset.AsSpan())) return null;
        try
        {
            var store = WorldPageArtifacts.Store(_project);
            return WorldPageArtifacts.Resolve(store, asset.AssetID, asset.Bytes, handheld: false, preview: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Runtime.Debug.LogWarning($"World page preview unavailable for {asset.Name}. {ex.Message}");
            return null;
        }
    }
}
