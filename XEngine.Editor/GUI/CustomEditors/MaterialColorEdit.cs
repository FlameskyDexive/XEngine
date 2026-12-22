using System;
using System.Collections.Generic;
using System.IO;
using XEngine.Echo;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Projects;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Rendering.Shaders;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.Inspector;

/// <summary>One color-picker gesture, with field-only history and current asset identity after reimport.</summary>
internal sealed class MaterialColorEdit : IInputEditSession
{
    private readonly record struct Value(bool Stored, bool Overridden, Color Color)
    {
        internal static Value Capture(Material m, string name) => new(m._properties.HasColor(name), m.IsOverridden(name),
            m._properties.HasColor(name) ? m._properties.GetColor(name) : default);
        internal void Restore(Material m, string name)
        {
            if (Overridden) m.SetColor(name, Color);
            else { m.RevertProperty(name); if (Stored) m._properties.SetColor(name, Color); }
        }
    }

    private static readonly List<MaterialColorEdit> s_active = new();
    private readonly WeakReference<Material> _runtime;
    private readonly WeakReference<EditorAssetBackend>? _backend;
    private readonly WeakReference<Shader> _runtimeShader;
    private readonly Guid _guid, _shaderGuid;
    private readonly string _name, _label, _materialName;
    private readonly string? _root, _path, _importer, _metaImporter;
    private byte[]? _source;
    private WeakReference<Material> _observed;
    private readonly Value _before;
    private Value _after;
    private Func<bool>? _canEdit;
    private Action<Material>? _changed;
    private ColorFieldEditSession? _ui;
    private bool _complete, _reset;

    internal MaterialColorEdit(Material material, string name, Func<bool>? canEdit = null, Action<Material>? changed = null, string label = "")
    {
        for (int i = s_active.Count - 1; i >= 0; i--)
            if (s_active[i].Owns(material)) s_active[i].Complete(false);
        _runtime = new(material); _observed = new(material); _guid = material.AssetID;
        _runtimeShader = new(material.Shader!); _shaderGuid = material.ShaderRef.AssetID; _name = name;
        // Unity's MaterialProperty.ApplyProperty names the step after the property's display name.
        _label = label.Length > 0 ? label : MaterialFieldsEdit.PropertyLabel(material, name); _materialName = material.Name;
        _before = _after = Value.Capture(material, name); _canEdit = canEdit; _changed = changed;
        if (_guid != Guid.Empty)
        {
            var db = EditorAssetBackend.Instance ?? throw new IOException("No material project is open.");
            var entry = db.GetEntry(_guid) ?? throw new IOException("The material is no longer indexed.");
            _backend = new(db); _root = Project.Current?.AssetsPath; _path = entry.Path; _importer = entry.ImporterType;
            string absolute = db.GetEntryAbsolutePath(entry);
            _metaImporter = MetaFile.Read(absolute + ".meta").ImporterType; _source = File.ReadAllBytes(absolute);
        }
        s_active.Add(this); Undo.TrackAssetEdit(this);
    }

    internal ColorFieldEditSession UiSession(Paper? owner = null)
    {
        if (_ui != null) return _ui;
        OwnModal(owner);
        return _ui = new(Read, c => Change(c), () => Complete(false));
    }

    internal void OwnModal(Paper? owner)
    {
        if (owner != null) Undo.TrackAssetModal(this, owner);
    }

    private bool Owns(Material material) => _guid != Guid.Empty ? _guid == material.AssetID
        : _runtime.TryGetTarget(out var old) && ReferenceEquals(old, material);

    internal static bool SaveDeferred(Guid guid)
    {
        for (int i = 0; i < s_active.Count; i++) if (s_active[i]._guid == guid && guid != Guid.Empty) return true;
        return false;
    }

    internal static void Tick()
    {
        for (int i = s_active.Count - 1; i >= 0; i--)
        {
            var edit = s_active[i];
            // Inspector calls FlushDueSaves while rebuilding its tree. The owner field
            // can only be checked by modal.Read after that tree has been rebuilt.
            if (edit._ui is { IsOpen: false }) edit.Complete(false);
        }
    }

    private Material? Resolve(Value expected, bool validateSource = true)
    {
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
            material = AssetDatabase.Get(_guid) as Material;
            if (material == null || material.IsDisposed) return null;
            if (validateSource)
            {
            string path = Path.GetFullPath(db.GetEntryAbsolutePath(entry));
            string prefix = Path.GetFullPath(_root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase)
                || !File.Exists(path)) return null;
            var meta = MetaFile.Read(path + ".meta");
            if (meta.Guid != _guid || meta.ImporterType != _metaImporter) return null;
            byte[] bytes = File.ReadAllBytes(path);
            if (!MaterialEditorGUI.MatchesLastSavedSource(material, bytes)
                || (_observed.TryGetTarget(out var old) && ReferenceEquals(old, material) && _source != null && !bytes.AsSpan().SequenceEqual(_source)))
            { MaterialEditorGUI.CancelPendingSave(material); db.Reimport(_guid); return null; }
            _source = bytes; _observed.SetTarget(material);
            }
        }
        var shader = material.Shader;
        if (shader == null || shader.IsDisposed || (_shaderGuid != Guid.Empty ? shader.AssetID != _shaderGuid
            : !_runtimeShader.TryGetTarget(out var original) || !ReferenceEquals(original, shader))) return null;
        bool found = false;
        foreach (var p in shader.Properties) if (p.Name == _name && p.PropertyType == ShaderPropertyType.Color) { found = true; break; }
        return found && Value.Capture(material, _name) == expected ? material : null;
    }

    private Color Effective(Material material)
    {
        if (material._properties.HasColor(_name)) return material._properties.GetColor(_name);
        foreach (var p in material.Shader.Properties) if (p.Name == _name) return (Color)p;
        return default;
    }

    internal Color? Read()
    {
        if (_complete || _canEdit?.Invoke() == false) return null;
        try { var material = Resolve(_after, validateSource: false); return material == null ? null : Effective(material); }
        catch { return null; }
    }

    internal bool Change(Color color)
    {
        if (_complete || _canEdit?.Invoke() == false || !float.IsFinite(color.R) || !float.IsFinite(color.G)
            || !float.IsFinite(color.B) || !float.IsFinite(color.A)) return false;
        try
        {
            var material = Resolve(_after); if (material == null || Effective(material).Equals(color)) return false;
            var next = new Value(true, true, color);
            MarkDirty(material); next.Restore(material, _name); _after = next; _changed?.Invoke(material); return true;
        }
        catch (Exception ex) { Debug.LogWarning("Material color unchanged: " + ex.Message); return false; }
    }

    internal bool Revert()
    {
        if (_complete || _canEdit?.Invoke() == false) return false;
        try
        {
            var material = Resolve(_after); if (material == null || !_after.Overridden) return false;
            MarkDirty(material); material.RevertProperty(_name); _after = Value.Capture(material, _name); _reset = true;
            _changed?.Invoke(material); return true;
        }
        catch (Exception ex) { Debug.LogWarning("Material color unchanged: " + ex.Message); return false; }
    }

    private void MarkDirty(Material material)
    {
        if (_backend == null) return;
        var doc = EchoObject.ReadFromString(System.Text.Encoding.UTF8.GetString(_source!));
        Guid sourceShader = Guid.Parse(doc["_shader"]["AssetID"].StringValue);
        MaterialEditorGUI.MarkShaderDirty(material, sourceShader); // Same source/meta guard protects every color save.
    }

    public void Apply(Action mutation) { if (!_complete && Read().HasValue) mutation(); }

    public void Complete(bool cancel)
    {
        if (_complete) return;
        var step = Finish(cancel);
        if (step != null)
            Undo.RegisterAssetAction(MaterialFieldsEdit.StepName(_reset ? "Reset" : "Modify", _label, _materialName),
                step.Value.Undo, step.Value.Redo, affectsScene: step.Value.InScene);
    }

    internal bool InScene => _runtime.TryGetTarget(out var held) && MaterialFieldsEdit.HeldInScene(held);
    internal string Label => _label;
    internal bool IsReset => _reset;

    /// <summary>Closes the gesture and returns what a step over it does; null when it changed nothing
    /// or was cancelled, in which case the colour is put back.</summary>
    internal (Action Undo, Action Redo, bool InScene)? Finish(bool cancel)
    {
        if (_complete) return null;
        _complete = true; s_active.Remove(this); Undo.UntrackAssetEdit(this);
        _ui = null; _canEdit = null; _changed = null;
        if (_before == _after) return null;
        if (cancel) { Restore(_after, _before); return null; }
        Value before = _before, after = _after;
        // A material a scene renderer holds inline is saved with the scene, like a component's property.
        bool inScene = InScene;
        if (inScene) EditorSceneManager.MarkDirty();
        return (() => Restore(after, before), () => Restore(before, after), inScene);
    }

    private void Restore(Value expected, Value replacement)
    {
        try
        {
            var material = Resolve(expected); if (material == null) return;
            MarkDirty(material); replacement.Restore(material, _name);
        }
        catch (Exception ex) { Debug.LogWarning("Material color unchanged: " + ex.Message); }
    }
}
