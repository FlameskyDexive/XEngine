using System;
using System.Collections.Generic;
using System.IO;
using XEngine.Echo;
using XEngine.Editor.Core;
using XEngine.Editor.Projects;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Inspector;

/// <summary>Field-scoped material edits that survive asset reimport without retaining GPU resources.</summary>
internal sealed class MaterialShaderUndo
{
    private readonly record struct ShaderIdentity(Guid Guid, WeakReference<Shader>? Instance, bool Unresolved)
    {
        internal static ShaderIdentity Capture(Shader? shader, Guid guid) => new(guid, shader == null ? null : new(shader), shader == null);
        internal Shader? Resolve() => Guid != System.Guid.Empty ? AssetDatabase.Get(Guid) as Shader
            : Instance != null && Instance.TryGetTarget(out var shader) && !shader.IsDisposed ? shader : null;
        internal bool Matches(Material material) => Guid != System.Guid.Empty ? material.ShaderRef.AssetID == Guid
            : Unresolved ? material.ShaderRef.AssetID == System.Guid.Empty && material.Shader == null
            : Instance != null && Instance.TryGetTarget(out var target) && ReferenceEquals(target, material.Shader);
        internal AssetRef<Shader> Reference(Shader? shader) => shader != null ? new(shader) : new(Guid);
    }

    private readonly WeakReference<Material> _runtime;
    private readonly WeakReference<EditorAssetBackend>? _backend;
    private readonly Guid _guid;
    private readonly string? _root, _relativePath, _importer, _metaImporter;
    private readonly ShaderIdentity _before, _after;
    private WeakReference<Material> _observedMaterial;
    private byte[]? _observedSource;

    private MaterialShaderUndo(Material material, Shader? before, Shader after)
    {
        _runtime = new(material); _observedMaterial = new(material); _guid = material.AssetID;
        _before = ShaderIdentity.Capture(before, material.ShaderRef.AssetID); _after = ShaderIdentity.Capture(after, after.AssetID);
        if (_guid == Guid.Empty) return;
        var db = EditorAssetBackend.Instance ?? throw new IOException("No material asset database is open.");
        var entry = db.GetEntry(_guid) ?? throw new IOException("The material is no longer indexed.");
        _backend = new(db); _root = Project.Current?.AssetsPath;
        _relativePath = entry.Path; _importer = entry.ImporterType;
        _metaImporter = MetaFile.Read(db.GetEntryAbsolutePath(entry) + ".meta").ImporterType;
        _observedSource = File.ReadAllBytes(db.GetEntryAbsolutePath(entry));
    }

    internal static bool Change(Material material, AssetRef<Shader> value)
    {
        if (material.IsDisposed || OrigamiUI.Origami.IsReadOnly) return false;
        var before = material.Shader; var after = value.Res;
        if (after == null || after.IsDisposed || material.ShaderRef == value) return false;
        try
        {
            var action = new MaterialShaderUndo(material, before, after);
            if (!action.Apply(action._before, action._after)) return false;
            // Unity's MaterialEditor.OnShaderChanged: Undo.RecordObject(material, "Assign shader").
            Undo.RegisterAssetAction("Assign shader",
                () => action.Apply(action._after, action._before),
                () => action.Apply(action._before, action._after));
            return true;
        }
        catch (Exception ex)
        { Debug.LogWarning("Material Shader unchanged: " + ex.Message); return false; }
    }

    /// <summary>Assigns the shader to every material selected together, as one undo step.</summary>
    internal static bool ChangeAll(IReadOnlyList<Material> materials, AssetRef<Shader> value)
    {
        if (OrigamiUI.Origami.IsReadOnly) return false;
        Shader? after = value.Res;
        if (after == null || after.IsDisposed) return false;
        var undo = new List<Action>();
        var redo = new List<Action>();
        try
        {
            for (int i = 0; i < materials.Count; i++)
            {
                Material material = materials[i];
                if (material.IsDisposed || material.ShaderRef == value) continue;
                var action = new MaterialShaderUndo(material, material.Shader, after);
                if (!action.Apply(action._before, action._after)) continue;
                undo.Add(() => action.Apply(action._after, action._before));
                redo.Add(() => action.Apply(action._before, action._after));
            }
        }
        catch (Exception ex)
        { Debug.LogWarning("Material Shader unchanged: " + ex.Message); }
        if (undo.Count == 0) return false;
        Undo.RegisterAssetAction("Assign shader",
            () => { for (int i = undo.Count - 1; i >= 0; i--) undo[i](); },
            () => { for (int i = 0; i < redo.Count; i++) redo[i](); });
        return true;
    }

    private bool Apply(ShaderIdentity expected, ShaderIdentity replacement)
    {
        try
        {
            Material? material;
            Guid sourceShader = Guid.Empty;
            if (_backend == null)
            {
                if (!_runtime.TryGetTarget(out material) || material.IsDisposed) return false;
            }
            else
            {
                if (!_backend.TryGetTarget(out var db) || !ReferenceEquals(EditorAssetBackend.Instance, db)
                    || _root == null || _root != Project.Current?.AssetsPath)
                    throw new IOException("The material project changed.");
                var entry = db.GetEntry(_guid);
                if (entry == null || entry.Path != _relativePath || entry.ImporterType != _importer)
                    throw new IOException("The material source identity changed.");
                string path = Path.GetFullPath(db.GetEntryAbsolutePath(entry));
                string prefix = Path.GetFullPath(_root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(Path.GetExtension(path), ".mat", StringComparison.OrdinalIgnoreCase)
                    || !File.Exists(path)) throw new IOException("The material source is missing or read-only.");
                var meta = MetaFile.Read(path + ".meta");
                if (meta.Guid != _guid || meta.ImporterType != _metaImporter)
                    throw new IOException("The material meta identity changed.");
                material = AssetDatabase.Get(_guid) as Material;
                if (material == null || material.IsDisposed) throw new IOException("The material is unavailable.");
                byte[] source = File.ReadAllBytes(path);
                if (!MaterialEditorGUI.MatchesLastSavedSource(material, source)
                    || (_observedMaterial.TryGetTarget(out var observed) && ReferenceEquals(observed, material)
                    && _observedSource != null && !source.AsSpan().SequenceEqual(_observedSource)))
                {
                    MaterialEditorGUI.CancelPendingSave(material);
                    throw new IOException("The material source changed externally. Reload the material.");
                }
                var doc = EchoObject.ReadFromString(File.ReadAllText(path));
                if (!doc.TryGet("_shader", out var field) || !field.TryGet("AssetID", out var id)
                    || !Guid.TryParse(id.StringValue, out sourceShader)) throw new IOException("The source Shader is malformed.");
                if (sourceShader != expected.Guid && MaterialEditorGUI.PendingShaderSource(material) != sourceShader)
                {
                    MaterialEditorGUI.CancelPendingSave(material);
                    throw new IOException("The source Shader changed externally. Reload the material.");
                }
                if (replacement.Guid == Guid.Empty && !replacement.Unresolved) throw new IOException("A saved material requires an indexed Shader.");
                _observedSource = source;
                _observedMaterial.SetTarget(material);
            }
            if (!expected.Matches(material)) throw new IOException("The current material Shader changed.");
            var shader = replacement.Resolve();
            if ((shader == null || shader.IsDisposed) && !replacement.Unresolved) throw new IOException("The Shader is unavailable.");
            if (shader != null) material.Shader = shader;
            else material.RestoreShaderReference(replacement.Reference(null));
            try { MaterialEditorGUI.MarkShaderDirty(material, sourceShader); }
            catch { material.RestoreShaderReference(expected.Reference(expected.Resolve())); throw; }
            return true;
        }
        catch (Exception ex)
        { Debug.LogWarning("Material Shader unchanged: " + ex.Message); return false; }
    }
}
