namespace XEngine.Editor.Importers;

/// <summary>
/// Fallback importer for unrecognized file types.
/// Tracks the file in the database but does not produce an importable asset.
/// </summary>
public class DefaultImporter : AssetImporter
{
    public override int Version => 1;

    /// <summary>
    /// DefaultImporter only tracks unrecognized files in the database without producing a cached
    /// runtime asset, so they must not enter player asset manifests or package closures.
    /// </summary>
    public override bool IsEditorOnlyAsset => true;

    public override bool Import(ImportContext ctx)
    {
        // Default importer just tracks the file no runtime asset produced
        return true;
    }
}
