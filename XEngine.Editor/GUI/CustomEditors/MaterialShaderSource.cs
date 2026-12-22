using System;
using System.IO;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Projects;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Inspector;

/// <summary>Source navigation only. No asset load, material authoring or file probing during drawing.</summary>
internal sealed class MaterialShaderSource
{
    private readonly WeakReference<Material> _material;
    private readonly WeakReference<EditorAssetBackend> _backend;
    private readonly WeakReference<Project> _project;
    private readonly Guid _materialGuid, _shaderGuid;
    private readonly string _materialPath, _materialImporter, _shaderPath, _shaderImporter;

    private MaterialShaderSource(Material material, EditorAssetBackend backend, Project project,
        AssetEntry entry, AssetEntry shader)
    {
        _material = new(material); _backend = new(backend); _project = new(project);
        _materialGuid = entry.Guid; _materialPath = entry.Path; _materialImporter = entry.ImporterType;
        _shaderGuid = shader.Guid; _shaderPath = shader.Path; _shaderImporter = shader.ImporterType;
    }

    internal static MaterialShaderSource? Capture(Material material, AssetEntry entry, MaterialShaderSource? previous = null)
    {
        var db = EditorAssetBackend.Instance; var project = Project.Current;
        if (db == null || project == null || material.IsDisposed || material.AssetID != entry.Guid
            || entry.MainAssetType != typeof(Material)) return null;
        var shader = material.ShaderRef.ResWeak;
        var source = db.GetEntry(material.ShaderRef.AssetID);
        if (shader == null || shader.IsDisposed || shader.AssetID != material.ShaderRef.AssetID
            || source?.MainAssetType != typeof(Shader)
            || !source.Path.EndsWith(".shader", StringComparison.OrdinalIgnoreCase)) return null;
        if (previous != null && previous._material.TryGetTarget(out var old) && ReferenceEquals(old, material)
            && previous._backend.TryGetTarget(out var oldDb) && ReferenceEquals(oldDb, db)
            && previous._project.TryGetTarget(out var oldProject) && ReferenceEquals(oldProject, project)
            && previous._materialGuid == entry.Guid && previous._materialPath == entry.Path
            && previous._materialImporter == entry.ImporterType && previous._shaderGuid == source.Guid
            && previous._shaderPath == source.Path && previous._shaderImporter == source.ImporterType) return previous;
        return new(material, db, project, entry, source);
    }

    internal bool TryOpen(Action<string>? open = null, Func<bool>? owner = null)
    {
        if (!TryGetPath(out string path, owner)) return false;
        if (open != null) open(path);
        else ExternalCodeEditor.Open(path);
        return true;
    }

    internal bool TryGetPath(out string path, Func<bool>? owner = null)
    {
        path = "";
        if (!_backend.TryGetTarget(out var backend) || !ReferenceEquals(backend, EditorAssetBackend.Instance)
            || !_project.TryGetTarget(out var project) || !ReferenceEquals(project, Project.Current)
            || !_material.TryGetTarget(out var material) || material.IsDisposed
            || material.AssetID != _materialGuid || material.ShaderRef.AssetID != _shaderGuid
            || material.ShaderRef.ResWeak is not { IsDisposed: false }) return false;
        if (owner != null) { if (!owner()) return false; }
        else if (Selection.Selected.Count != 1 || Selection.ActiveObject is not ContentItem item
            || item.IsFolder || item.IsSubAsset || item.RelativePath != _materialPath
            || (item.Guid != Guid.Empty && item.Guid != _materialGuid)) return false;
        var entry = backend.GetEntry(_materialGuid); var shader = backend.GetEntry(_shaderGuid);
        if (entry?.MainAssetType != typeof(Material) || entry.Path != _materialPath || entry.ImporterType != _materialImporter
            || shader?.MainAssetType != typeof(Shader) || shader.Path != _shaderPath || shader.ImporterType != _shaderImporter)
            return false;
        try
        {
            string absolute = backend.GetEntryAbsolutePath(shader);
            if (!File.Exists(absolute) || MetaFile.Read(absolute + ".meta").Guid != _shaderGuid) return false;
            path = absolute; return true;
        }
        catch (Exception) { return false; }
    }
}
