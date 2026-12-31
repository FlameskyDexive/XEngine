using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Echo;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Prefabs;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Inspector;

[CustomAssetEditor(typeof(PrefabAsset))]
public class PrefabAssetEditor : AssetImporterEditor
{
    internal const float OpenButtonWidth = 48f;
    private const float SelectButtonWidth = 56f;

    private static PrefabAssetEditor? s_activeInstance;
    private static bool s_selectionHooked;

    private PrefabAsset? _summaryAsset;
    private object? _summaryData;
    private PrefabInspectorSummary? _summary;

    private Guid _editingGuid;
    private string _editingPath = "";
    private object? _editingSourceData;
    private GameObject? _editingRoot;
    private string _baselineEcho = "";
    private string? _saveError;

    public override AssetInspectorCapabilities Capabilities => new(
        CanEdit: true,
        HasImporterSettings: false,
        SupportsSubAssets: false,
        SupportsMultiEdit: false,
        SupportsPreview: false,
        PreviewKind: AssetPreviewKind.None,
        ThumbnailKind: AssetPreviewKind.Prefab);

    internal readonly record struct PrefabInspectorSummary(
        string RootName,
        string ComponentTypes,
        int ImmediateChildCount,
        int DescendantCount);

    internal static string InspectorTitle(string prefabName) => $"{prefabName} (Prefab Asset)";

    internal static string InspectorTitle(PrefabAsset prefab)
        => prefab.InstanceType switch
        {
            PrefabInstanceType.Variant => $"{prefab.Name} (Prefab Variant)",
            PrefabInstanceType.Model => $"{prefab.Name} (Model Prefab)",
            _ => InspectorTitle(prefab.Name),
        };

    internal static string InspectorDescription(bool hasSerializedRoot)
        => hasSerializedRoot
            ? "Root in Prefab Asset (Open for full editing support)"
            : "Empty prefab (no data).";

    [OnAssemblyUnload]
    internal static void ClearForReload()
    {
        s_activeInstance?.DisposeEditingRoot();
        s_activeInstance = null;
        if (s_selectionHooked)
        {
            Selection.OnSelectionChanged -= OnGlobalSelectionChanged;
            s_selectionHooked = false;
        }
    }

    private static void EnsureSelectionHook()
    {
        if (s_selectionHooked) return;
        s_selectionHooked = true;
        Selection.OnSelectionChanged += OnGlobalSelectionChanged;
    }

    private static void OnGlobalSelectionChanged()
    {
        var active = s_activeInstance;
        if (active == null || active._editingRoot == null) return;
        if (Selection.ActiveObject is ContentItem item && item.Guid == active._editingGuid)
            return;
        active.DisposeEditingRoot();
    }

    internal GameObject? EditingRoot => _editingRoot;

    internal void DisposeEditingRoot()
    {
        if (_editingRoot != null)
        {
            _editingRoot.Dispose();
            _editingRoot = null;
        }
        _editingGuid = Guid.Empty;
        _editingPath = "";
        _editingSourceData = null;
        _baselineEcho = "";
        _saveError = null;
    }

    internal bool TryBeginInPlaceEdit(AssetEntry entry, PrefabAsset prefab)
    {
        if (prefab.GameObjectData == null)
        {
            DisposeEditingRoot();
            return false;
        }

        // Only attach a live temporary root when the Echo data contains a valid serialized GameObject
        // (at least a Name or Transform key), so minimal/empty test compounds stay lightweight.
        if (prefab.GameObjectData.Get("Transform") == null && prefab.GameObjectData.Get("Name") == null)
        {
            DisposeEditingRoot();
            return false;
        }

        if (_editingRoot != null && !_editingRoot.IsDisposed
            && _editingGuid == entry.Guid
            && ReferenceEquals(_editingSourceData, prefab.GameObjectData))
            return true;

        DisposeEditingRoot();
        try
        {
            var root = GameObject.DeserializePreservingIdentifiers(prefab.GameObjectData);
            if (root == null) return false;
            root.ClearPrefabDataRecursive();
            MarkHideAndDontSave(root);

            _editingRoot = root;
            _editingGuid = entry.Guid;
            _editingPath = entry.Path ?? "";
            _editingSourceData = prefab.GameObjectData;
            _baselineEcho = SerializeRootEcho(root);
            _saveError = null;
            s_activeInstance = this;
            EnsureSelectionHook();
            return true;
        }
        catch (Exception)
        {
            DisposeEditingRoot();
            return false;
        }
    }

    internal bool HasUnsavedChanges()
    {
        if (_editingRoot == null || _editingRoot.IsDisposed || string.IsNullOrEmpty(_baselineEcho))
            return false;
        return !string.Equals(SerializeRootEcho(_editingRoot), _baselineEcho, StringComparison.Ordinal);
    }

    internal bool ApplyInPlaceEdit(AssetEntry entry, PrefabAsset prefab)
    {
        if (_editingRoot == null || _editingRoot.IsDisposed || Project.Current == null || string.IsNullOrEmpty(entry.Path))
            return false;
        if (prefab.IsReadOnly || !Project.Current.TryGetEditableAssetPath(entry.Path, out string absPath))
            return false;

        try
        {
            bool saved = PrefabUtility.SavePrefabContentsInternal(
                entry.Guid, _editingRoot, prefab.IsVariant, prefab.BasePrefabAssetId);
            if (!saved)
            {
                _saveError = "Failed to save prefab.";
                return false;
            }
            _baselineEcho = SerializeRootEcho(_editingRoot);
            _saveError = null;

            if (AssetDatabase.Get(entry.Guid) is PrefabAsset refreshed)
            {
                _editingSourceData = refreshed.GameObjectData;
                _summaryAsset = null;
                _summaryData = null;
            }
            return true;
        }
        catch (Exception ex)
        {
            _saveError = $"Failed to save prefab: {ex.Message}";
            return false;
        }
    }

    internal void RevertInPlaceEdit(AssetEntry entry, PrefabAsset prefab)
    {
        DisposeEditingRoot();
        TryBeginInPlaceEdit(entry, prefab);
    }

    private static string SerializeRootEcho(GameObject root)
    {
        HideFlags savedFlags = root.HideFlags;
        root.HideFlags = HideFlags.None;
        try
        {
            EchoObject? echo = Serializer.Serialize(typeof(object), root);
            return echo?.WriteToString() ?? "";
        }
        finally
        {
            root.HideFlags = savedFlags;
        }
    }

    private static void MarkHideAndDontSave(GameObject go)
    {
        go.HideFlags = HideFlags.HideAndDontSave;
        for (int i = 0; i < go.Children.Count; i++)
            MarkHideAndDontSave(go.Children[i]);
    }

    /// <summary>Reads the serialized root once for the Inspector and returns only stable display data.
    /// The temporary tree is disposed immediately, so drawing a prefab never leaves a second live
    /// hierarchy or component graph behind.</summary>
    internal static bool TryGetSummary(PrefabAsset prefab, out PrefabInspectorSummary summary)
    {
        summary = default;
        if (prefab.GameObjectData == null) return false;

        GameObject? root = null;
        try
        {
            root = GameObject.DeserializePreservingIdentifiers(prefab.GameObjectData);
            if (root == null) return false;

            var componentTypes = new List<string> { "Transform" };
            foreach (MonoBehaviour component in root.GetComponents())
                componentTypes.Add(component.GetType().Name);

            summary = new PrefabInspectorSummary(
                string.IsNullOrWhiteSpace(root.Name) ? "GameObject" : root.Name,
                string.Join(", ", componentTypes),
                root.Children.Count,
                CountDescendants(root));
            return true;
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            root?.Dispose();
        }
    }

    private static int CountDescendants(GameObject root)
    {
        int count = 0;
        for (int i = 0; i < root.Children.Count; i++)
        {
            count++;
            count += CountDescendants(root.Children[i]);
        }
        return count;
    }

    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
        => OnInspectorGUI(paper, id, entry, asset, default);

    public override void OnInspectorGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset, in AssetInspectorContext context)
    {
        var prefab = asset as PrefabAsset;
        if (prefab == null) return;

        var font = EditorTheme.DefaultFont;
        if (font == null) return;

        using (paper.Row($"{id}_hdr").Width(UnitValue.Stretch()).Height(24).Padding(4, 4, 0, 0).RowBetween(6).Enter())
        {
            paper.Box($"{id}_title").Width(UnitValue.Stretch()).Height(22).Clip().IsNotInteractable()
                .Text($"{EditorIcons.Cubes}  {InspectorTitle(prefab)}", font)
                .TextColor(EditorTheme.Ink500).FontSize(EditorTheme.FontSize)
                .Alignment(TextAlignment.MiddleLeft);

            if (entry.Guid != Guid.Empty)
            {
                Origami.Button(paper, $"{id}_select", "Select", () => Selection.Ping(entry.Guid))
                    .Width(SelectButtonWidth).Height(20).Tooltip("Reveal Prefab in Project").Show();
            }

            if (!prefab.IsReadOnly)
            {
                Origami.Button(paper, $"{id}_edit", "Open", () => PrefabEditingMode.Enter(entry.Guid))
                    .Width(OpenButtonWidth).Height(20).Tooltip("Open Prefab").Show();
            }
        }

        if (prefab.IsVariant)
        {
            AssetEntry? baseEntry = EditorAssetBackend.Instance?.GetEntry(prefab.BasePrefabAssetId);
            string baseName = baseEntry != null
                ? Path.GetFileNameWithoutExtension(baseEntry.Path)
                : "(Missing Base Prefab)";
            Guid baseGuid = prefab.BasePrefabAssetId;
            bool baseEditable = baseEntry != null && AssetDatabase.Get(baseGuid) is PrefabAsset { IsReadOnly: false };

            EditorGUI.Row(paper, $"{id}_base_prefab", "Base Prefab", () =>
            {
                using (paper.Row($"{id}_base_row").Height(EditorTheme.RowHeight).RowBetween(4).Enter())
                {
                    paper.Box($"{id}_base_name").Width(UnitValue.Stretch()).Height(EditorTheme.RowHeight).Clip()
                        .Text(baseName, font)
                        .TextColor(baseEntry != null ? EditorHierarchyStyle.PrefabText : EditorTheme.Red400)
                        .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft);
                    if (baseEntry != null)
                    {
                        Origami.Button(paper, $"{id}_base_sel", "Select", () => Selection.Ping(baseGuid))
                            .Width(48).Height(18).Show();
                        if (baseEditable)
                        {
                            Origami.Button(paper, $"{id}_base_open", "Open", () => PrefabEditingMode.Enter(baseGuid))
                                .Width(44).Height(18).Show();
                        }
                    }
                }
            });
        }

        if (prefab.GameObjectData == null)
        {
            DisposeEditingRoot();
            Origami.Label(paper, $"{id}_info", InspectorDescription(false)).Show();
            return;
        }

        if (!ReferenceEquals(_summaryAsset, prefab) || !ReferenceEquals(_summaryData, prefab.GameObjectData))
        {
            _summaryAsset = prefab;
            _summaryData = prefab.GameObjectData;
            _summary = TryGetSummary(prefab, out PrefabInspectorSummary value) ? value : null;
        }

        if (_summary is not { } summary)
        {
            DisposeEditingRoot();
            Origami.Label(paper, $"{id}_info", "Prefab data could not be read.").Show();
            return;
        }

        Origami.Label(paper, $"{id}_info", InspectorDescription(true)).Show();
        EditorGUI.Row(paper, $"{id}_root", "Root", () =>
            paper.Box($"{id}_root_value").Height(EditorTheme.RowHeight).Text(summary.RootName,
                font).TextColor(EditorTheme.Ink400).FontSize(EditorTheme.FontSizeSmall));
        EditorGUI.Row(paper, $"{id}_components", "Components", () =>
            paper.Box($"{id}_components_value").Height(EditorTheme.RowHeight).Text(summary.ComponentTypes,
                font).TextColor(EditorTheme.Ink400).FontSize(EditorTheme.FontSizeSmall).TextTruncate()
                .Tooltip(summary.ComponentTypes));
        EditorGUI.Row(paper, $"{id}_children", "Children", () =>
            paper.Box($"{id}_children_value").Height(EditorTheme.RowHeight)
                .Text(summary.DescendantCount == summary.ImmediateChildCount
                    ? summary.ImmediateChildCount.ToString()
                    : $"{summary.ImmediateChildCount} direct / {summary.DescendantCount} total",
                    font).TextColor(EditorTheme.Ink400).FontSize(EditorTheme.FontSizeSmall));

        bool isReadOnly = prefab.IsReadOnly || Application.IsPlaying || ProjectPanel.IsReadOnlyPackageAsset(entry.Path);
        if (TryBeginInPlaceEdit(entry, prefab) && _editingRoot != null)
        {
            EditorGUI.SectionHeader(paper, $"{id}_inplace_hdr", "Root Components");
            GameObjectInspector.DrawPrefabAssetRoot(paper, font, _editingRoot, isReadOnly, context.Debug);

            if (!string.IsNullOrEmpty(_saveError))
            {
                paper.Box($"{id}_save_err").Height(UnitValue.Auto).Margin(8, 8, 4, 2)
                    .Text(_saveError, font).FontSize(EditorTheme.FontSizeSmall)
                    .TextColor(EditorTheme.Red400).Wrap(XEngine.Scribe.TextWrapMode.Wrap).IsNotInteractable();
            }

            if (!isReadOnly)
            {
                bool dirty = HasUnsavedChanges();
                ImporterFooter.Draw(paper, $"{id}_footer", dirty,
                    () => RevertInPlaceEdit(entry, prefab),
                    () => ApplyInPlaceEdit(entry, prefab));
            }
        }
        // Preview is rendered by the Inspector's universal preview bar.
    }
}
