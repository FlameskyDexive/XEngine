using System;
using System.Collections.Generic;
using System.IO;
using XEngine.Echo;
using XEngine.Editor.Core;
using XEngine.Editor.Projects;
using XEngine.OrigamiUI;
using XEngine.Runtime;
using XEngine.Runtime.Rendering.Shaders;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Inspector;

// History and delayed selectors retain GUIDs or weak runtime identities, never an AssetRef's GPU owner.
internal readonly record struct MaterialTextureIdentity(Guid Guid, WeakReference<Texture2D>? Runtime)
{
    internal static MaterialTextureIdentity Capture(AssetRef<Texture2D> value) => new(value.AssetID,
        value.AssetID == System.Guid.Empty && value.ResWeak is { } texture ? new(texture) : null);

    internal bool Matches(AssetRef<Texture2D> value) => Guid == value.AssetID && (Guid != System.Guid.Empty
        || (Runtime == null ? value.ResWeak == null : Runtime.TryGetTarget(out var texture) && ReferenceEquals(texture, value.ResWeak)));

    internal bool TryReference(out AssetRef<Texture2D> value)
    {
        value = new(Guid);
        if (Guid != System.Guid.Empty || Runtime == null) return true;
        if (!Runtime.TryGetTarget(out var texture) || texture.IsDisposed) return false;
        value = new(texture); return true;
    }
}

/// <summary>A discrete Texture2D field transaction, also used as a guarded delayed-selector ticket.</summary>
internal sealed class MaterialTextureEdit
{
    internal readonly record struct Value(bool Stored, bool Overridden, MaterialTextureIdentity Texture)
    {
        internal static Value Capture(Material material, string name) => new(material._properties.HasTexture(name),
            material.IsOverridden(name), MaterialTextureIdentity.Capture(material._properties.GetTextureRef(name)));
        internal bool Matches(Material material, string name) => Stored == material._properties.HasTexture(name)
            && Overridden == material.IsOverridden(name) && Texture.Matches(material._properties.GetTextureRef(name));
        internal void Restore(Material material, string name, AssetRef<Texture2D> reference)
        {
            material.SetTexture(name, reference); // Invalidate runtime caches without deleting other type buckets.
            if (!Stored) material._properties._textures.Remove(name);
            if (!Overridden) material._overrides.Remove(name);
        }
    }

    private readonly WeakReference<Material> _runtime;
    private readonly WeakReference<Shader> _runtimeShader;
    private readonly WeakReference<EditorAssetBackend>? _backend;
    private readonly WeakReference<AssetBackendBase>? _assetContext;
    private readonly Guid _guid, _shaderGuid;
    private readonly string _name;
    private readonly string _label, _materialName;
    private readonly string? _root, _path, _importer, _metaImporter;
    private readonly Value _before;
    private readonly MaterialEditorGUI.SavedSourceReceipt? _saveReceipt;
    private readonly long _sourceEpoch;
    private byte[]? _source;

    internal MaterialTextureEdit(Material material, string name)
    {
        _runtime = new(material); _guid = material.AssetID; _name = name;
        // Unity's MaterialProperty.ApplyProperty names the step after the property's display name.
        _label = MaterialFieldsEdit.PropertyLabel(material, name); _materialName = material.Name;
        if (AssetDatabase.Current is { } context) _assetContext = new(context);
        _root = Project.Current?.AssetsPath;
        _runtimeShader = new(material.Shader!); _shaderGuid = material.ShaderRef.AssetID;
        _before = Value.Capture(material, name);
        if (_guid == Guid.Empty) return;
        var db = EditorAssetBackend.Instance ?? throw new IOException("No material project is open.");
        var entry = db.GetEntry(_guid) ?? throw new IOException("The material is no longer indexed.");
        _backend = new(db); _path = entry.Path; _importer = entry.ImporterType;
        _saveReceipt = MaterialEditorGUI.CaptureSavedSourceReceipt(db, _guid);
        _sourceEpoch = _saveReceipt.Epoch;
        string absolute = db.GetEntryAbsolutePath(entry);
        _metaImporter = MetaFile.Read(absolute + ".meta").ImporterType; _source = File.ReadAllBytes(absolute);
    }

    internal Material? Resolve(Value expected, out Guid sourceShader)
    {
        sourceShader = Guid.Empty;
        if (_saveReceipt != null && _saveReceipt.Epoch != _sourceEpoch) return null;
        if (_root != Project.Current?.AssetsPath || (_assetContext == null ? AssetDatabase.Current != null
            : !_assetContext.TryGetTarget(out var context) || !ReferenceEquals(context, AssetDatabase.Current))) return null;
        Material? material;
        if (_backend == null)
        {
            if (!_runtime.TryGetTarget(out material) || material.IsDisposed) return null;
        }
        else
        {
            if (!_backend.TryGetTarget(out var db) || !ReferenceEquals(db, EditorAssetBackend.Instance)
                || _root == null || _root != Project.Current?.AssetsPath) return null;
            var entry = db.GetEntry(_guid);
            if (entry == null || entry.Path != _path || entry.ImporterType != _importer) return null;
            string path = Path.GetFullPath(db.GetEntryAbsolutePath(entry));
            string prefix = Path.GetFullPath(_root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase)
                || !File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0) return null;
            var meta = MetaFile.Read(path + ".meta");
            if (meta.Guid != _guid || meta.ImporterType != _metaImporter) return null;
            material = AssetDatabase.Get(_guid) as Material;
            if (material == null || material.IsDisposed) return null;
            byte[] bytes = File.ReadAllBytes(path);
            if (_saveReceipt?.Bytes != null && !_saveReceipt.Matches(bytes)
                && _source != null && bytes.AsSpan().SequenceEqual(_source)
                && !MaterialEditorGUI.HasKnownSavedSource(material, bytes))
            {
                // A new gesture must not adopt external bytes while editing older live data.
                // Only a confirmed reload starts a new history epoch; failed imports keep rejecting.
                MaterialEditorGUI.CancelPendingSave(material);
                var result = db.ReimportWithResult(_guid);
                if (result.Status == AssetReimportStatus.Imported
                    && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)
                    && db.GetLoadedAsset(_guid) is Material refreshed)
                    MaterialEditorGUI.RestartSavedSourceReceipt(_saveReceipt, refreshed, bytes);
                return null;
            }
            if (!MaterialEditorGUI.MatchesLastSavedSource(material, bytes)
                || (_source != null && !bytes.AsSpan().SequenceEqual(_source)
                    && _saveReceipt?.Matches(bytes) != true))
            { MaterialEditorGUI.CancelPendingSave(material); return null; }
            var doc = EchoObject.ReadFromString(System.Text.Encoding.UTF8.GetString(bytes));
            if (!doc.TryGet("_shader", out var field) || !field.TryGet("AssetID", out var id)
                || !Guid.TryParse(id.StringValue, out sourceShader)) return null;
            if (sourceShader != _shaderGuid && MaterialEditorGUI.PendingShaderSource(material) != sourceShader)
            { MaterialEditorGUI.CancelPendingSave(material); return null; }
            _source = bytes;
        }
        var shader = material.Shader;
        if (shader == null || shader.IsDisposed || (_shaderGuid != Guid.Empty ? shader.AssetID != _shaderGuid
            : !_runtimeShader.TryGetTarget(out var original) || !ReferenceEquals(original, shader))) return null;
        foreach (var property in shader.Properties)
            if (property.Name == _name && property.PropertyType == ShaderPropertyType.Texture2D)
                return expected.Matches(material, _name) ? material : null;
        return null;
    }

    internal Material? Current() => Resolve(_before, out _);

    internal bool Assign(AssetRef<Texture2D> replacement, bool revert = false)
    {
        if (Origami.IsReadOnly) return false;
        try
        {
            if (!Prepare(replacement, revert, out var after, out var undo, out var redo)) return false;
            Undo.RegisterAssetAction(MaterialFieldsEdit.StepName(revert ? "Reset" : "Modify", _label, _materialName), undo, redo);
            return true;
        }
        catch (Exception ex) { Debug.LogWarning("Material texture unchanged: " + ex.Message); return false; }
    }

    /// <summary>Checks that the slot still holds what it held and writes the texture, without recording
    /// anything; returns what a step over the change does. False when nothing would change.</summary>
    private bool Prepare(AssetRef<Texture2D> replacement, bool revert, out Value after, out Action undo, out Action redo)
    {
        after = default; undo = null!; redo = null!;
        var material = Resolve(_before, out _); if (material == null) return false;
        if (revert ? !_before.Overridden : Effective(material).Matches(replacement)) return false;
        after = revert ? new Value(false, false, default) : new Value(true, true, MaterialTextureIdentity.Capture(replacement));
        if (!after.Texture.TryReference(out _)) return false;
        // Commit earlier continuous gestures only for an actual, valid discrete edit.
        Undo.CommitNumericEdits();
        if (!Apply(_before, after)) return false;
        Value applied = after;
        undo = () => Apply(applied, _before);
        redo = () => Apply(_before, applied);
        return true;
    }

    /// <summary>Assigns the texture to every material selected together, as one undo step. A material
    /// that cannot take it is left alone, as one that already holds it.</summary>
    internal static bool AssignAll(IReadOnlyList<Material> materials, string name, AssetRef<Texture2D> value, bool revert = false)
    {
        if (Origami.IsReadOnly) return false;
        var edits = new List<MaterialTextureEdit>(materials.Count);
        try
        {
            foreach (var material in materials)
            {
                if (material.IsDisposed) continue;
                edits.Add(new MaterialTextureEdit(material, name));
            }
        }
        catch (Exception ex) { Debug.LogWarning("Material texture unchanged: " + ex.Message); return false; }
        var undo = new List<Action>(edits.Count);
        var redo = new List<Action>(edits.Count);
        foreach (var edit in edits)
        {
            try
            {
                if (edit.Prepare(value, revert, out _, out var undoStep, out var redoStep))
                {
                    undo.Add(undoStep);
                    redo.Add(redoStep);
                }
            }
            catch (Exception ex) { Debug.LogWarning("Material texture unchanged: " + ex.Message); }
        }
        if (undo.Count == 0) return false;
        Undo.RegisterAssetAction(MaterialTargets.StepName(revert ? "Reset" : "Modify", edits[0]._label, materials),
            () => { for (int i = undo.Count - 1; i >= 0; i--) undo[i](); },
            () => { for (int i = 0; i < redo.Count; i++) redo[i](); });
        return true;
    }

    private MaterialTextureIdentity Effective(Material material)
    {
        if (_before.Stored) return _before.Texture;
        foreach (var property in material.Shader.Properties)
            if (property.Name == _name) return MaterialTextureIdentity.Capture(new(property.Texture2DValue));
        return default;
    }

    private bool Apply(Value expected, Value replacement)
    {
        try
        {
            var material = Resolve(expected, out Guid sourceShader);
            if (material == null || !replacement.Texture.TryReference(out var reference)) return false;
            if (_backend != null) MaterialEditorGUI.MarkShaderDirty(material, sourceShader);
            replacement.Restore(material, _name, reference);
            return true;
        }
        catch (Exception ex) { Debug.LogWarning("Material texture unchanged: " + ex.Message); return false; }
    }

    internal static bool Change(Material material, string name, AssetRef<Texture2D> value, bool revert = false)
    {
        if (material.IsDisposed) return false;
        try { return new MaterialTextureEdit(material, name).Assign(value, revert); }
        catch (Exception ex) { Debug.LogWarning("Material texture unchanged: " + ex.Message); return false; }
    }
}
