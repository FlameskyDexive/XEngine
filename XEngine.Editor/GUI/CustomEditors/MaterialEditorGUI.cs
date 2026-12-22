// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;

using XEngine.Echo;
using XEngine.Editor.GUI;
using XEngine.Editor.Projects;
using XEngine.Editor;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

using PropertyGridUtils = XEngine.Editor.GUI.PropertyGridUtils;

namespace XEngine.Editor.Inspector;

/// <summary>
/// Shared material inspector body (shader slot + property rows) with debounced auto-save
/// for disk-backed materials. Runtime-only instances stay in memory.
/// </summary>
public static class MaterialEditorGUI
{
    public const float AutoSaveDelaySeconds = 0.5f;

    private struct PendingSave
    {
        public Material Material;
        public float LastChangeTime;
        public Guid? ShaderSource;
        public ShaderSaveIdentity? ShaderIdentity;
        public bool PreserveSourceFields;
    }

    // Captured only on authoring, never during idle frame ticks.
    private sealed record ShaderSaveIdentity(WeakReference<EditorAssetBackend> Backend, string Root, string Path, string Importer, string MetaImporter, byte[] Source)
    {
        internal static ShaderSaveIdentity Capture(Material material)
        {
            var db = EditorAssetBackend.Instance ?? throw new IOException("The material project is unavailable.");
            var entry = db.GetEntry(material.AssetID) ?? throw new IOException("The material is no longer indexed.");
            return new(new(db), Project.Current!.AssetsPath, entry.Path, entry.ImporterType,
                MetaFile.Read(db.GetEntryAbsolutePath(entry) + ".meta").ImporterType,
                File.ReadAllBytes(db.GetEntryAbsolutePath(entry)));
        }

        internal bool Matches(EditorAssetBackend db, AssetEntry entry)
            => Backend.TryGetTarget(out var captured) && ReferenceEquals(captured, db)
                && Root == Project.Current?.AssetsPath && Path == entry.Path && Importer == entry.ImporterType;
    }

    private static readonly Dictionary<Guid, PendingSave> s_pending = new();
    private static readonly List<Guid> s_flushScratch = new();
    private sealed record SavedSource(byte[] Bytes);
    private static readonly ConditionalWeakTable<Material, SavedSource> s_savedSources = new();

    internal static bool MatchesLastSavedSource(Material material, byte[] source)
        => !s_savedSources.TryGetValue(material, out var saved) || source.AsSpan().SequenceEqual(saved.Bytes);

    // The file watcher may reimport an own save again after TrySave has returned.
    // Receipts belong to live history/selector tickets, not disposable Material instances.
    internal sealed class SavedSourceReceipt(EditorAssetBackend backend, Guid guid)
    {
        internal readonly WeakReference<EditorAssetBackend> Backend = new(backend);
        internal readonly Guid Guid = guid;
        internal byte[]? Bytes;
        internal long Epoch;
        internal bool Matches(byte[] source) => Bytes != null && source.AsSpan().SequenceEqual(Bytes);
    }
    private static readonly List<WeakReference<SavedSourceReceipt>> s_sourceReceipts = new();

    internal static SavedSourceReceipt CaptureSavedSourceReceipt(EditorAssetBackend backend, Guid guid)
    {
        SavedSourceReceipt? found = null;
        for (int i = s_sourceReceipts.Count - 1; i >= 0; i--)
        {
            if (!s_sourceReceipts[i].TryGetTarget(out var receipt) || !receipt.Backend.TryGetTarget(out var db))
                s_sourceReceipts.RemoveAt(i);
            else if (ReferenceEquals(db, backend) && receipt.Guid == guid) found = receipt;
        }
        if (found != null) return found;
        var created = new SavedSourceReceipt(backend, guid); s_sourceReceipts.Add(new(created)); return created;
    }

    private static void RecordSavedSource(EditorAssetBackend backend, Guid guid, byte[] bytes)
    {
        for (int i = s_sourceReceipts.Count - 1; i >= 0; i--)
        {
            if (!s_sourceReceipts[i].TryGetTarget(out var receipt) || !receipt.Backend.TryGetTarget(out var db))
                s_sourceReceipts.RemoveAt(i);
            else if (ReferenceEquals(db, backend) && receipt.Guid == guid) receipt.Bytes = bytes;
        }
    }

    internal static bool HasKnownSavedSource(Material material, byte[] source)
        => s_savedSources.TryGetValue(material, out var saved) && source.AsSpan().SequenceEqual(saved.Bytes);

    internal static void RestartSavedSourceReceipt(SavedSourceReceipt receipt, Material reloaded, byte[] source)
    {
        // Advance one shared epoch instead of retaining an unbounded chain of old receipts.
        receipt.Epoch++;
        receipt.Bytes = source;
        s_savedSources.Remove(reloaded);
        s_savedSources.Add(reloaded, new SavedSource(source));
    }

    public static bool HasPendingSaves => s_pending.Count > 0;

    public static bool IsSaveDue(float lastChangeTime, float now)
        => now - lastChangeTime >= AutoSaveDelaySeconds;

    public static void Draw(Paper paper, string id, Material material)
    {
        FlushDueSaves();
        if (material == null) return;

        DrawShader(paper, id, material);
        DrawProperties(paper, id, material);
    }

    /// <param name="targets">Several materials selected together; <paramref name="material"/> is the
    /// first of them and a change is made on all of them.</param>
    internal static void DrawShader(Paper paper, string id, Material material, bool headerControl = false,
        IReadOnlyList<Material>? targets = null)
    {
        // Capture the scope for delayed selector callbacks as well as immediate drops.
        bool readOnly = Origami.IsReadOnly;
        // Unity's HasMultipleMixedShaderValues: the Shader field shows a mixed value that cannot be changed.
        bool mixedShaders = MaterialTargets.MixedShaders(targets);
        void Changed(object? newVal)
        {
            if (readOnly || mixedShaders || material.IsDisposed) return;
            var value = (AssetRef<Shader>)newVal!;
            if (MaterialTargets.Many(targets)) MaterialShaderUndo.ChangeAll(targets!, value);
            else MaterialShaderUndo.Change(material, value);
        }
        if (headerControl)
        {
            s_headerShaderEditor.Draw(paper, $"{id}_shader", "Shader", material.ShaderRef,
                Changed, mixed: mixedShaders, compact: true, headerControl: true, canAssign: () => !material.IsDisposed && !mixedShaders);
            return;
        }

        PropertyGridUtils.DrawField(paper, $"{id}_shader", "Shader", typeof(AssetRef<Shader>), material.ShaderRef,
            Changed, 0);
    }

    private static readonly GUI.PropertyEditors.AssetRefPropertyEditor s_headerShaderEditor = new();

    /// <param name="targets">Several materials selected together: the properties are those of the first
    /// one's shader, values are reported as mixed when another differs, and a change is made on all of
    /// them. Only called when they share the shader, as Unity draws no property otherwise.</param>
    internal static void DrawProperties(Paper paper, string id, Material material, bool showHeading = true,
        IReadOnlyList<Material>? targets = null)
    {
        var shader = material.Shader;
        if (shader == null) return;

        if (showHeading) Origami.Header(paper, $"{id}_h_props", "Properties").Underline().Show();
        Action onChanged = () => MarkDirty(material);
        // Every gesture in the scope is opened on all of the materials; each of them saves on its own.
        using var scope = new MaterialPropertyDrawer.TargetsScope(targets);
        if (!MaterialTargets.Many(targets) && MaterialDebugView.IsDebug(material))
        {
            MaterialDebugView.Draw(paper, id, material, onChanged);
            return;
        }
        // Unity wraps a URP-style shader's properties in Surface Options and Advanced Options.
        bool surfaceOptions = EditorGUI.UsesCompactInspectorStyle && MaterialSurfaceOptions.IsSupported(material);
        if (surfaceOptions)
            Origami.Foldout(paper, $"{id}_surface_options", "Surface Options").DefaultExpanded(true)
                .Body(() => MaterialSurfaceOptions.DrawSurfaceOptions(paper, $"{id}_so", material, onChanged));
        MaterialPropertyDrawer.DrawProperties(paper, id, material, onChanged);
        if (surfaceOptions)
            Origami.Foldout(paper, $"{id}_advanced_options", "Advanced Options").DefaultExpanded(true)
                .Body(() => MaterialSurfaceOptions.DrawAdvancedOptions(paper, $"{id}_ao", material, onChanged));
    }

    public static void MarkDirty(Material material)
    {
        if (material == null) return;
        XEngine.Editor.GUI.Panels.SceneViewPanel.InvalidateAll();
        XEngine.Editor.GUI.Panels.GameViewPanel.ActiveInstance?.RequestRender();
        XEngine.Editor.Core.EditorApplication.Instance?.InvalidateSurface(
            XEngine.Editor.Core.EditorSurfaceDirtyReason.AssetData);
        if (material.AssetID == Guid.Empty) return;
        Guid? shaderSource = PendingShaderSource(material);
        var shaderIdentity = s_pending.TryGetValue(material.AssetID, out var pending)
            && ReferenceEquals(pending.Material, material) ? pending.ShaderIdentity : null;
        s_pending[material.AssetID] = new PendingSave
        {
            Material = material,
            LastChangeTime = Time.UnscaledTotalTime,
            ShaderSource = shaderSource,
            ShaderIdentity = shaderIdentity,
            PreserveSourceFields = s_pending.TryGetValue(material.AssetID, out var old)
                && ReferenceEquals(old.Material, material) && old.PreserveSourceFields,
        };
    }

    internal static Guid? PendingShaderSource(Material material)
        => s_pending.TryGetValue(material.AssetID, out var save) && ReferenceEquals(save.Material, material) ? save.ShaderSource : null;

    internal static void MarkShaderDirty(Material material, Guid sourceShader, bool preserveSourceFields = false, byte[]? expectedSource = null)
    {
        if (material.AssetID == Guid.Empty) return;
        var identity = s_pending.TryGetValue(material.AssetID, out var previous)
            && ReferenceEquals(previous.Material, material) ? previous.ShaderIdentity : null;
        identity ??= ShaderSaveIdentity.Capture(material);
        if (expectedSource != null && !identity.Source.AsSpan().SequenceEqual(expectedSource))
            throw new IOException("The material source changed before the edit could be saved.");
        MarkDirty(material);
        Scene.Current?.InvalidateStaticBatches();
        if (s_pending.TryGetValue(material.AssetID, out var save))
        {
            save.ShaderSource ??= sourceShader;
            save.ShaderIdentity = identity;
            save.PreserveSourceFields |= preserveSourceFields;
            s_pending[material.AssetID] = save;
        }
    }

    internal static void CancelPendingSave(Material material)
    {
        if (s_pending.TryGetValue(material.AssetID, out var save) && ReferenceEquals(save.Material, material))
            s_pending.Remove(material.AssetID);
    }

    public static void Tick()
    {
        FlushDueSaves();
    }

    public static void FlushDueSaves()
    {
        MaterialColorEdit.Tick();
        MaterialFieldsEdit.Tick();
        if (s_pending.Count == 0) return;

        float now = Time.UnscaledTotalTime;
        s_flushScratch.Clear();
        foreach (var kv in s_pending)
        {
            // A gesture in progress keeps the instance alive: its save follows once it completes.
            if (!MaterialColorEdit.SaveDeferred(kv.Key) && !MaterialFieldsEdit.SaveDeferred(kv.Value.Material)
                && IsSaveDue(kv.Value.LastChangeTime, now))
                s_flushScratch.Add(kv.Key);
        }

        for (int i = 0; i < s_flushScratch.Count; i++)
        {
            Guid id = s_flushScratch[i];
            if (!s_pending.Remove(id, out var pending)) continue;
            TrySave(pending.Material, pending.ShaderSource, pending.ShaderIdentity, pending.PreserveSourceFields);
        }
    }

    public static bool TrySave(Material material)
    {
        if (material == null) return false;
        MaterialColorEdit.Tick();
        if (MaterialColorEdit.SaveDeferred(material.AssetID) || MaterialFieldsEdit.SaveDeferred(material)) return false;
        s_pending.TryGetValue(material.AssetID, out var pending);
        bool same = ReferenceEquals(pending.Material, material);
        return TrySave(material, same ? pending.ShaderSource : null, same ? pending.ShaderIdentity : null,
            same && pending.PreserveSourceFields);
    }

    private static bool TrySave(Material material, Guid? sourceShader, ShaderSaveIdentity? identity, bool preserveSourceFields = false)
    {
        if (material == null || material.IsDisposed || material.AssetID == Guid.Empty) return false;
        if (Project.Current == null) return false;

        var db = EditorAssetBackend.Instance;
        var entry = db?.GetEntry(material.AssetID);
        if (entry == null || string.IsNullOrEmpty(entry.Path)) return false;

        try
        {
            if (!ReferenceEquals(db!.GetLoadedAsset(material.AssetID), material))
                throw new IOException("The material instance was replaced. Reload the material.");
            string absolutePath = Path.GetFullPath(db.GetEntryAbsolutePath(entry));
            string prefix = Path.GetFullPath(Project.Current.AssetsPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!absolutePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetExtension(absolutePath), ".mat", StringComparison.OrdinalIgnoreCase)
                || !File.Exists(absolutePath)) throw new IOException("The material source is unavailable.");
            var meta = MetaFile.Read(absolutePath + ".meta");
            if (meta.Guid != material.AssetID || (identity != null && meta.ImporterType != identity.MetaImporter))
                throw new IOException("The material meta identity changed.");
            if (sourceShader.HasValue)
            {
                if (identity == null || !identity.Matches(db, entry)) throw new IOException("The material source identity changed.");
                if (!File.ReadAllBytes(absolutePath).AsSpan().SequenceEqual(identity.Source))
                    throw new IOException("The material source changed externally. Reload the material.");
                var source = EchoObject.ReadFromString(File.ReadAllText(absolutePath));
                if (!source.TryGet("_shader", out var field) || !field.TryGet("AssetID", out var id)
                    || !Guid.TryParse(id.StringValue, out var current) || current != sourceShader.Value)
                    throw new IOException("The source Shader changed externally. Reload the material.");
            }
            var savedId = material.AssetID;
            EchoObject echo;
            try
            {
                material.AssetID = Guid.Empty;
                echo = Serializer.Serialize(typeof(object), material);
            }
            finally { material.AssetID = savedId; }

            if (echo == null) return false;
            if (preserveSourceFields && identity != null)
                echo = MaterialPresetEdit.MergeSource(EchoObject.ReadFromString(System.Text.Encoding.UTF8.GetString(identity.Source)), echo);
            string temporary = absolutePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, echo.WriteToString());
                if (identity != null && !File.ReadAllBytes(absolutePath).AsSpan().SequenceEqual(identity.Source))
                    throw new IOException("The material source changed during save. Reload the material.");
                var currentMeta = MetaFile.Read(absolutePath + ".meta");
                if (currentMeta.Guid != savedId || currentMeta.ImporterType != meta.ImporterType)
                    throw new IOException("The material meta identity changed during save.");
                File.Move(temporary, absolutePath, overwrite: true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            db.RegisterInternalWrite(absolutePath);
            s_pending.Remove(savedId);
            byte[] savedBytes = System.Text.Encoding.UTF8.GetBytes(echo.WriteToString());
            RecordSavedSource(db, savedId, savedBytes);
            db.Reimport(entry.Guid);
            if (AssetDatabase.Get(savedId) is Material replacement)
            {
                s_savedSources.Remove(replacement);
                s_savedSources.Add(replacement, new SavedSource(savedBytes));
            }
            return true;
        }
        catch (Exception ex)
        {
            CancelPendingSave(material);
            Runtime.Debug.LogError($"Failed to save material: {ex.Message}");
            return false;
        }
    }
}
