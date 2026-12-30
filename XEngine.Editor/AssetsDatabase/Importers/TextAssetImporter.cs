// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;

using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Importers;

/// <summary>
/// Imports binary and structured text assets (<c>.bytes</c>, <c>.textasset</c>, <c>.json</c>,
/// <c>.xml</c>, <c>.csv</c>) into runtime <see cref="TextAsset"/> objects so configuration tables,
/// navigation meshes, hotfix DLL/PDB payloads, and data files can be packaged and loaded through
/// <see cref="AssetDatabase"/> and <see cref="Runtime.AssetBundles.XAssets"/>.
/// <para>
/// Note: plain <c>.txt</c> files (such as package <c>LICENSE*.txt</c> files) remain on
/// <see cref="DefaultImporter"/> so license/readme text under <c>Resources/</c> does not leak
/// into player builds; use <c>.bytes</c> or <c>.textasset</c> for runtime text payloads.
/// </para>
/// </summary>
[ImporterFor(".bytes", ".textasset", ".json", ".xml", ".csv")]
public sealed class TextAssetImporter : AssetImporter
{
    public override int Version => 1;

    public override bool Import(ImportContext ctx)
    {
        try
        {
            byte[] data = File.ReadAllBytes(ctx.AbsolutePath);
            string name = Path.GetFileNameWithoutExtension(ctx.AbsolutePath);
            var asset = new TextAsset(data, name);
            ctx.SetMainAsset(asset);
            // Prime only tagged world formats. Preserve exact source bytes and
            // the standard TextAsset cache for edits, bundles and variant selection.
            if (Build.PlatformCache.WorldPageArtifacts.Recognizes(data) &&
                AssetDatabase.Current is Runtime.AssetStreaming.IWorldPagePreview preview)
                preview.PreviewWorldAsset(asset);
            return true;
        }
        catch (Exception ex)
        {
            Debug.LogError($"Failed to import TextAsset '{ctx.AbsolutePath}': {ex.Message}");
            return false;
        }
    }
}
