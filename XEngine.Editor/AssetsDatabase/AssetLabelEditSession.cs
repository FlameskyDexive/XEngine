using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using XEngine.Echo;
using XEngine.Editor.Core;
using XEngine.Editor.Projects;
using XEngine.Runtime;

namespace XEngine.Editor;

/// <summary>Immediate, field-scoped source-label transactions. No IO occurs while drawing.</summary>
internal sealed class AssetLabelEditSession
{
    private readonly WeakReference<EditorAssetBackend> _backend;
    private readonly string _assetsRoot;
    private readonly string _relativePath;
    private readonly string _metaPath;
    private readonly Guid _guid;
    private readonly string _importer;
    private readonly string _metaImporter;
    private readonly bool _isFolder;
    private EchoObject? _expected;
    public string[] Labels { get; private set; }
    public string? Error { get; private set; }

    private AssetLabelEditSession(EditorAssetBackend db, string assetsRoot, AssetEntry entry, EchoObject document)
    {
        _backend = new(db);
        _assetsRoot = assetsRoot;
        _relativePath = entry.Path;
        _metaPath = db.GetEntryAbsolutePath(entry) + ".meta";
        _guid = entry.Guid;
        _importer = entry.ImporterType;
        _metaImporter = entry.SourceMetaImporterType ?? entry.ImporterType;
        _isFolder = entry.IsFolder;
        document.TryGet("labels", out _expected);
        _expected = _expected?.Clone();
        Labels = ReadLabels(document);
    }

    public bool Matches(EditorAssetBackend db, AssetEntry entry)
        => _backend.TryGetTarget(out var target) && ReferenceEquals(target, db)
            && _guid == entry.Guid && _relativePath == entry.Path && _importer == entry.ImporterType
            && _metaImporter == (entry.SourceMetaImporterType ?? entry.ImporterType)
            && _isFolder == entry.IsFolder
            && _assetsRoot == Project.Current?.AssetsPath;

    public static AssetLabelEditSession Load(EditorAssetBackend db, AssetEntry entry)
    {
        string root = Project.Current?.AssetsPath ?? throw new IOException("No project is open.");
        RequireWritable(db, root, entry);
        EchoObject document = ReadDocument(File.ReadAllBytes(db.GetEntryAbsolutePath(entry) + ".meta"));
        RequireIdentity(document, entry.Guid, entry.SourceMetaImporterType ?? entry.ImporterType);
        if (document.TryGet("labels", out var labels))
        {
            if (labels.TagType != EchoType.List) throw new InvalidDataException("The source labels field is malformed.");
            foreach (var label in labels.List)
                if (label.TagType != EchoType.String) throw new InvalidDataException("The source labels list is malformed.");
        }
        var session = new AssetLabelEditSession(db, root, entry, document);
        db.SetEntryLabels(entry, session.Labels);
        return session;
    }

    private static void RequireWritable(EditorAssetBackend db, string root, AssetEntry entry)
    {
        if (!ReferenceEquals(EditorAssetBackend.Instance, db) || root != Project.Current?.AssetsPath)
            throw new IOException("The project changed. Reselect the asset.");
        if (Application.IsPlaying) throw new IOException("Exit Play mode before editing labels.");
        if (entry.Path.Replace('\\', '/').StartsWith("Packages/", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Package labels are read-only.");
        string path = Path.GetFullPath(db.GetEntryAbsolutePath(entry));
        string prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Package labels are read-only.");
        if (entry.Guid == Guid.Empty || !ReferenceEquals(db.GetEntry(entry.Guid), entry)
            || !(entry.IsFolder ? Directory.Exists(path) : File.Exists(path)))
            throw new IOException("The source asset is missing or changed. Reselect it.");
    }

    internal static EchoObject ReadDocument(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        EchoObject document = EchoObject.ReadFromString(reader.ReadToEnd());
        if (document.TagType != EchoType.Compound) throw new InvalidDataException("The source meta is not a document.");
        return document;
    }

    private static void RequireIdentity(EchoObject document, Guid guid, string importer)
    {
        if (!document.TryGet("guid", out var id) || id.TagType != EchoType.String
            || !Guid.TryParse(id.StringValue, out var parsed) || parsed != guid
            || !document.TryGet("importer", out var source) || source.TagType != EchoType.String
            || string.IsNullOrWhiteSpace(source.StringValue) || source.StringValue != importer)
            throw new InvalidDataException("The source meta identity changed. Reselect the asset.");
    }

    private static string[] ReadLabels(EchoObject document)
    {
        if (!document.TryGet("labels", out var field) || field.TagType != EchoType.List) return Array.Empty<string>();
        var labels = new List<string>(field.List.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var label in field.List)
            if (label.TagType == EchoType.String && !string.IsNullOrWhiteSpace(label.StringValue) && seen.Add(label.StringValue))
                labels.Add(label.StringValue);
        return labels.ToArray();
    }

    public bool Add(string label)
    {
        label = label.Trim();
        if (label.Length == 0) { Error = "Enter a label name."; return false; }
        for (int i = 0; i < Labels.Length; i++)
            if (string.Equals(Labels[i], label, StringComparison.OrdinalIgnoreCase)) { Error = "This label already exists."; return false; }
        var values = new string[Labels.Length + 1];
        Labels.CopyTo(values, 0);
        values[^1] = label;
        return Change(values);
    }

    public bool Remove(string label)
    {
        int index = -1;
        for (int i = 0; i < Labels.Length; i++)
            if (string.Equals(Labels[i], label, StringComparison.OrdinalIgnoreCase)) { index = i; break; }
        if (index < 0) return false;
        var values = new string[Labels.Length - 1];
        Array.Copy(Labels, 0, values, 0, index);
        Array.Copy(Labels, index + 1, values, index, Labels.Length - index - 1);
        return Change(values);
    }

    private bool Change(string[] labels)
    {
        EchoObject? before = _expected?.Clone();
        EchoObject? after = null;
        if (labels.Length > 0)
        {
            after = EchoObject.NewList();
            foreach (string label in labels) after.ListAdd(new EchoObject(label));
        }
        if (!Write(before, after)) return false;
        Undo.RegisterAssetAction("Change Asset Labels",
            () => Replay(after, before), () => Replay(before, after));
        return true;
    }

    private void Replay(EchoObject? expected, EchoObject? replacement)
    {
        if (!Write(expected, replacement)) Debug.LogWarning("Asset labels unchanged: " + Error);
    }

    private bool Write(EchoObject? expected, EchoObject? replacement)
    {
        try
        {
            if (!_backend.TryGetTarget(out var db)) throw new IOException("The project closed.");
            var entry = db.GetEntry(_guid) ?? throw new IOException("The asset is no longer indexed.");
            if (!Matches(db, entry)) throw new IOException("The label target changed. Reselect the asset.");
            RequireWritable(db, _assetsRoot, entry);
            byte[] bytes = File.ReadAllBytes(_metaPath);
            EchoObject document = ReadDocument(bytes);
            RequireIdentity(document, _guid, _metaImporter);
            document.TryGet("labels", out var current);
            if (!(current?.Equals(expected) ?? expected == null))
                throw new IOException("Labels changed externally. Reload Labels before editing.");
            if (replacement == null) document.Remove("labels");
            else document["labels"] = replacement.Clone();
            byte[] saved = Encoding.UTF8.GetBytes(document.WriteToString());
            string tempPath = _metaPath + ".labels-" + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(tempPath, saved);
                if (!bytes.AsSpan().SequenceEqual(File.ReadAllBytes(_metaPath)))
                    throw new IOException("The meta changed while saving. Reload Labels and retry.");
                File.Move(tempPath, _metaPath, overwrite: true);
            }
            finally { if (File.Exists(tempPath)) File.Delete(tempPath); }
            _expected = replacement?.Clone();
            Labels = ReadLabels(document);
            db.SetEntryLabels(entry, Labels);
            db.RegisterInternalWrite(_metaPath);
            db.SaveMetadataIndex();
            Error = null;
            return true;
        }
        catch (Exception ex)
        { Error = ex.Message; return false; }
    }
}
