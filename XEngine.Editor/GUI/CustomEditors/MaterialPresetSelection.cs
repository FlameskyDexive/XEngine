using System;
using System.IO;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Projects;
using XEngine.OrigamiUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Inspector;

/// <summary>Search-picker tracking. Owns text/identity only, including across autosave/reimport.</summary>
internal sealed class MaterialPresetSelection
{
    private readonly WeakReference<EditorAssetBackend> _backend;
    private readonly WeakReference<Project> _project;
    private readonly Guid _guid;
    private readonly string _path, _importer, _initial;
    private readonly Func<bool>? _owner;
    private string _expected;
    private bool _finished;

    private MaterialPresetSelection(Material material, AssetEntry entry, Func<bool>? owner)
    {
        _backend = new(EditorAssetBackend.Instance!); _project = new(Project.Current!);
        _guid = entry.Guid; _path = entry.Path; _importer = entry.ImporterType; _owner = owner;
        _initial = _expected = MaterialPresetEdit.CaptureData(material).WriteToString();
    }

    internal static MaterialPresetSelection? Open(Material material, AssetEntry entry, Func<bool>? owner)
    {
        if (Origami.IsReadOnly || Application.IsPlaying || Project.Current == null || EditorAssetBackend.Instance == null
            || entry.MainAssetType != typeof(Material) || entry.Guid != material.AssetID || material.IsDisposed
            || !entry.Path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase)
            || entry.Path.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var result = new MaterialPresetSelection(material, entry, owner);
            return result.Resolve() != null ? result : null;
        }
        catch (Exception ex) { Debug.LogWarning("Material preset selector unavailable: " + ex.Message); return null; }
    }

    // Cheap identity guard for drawing; no source reads, candidate loads or snapshots here.
    internal bool IsCurrent
    {
        get
        {
            if (_finished || Application.IsPlaying || !_backend.TryGetTarget(out var db)
                || !ReferenceEquals(db, EditorAssetBackend.Instance) || !_project.TryGetTarget(out var project)
                || !ReferenceEquals(project, Project.Current)) return false;
            var entry = db.GetEntry(_guid);
            if (entry?.MainAssetType != typeof(Material) || entry.Path != _path || entry.ImporterType != _importer) return false;
            return _owner != null ? _owner() : Selection.Selected.Count == 1
                && Selection.ActiveObject is ContentItem { IsFolder: false, IsSubAsset: false } item
                && item.RelativePath == _path && (item.Guid == Guid.Empty || item.Guid == _guid);
        }
    }

    private Material? Resolve()
    {
        if (!IsCurrent || Origami.IsReadOnly || AssetDatabase.Get(_guid) is not Material { IsDisposed: false } material) return null;
        // Do not restore over an unrelated edit while the picker was open.
        return MaterialPresetEdit.CaptureData(material).WriteToString() == _expected ? material : null;
    }

    internal bool Select(Preset? preset)
    {
        try
        {
            var material = Resolve(); if (material == null) return false;
            using var initial = preset == null ? new Preset { TargetType = typeof(Material).AssemblyQualifiedName!, Data = _initial } : null;
            if (!MaterialPresetEdit.Change(preset ?? initial!, material, acceptUnchanged: true)) return false;
            _expected = MaterialPresetEdit.CaptureData(material).WriteToString(); return true;
        }
        catch (Exception ex) { Debug.LogWarning("Material preset selection unchanged: " + ex.Message); return false; }
    }

    internal void Finish(bool cancel)
    {
        if (_finished) return;
        if (cancel) Select(null);
        _finished = true;
    }

    internal Guid Create(string absolutePath)
    {
        try
        {
            var material = Resolve(); if (material == null || !_backend.TryGetTarget(out var db)
                || !_project.TryGetTarget(out var project)) return Guid.Empty;
            string path = Path.GetFullPath(absolutePath);
            string prefix = Path.GetFullPath(project.AssetsPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || !path.EndsWith(".preset", StringComparison.OrdinalIgnoreCase)
                || !Directory.Exists(Path.GetDirectoryName(path))) return Guid.Empty;
            string relative = Path.GetRelativePath(project.AssetsPath, path).Replace('\\', '/');
            if (File.Exists(path) && (db.GetEntry(relative)?.MainAssetType != typeof(Preset)
                || (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0)) return Guid.Empty;
            using var preset = new Preset { Name = Path.GetFileNameWithoutExtension(path),
                TargetType = typeof(Material).AssemblyQualifiedName!, Data = MaterialPresetEdit.CaptureData(material).WriteToString() };
            File.WriteAllText(path, XEngine.Echo.Serializer.Serialize(typeof(object), preset).WriteToString());
            Guid guid = db.ImportFile(relative);
            return db.GetEntry(guid)?.MainAssetType == typeof(Preset) && AssetDatabase.Get(guid) is Preset ? guid : Guid.Empty;
        }
        catch (Exception ex) { Debug.LogWarning("Could not create Material preset: " + ex.Message); return Guid.Empty; }
    }
}
