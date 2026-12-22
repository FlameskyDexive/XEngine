// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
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

/// <summary>
/// One Inspector gesture on a material's scalar fields, with field-only history and the current asset
/// identity after a reimport. A field is a float, int or vector entry of the material's property state;
/// a gesture also remembers the user keywords and the render queue, which drawers such as Toggle and
/// Surface Type change alongside their field. Like <see cref="MaterialColorEdit"/>, whose machinery it
/// mirrors: saving reimports a material and replaces the instance, so history resolves the asset again
/// and writes back only what the gesture owns.
/// </summary>
internal sealed class MaterialFieldsEdit : IMaterialFieldsGesture
{
    // The control factories of each field, built once per material instance and surface.
    private static readonly ConditionalWeakTable<Paper, ConditionalWeakTable<Material, Dictionary<(string Label, string Field, bool Titled), FieldFactories>>> s_factories = new();
    private static readonly Func<object, bool> s_ownsSnapshotTarget = OwnsSnapshotTarget;
    private static readonly List<MaterialFieldsEdit> s_active = new();
    private readonly WeakReference<Paper>? _paper;
    private readonly WeakReference<Material> _runtime;
    private readonly WeakReference<EditorAssetBackend>? _backend;
    private readonly WeakReference<Shader> _runtimeShader;
    private readonly Guid _guid, _shaderGuid;
    private readonly string _description, _label;
    private readonly string[] _fields;
    private readonly bool _titled, _pointer, _inScene;
    private readonly int _control;
    private readonly long _selection;
    private readonly string? _root, _path, _importer, _metaImporter;
    private byte[]? _source;
    private WeakReference<Material> _observed;
    private readonly State _before;
    private State _after;
    private bool _complete;
    // Set when the gesture is one material's part of a gesture on several selected materials.
    private MaterialFieldsEditGroup? _group;

    private const string Modify = "Modify", ResetVerb = "Reset";

    internal bool IsComplete => _complete;
    bool IMaterialFieldsGesture.IsComplete => _complete;
    internal bool OwnsField(string field) => Array.IndexOf(_fields, field) >= 0;
    internal bool InScene => _inScene;
    internal MaterialFieldsEditGroup? Group => _group;

    private MaterialFieldsEdit(Paper? paper, Material material, string verb, string label, string[] fields, bool titled, bool pointer)
    {
        for (int i = s_active.Count - 1; i >= 0; i--)
            if (s_active[i].Owns(material)) s_active[i].Complete(false);
        _paper = paper == null ? null : new(paper); _pointer = pointer;
        _control = paper == null ? 0 : pointer ? paper.ActiveElementId : paper.FocusedElementId;
        _selection = Selection.ChangeVersion;
        _runtime = new(material); _observed = new(material); _guid = material.AssetID;
        _runtimeShader = new(material.Shader!); _shaderGuid = material.ShaderRef.AssetID;
        _fields = fields; _label = label; _titled = titled;
        _description = StepName(verb, label, material.Name, titled);
        _before = _after = State.Capture(material, fields);
        _inScene = HeldInScene(material);
        if (_guid != Guid.Empty)
        {
            var db = EditorAssetBackend.Instance ?? throw new IOException("No material project is open.");
            var entry = db.GetEntry(_guid) ?? throw new IOException("The material is no longer indexed.");
            _backend = new(db); _root = Project.Current?.AssetsPath; _path = entry.Path; _importer = entry.ImporterType;
            string absolute = db.GetEntryAbsolutePath(entry);
            _metaImporter = MetaFile.Read(absolute + ".meta").ImporterType; _source = File.ReadAllBytes(absolute);
        }
        s_active.Add(this); Undo.TrackAssetEdit(this); Undo.TrackAssetFieldOwner(this, s_ownsSnapshotTarget);
    }

    /// <summary>Unity's name for a step on a material: "<verb> <label> of <material>". The rows of the
    /// Surface and Advanced Options name the target by its title instead, as MaterialEditor's
    /// RegisterPropertyChangeUndo does: "Modify Surface Type of Anbi (Material)".</summary>
    internal static string StepName(string verb, string label, string materialName, bool titled = false)
        => $"{verb} {label} of {materialName}{(titled ? " (Material)" : "")}";

    /// <summary>Unity's target title for several selected materials (<see cref="MaterialEditor"/>:
    /// <c>targets.Length + " Materials"</c>); a step on them has no "(Material)" suffix.</summary>
    internal static string StepName(string verb, string label, IReadOnlyList<Material> materials)
        => $"{verb} {label} of {materials.Count} Materials";

    /// <summary>The name a property is shown under: its display name, or its reference name when it has none.</summary>
    internal static string PropertyLabel(Material material, string name)
    {
        var shader = material.Shader;
        if (shader != null)
            foreach (ShaderProperty property in shader.Properties)
                if (property.Name == name && !string.IsNullOrEmpty(property.DisplayName)) return property.DisplayName;
        return name;
    }

    private bool Owns(Material material) => _guid != Guid.Empty ? _guid == material.AssetID
        : _runtime.TryGetTarget(out var old) && ReferenceEquals(old, material);

    /// <summary>True while the control still holds the gesture: the field has the focus, the drag the
    /// pointer, and the selection has not moved on.</summary>
    private bool InUse()
    {
        if (_paper == null || !_paper.TryGetTarget(out var paper) || _selection != Selection.ChangeVersion) return false;
        return _control != 0 && _control == (_pointer ? paper.ActiveElementId : paper.FocusedElementId);
    }

    /// <summary>The gesture being made on <paramref name="material"/>, or null.</summary>
    internal static MaterialFieldsEdit? Active(Material material)
    {
        for (int i = 0; i < s_active.Count; i++)
            if (s_active[i].Owns(material)) return s_active[i];
        return null;
    }

    /// <summary>True while a gesture on the material is open: saving now would reimport it mid-gesture.</summary>
    internal static bool SaveDeferred(Material material)
    {
        var edit = Active(material);
        return edit != null && edit._guid != Guid.Empty;
    }

    /// <summary>Opens a gesture on the material's field for the control of <paramref name="paper"/> that
    /// has the focus, or the pointer with <paramref name="pointer"/>. A gesture that control already
    /// opened on the same field continues; any other gesture on the material is completed as its own step.</summary>
    internal static MaterialFieldsEdit Begin(Paper paper, Material material, string label, string field, bool titled = false, bool pointer = false)
    {
        var open = Active(material);
        if (open != null && open.OwnsField(field) && open.InUse()) return open;
        return new MaterialFieldsEdit(paper, material, Modify, label, [field], titled, pointer);
    }

    /// <summary>The same, or null when the material cannot be edited.</summary>
    internal static MaterialFieldsEdit? Open(Paper paper, Material material, string label, string field, bool titled = false, bool pointer = false)
    {
        try { return Begin(paper, material, label, field, titled, pointer); }
        catch (Exception ex) { Debug.LogWarning("Material value unchanged: " + ex.Message); return null; }
    }

    /// <summary>Opens a gesture that is one material's part of <paramref name="group"/>: completing any
    /// part completes the whole group as one step.</summary>
    internal static MaterialFieldsEdit Join(Paper? paper, Material material, string label, string[] fields, bool titled, bool pointer,
        MaterialFieldsEditGroup group)
    {
        var edit = new MaterialFieldsEdit(paper, material, Modify, label, fields, titled, pointer);
        edit._group = group;
        return edit;
    }

    /// <summary>The gesture that continues this one after its control was considered done. Gestures a
    /// control opens hold a single field.</summary>
    private MaterialFieldsEdit? Reopen()
    {
        if (_runtime.TryGetTarget(out var material) && !material.IsDisposed && _paper != null && _paper.TryGetTarget(out var paper))
            return Open(paper, material, _label, _fields[0], _titled, _pointer);
        return null;
    }

    IMaterialFieldsGesture? IMaterialFieldsGesture.Reopen() => _group != null ? ((IMaterialFieldsGesture)_group).Reopen() : Reopen();

    /// <summary>True while the control still holds the gesture, for the group the gesture is part of.</summary>
    internal bool HeldByControl => InUse();

    internal bool TryGetMaterial(out Material? material)
    {
        material = null;
        if (_guid != Guid.Empty)
        {
            if (_backend == null || !_backend.TryGetTarget(out var db) || !ReferenceEquals(db, EditorAssetBackend.Instance)) return false;
            material = AssetDatabase.Get(_guid) as Material;
        }
        else if (_runtime.TryGetTarget(out var runtime)) material = runtime;
        return material != null && !material.IsDisposed;
    }

    /// <summary>Applies a one-step change and records it as a single undo step.</summary>
    internal static bool Change(Material material, string label, Action<Material> mutation, string[] fields, bool titled = false)
        => Commit(material, Modify, label, mutation, fields, titled);

    /// <summary>Puts a property back to its shader default as one undo step, named "Reset <label> of <material>".</summary>
    internal static bool Reset(Material material, string label, Action<Material> mutation, string[] fields)
        => Commit(material, ResetVerb, label, mutation, fields, titled: false);

    private static bool Commit(Material material, string verb, string label, Action<Material> mutation, string[] fields, bool titled)
    {
        var edit = TryCreate(null, material, verb, label, fields, titled, pointer: false);
        if (edit == null) return false;
        bool changed = edit.Apply(mutation);
        edit.Complete(false);
        return changed;
    }

    /// <summary>Applies a change to one field. A gesture the field's control has open (a slider drag, a
    /// focused numeric field) takes the change; on its own the change is one undo step.</summary>
    internal static bool Set(Material material, string label, Action<Material> mutation, string field, bool titled = false)
    {
        var open = Active(material);
        if (open != null && open.OwnsField(field) && open.InUse()) return open.Apply(mutation);
        return Commit(material, Modify, label, mutation, [field], titled);
    }

    /// <summary>Closes the gesture on the material, recording it when it changed anything.</summary>
    internal static void End(Material material) => Active(material)?.Complete(false);

    /// <summary>Closes the gestures whose control is done with them: the field lost the focus or the drag
    /// released, also when the control vanished without reporting. A typed value is one step however long
    /// its field keeps the focus, like a component's numeric field.</summary>
    internal static void Tick()
    {
        for (int i = s_active.Count - 1; i >= 0; i--)
            if (!s_active[i].InUse()) s_active[i].Complete(false);
    }

    private static MaterialFieldsEdit? TryCreate(Paper? paper, Material material, string verb, string label, string[] fields, bool titled, bool pointer)
    {
        try { return new MaterialFieldsEdit(paper, material, verb, label, fields, titled, pointer); }
        catch (Exception ex) { Debug.LogWarning("Material value unchanged: " + ex.Message); return null; }
    }

    /// <summary>Makes the controls drawn in the scope edit the material's field through a gesture: a
    /// typed or scrubbed value stays one gesture until its control is done with it, instead of the
    /// component's own numeric history. While the Inspector shows several selected materials, the
    /// gesture is on all of them.</summary>
    internal static FieldScope Fields(Paper paper, Material material, string label, string field, bool titled = false)
    {
        if (MaterialPropertyDrawer.Targets is { Count: > 1 } targets)
        {
            // The selected materials are captured here: Paper starts a control's edit before the Inspector
            // draws it again, when the scope that names them is not active.
            return new(
                () => new FieldSession(MaterialFieldsEditGroup.Open(paper, targets, label, [field], titled)),
                () => new FieldSession(MaterialFieldsEditGroup.Open(paper, targets, label, [field], titled, pointer: true)));
        }
        var fields = s_factories.GetValue(paper, static _ => new()).GetValue(material, static _ => new());
        if (!fields.TryGetValue((label, field, titled), out var factories))
            fields.Add((label, field, titled), factories = new(paper, material, label, field, titled));
        return new(factories.Text, factories.Drag);
    }

    /// <summary>Replaces the numeric control factories for a scope, as <see cref="Undo.BeginNumericFields(object, Paper)"/>
    /// does for a component.</summary>
    internal readonly struct FieldScope : IDisposable
    {
        private readonly Func<ITextInputEditSession>? _text;
        private readonly Func<IInputEditSession>? _drag;

        internal FieldScope(Func<ITextInputEditSession> text, Func<IInputEditSession> drag)
        {
            _text = NumericSubmit.EditSessionFactory; _drag = NumericSubmit.DragEditSessionFactory;
            if (Application.IsPlaying) return;
            NumericSubmit.EditSessionFactory = text; NumericSubmit.DragEditSessionFactory = drag;
        }

        public void Dispose()
        {
            NumericSubmit.EditSessionFactory = _text;
            NumericSubmit.DragEditSessionFactory = _drag;
        }
    }

    private sealed class FieldFactories(Paper paper, Material material, string label, string field, bool titled)
    {
        internal readonly Func<ITextInputEditSession> Text = () => new FieldSession(Open(paper, material, label, field, titled));
        internal readonly Func<IInputEditSession> Drag = () => new FieldSession(Open(paper, material, label, field, titled, pointer: true));
    }

    private sealed class FieldSession(IMaterialFieldsGesture? gesture) : ITextInputEditSession
    {
        public void Apply(Action mutation)
        {
            // The gesture may have been closed while its control was still editing: continue in a new one.
            if (gesture is { IsComplete: true }) gesture = gesture.Reopen();
            if (gesture == null) mutation();
            else gesture.Apply(mutation);
        }

        public void Complete(bool cancel) { gesture?.Complete(cancel); gesture = null; }
    }

    /// <summary>What the open gestures own besides their materials: a renderer that holds the material,
    /// whose snapshot would carry a copy of the fields being edited.</summary>
    private static bool OwnsSnapshotTarget(object target)
    {
        for (int i = 0; i < s_active.Count; i++)
            if (s_active[i].Holds(target)) return true;
        return false;
    }

    private bool Holds(object target)
        => target is Material material ? Owns(material)
            : target is MeshRenderer mesh ? Holds(mesh.Materials)
            : target is SkinnedMeshRenderer skinned ? Holds(skinned.Materials)
            : target is VirtualGeometryRenderer geometry ? Holds(geometry.Materials)
            : false;

    private bool Holds(List<AssetRef<Material>> materials)
    {
        for (int i = 0; i < materials.Count; i++)
        {
            var reference = materials[i];
            if (_guid != Guid.Empty && reference.AssetID == _guid) return true;
            if (reference.ResWeak is { } material && Owns(material)) return true;
        }
        return false;
    }

    private static readonly List<MeshRenderer> s_meshRenderers = new();
    private static readonly List<SkinnedMeshRenderer> s_skinnedRenderers = new();
    private static readonly List<VirtualGeometryRenderer> s_geometryRenderers = new();

    /// <summary>Whether a renderer of the open scene holds the material itself rather than an asset: its
    /// state lives in the scene file, so an edit to it is an edit to the scene.</summary>
    internal static bool HeldInScene(Material material)
    {
        var scene = Scene.Current;
        if (scene == null || scene.IsDisposed || material.AssetID != Guid.Empty) return false;
        foreach (GameObject go in scene.AllObjects)
        {
            go.GetComponents(s_meshRenderers);
            for (int i = 0; i < s_meshRenderers.Count; i++) if (Holds(s_meshRenderers[i].Materials, material)) return true;
            go.GetComponents(s_skinnedRenderers);
            for (int i = 0; i < s_skinnedRenderers.Count; i++) if (Holds(s_skinnedRenderers[i].Materials, material)) return true;
            go.GetComponents(s_geometryRenderers);
            for (int i = 0; i < s_geometryRenderers.Count; i++) if (Holds(s_geometryRenderers[i].Materials, material)) return true;
        }
        return false;

        static bool Holds(List<AssetRef<Material>> materials, Material material)
        {
            for (int i = 0; i < materials.Count; i++)
                if (ReferenceEquals(materials[i].ResWeak, material)) return true;
            return false;
        }
    }

    private Material? Resolve(State expected)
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
        var shader = material.Shader;
        // The shader identity guard above already pins the property set, so the fields can be written back as they were.
        if (shader == null || shader.IsDisposed || (_shaderGuid != Guid.Empty ? shader.AssetID != _shaderGuid
            : !_runtimeShader.TryGetTarget(out var original) || !ReferenceEquals(original, shader))) return null;
        return State.Capture(material, _fields).SameAs(expected) ? material : null;
    }

    internal bool Apply(Action<Material> mutation)
    {
        if (_complete) return false;
        try
        {
            var material = Resolve(_after); if (material == null) return false;
            MarkDirty(material); mutation(material);
            _after = State.Capture(material, _fields);
            return !_before.SameAs(_after);
        }
        catch (Exception ex) { Debug.LogWarning("Material value unchanged: " + ex.Message); return false; }
    }

    private void MarkDirty(Material material)
    {
        if (_backend == null) return;
        var doc = EchoObject.ReadFromString(System.Text.Encoding.UTF8.GetString(_source!));
        Guid sourceShader = Guid.Parse(doc["_shader"]["AssetID"].StringValue);
        MaterialEditorGUI.MarkShaderDirty(material, sourceShader); // Same source/meta guard protects every value save.
    }

    public void Apply(Action mutation) { if (!_complete) mutation(); }

    public void Complete(bool cancel)
    {
        if (_complete) return;
        if (_group != null) { _group.Complete(cancel); return; }
        var step = Finish(cancel);
        if (step != null) Undo.RegisterAssetAction(_description, step.Value.Undo, step.Value.Redo, affectsScene: _inScene);
    }

    /// <summary>Closes the gesture and returns what a step over it does; null when it changed nothing
    /// or was cancelled, in which case the material is put back.</summary>
    internal (Action Undo, Action Redo)? Finish(bool cancel)
    {
        if (_complete) return null;
        _complete = true; s_active.Remove(this); Undo.UntrackAssetEdit(this);
        if (_before.SameAs(_after)) return null;
        if (cancel) { Restore(_after, _before); return null; }
        State before = _before, after = _after;
        // A material a scene renderer holds inline is saved with the scene, like a component's property.
        if (_inScene) EditorSceneManager.MarkDirty();
        return (() => Restore(after, before), () => Restore(before, after));
    }

    private void Restore(State expected, State replacement)
    {
        try
        {
            var material = Resolve(expected); if (material == null) return;
            MarkDirty(material); replacement.Restore(material);
        }
        catch (Exception ex) { Debug.LogWarning("Material value unchanged: " + ex.Message); }
    }

    private enum Kind { None, Float, Int, Vector2, Vector3, Vector4 }

    private readonly record struct Field(bool Stored, bool Overridden, Kind Kind, Float4 Value)
    {
        internal static Field Capture(Material m, string name)
        {
            var p = m._properties;
            bool overridden = m.IsOverridden(name);
            if (p.HasFloat(name)) return new(true, overridden, Kind.Float, new Float4(p.GetFloat(name), 0, 0, 0));
            if (p.HasInt(name)) return new(true, overridden, Kind.Int, new Float4(p.GetInt(name), 0, 0, 0));
            if (p.HasVector2(name)) { Float2 v = p.GetVector2(name); return new(true, overridden, Kind.Vector2, new Float4(v.X, v.Y, 0, 0)); }
            if (p.HasVector3(name)) { Float3 v = p.GetVector3(name); return new(true, overridden, Kind.Vector3, new Float4(v.X, v.Y, v.Z, 0)); }
            if (p.HasVector4(name)) return new(true, overridden, Kind.Vector4, p.GetVector4(name));
            return new(false, overridden, Kind.None, default);
        }

        /// <summary>Puts the entry back as it was: absent, present without counting as an override, or
        /// present as the user's value.</summary>
        internal void Restore(Material m, string name)
        {
            if (!Stored) { m.RevertProperty(name); return; }
            if (!Overridden)
            {
                m.RevertProperty(name); Write(m, name); m._overrides.Remove(name);
                return;
            }
            Write(m, name);
        }

        private void Write(Material m, string name)
        {
            switch (Kind)
            {
                case Kind.Float: m.SetFloat(name, Value.X); break;
                case Kind.Int: m.SetInt(name, (int)Value.X); break;
                case Kind.Vector2: m.SetVector(name, new Float2(Value.X, Value.Y)); break;
                case Kind.Vector3: m.SetVector(name, new Float3(Value.X, Value.Y, Value.Z)); break;
                case Kind.Vector4: m.SetVector(name, Value); break;
            }
        }

        internal bool SameAs(Field other)
            => Stored == other.Stored && Overridden == other.Overridden && Kind == other.Kind
                && Value.X == other.Value.X && Value.Y == other.Value.Y && Value.Z == other.Value.Z && Value.W == other.Value.W;
    }

    /// <summary>What a gesture owns: its fields' entries, the user keywords and the render queue.</summary>
    private sealed class State
    {
        internal readonly Dictionary<string, Field> Fields = new(StringComparer.Ordinal);
        internal string[] Keywords;
        internal int RenderQueue;

        private State() => Keywords = [];

        internal static State Capture(Material material, string[] fields)
        {
            var state = new State { Keywords = SortedKeywords(material), RenderQueue = material.RenderQueue };
            foreach (string name in fields) state.Fields[name] = Field.Capture(material, name);
            return state;
        }

        internal bool SameAs(State other)
        {
            if (RenderQueue != other.RenderQueue || Keywords.Length != other.Keywords.Length
                || Fields.Count != other.Fields.Count) return false;
            for (int i = 0; i < Keywords.Length; i++)
                if (Keywords[i] != other.Keywords[i]) return false;
            foreach (var (name, field) in Fields)
                if (!other.Fields.TryGetValue(name, out Field otherField) || !field.SameAs(otherField)) return false;
            return true;
        }

        internal void Restore(Material material)
        {
            foreach (var (name, field) in Fields) field.Restore(material, name);
            material.RenderQueue = RenderQueue;
            foreach (string keyword in SortedKeywords(material))
                if (Array.IndexOf(Keywords, keyword) < 0) material.DisableKeyword(keyword);
            foreach (string keyword in Keywords)
                if (!material.IsKeywordEnabled(keyword)) material.EnableKeyword(keyword);
        }

        private static string[] SortedKeywords(Material material)
        {
            var keywords = material._userKeywords.ToArray();
            Array.Sort(keywords, StringComparer.Ordinal);
            return keywords;
        }
    }
}
