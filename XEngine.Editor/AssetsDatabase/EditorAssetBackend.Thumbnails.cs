using System;
using XEngine.Editor.Thumbnails;

namespace XEngine.Editor;

public partial class EditorAssetBackend
{
    private void InvalidateDependentThumbnails(Guid mainGuid, Guid[] previousSubGuids)
    {
        // Walk before retiring the family: removing an old subasset also removes its
        // reverse edges. Shader -> material -> model previews must all become stale,
        // including unloaded consumers, without reimporting or loading those consumers.
        var roots = new Guid[previousSubGuids.Length + 1];
        roots[0] = mainGuid;
        Array.Copy(previousSubGuids, 0, roots, 1, previousSubGuids.Length);
        foreach (Guid guid in _dependencies.GetTransitiveDependents(roots))
        {
            ThumbnailGenerator.DeleteThumbnail(guid, _project.ThumbnailsPath);
            InvalidateThumbnailTexture(guid);
        }
        // Visible loaded assets enqueue their replacement on the next thumbnail lookup.
        // Hidden/unloaded assets retain the normal lazy, editor-backend-owned lifecycle.
    }
}
