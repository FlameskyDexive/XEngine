using System;
using System.IO;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Registries;
using XEngine.Editor.Projects;
using XEngine.Runtime;

namespace XEngine.Editor.GUI.Panels;

internal readonly record struct ProjectFooterAsset(string Path, AssetTypeStyle Style);

public partial class ProjectPanel
{
    private readonly ProjectAssetRevisionObserver _footerMetadata = new();
    private long _footerMetadataRevision = -1;
    private Project? _footerProject;
    private long _footerSelectionVersion = -1;
    private int _footerFolderVersion = -1;
    private ProjectFooterAsset _footerAsset = new("", default);

    internal ProjectFooterAsset GetFooterAsset()
    {
        var project = Project.Current;
        var db = EditorAssetBackend.Instance;
        _footerMetadata.Bind(db);
        int folderVersion = db?.FolderIndexVersion ?? -1;
        if (_footerMetadataRevision == _footerMetadata.Revision && ReferenceEquals(project, _footerProject) && _footerSelectionVersion == Selection.ChangeVersion
            && _footerFolderVersion == folderVersion) return _footerAsset;

        _footerProject = project; _footerSelectionVersion = Selection.ChangeVersion; _footerFolderVersion = folderVersion;
        _footerMetadataRevision = _footerMetadata.Revision;
        _footerAsset = new("", default);
        if (project == null || db == null || !db.IsForProject(project)) return _footerAsset;

        var selected = Selection.ActiveObject;
        Guid guid = selected switch { ContentItem item => item.Guid, EngineObject asset => asset.AssetID, _ => Guid.Empty };
        string? path = guid != Guid.Empty ? db.GuidToPathIncludingSubAssets(guid) : null;
        // Confirm current membership even if a lookup entry from before reimport still exists.
        Guid parentGuid = Guid.Empty;
        bool isChild = guid != Guid.Empty && db.TryGetParentGuid(guid, out parentGuid);
        if (!isChild && selected is ContentItem { IsSubAsset: true } child)
        { isChild = true; parentGuid = child.ParentGuid; }
        if (isChild)
        {
            path = null;
            if (guid != Guid.Empty && db.GetEntry(parentGuid) is { } parent)
                foreach (var sub in parent.SubAssets)
                    if (sub.Guid == guid) { path = parent.Path; break; }
        }

        if (path == null && selected is ContentItem { IsFolder: true, Guid: var folderGuid } folder && folderGuid == Guid.Empty)
        {
            // Assets and Packages are virtual roots. Read-only package folders need not carry meta.
            if (folder.RelativePath == "" || (IsPackagesTreePath(folder.RelativePath) && db.FolderExists(folder.RelativePath)))
                path = folder.RelativePath;
        }
        if (path == null) return _footerAsset;

        var entry = db.GetEntry(path);
        bool isFolder = path.Length == 0 || IsPackagesTreePath(path) && db.FolderExists(path) || entry?.IsFolder == true;
        var style = isFolder ? (IsPackagesTreePath(path) ? AssetTypeStyles.Package : AssetTypeStyles.Folder)
            : AssetTypeStyles.For(Path.GetExtension(path), entry?.MainAssetType?.Name);
        _footerAsset = new(IsPackagesTreePath(path) ? path : path.Length == 0 ? "Assets" : "Assets/" + path, style);
        return _footerAsset;
    }

    private void ClearFooterAssetCache()
    {
        _footerMetadata.Dispose(); _footerMetadataRevision = -1;
        _footerProject = null; _footerSelectionVersion = -1; _footerFolderVersion = -1;
        _footerAsset = new("", default);
    }
}
