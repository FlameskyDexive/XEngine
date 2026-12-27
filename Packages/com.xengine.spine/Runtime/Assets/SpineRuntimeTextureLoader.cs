using System;
using System.IO;

using Spine;

using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Spine;

/// <summary>Binds atlas page <see cref="AtlasPage.rendererObject"/> to imported <see cref="Texture2D"/> refs.</summary>
public sealed class SpineRuntimeTextureLoader : TextureLoader
{
    private readonly SpineAtlasAsset _atlas;

    public SpineRuntimeTextureLoader(SpineAtlasAsset atlas) => _atlas = atlas;

    public void Load(AtlasPage page, string path)
    {
        string fileName = Path.GetFileName(path);
        for (int i = 0; i < _atlas.PageFileNames.Count; i++)
        {
            if (!NamesMatch(_atlas.PageFileNames[i], fileName, page.name))
                continue;
            if (i >= _atlas.PageTextures.Count)
                break;
            AssetRef<Texture2D> textureRef = _atlas.PageTextures[i];
            // Idle editor previews have no frame pump. In play mode keep the reference while
            // the page streams, so the mesh generator can retry on subsequent frames.
            Texture2D? texture = Application.IsPlaying ? textureRef.Res : AssetDatabase.Get(textureRef.AssetID) as Texture2D;
            page.rendererObject = texture ?? (object)textureRef;
            return;
        }

        page.rendererObject = path;
    }

    public void Unload(object texture) { }

    private static bool NamesMatch(string pageFileName, string pathFileName, string pageName)
        => string.Equals(pageFileName, pathFileName, StringComparison.OrdinalIgnoreCase)
        || string.Equals(pageFileName, pageName, StringComparison.OrdinalIgnoreCase)
        || string.Equals(pageName, pathFileName, StringComparison.OrdinalIgnoreCase);
}
