using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using XEngine.Editor.AnimationEditor;
using XEngine.Animation;
using XEngine.OrigamiUI;
using XEngine.Editor.Inspector;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

using Color = System.Drawing.Color;
using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.Editor.Projects;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Registries;
using XEngine.Editor.Importers;
using XEngine.Editor.UI;
using XEngine.Editor.UI.Rendering;
namespace XEngine.Editor.GUI.Panels;

public partial class InspectorPanel : DockPanel, IScriptReloadCleanup
{
    [MenuItem("Window/General/Inspector", priority: 3)]
    static void Open() => EditorApplication.Instance?.OpenPanel(typeof(InspectorPanel));

    public override string Title => Loc.Get("panel.inspector");
    public override string Icon => EditorIconBindings.PanelInspector;

    // ── Incremental paint (Program.InspectorPaintIncremental) ────────────────────────────
    // One compared subtree region wraps the property scroll body (header, transform, component
    // grids, add-component). The preview bar stays on the host: it blits a live scene / clip
    // texture and its transport widgets animate. Regions are recreated when the panel changes
    // host Paper and released on close / before a script reload.
    private UiPaperSubtreeRegion? _scrollPaintRegion;
    private Paper? _paintRegionPaper;
    private readonly UiMemoryBudget _paintGeometryBudget = new(8 * 1024 * 1024);
    private readonly UiMemoryBudget _paintAtlasBudget = new(16 * 1024 * 1024);

    internal static bool PaintIncremental => Program.InspectorPaintIncremental;
    internal long ScrollRegionCaptures => _scrollPaintRegion?.CaptureCount ?? -1;

    private void DisposePaintRegions()
    {
        _scrollPaintRegion?.Dispose(); _scrollPaintRegion = null;
        _paintRegionPaper = null;
    }

    /// <summary>Attach (creating on demand) the property-scroll paint region to the current parent.
    /// No-op unless the incremental flag is set and the renderer can paint to a separate layer.</summary>
    private void AttachPaintRegion(Paper paper)
    {
        if (!Program.InspectorPaintIncremental || !paper.Renderer.SupportsRenderLayers) return;
        if (!ReferenceEquals(_paintRegionPaper, paper))
        {
            _scrollPaintRegion?.Dispose(); _scrollPaintRegion = null;
            _paintRegionPaper = paper;
        }
        if (_scrollPaintRegion == null)
        {
            paper.StabilizeFontAtlasBeforeRender = true;
            paper.Canvas.EnableFontAtlasRetirement();
            _scrollPaintRegion = new UiPaperSubtreeRegion(paper, _paintGeometryBudget, _paintAtlasBudget, 512,
                shareHostFonts: true, compareVisualState: true);
        }
        _scrollPaintRegion.Attach(paper.CurrentParent);
    }

    // Remember the last non-folder selection so navigating folders doesn't clear the inspector.
    private object? _lastInspectable;
    private bool _subscribed;
    private readonly ModelSourceUnitCaptionBinding _unitCaptionBinding;

    public InspectorPanel() => _unitCaptionBinding = new(this);

    // The eventual probe owner is installed per panel and is never cached by EditorRegistries.
    internal void SetModelSourceUnitCaptionProvider(IModelSourceUnitCaptionProvider? provider)
        => _unitCaptionBinding.SetProvider(provider);

    // Inspector lock: while locked, the panel keeps editing the selection captured at lock time
    // and ignores Selection changes (Unity's inspector lock pin).
    private bool _locked;
    private long _graphInspectorEpoch;
    private bool _graphInspectorClosed;
    private readonly List<object> _lockedSelection = new();
    private bool _lockedHasContentItem;
    private Project? _lockedContentProject;
    internal const string ForeignPinnedAssetMessage = "Pinned asset belongs to a different project.";
    private static readonly List<GameObject> s_lockedGameObjects = new();

    // Debug mode: raw field grids (private fields included, read-only unless [SerializeField])
    // instead of custom editors, and raw asset data instead of importer editors (Unity ⋮ > Debug).
    private bool _debugMode;

    // ── Universal preview bar (bottom of inspector, collapsible + drag-resizable) ──
    private const float PreviewContentHeight = InspectorPreviewPaneState.DefaultBodyHeight;
    private const float PreviewOverlayHeight = 28f;
    private PreviewWidget? _previewWidget;
    private readonly TexturePreviewState _texturePreview = new();
    private readonly TexturePreviewSurfaceCache _texturePreviewSurface = new();
    private Texture2D? _texturePreviewSubject;
    private Guid _texturePreviewMetaGuid;
    private long _texturePreviewMetaTicks;
    private TextureImportType? _texturePreviewImportType;
    internal TexturePreviewState TexturePreview => _texturePreview;
    private readonly TooltipContent _previewClipNameTooltip = new() { Title = "Animation clip" };
    private static readonly List<GameObject> s_selectedGameObjects = new();
    private static readonly List<MonoBehaviour> s_previewComponentsScratch = new();
    private Guid _previewAvatarKey;
    // Last package asset editor that drew into the preview bar; its render resources must be
    // released on hot-reload (the editor singleton itself lives in EditorRegistries' cache).
    private Inspector.AssetImporterEditor? _customPreviewEditor;
    private bool _pointerCapturedInInspector;

    // The cached inspectable is usually a scene GameObject/component (a user type), which would
    // pin the script AssemblyLoadContext across a hot-reload. Drop it before the unload.
    // The preview widget must also be disposed — its PreviewRenderer holds a Scene with
    // instantiated model/prefab GameObjects that may carry user-script Component types.
    public void OnScriptReloadCleanup()
    {
        _materialSourcePaper = null;
        _unitCaptionBinding.Release();
        ReleasePreviewPaneBinding();
        _previewClipNameTooltip.Text = string.Empty;
        if (_subscribed)
        {
            Selection.OnSelectionChanged -= OnSelectionChanged;
            _subscribed = false;
        }
        DisposePaintRegions();
        ResetAssetLabels();
        _lastInspectable = null;
        _graphInspectorEpoch++; _graphInspectorClosed = true;
        _locked = false;
        _lockedSelection.Clear();
        _lockedHasContentItem = false;
        _lockedContentProject = null;
        s_previewComponentsScratch.Clear();
        _previewWidget?.Dispose();
        _previewWidget = null;
        _customPreviewEditor?.OnPreviewCleanup();
        _customPreviewEditor = null;
        XEngine.OrigamiUI.PropertyGridRenderer.ClearTransientCaches();
    }

    public override bool SerializeState(System.Text.Json.Nodes.JsonObject state)
    {
        // Selection is global, so the Inspector is the natural owner of its persistence.
        // Only GameObjects round-trip here arbitrary objects (assets, etc.) would need
        // their own addressing scheme and currently aren't stable enough to restore.
        var arr = new System.Text.Json.Nodes.JsonArray();
        foreach (var go in Selection.GetSelected<GameObject>())
            arr.Add(go.Identifier.ToString());
        if (arr.Count > 0)
            state["selection"] = arr;
        SavePreviewPane(state);
        state["debugMode"] = _debugMode;
        return true;
    }

    public override void RestoreState(System.Text.Json.Nodes.JsonObject state)
    {
        RestorePreviewPane(state); // Before selection-only early returns.
        if (state["debugMode"] is System.Text.Json.Nodes.JsonValue dbg && dbg.TryGetValue<bool>(out var dm))
            _debugMode = dm;

        if (state["selection"] is not System.Text.Json.Nodes.JsonArray arr) return;

        var scene = Runtime.Resources.Scene.Current;
        if (scene == null) return;

        bool first = true;
        foreach (var node in arr)
        {
            string? guidStr = node?.GetValue<string>();
            if (!Guid.TryParse(guidStr, out var guid)) continue;
            var go = scene.FindObjectByIdentifier<GameObject>(guid);
            if (go == null) continue;

            if (first) { Selection.Select(go); first = false; }
            else Selection.AddToSelection(go);
        }
    }

    /// <summary>
    /// Resolve a multi-selection to same-concrete-type EngineObjects (ContentItems resolve to
    /// their loaded main asset). Returns false for mixed kinds, dead lookups, or non-asset objects.
    /// </summary>
    private static bool TryResolveMultiAssets(IReadOnlyList<object> selected, out List<EngineObject> assets)
    {
        assets = new List<EngineObject>(selected.Count);
        Type? commonType = null;
        for (int i = 0; i < selected.Count; i++)
        {
            EngineObject? eo = selected[i] switch
            {
                EngineObject direct => direct,
                ContentItem { IsFolder: false, IsSubAsset: false } ci => ResolveAsset(ci),
                _ => null,
            };
            if (eo == null) return false;

            var t = eo.GetType();
            if (commonType == null) commonType = t;
            else if (t != commonType) return false;
            assets.Add(eo);
        }
        return assets.Count > 1;
    }

    /// <summary>The editor the Inspector asks about an asset's header, labels, content and preview
    /// (<see cref="AssetImporterEditor"/>): the one registered for the asset's importer, then the
    /// one registered for its type.</summary>
    internal static AssetImporterEditor? ResolveAssetEditor(AssetEntry entry)
    {
        var byImporter = EditorRegistries.GetAssetEditorForImporter(entry.ImporterType);
        if (entry.MainAssetType != null)
            return byImporter ?? EditorRegistries.GetAssetEditor(entry.MainAssetType);
        return byImporter is { InspectFromMetadata: true } ? byImporter : null;
    }

    /// <inheritdoc cref="ResolveAssetEditor(AssetEntry)"/>
    /// <remarks>A sub-asset uses the editor registered for its own type; a folder has none.</remarks>
    internal static AssetImporterEditor? ResolveAssetEditor(ContentItem item)
    {
        if (item.IsFolder) return null;
        if (item.IsSubAsset)
        {
            var subAsset = Runtime.AssetDatabase.Get(item.Guid);
            return subAsset != null ? EditorRegistries.GetAssetEditor(subAsset.GetType()) : null;
        }
        var entry = EditorAssetBackend.Instance?.GetEntry(item.RelativePath);
        return entry != null ? ResolveAssetEditor(entry) : null;
    }

    /// <inheritdoc cref="ResolveAssetEditor(AssetEntry)"/>
    internal static AssetImporterEditor? ResolveAssetEditor(EngineObject asset) => EditorRegistries.GetAssetEditor(asset.GetType());

    private static readonly List<ContentItem> s_multiItems = new();

    /// <summary>An editor that edits a multi-selection together, as Unity's
    /// <c>CanEditMultipleObjects</c> editors do, in place of the generic property grid. Debug mode
    /// keeps the grid. <paramref name="items"/> is valid only during the draw it is passed to.</summary>
    private static bool TryGetMultiAssetEditor(IReadOnlyList<object> selected, List<EngineObject> assets, bool debug,
        out AssetImporterEditor editor, out AssetEntry entry, out IReadOnlyList<ContentItem> items)
    {
        (editor, entry, items) = (null!, null!, null!);
        if (debug || selected[0] is not ContentItem first || ResolveAssetEditor(first) is not { } candidate
            || EditorAssetBackend.Instance?.GetEntry(first.RelativePath) is not { } firstEntry) return false;
        s_multiItems.Clear();
        for (int i = 0; i < selected.Count; i++)
        {
            if (selected[i] is not ContentItem item) return false;
            s_multiItems.Add(item);
        }
        if (!candidate.EditsTogether(s_multiItems, assets)) return false;
        editor = candidate; entry = firstEntry; items = s_multiItems;
        return true;
    }

    private static void DrawMultiAssetInspector(Paper paper, AssetImporterEditor editor, AssetEntry entry,
        List<EngineObject> assets, IReadOnlyList<ContentItem> items)
    {
        using var assetInspectorStyle = EditorGUI.PushInspectorStyleProfile(EditorGUI.InspectorStyleProfile.AssetUnity7);
        try
        {
            editor.OnMultiInspectorGUI(paper, "insp_asset_editor", entry, assets,
                new AssetInspectorContext(items[0], debug: false, null, null));
        }
        catch (Exception ex)
        {
            Runtime.Debug.LogError($"[Inspector] Multi-asset editor for {entry.MainAssetType?.Name} threw and was skipped: {ex.Message}");
        }
    }

    private static EngineObject? ResolveAsset(ContentItem ci)
    {
        Guid guid = ci.Guid;
        if (guid == Guid.Empty)
            guid = EditorAssetBackend.Instance?.GetEntry(ci.RelativePath)?.Guid ?? Guid.Empty;
        return guid == Guid.Empty ? null : Runtime.AssetDatabase.Get(guid);
    }

    public override float HeaderWidth => 56f;

    public override void OnHeaderContent(Paper paper, float width, float height)
    {
        DrawHeaderToggle(paper, "insp_hdr_lock", _locked ? EditorIconBindings.LockInspector : EditorIcons.LockOpen,
            _locked, ToggleLock);
        DrawHeaderToggle(paper, "insp_hdr_debug", EditorIcons.Bug, _debugMode, () => _debugMode = !_debugMode);
    }

    /// <summary>A 24x24 tab-bar toggle that tints while active (lock / debug mode).</summary>
    private static void DrawHeaderToggle(Paper paper, string id, string icon, bool active, Action onClick)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null) return;
        paper.Box(id).Width(24).Height(24).Rounded(6).Margin(0, 0, UnitValue.StretchOne, UnitValue.StretchOne)
            .BackgroundColor(active ? EditorTheme.Selected : Color.Transparent)
            .Hovered.BackgroundColor(EditorTheme.Hover).End()
            .Text(icon, font).TextColor(active ? EditorTheme.AccentText : EditorTheme.Ink300)
            .FontSize(13f).Alignment(TextAlignment.MiddleCenter)
            .OnClick(_ => onClick());
    }

    private void ToggleLock()
    {
        _graphInspectorEpoch++;
        _locked = !_locked;
        _lockedSelection.Clear();
        _lockedHasContentItem = false;
        _lockedContentProject = null;
        if (!_locked) return;
        foreach (var o in Selection.Selected)
            _lockedSelection.Add(o);
        // The existing locked Inspector displays the first selected item. A mixed selection
        // starting with a GameObject keeps that path and does not resolve the later ContentItem.
        _lockedHasContentItem = _lockedSelection.Count > 0 && _lockedSelection[0] is ContentItem;
        if (_lockedHasContentItem) _lockedContentProject = Project.Current;
        if (_lockedSelection.Count == 0)
            _locked = false; // nothing to pin
    }

    /// <summary>Unity-style debug-mode banner with an exit button.</summary>
    private void DrawDebugBanner(Paper paper, Scribe.FontFile font, float width, float height)
    {
        using (paper.Row("insp_debug_banner").Width(width).Height(height).Clip()
            .BackgroundColor(Color.FromArgb(48, EditorTheme.Amber400))
            .Rounded(4).ChildLeft(8).RowBetween(6).Enter())
        {
            paper.Box("insp_debug_icon").Width(16).Height(height)
                .Text(EditorIcons.Bug, font).TextColor(EditorTheme.Amber400).FontSize(11f)
                .Alignment(TextAlignment.MiddleCenter).IsNotInteractable();
            paper.Box("insp_debug_title").Width(UnitValue.Stretch()).Height(height)
                .Text(Loc.Get("inspector.debug_mode"), font).TextColor(EditorTheme.Amber400)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleLeft).IsNotInteractable();
            paper.Box("insp_debug_exit").Width(UnitValue.Auto).Height(Math.Min(20f, height)).Rounded(4).Padding(8, 8, 0, 0)
                .Hovered.BackgroundColor(Color.FromArgb(60, EditorTheme.Amber400)).End()
                .Text(Loc.Get("inspector.exit_debug"), font).TextColor(EditorTheme.Amber400)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleCenter)
                .OnClick(_ => _debugMode = false).Cursor(PaperUI.PaperCursor.Pointer);
        }
    }

    public override void OnClosed()
    {
        EditorAudio.StopPreview();
        if (_subscribed)
        {
            Selection.OnSelectionChanged -= OnSelectionChanged;
            _subscribed = false;
        }
        OnScriptReloadCleanup();
    }

    private void OnSelectionChanged()
    {
        if (!_locked) EditorAudio.StopPreview();
        if (!_locked) _graphInspectorEpoch++;
        var active = Selection.ActiveObject;

        if (!_locked) ResetAssetLabels();
        _lastInspectable = active;
    }

    public override void OnGUI(Paper paper, float width, float height)
    {
        _graphInspectorClosed = false;
        using var unitCaptionFrame = _unitCaptionBinding.BeginFrame();
        var font = EditorTheme.DefaultFont;
        if (font == null) { ReleasePreviewPaneBinding(); return; }
        using var inspectorStyle = EditorGUI.PushInspectorStyleProfile(EditorGUI.InspectorStyleProfile.Unity7);
        using var unitWidth = InspectorFileUnitRow.PushWidth(width);
        using var profilerScope = EditorProfiler.BeginCpuScope("Inspector");

        if (!_subscribed)
        {
            Selection.OnSelectionChanged += OnSelectionChanged;
            _subscribed = true;
            OnSelectionChanged();
        }

        // While locked, edit the selection captured at lock time; Selection changes are ignored.
        bool foreignPinnedAsset = _locked && _lockedHasContentItem
            && !ReferenceEquals(_lockedContentProject, Project.Current);
        object? active;
        if (foreignPinnedAsset)
        {
            active = null;
        }
        else if (_locked && _lockedSelection.Count > 0)
        {
            active = _lockedSelection[0];
        }
        else
        {
            // Folders are inspectable source assets with their own identity and labels.
            active = Selection.ActiveObject;
        }

        // Determine whether a previewable asset (or a GameObject component with a lightweight
        // 2D preview such as UI Image / RawImage) is selected.
        var previewAsset = TryGetPreviewAsset(active);
        MonoBehaviour? previewComponent = null;
        CustomEditor? previewComponentEditor = null;
        bool singleGameObject = active is GameObject activeGo
            && !activeGo.IsDisposed
            && (_locked ? CountLockedGameObjects() == 1 : Selection.Count == 1);
        bool showComponentPreview = previewAsset == null
            && singleGameObject
            && TryGetComponentPreview(active, out previewComponent, out previewComponentEditor);
        bool showPreview = previewAsset != null || showComponentPreview;
        BindPreviewPaneCore(paper, previewAsset, previewComponent, previewComponentEditor, active);
        if (previewAsset == null && _previewWidget != null)
        {
            _previewWidget.Dispose();
            _previewWidget = null;
        }
        var materialLabels = GetMaterialLabelsItem(active);
        ValidateMaterialLabelsOwner(paper, materialLabels);
        var fit = _previewPane.Fit(height, showPreview, _debugMode ? 24f : 0f,
            materialLabels != null ? MaterialLabelsStripHeight : 0f);
        _previewFittedBody = fit.BodyHeight;

        using (paper.Column("insp_root").Size(width, height).Enter())
        {
            bool hovered = paper.IsParentHovered;
            bool anyPointerDown = paper.IsPointerDown(PaperMouseBtn.Left)
                || paper.IsPointerDown(PaperMouseBtn.Right)
                || paper.IsPointerDown(PaperMouseBtn.Middle);
            if (!anyPointerDown)
                _pointerCapturedInInspector = false;
            else if (hovered && (paper.IsPointerPressed(PaperMouseBtn.Left)
                || paper.IsPointerPressed(PaperMouseBtn.Right)
                || paper.IsPointerPressed(PaperMouseBtn.Middle)
                || paper.HasPendingButtonEdge))
                _pointerCapturedInInspector = true;
            bool kbdInput = paper.InputString.Count > 0
                || paper.IsKeyPressedOrRepeating(PaperKey.Backspace) || paper.IsKeyPressedOrRepeating(PaperKey.Delete)
                || paper.IsKeyPressed(PaperKey.Enter) || paper.IsKeyPressed(PaperKey.Space)
                || ((paper.IsKeyDown(PaperKey.LeftControl) || paper.IsKeyDown(PaperKey.RightControl))
                    && (paper.IsKeyPressedOrRepeating(PaperKey.V) || paper.IsKeyPressedOrRepeating(PaperKey.X)));
            using var undoGate = Undo.PushInteractiveSnapshotGate(hovered || _pointerCapturedInInspector || kbdInput);

            if (_debugMode && fit.AuxiliaryHeight > 0f)
                DrawDebugBanner(paper, font, width, fit.AuxiliaryHeight);

            // The debug banner and the preview bar stay on the host (banner is a one-row chrome;
            // preview samples a live texture). The scroll body is the compared paint region.
            float scrollH = fit.PropertyHeight;
            using (paper.Column("insp_scroll_paint_body").Size(width, scrollH).Enter())
            {
            AttachPaintRegion(paper);
            Origami.ScrollView(paper, "insp_scroll", width, scrollH).Padding(0, 0, 0, 0).Body(() =>
            {
            if (foreignPinnedAsset)
            {
                paper.Box("insp_foreign_pinned_asset").Width(UnitValue.Stretch()).Height(30).Padding(8, 8, 0, 0)
                    .Text(ForeignPinnedAssetMessage, font).TextColor(EditorTheme.Ink300)
                    .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleLeft).TextTruncate().IsNotInteractable();
                return;
            }
            // Unity parity: while the Animator graph owns the browsing context (its .controller asset
            // is the current selection, or nothing else is selected), a picked state / transition
            // renders its properties HERE instead of the object grid.
            bool graphSelection = AnimatorWindow.ResolveInspectorSelection(active, out var animatorWindow, out var graphIdentity);
            if (graphSelection || animatorWindow != null && animatorWindow.OwnsInspectorContext(active))
            {
                // A different graph owner/selection gets fresh input state; ordinary editing
                // keeps its subtree and the surrounding shared scroll/paint ownership stable.
                using var graphScope = paper.Column("animator_inspector_" + graphIdentity).Width(width).Height(UnitValue.Auto).Enter();
                long epoch = _graphInspectorEpoch;
                bool drawn = animatorWindow != null && animatorWindow.TryDrawSelectionInspector(paper, width,
                    () => !_graphInspectorClosed && epoch == _graphInspectorEpoch);
                if (drawn || graphSelection)
                {
                    if (!drawn) paper.Box("animator_selection_empty").Height(24)
                        .Text("Select a state or transition", font).TextColor(EditorTheme.Ink300).IsNotInteractable();
                    paper.Box("insp_bottom_pad").Height(20);
                    return;
                }
            }

            if (Selection.Count == 0 && _lastInspectable == null && !_locked)
            {
                DrawEmpty(paper, font, width);
                return;
            }

            if (active == null)
            {
                DrawEmpty(paper, font, width);
                return;
            }

            // Set when the same-type multi-asset editor rendered below (suppresses the name list).
            bool multiAssetsRendered = false;

            // Draw based on type GameObject has its own header
            if (active is GameObject gameObject)
            {
                if (_locked)
                {
                    // Multi-edit the pinned selection; a destroyed GO auto-unlocks the panel.
                    s_lockedGameObjects.Clear();
                    foreach (var o in _lockedSelection)
                    {
                        if (o is GameObject lg) s_lockedGameObjects.Add(lg);
                    }
                    try
                    {
                        if (s_lockedGameObjects.Count > 1)
                            GameObjectInspector.DrawMulti(paper, font, s_lockedGameObjects, _debugMode);
                        else
                            GameObjectInspector.Draw(paper, font, gameObject, _debugMode);
                    }
                    catch (Exception)
                    {
                        _locked = false;
                        _lockedSelection.Clear();
                        throw;
                    }
                }
                else
                {
                    Selection.GetSelected(s_selectedGameObjects);
                    if (s_selectedGameObjects.Count > 1)
                        GameObjectInspector.DrawMulti(paper, font, s_selectedGameObjects, _debugMode);
                    else
                        GameObjectInspector.Draw(paper, font, gameObject, _debugMode);
                }
            }
            else
            {
                // Multi-selection of same-type assets (ContentItems resolve to their loaded
                // EngineObject): Unity-style shared property grid with mixed-value flags.
                var selected = _locked ? (IReadOnlyList<object>)_lockedSelection : Selection.Selected;
                if (selected.Count > 1 && TryResolveMultiAssets(selected, out var multiAssets))
                {
                    multiAssetsRendered = true;
                    if (TryGetMultiAssetEditor(selected, multiAssets, _debugMode, out var multiEditor, out var multiEntry, out var multiItems))
                        DrawMultiAssetInspector(paper, multiEditor, multiEntry, multiAssets, multiItems);
                    else
                    {
                        DrawSelectionHeader(paper, font, multiAssets[0]);
                        Origami.Separator(paper, "insp_sep_header").Show();
                        Origami.Label(paper, "insp_multi_assets_count",
                            $"{multiAssets.Count} {multiAssets[0].GetType().Name} {Loc.Get("inspector.objects_selected")}").Show();
                        try
                        {
                            PropertyGridUtils.DrawMulti(paper, "insp_multi_assets", multiAssets);
                        }
                        catch (Exception ex)
                        {
                            Runtime.Debug.LogError($"[Inspector] Multi-asset editor threw: {ex.Message}");
                        }
                    }
                }
                else
                {
                    if (active is ContentItem contentItem)
                    {
                        // The asset's editor says what the Inspector draws around its content.
                        var assetEditor = ResolveAssetEditor(contentItem);
                        bool ownsHeader = selected.Count == 1 && !_debugMode && assetEditor?.DrawsOwnHeader(contentItem) == true;
                        if (!ownsHeader)
                        {
                            // Unity names a mesh inside a model by its own name, with a thumbnail.
                            AssetSubAssetHeader? subAssetHeader = selected.Count == 1 && !_debugMode ? SubAssetHeader(contentItem) : null;
                            DrawSelectionHeader(paper, font, active, subAssetHeader);
                            Origami.Separator(paper, "insp_sep_header").Show();
                        }

                        // The strip along the bottom edge carries the labels. The block with its editing
                        // rows stays in Debug mode and for a sub-asset in the default (non-Unity 7)
                        // presentation; an editor may instead put them in a footer under its content, as a
                        // model's disclosure.
                        bool labelsFooter = !_debugMode && assetEditor?.LabelsPlacement == AssetLabelsPlacement.Footer;
                        bool labelsBlock = _debugMode || (!labelsFooter && !ownsHeader && contentItem.IsSubAsset
                            && ShouldDrawSubAssetLabels(EditorGUI.UsesCompactInspectorStyle, _debugMode));
                        if (labelsBlock) DrawAssetLabels(paper, font, contentItem);
                        _materialSourcePaper = ownsHeader ? paper : null;
                        DrawAssetInspector(paper, font, contentItem, _debugMode, _unitCaptionBinding,
                            _materialSourceOwner ??= MatchesMaterialSourceOwner);
                        if (labelsFooter) DrawAssetLabels(paper, font, contentItem, compactFooter: true);
                    }
                    else
                    {
                        DrawSelectionHeader(paper, font, active);
                        Origami.Separator(paper, "insp_sep_header").Show();

                        if (active is EngineObject engineObj)
                            DrawEngineObjectInspector(paper, font, engineObj);
                        else
                            DrawGenericInspector(paper, font, active);
                    }
                }
            }

            // Multi-selection summary (GameObjects and same-type asset multi-editors already get
            // a full multi-object inspector above).
            if (!_locked && !multiAssetsRendered && Selection.Count > 1 && active is not GameObject)
            {
                                Origami.Header(paper, "insp_h_multi", Loc.Get("inspector.selection")).Underline().Show();
                Origami.Label(paper, "insp_multi_count", $"{Selection.Count} {Loc.Get("inspector.objects_selected")}").Show();

                for (int i = 0; i < Selection.Count && i < 20; i++)
                {
                    var obj = Selection.Selected[i];
                    string name = obj switch
                    {
                        ContentItem ci => $"{(ci.IsFolder ? EditorIcons.Folder : GetExtensionIcon(Path.GetExtension(ci.Name).ToLowerInvariant()))} {ci.Name}",
                        EngineObject eo => $"{EditorIcons.Cube} {eo.Name}",
                        _ => obj.ToString() ?? Loc.Get("inspector.unknown")
                    };
                    Origami.Label(paper, UiId.Cat("insp_sel_", i), name).Show();
                }

                if (Selection.Count > 20)
                    Origami.Label(paper, "insp_more", Loc.Get("inspector.and_more", new { count = Selection.Count - 20 })).Show();
            }

            paper.Box("insp_bottom_pad").Height(20);
        });
            } // insp_scroll_paint_body

            // Universal preview bar at the bottom (collapsible).
            if (showPreview && fit.FooterHeight > 0f)
            {
                if (previewAsset != null)
                    DrawPreviewBar(paper, width, fit, previewAsset);
                else if (previewComponent != null && previewComponentEditor != null)
                    DrawComponentPreviewBar(paper, width, fit, previewComponent, previewComponentEditor);
            }
            if (materialLabels != null && fit.LabelsHeight > 0f)
                DrawMaterialLabelsStrip(paper, width, fit.LabelsHeight, materialLabels);
        } // end Column

        // Drag a script (.cs) from the Project panel onto the inspector to add it as a component.
        DrawScriptComponentDropZone(paper, font, width, height);
    }

    /// <summary>
    /// While a single GameObject is selected and a script asset that resolves to a component type is
    /// being dragged, overlays the inspector with a drop target that adds that component on drop.
    /// </summary>
    private static void DrawScriptComponentDropZone(Paper paper, Scribe.FontFile font, float width, float height)
    {
        if (!DragDrop.IsDragging && !DragDrop.IsDropFrame) return;
        if (DragDrop.Payload is not AssetDragPayload payload) return;

        var go = Selection.ActiveObject as GameObject;
        if (go == null || Selection.GetSelected<GameObject>().Count() != 1) return;

        Type? componentType = XEngine.Editor.Projects.Scripting.ScriptComponentResolver.ResolveComponentType(payload);
        if (componentType == null) return;

        using (paper.Box("insp_script_drop")
            .PositionType(PositionType.SelfDirected).Position(0, 0).Size(width, height)
            .Layer(Layer.Overlay)
            .BackgroundColor(Color.FromArgb(38, EditorTheme.Purple400))
            .BorderColor(EditorTheme.Purple400).BorderWidth(2).Rounded(6)
            .Enter())
        {
            if (DragDrop.IsDragging && paper.IsParentHovered) DragDrop.SetVisualMode(paper, DragVisualMode.Copy);
            paper.Box("insp_script_drop_lbl")
                .Width(UnitValue.Stretch()).Height(UnitValue.Stretch()).IsNotInteractable()
                .Text($"{EditorIcons.Plus}  {Loc.Get("inspector.add_component")}: {componentType.Name}", font)
                .TextColor(EditorTheme.Purple400)
                .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleCenter);

            // Complete the drop: the drag has ended (released) while over this overlay.
            if (paper.IsParentHovered && DragDrop.IsDropFrameFor(paper))
            {
                GameObjectInspector.AddComponentWithUndo(go, componentType);
                DragDrop.EndDrag();
            }
        }
    }

    // ─────────────────────────────────────────────────────────────
    //  Universal Preview Bar
    // ─────────────────────────────────────────────────────────────

    /// <summary>
    /// GameObject materials stay in the embedded inspector. A 256px pipeline preview
    /// on every Hierarchy click was compiling/running post+shadows on the select frame.
    /// </summary>
    internal static bool ShouldPreviewSelection(object? active)
        => active is not GameObject and not null;

    private int CountLockedGameObjects()
    {
        int count = 0;
        for (int i = 0; i < _lockedSelection.Count; i++)
            if (_lockedSelection[i] is GameObject) count++;
        return count;
    }

    internal static bool TryGetComponentPreview(object? active, out MonoBehaviour? component, out CustomEditor? editor)
    {
        component = null;
        editor = null;
        if (active is not GameObject go || go.IsDisposed)
            return false;

        go.GetComponents(s_previewComponentsScratch);
        try
        {
            for (int i = 0; i < s_previewComponentsScratch.Count; i++)
            {
                var c = s_previewComponentsScratch[i];
                if (c.HideFlags.HasFlag(HideFlags.Hide)) continue;
                var custom = EditorRegistries.GetCustomEditor(c.GetType());
                if (custom != null && custom.HasPreview(c))
                {
                    component = c;
                    editor = custom;
                    return true;
                }
            }
        }
        finally
        {
            s_previewComponentsScratch.Clear();
        }
        return false;
    }

    private void DrawComponentPreviewBar(Paper paper, float width, PreviewPaneFit fit,
        MonoBehaviour component, CustomEditor editor)
    {
        var assetChrome = EditorTheme.AssetInspectorChrome;
        float contentH = fit.BodyHeight;
        using (paper.Column("insp_preview_bar").Width(width).Height(fit.FooterHeight).Clip()
            .BackgroundColor(assetChrome.PreviewBackground)
            .BorderColor(assetChrome.PreviewBorder).BorderWidth(assetChrome.PreviewBorderWidth)
            .Rounded(assetChrome.PreviewRadius).Enter())
        {
            DrawPreviewPaneHeader(paper, width, fit.HeaderHeight, asset: null, meshPreview: null);
            if (!_previewPane.Expanded || !fit.HasBody || width < 1f) return;
            using (paper.Row("insp_preview_content").Width(width).Height(contentH).Enter())
                editor.OnPreviewGUI(paper, "insp_pv_comp", component, width, contentH);
        }
    }

    /// <summary>Resolves the currently inspected asset (locked selection or live selection) to a
    /// previewable EngineObject, or null.</summary>
    private Runtime.EngineObject? TryGetPreviewAsset(object? active)
    {
        if (!ShouldPreviewSelection(active))
            return null;
        if (active is not ContentItem ci || ci.IsFolder)
            return null;

        if (!ci.IsSubAsset && ResolveAssetEditor(ci)?.InspectFromMetadata == true)
            return null;

        Guid guid = ci.Guid;
        if (guid == Guid.Empty)
        {
            var entry = EditorAssetBackend.Instance?.GetEntry(ci.RelativePath);
            guid = entry?.Guid ?? Guid.Empty;
        }
        if (guid == Guid.Empty && ci.IsSubAsset)
            guid = ci.Guid;
        if (guid == Guid.Empty) return null;

        var asset = Runtime.AssetDatabase.Get(guid);
        if (asset == null) return null;
        if (AnimationPreviewAvatar.IsPreviewable(asset)) return asset;

        // Optional-package assets (Spine, ...) preview through their own asset editor's hook.
        var assetEditor = EditorRegistries.GetAssetEditor(asset.GetType());
        return assetEditor != null && assetEditor.HasPreview(asset) ? asset : null;
    }

    /// <summary>Draws the collapsible preview bar at the bottom of the inspector. The top edge is a
    /// drag splitter (Unity's resizable asset-preview footer): drag up/down to resize the surface.</summary>
    private void DrawPreviewBar(Paper paper, float width, PreviewPaneFit fit, Runtime.EngineObject asset)
    {
        var assetChrome = EditorTheme.AssetInspectorChrome;
        float contentH = fit.BodyHeight;
        PreviewRenderer? meshPreview = null;
        if (asset is Mesh meshAsset && _previewPane.Expanded && fit.HasBody && width >= 1f)
        {
            _previewWidget ??= new PreviewWidget((int)width, (int)contentH);
            meshPreview = _previewWidget.Get(meshAsset, p => p.SetupForMesh(meshAsset));
        }
        using (paper.Column("insp_preview_bar").Width(width).Height(fit.FooterHeight).Clip()
            .BackgroundColor(assetChrome.PreviewBackground)
            .BorderColor(assetChrome.PreviewBorder).BorderWidth(assetChrome.PreviewBorderWidth)
            .Rounded(assetChrome.PreviewRadius).Enter())
        {
            DrawPreviewPaneHeader(paper, width, fit.HeaderHeight, asset, meshPreview);
            // Collapsed/fitted-zero previews do not create a renderer, tick, or dispatch package hooks.
            if (!_previewPane.Expanded || !fit.HasBody || width < 1f) return;
            _previewWidget ??= new PreviewWidget((int)width, (int)contentH);

            // Preview content.
            if (_previewPane.Expanded)
            {
                if (asset is Mesh mesh)
                {
                    PreviewRenderer preview = meshPreview ?? _previewWidget.Get(mesh, p => p.SetupForMesh(mesh));
                    bool controlsInHeader = HasInlineMeshPreviewControls(width);
                    float chromeHeight = MeshPreviewChromeHeight(preview, controlsInHeader);
                    if (contentH < chromeHeight)
                        DrawConstrainedMeshPreview(paper, mesh, preview, width, contentH, chromeHeight, controlsInHeader);
                    else
                        DrawMeshPreviewBody(paper, mesh, preview, width, contentH, controlsInHeader);
                }
                else
                    using (paper.Row("insp_preview_content").Width(width).Height(contentH).Enter())
                        SetupAndDrawPreview(paper, asset, width, contentH);
            }
        }
    }

    // Keep the capturing ScrollView callback confined to constrained panes.
    private void DrawConstrainedMeshPreview(Paper paper, Mesh mesh, PreviewRenderer preview,
        float width, float contentH, float chromeHeight, bool controlsInHeader)
        => Origami.ScrollView(paper, "insp_preview_mesh_body", width, contentH).Padding(0)
            .ContentHeight(chromeHeight).Body(() => DrawMeshPreviewBody(paper, mesh, preview, width, chromeHeight, controlsInHeader));

    private void DrawMeshPreviewBody(Paper paper, Mesh mesh, PreviewRenderer preview, float width, float contentH,
        bool controlsInHeader)
    {
        float meshToolbarHeight = 0f;
        if (!controlsInHeader && (preview.MeshDisplayMode is MeshPreviewDisplayMode.UVChecker or MeshPreviewDisplayMode.UVLayout))
        {
            using (paper.Row("insp_preview_mesh_uv").Width(width).Height(24).ColBetween(4).Enter())
            {
                Origami.Dropdown(paper, "insp_preview_uv_channel", preview.MeshUvChannel,
                    channel => preview.TrySetMeshUvChannel(channel), MeshUvChannels)
                    .Display(MeshUvChannelLabel).IsItemEnabled(preview.IsMeshUvChannelAvailable)
                    .Width(108).Height(24).PopoverWidth(140).Show();
                if (preview.MeshDisplayMode == MeshPreviewDisplayMode.UVChecker)
                {
                    Origami.Label(paper, "insp_preview_uv_density_label", XEngine.Rosetta.Loc.Get("inspector.density")).Width(44).Height(24).Show();
                    // Unity's preview slider runs from dense on the left to sparse
                    // on the right. Keep its direction without reversing the shared
                    // slider's numeric range; the optional text box is hidden.
                    Origami.IntSlider(paper, "insp_preview_uv_density", 31 - preview.MeshCheckerDensity,
                        value => preview.SetMeshCheckerDensity(31 - value), 1, 30)
                        .ShowValue(false).ShowTooltip(false)
                        .Width(Math.Max(32f, width - 160f)).Height(24).Show();
                }
            }
            meshToolbarHeight += 24f;
        }
        if (!controlsInHeader && preview.IsMeshBlendShape)
        {
            Origami.Dropdown(paper, "insp_preview_mesh_blendshape", preview.MeshBlendShapeIndex,
                index => preview.TrySetMeshBlendShape(index), preview.MeshBlendShapeChoices)
                .Display(preview.MeshBlendShapeLabel).Width(Math.Min(220f, width)).Height(24)
                .PopoverWidth(Math.Min(300f, width)).Show();
            meshToolbarHeight += 24f;
        }
        if (preview.MeshBlendShapeUnavailable.Length != 0)
        {
            Origami.Label(paper, "insp_preview_mesh_blendshape_error", XEngine.Rosetta.Loc.Get("inspector.blendshape_unavailable"))
                .Warning().Ellipsis().Width(width).Height(24).Tooltip(preview.MeshBlendShapeUnavailable).Show();
            meshToolbarHeight += 24f;
        }
        float summaryHeight = Math.Min(MeshPreviewSummaryHeight, Math.Max(0f, contentH - meshToolbarHeight));
        float meshViewHeight = Math.Max(0f, contentH - meshToolbarHeight - summaryHeight);
        if (meshViewHeight >= 1f) SetupAndDrawPreview(paper, mesh, width, meshViewHeight);
        if (summaryHeight >= 1f) DrawMeshPreviewSummary(paper, mesh, width, summaryHeight);
    }

    private static readonly MeshPreviewDisplayMode[] MeshDisplayModes =
        [MeshPreviewDisplayMode.Shaded, MeshPreviewDisplayMode.UVChecker, MeshPreviewDisplayMode.UVLayout, MeshPreviewDisplayMode.VertexColor, MeshPreviewDisplayMode.Normals, MeshPreviewDisplayMode.Tangents, MeshPreviewDisplayMode.Blendshapes];

    private static readonly int[] MeshUvChannels = [0, 1, 2, 3, 4, 5, 6, 7];
    private static readonly IOrigamiIcon MeshPreviewShadedIcon = new SvgIcon(
        "M8 1.4 A6.6 6.6 0 1 0 8 14.6 A6.6 6.6 0 1 0 8 1.4 Z", fill: true);
    private static readonly IOrigamiIcon MeshPreviewWireframeIcon = new SvgIcon(
        "M2.4 4.5 L8 2 L13.6 4.5 L13.6 11.5 L8 14 L2.4 11.5 Z M2.4 4.5 L8 7 L13.6 4.5 M8 7 L8 14 M8 7 L2.4 11.5 M8 7 L13.6 11.5");
    private static string MeshUvChannelLabel(int channel) => channel switch
    {
        1 => "Channel 1", 2 => "Channel 2", 3 => "Channel 3", 4 => "Channel 4",
        5 => "Channel 5", 6 => "Channel 6", 7 => "Channel 7", _ => "Channel 0",
    };

    private static string MeshDisplayLabel(MeshPreviewDisplayMode mode) => mode switch
    {
        MeshPreviewDisplayMode.VertexColor => "Vertex Color",
        MeshPreviewDisplayMode.Normals => "Normals",
        MeshPreviewDisplayMode.Tangents => "Tangents",
        MeshPreviewDisplayMode.UVChecker => "UV Checker",
        MeshPreviewDisplayMode.UVLayout => "UV Layout",
        MeshPreviewDisplayMode.Blendshapes => "Blendshapes",
        _ => "Shaded",
    };

    private static bool HasInlineMeshPreviewControls(float width) => width >= 320f;

    private static float MeshPreviewModeControlWidth(PreviewRenderer preview, bool inlineOptions)
    {
        if (!inlineOptions || preview.MeshDisplayMode is MeshPreviewDisplayMode.Shaded
            or MeshPreviewDisplayMode.UVChecker or MeshPreviewDisplayMode.UVLayout)
            return 28f;
        return Math.Clamp(18f + MeshDisplayLabel(preview.MeshDisplayMode).Length * 5.2f, 58f, 88f);
    }

    private static IOrigamiIcon MeshPreviewModeIcon(MeshPreviewDisplayMode mode) => mode switch
    {
        MeshPreviewDisplayMode.Shaded => MeshPreviewShadedIcon,
        MeshPreviewDisplayMode.UVChecker => EditorIcons.BorderAll_I,
        MeshPreviewDisplayMode.UVLayout => EditorIcons.DrawPolygon_I,
        MeshPreviewDisplayMode.VertexColor => EditorIcons.Palette_I,
        MeshPreviewDisplayMode.Normals => EditorIcons.ArrowsToCircle_I,
        MeshPreviewDisplayMode.Tangents => EditorIcons.VectorSquare_I,
        MeshPreviewDisplayMode.Blendshapes => EditorIcons.Shapes_I,
        _ => EditorIcons.Cube_I,
    };

    private void DrawMeshPreviewHeaderControls(Paper paper, PreviewRenderer preview, float width, float height)
    {
        bool inlineOptions = HasInlineMeshPreviewControls(width);
        float rowWidth = MeshPreviewHeaderControlsWidth(width, preview);
        float controlHeight = Math.Min(20f, height);
        using (paper.Row("insp_preview_settings").Width(rowWidth).Height(height).ColBetween(2).Clip().Enter())
        {
            float modeWidth = MeshPreviewModeControlWidth(preview, inlineOptions);
            var mode = Origami.Dropdown(paper, "insp_preview_mesh_mode", preview.MeshDisplayMode,
                value => preview.TrySetMeshDisplayMode(value), MeshDisplayModes)
                .Display(MeshDisplayLabel).IsItemEnabled(preview.IsMeshDisplayModeAvailable)
                .Variant(OrigamiVariant.Subtle).Width(modeWidth).Height(controlHeight).PopoverWidth(180).NoChevron();
            mode.CustomTrigger(ctx =>
            {
                if (modeWidth >= 50f)
                {
                    paper.Box("insp_preview_mesh_mode_label").Width(UnitValue.Stretch()).Height(controlHeight)
                        .Padding(5, 2, 0, 0).Tooltip("Change display mode")
                        .Text(ctx.DisplayText, EditorTheme.DefaultFont!).FontSize(EditorTheme.FontSizeSmall)
                        .TextColor(EditorTheme.Ink300).Alignment(TextAlignment.MiddleLeft).TextTruncate();
                }
                else
                {
                    paper.Box("insp_preview_mesh_mode_icon").Width(15).Height(controlHeight)
                        .Margin(5, 0, UnitValue.StretchOne, UnitValue.StretchOne).Tooltip($"Display mode: {ctx.DisplayText}")
                        .Icon(paper, MeshPreviewModeIcon(preview.MeshDisplayMode), EditorTheme.Ink300, size: 13f);
                }
                paper.Box("insp_preview_mesh_mode_chevron").Width(8).Height(controlHeight)
                    .Margin(0, 4, UnitValue.StretchOne, UnitValue.StretchOne).IsNotInteractable()
                    .Icon(paper, EditorIcons.ChevronDown_I, EditorTheme.Ink300, size: 7f);
            });
            mode.Show();

            if (inlineOptions && (preview.MeshDisplayMode is MeshPreviewDisplayMode.UVChecker or MeshPreviewDisplayMode.UVLayout))
            {
                Origami.Dropdown(paper, "insp_preview_uv_channel", preview.MeshUvChannel,
                    channel => preview.TrySetMeshUvChannel(channel), MeshUvChannels)
                    .Display(MeshUvChannelLabel).IsItemEnabled(preview.IsMeshUvChannelAvailable)
                    .Variant(OrigamiVariant.Subtle).Width(84).Height(controlHeight).PopoverWidth(140).Show();
                if (preview.MeshDisplayMode == MeshPreviewDisplayMode.UVChecker)
                {
                    using (paper.Box("insp_preview_uv_density_host").Width(60).Height(controlHeight)
                        .Tooltip("Checker density").Enter())
                    {
                        Origami.IntSlider(paper, "insp_preview_uv_density", 31 - preview.MeshCheckerDensity,
                            value => preview.SetMeshCheckerDensity(31 - value), 1, 30)
                            .ShowValue(false).ShowTooltip(false).Width(60).Height(controlHeight).Show();
                    }
                }
            }
            if (inlineOptions && preview.IsMeshBlendShape)
            {
                Origami.Dropdown(paper, "insp_preview_mesh_blendshape", preview.MeshBlendShapeIndex,
                    index => preview.TrySetMeshBlendShape(index), preview.MeshBlendShapeChoices)
                    .Display(preview.MeshBlendShapeLabel).Width(Math.Clamp(width * 0.3f, 88f, 140f))
                    .Height(controlHeight).PopoverWidth(Math.Min(300f, width)).Show();
            }

            DrawMeshWireButton(paper, preview, controlHeight);
            EditorToolbar.IconButton(paper, "insp_preview_settings_button", EditorIcons.EllipsisVertical_I,
                _previewSettingsClick ??= ShowPreviewSettings, height: controlHeight)
                .Tooltip("Preview settings").Width(24).Show();
        }
    }

    private static void DrawMeshWireButton(Paper paper, PreviewRenderer? preview, float height)
    {
        if (preview == null) return;
        EditorToolbar.IconButton(paper, "insp_preview_wire", MeshPreviewWireframeIcon, () =>
        {
            preview.ShowMeshWireframe = !preview.ShowMeshWireframe;
        }, active: preview.CanShowMeshWireframe && preview.ShowMeshWireframe,
            enabled: preview.CanShowMeshWireframe, height: height)
            .Tooltip(preview.IsMeshUvLayout ? "UV Layout already displays surface edges."
                : preview.CanShowMeshWireframe ? "Show triangle edges over the shaded mesh."
                : preview.MeshWireframeUnavailable.Length != 0 ? preview.MeshWireframeUnavailable : "Wireframe is unavailable.")
            .Show();
    }

    /// <summary>Dispatches to the right PreviewRenderer setup based on asset type.</summary>
    private void SetupAndDrawPreview(Paper paper, Runtime.EngineObject asset, float width, float contentH)
    {
        float previewW = width;
        switch (asset)
        {
            case Runtime.Resources.Material mat:
                _previewWidget!.Get(mat, p => p.SetupForMaterial(mat)).DrawPreview(paper, "insp_pv", previewW, contentH);
                break;
            case Runtime.Resources.Mesh mesh:
                _previewWidget!.Get(mesh, p => p.SetupForMesh(mesh)).DrawPreview(paper, "insp_pv", previewW, contentH);
                break;
            // Model files import as PrefabAsset (prowl-sync M4.1) — one preview path covers both.
            case Runtime.Resources.PrefabAsset prefab:
                // Animated model preview: when the import-settings editor tracks this model and
                // holds clips, play its selected clip on the model itself with the shared
                // transport (Unity parity: selecting an animated FBX animates the preview).
                if (TryGetModelPreviewClip(prefab.AssetID, out AnimationClip? modelClip))
                {
                    DrawAnimationAssetPreview(paper, modelClip, width, width, avatarOverride: prefab, contentH: contentH);
                    break;
                }
                SubAssetEntry[] modelSubs = EditorAssetBackend.Instance?.GetSubAssets(prefab.AssetID) ?? [];
                bool hasClips = false;
                for (int i = 0; i < modelSubs.Length && !hasClips; i++)
                    hasClips = modelSubs[i].Type == typeof(AnimationClip);
                float clipListW = hasClips ? Math.Min(140f, width * 0.4f) : 0f;
                _previewWidget!.Get(prefab, p => p.SetupForPrefab(prefab))
                    .DrawPreview(paper, "insp_pv", previewW - clipListW, contentH);
                if (hasClips)
                {
                    using (paper.Column("insp_pv_clips").Width(clipListW).Height(contentH).Clip().Enter())
                        DrawModelClipList(paper, clipListW, prefab.AssetID, modelSubs);
                }
                break;
            case AnimationClip animClip:
                DrawAnimationAssetPreview(paper, animClip, width, previewW, contentH: contentH);
                break;
            case AnimatorController controller:
                DrawAnimationAssetPreview(paper, controller, width, previewW, contentH: contentH);
                break;
            case BlendTree blendTree:
                DrawAnimationAssetPreview(paper, blendTree, width, previewW, contentH: contentH);
                break;
            case AvatarMask:
                DrawAvatarMaskPreview(paper, previewW, contentH);
                break;
            case Runtime.Resources.Texture2D tex:
                DrawTexturePreviewPane(paper, tex, previewW, contentH);
                break;
            default:
                var assetEditor = EditorRegistries.GetAssetEditor(asset.GetType());
                if (assetEditor != null && assetEditor.HasPreview(asset))
                {
                    _customPreviewEditor = assetEditor;
                    assetEditor.OnPreviewGUI(paper, "insp_pv_pkg", asset, width, contentH);
                }
                else if (asset.GetType().Name == "TimelineAsset")
                {
                    DrawTimelinePreview(paper, previewW, contentH);
                }
                break;
        }
    }

    private void DrawAnimationAssetPreview(Paper paper, EngineObject asset, float width, float previewW,
        EngineObject? avatarOverride = null, float contentH = PreviewContentHeight)
    {
        bool usingCustom = false;
        EngineObject? avatar = avatarOverride ?? AnimationPreviewAvatar.ResolveAvatar(asset.AssetID, out usingCustom);
        Guid avatarKey = avatar?.AssetID ?? Guid.Empty;
        if (avatarKey != _previewAvatarKey)
        {
            _previewWidget!.Invalidate();
            _previewAvatarKey = avatarKey;
        }

        // Narrow panes fold the transport into two stacked rows — reserve the extra height.
        bool compactTransport = previewW < 720f;
        float transportH = PreviewOverlayHeight * (compactTransport ? 2 : 1);
        float viewH = Math.Max(0f, contentH - transportH);
        var renderer = _previewWidget!.Get(asset, p =>
        {
            switch (asset)
            {
                case AnimationClip clip:
                    p.SetupForAnimationClip(clip, avatar);
                    break;
                case AnimatorController controller:
                    p.SetupForAnimatorController(controller, avatar);
                    break;
                case BlendTree tree:
                    p.SetupForBlendTree(tree, avatar);
                    break;
            }
        });

        bool hasModel = renderer.HasSkinnedAvatar;
        if (hasModel && viewH >= 1f)
        {
            renderer.TickPreview((float)Time.UnscaledDeltaTime);
            RequestPreviewAnimationFrame(renderer);
        }
        else if (!hasModel)
        {
            // Skeleton markers remain available to debug preview callers. An Inspector
            // without a renderable model presents only the drop hint and stays idle.
            renderer.PreviewPlaying = false;
            viewH = contentH;
        }

        if (hasModel && contentH < transportH)
        {
            DrawConstrainedAnimationPreview(paper, renderer, previewW, contentH, transportH, compactTransport);
            return;
        }

        using (paper.Column("insp_pv_anim_col").Width(previewW).Height(contentH).Clip().Enter())
        {
            if (viewH >= 1f)
            {
                // Fixed-position model controls must not cover the transport when the
                // fitted viewport is shorter than their normal overlay positions.
                using (paper.Column("insp_preview_animation_surface").Width(previewW).Height(viewH).Clip().Enter())
                {
                    if (hasModel)
                        renderer.DrawPreview(paper, "insp_pv", previewW, viewH);
                    else
                        paper.Box("insp_pv").Width(previewW).Height(viewH)
                            .BackgroundColor(AnimationEditorChrome.ModelPreviewEmpty);
                    bool canResetTarget = avatarOverride == null
                        && !string.IsNullOrEmpty(EditorSettings.Instance.LastAnimationPreviewAvatarGuid);
                    float pickerWidth = avatarOverride == null ? 64f : 0f;
                    string source = avatarOverride != null ? "Source" : usingCustom ? "Custom" : "Auto";
                    using (paper.Row("insp_preview_av_overlay").PositionType(PositionType.SelfDirected).Position(6, 4)
                        .Width(Math.Max(0f, previewW - 12f)).Height(20).Enter())
                    {
                        Origami.Label(paper, "insp_preview_av", avatar != null ? $"Model: {avatar.Name} ({source})" : "Model: (none) (Auto)")
                            .Ellipsis().Width(Math.Max(0f, previewW - 12f - pickerWidth - (canResetTarget ? 48f : 0f))).Height(20).Show();
                        if (avatarOverride == null)
                            Origami.Button(paper, "insp_preview_av_choose", XEngine.Rosetta.Loc.Get("inspector.model_picker"), OpenAnimationPreviewModelPicker)
                                .Ghost().Width(pickerWidth).Height(20).Tooltip("Choose a model asset for animation preview.").Show();
                        if (canResetTarget)
                            Origami.Button(paper, "insp_preview_av_auto", XEngine.Rosetta.Loc.Get("inspector.auto"), () =>
                            {
                                AnimationPreviewAvatar.UseAutomaticAvatar();
                                _previewWidget?.Invalidate();
                            }).Ghost().Width(48).Height(20).Tooltip("Use this clip's source model automatically.").Show();
                    }
                    if (hasModel && renderer.AnimationBindingMessage is { } bindingMessage)
                    {
                        bindingMessage.Tooltip.MaxWidth = Math.Max(40f, Math.Min(360f, previewW - 12f));
                        using (paper.Box("insp_preview_binding_overlay").PositionType(PositionType.SelfDirected).Position(6, 26)
                            .Width(Math.Max(0f, previewW - 12f)).Height(20).Tooltip(bindingMessage.Tooltip).Enter())
                        {
                            var label = Origami.Label(paper, "insp_preview_binding", bindingMessage.Text)
                                .Ellipsis().Width(Math.Max(0f, previewW - 12f)).Height(20);
                            if (bindingMessage.IsWarning) label.Warning();
                            else label.TextColor(AnimationEditorChrome.TextMuted);
                            label.Show();
                        }
                    }
                    // A clip selected inside its model importer always previews that source model.
                    if (avatarOverride == null) DrawPreviewDropOverlay(paper, previewW, viewH);

                    if (!hasModel)
                    {
                        paper.Box("insp_pv_empty").PositionType(PositionType.SelfDirected).Position(0, 0)
                            .Size(previewW, viewH).IsNotInteractable()
                            .Text(AnimationEditorChrome.EmptyPreview, EditorTheme.DefaultFont!)
                            .TextColor(AnimationEditorChrome.TextMuted).Alignment(TextAlignment.MiddleCenter);
                    }
                }
            }
            if (hasModel) DrawPreviewTransport(paper, renderer, previewW, compactTransport);
        }
    }

    private void DrawConstrainedAnimationPreview(Paper paper, PreviewRenderer renderer,
        float previewW, float contentH, float transportH, bool compactTransport)
        => Origami.ScrollView(paper, "insp_preview_animation_body", previewW, contentH).Padding(0)
            .ContentHeight(transportH).Body(() =>
            {
                using (paper.Column("insp_pv_anim_col").Width(previewW).Height(transportH).Clip().Enter())
                    DrawPreviewTransport(paper, renderer, previewW, compactTransport);
            });

    private static void OpenAnimationPreviewModelPicker()
    {
        GUI.Popups.SelectorModal.Open("Select Preview Model", typeof(PrefabAsset), GUI.Popups.SelectorTabs.Assets,
            static selected =>
            {
                if (AnimationPreviewAvatar.TryChooseAvatar(selected))
                    EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.ExplicitRepaint);
            });
    }

    private void DrawPreviewTransport(Paper paper, PreviewRenderer renderer, float width, bool compact)
    {
        bool rateUnknown = renderer.PreviewFrameRate == 0f;
        float rate = rateUnknown ? AnimationFrameTime.PreviewFallbackRate : renderer.PreviewFrameRate;
        string frameSuffix = rateUnknown ? "*" : "";
        string frameHint = rateUnknown ? AnimationFrameTime.UnknownRateHint : "Elapsed frame at the clip's nominal frame rate.";
        if (compact)
        {
            // Two stacked rows so every control stays usable in narrow docks: play + scrub on
            // top, clip/time/speed beneath. The preview viewport already reserved 2 rows.
            using (paper.Row("insp_pv_tr").Width(width).Height(PreviewOverlayHeight).ColBetween(6).Padding(6, 6, 2, 2).Enter())
            {
                string playLabel = renderer.PreviewPlaying ? "Pause" : "Play";
                Origami.Button(paper, "insp_pv_play", playLabel, () =>
                {
                    renderer.PreviewPlaying = !renderer.PreviewPlaying;
                    RequestPreviewAnimationFrame(renderer);
                }).Width(52).Height(24).Show();
                DrawPreviewScrubber(paper, renderer);
            }
            using (paper.Row("insp_pv_tr2").Width(width).Height(PreviewOverlayHeight).ColBetween(6).Padding(6, 6, 2, 2).Enter())
            {
                if (!string.IsNullOrEmpty(renderer.PreviewClipName))
                {
                    DrawPreviewClipName(paper, renderer.PreviewClipName, Math.Min(100f, width * 0.25f), width);
                }
                float dur = renderer.PreviewDuration;
                float t = renderer.PreviewTime;
                int frame = dur > 0f ? AnimationFrameTime.Frame(t, rate) : 0;
                string timeLabel = width < 340f ? $"{t:F2}s  f{frame}{frameSuffix}"
                    : $"{t:F2}s ({renderer.PreviewNormalizedTime * 100f:F1}%) Frame {frame}{frameSuffix}";
                float clipLabelW = string.IsNullOrEmpty(renderer.PreviewClipName) ? 0f : Math.Min(100f, width * 0.25f);
                Origami.Label(paper, "insp_pv_time", timeLabel).Tooltip(frameHint).Width(Math.Max(0f, width - clipLabelW - 88f)).Height(24).Show();
                Origami.NumericField(paper, "insp_pv_spd", renderer.PreviewSpeed, v => renderer.PreviewSpeed = v)
                    .Width(64).Height(24).Min(0.1f).Max(2f).Format("0.00").Suffix("x").Show();
            }
            return;
        }

        using (paper.Row("insp_pv_tr").Width(width).Height(PreviewOverlayHeight).ColBetween(6).Padding(6, 6, 2, 2).Enter())
        {
            string playLabel = renderer.PreviewPlaying ? "Pause" : "Play";
            Origami.Button(paper, "insp_pv_play", playLabel, () =>
            {
                renderer.PreviewPlaying = !renderer.PreviewPlaying;
                RequestPreviewAnimationFrame(renderer);
            }).Width(52).Height(24).Show();

            if (!string.IsNullOrEmpty(renderer.PreviewClipName))
                DrawPreviewClipName(paper, renderer.PreviewClipName, 100f, width);

            float norm = renderer.PreviewNormalizedTime;
            DrawPreviewScrubber(paper, renderer);

            float dur = renderer.PreviewDuration;
            float t = renderer.PreviewTime;
            int frame = dur > 0f ? AnimationFrameTime.Frame(t, rate) : 0;
            float pct = norm * 100f;
            // The scrub thumb extends beyond its track at the endpoint.
            Origami.Label(paper, "insp_pv_time",
                $"{t:F2}s ({pct:F1}%) Frame {frame}{frameSuffix}").Tooltip(frameHint).Padding(10f, 0f).Height(24).Show();

            Origami.Slider(paper, "insp_pv_spd", renderer.PreviewSpeed, v => renderer.PreviewSpeed = v,
                0.1f, 2f).Width(120).Height(24).ShowValue(false).Show();
            Origami.Label(paper, "insp_pv_spdl", $"{renderer.PreviewSpeed:F2}x").Height(24).Show();

            if (renderer.HasBlendParameter)
            {
                Origami.Slider(paper, "insp_pv_blend", renderer.BlendParameter, v => renderer.BlendParameter = v,
                    0f, 1f).Width(80).Height(24).ShowValue(false).Show();
            }
        }
    }

    private void RequestPreviewAnimationFrame(PreviewRenderer renderer)
    {
        if (EditorUiRenderGate.ShouldInvalidateForInspectorPreview(renderer.HasLiveAnimation))
            EditorApplication.Instance?.RequestContinuousRedraw(this);
    }

    private static void DrawPreviewScrubber(Paper paper, PreviewRenderer renderer)
    {
        Origami.Slider(paper, "insp_pv_scrub", renderer.PreviewNormalizedTime, v =>
        {
            renderer.PreviewPlaying = false;
            renderer.SeekPreview(v);
        }, 0f, 1f).Height(24).ShowValue(false).KeyboardInput((input, _) =>
        {
            if (input.IsKeyPressedOrRepeating(PaperKey.Left)) renderer.NudgePreviewTime(-0.01f);
            if (input.IsKeyPressedOrRepeating(PaperKey.Right)) renderer.NudgePreviewTime(0.01f);
        }).Show();
    }

    private void DrawPreviewClipName(Paper paper, string name, float width, float hostWidth)
    {
        // Keep the time field readable, while preserving the full identity on hover.
        _previewClipNameTooltip.Text = name;
        _previewClipNameTooltip.MaxWidth = Math.Max(40f, Math.Min(360f, hostWidth - 12f));
        using (paper.Box("insp_pv_clipn_host").Width(width).Height(24).Tooltip(_previewClipNameTooltip).Enter())
            Origami.Label(paper, "insp_pv_clipn", name).Ellipsis().Width(width).Height(24).Show();
    }

    private void DrawPreviewDropOverlay(Paper paper, float width, float height)
    {
        if (!DragDrop.IsDragging && !DragDrop.IsDropFrame) return;
        if (DragDrop.Payload is not AssetDragPayload) return;

        using (paper.Box("insp_pv_drop")
            .PositionType(PositionType.SelfDirected).Position(0, 0)
            .Size(width, height)
            .Layer(Layer.Overlay)
            .BackgroundColor(Color.FromArgb(40, 44, 93, 135))
            .Enter())
        {
            if (DragDrop.IsDragging && paper.IsParentHovered && DragDrop.Payload is AssetDragPayload drag)
                DragDrop.SetVisualMode(paper, drag.AssetType == typeof(PrefabAsset) ? DragVisualMode.Link : DragVisualMode.Rejected);
            if (paper.IsParentHovered && DragDrop.IsDropFrameFor(paper)
                && AnimationPreviewAvatar.TryAcceptDrop(DragDrop.Payload, out _))
            {
                _previewWidget?.Invalidate();
                DragDrop.EndDrag();
            }
        }
    }

    private void DrawAvatarMaskPreview(Paper paper, float previewW, float contentH)
    {
        paper.Box("insp_pv_mask").Width(previewW).Height(contentH)
            .BackgroundColor(AnimationEditorChrome.PreviewEmpty)
            .Text("Avatar Mask", EditorTheme.DefaultFont!)
            .TextColor(AnimationEditorChrome.TextMuted)
            .Alignment(XEngine.PaperUI.TextAlignment.MiddleCenter);
    }

    private static void DrawTimelinePreview(Paper paper, float previewW, float contentH)
    {
        paper.Box("insp_pv_tl").Width(previewW).Height(contentH)
            .BackgroundColor(AnimationEditorChrome.Canvas)
            .OnPostLayout((handle, r) => paper.Draw(ref handle, (canvas, rect) =>
            {
                float rx = (float)rect.Min.X, ry = (float)rect.Min.Y;
                float rw = (float)rect.Size.X, rh = (float)rect.Size.Y;
                canvas.RectFilled(rx, ry, rw, rh, AnimationEditorChrome.Canvas32);
                float row = MathF.Max(8f, (rh - 16f) / 4f);
                var colors = new[]
                {
                    new XEngine.Vector.Color32(70, 130, 180, 255),
                    new XEngine.Vector.Color32(60, 160, 90, 255),
                    new XEngine.Vector.Color32(180, 140, 50, 255),
                    new XEngine.Vector.Color32(160, 70, 90, 255),
                };
                for (int i = 0; i < 4; i++)
                    canvas.RectFilled(rx + 8f, ry + 8f + i * row, rw - 16f, row - 4f, colors[i]);
            }));
    }

    /// <summary>
    /// The Model Import Settings editor is resolved through the registry's per-type instance cache,
    /// so the Animation-tab clip selection and the preview bar share one editor instance. The guid
    /// guard rejects the instance's stale clip list when a plain prefab (never tracked by it) or a
    /// not-yet-drawn model is selected — those fall back to the static prefab preview.
    /// </summary>
    private static bool TryGetModelPreviewClip(Guid prefabGuid, out AnimationClip? clip)
    {
        clip = null;
        if (prefabGuid == Guid.Empty) return false;
        if (EditorRegistries.GetAssetEditorForImporter(nameof(XEngine.Editor.Importers.EditorModelImporter))
            is not ModelAssetEditor editor)
            return false;
        return editor.TryGetPreviewClip(prefabGuid, out clip!);
    }

    private void DrawModelClipList(Paper paper, float width, Guid parentGuid, SubAssetEntry[] subs)
    {
        int shown = 0;
        for (int i = 0; i < subs.Length && shown < 8; i++)
        {
            if (subs[i].Type != typeof(AnimationClip)) continue;
            Guid clipGuid = subs[i].Guid;
            string name = subs[i].Name;
            Origami.Button(paper, UiId.Cat("insp_pv_clip_", shown), name, () =>
            {
                if (AssetDatabase.Get(clipGuid) is AnimationClip clip)
                {
                    EngineObject? avatar = AssetDatabase.Get(parentGuid);
                    _previewWidget?.Invalidate();
                    _previewWidget?.Get(clip, p => p.SetupForAnimationClip(clip, avatar));
                }
            }).Width(width).Show();
            shown++;
        }
    }

    private const float TexturePreviewSummaryHeight = 20f;

    private TextureImportType? ResolveTextureImportType(Texture2D tex)
    {
        if (tex == null || tex.IsDisposed || tex.AssetID == Guid.Empty || Project.Current == null)
            return null;
        AssetEntry? entry = EditorAssetBackend.Instance?.GetEntry(tex.AssetID);
        if (entry == null || !Project.Current.TryGetEditableAssetPath(entry.Path, out string path)) return null;
        string metaPath = MetaFile.GetMetaPath(path);
        if (!File.Exists(metaPath)) return null;
        long ticks = File.GetLastWriteTimeUtc(metaPath).Ticks;
        if (_texturePreviewMetaGuid == tex.AssetID && _texturePreviewMetaTicks == ticks)
            return _texturePreviewImportType;

        _texturePreviewMetaGuid = tex.AssetID;
        _texturePreviewMetaTicks = ticks;
        try
        {
            var meta = MetaFile.Read(metaPath);
            _texturePreviewImportType = meta.Settings != null
                ? TextureImporter.ResolveImportType(meta.Settings)
                : TextureImportType.Default;
        }
        catch
        {
            _texturePreviewImportType = null;
        }
        return _texturePreviewImportType;
    }

    private void DrawTexturePreviewPane(Paper paper, Runtime.Resources.Texture2D tex, float previewW, float contentH)
    {
        _texturePreviewSubject = tex;
        TextureImportType? importType = ResolveTextureImportType(tex);
        _texturePreview.SetTextureCapabilities(tex.Width, tex.Height, tex.IsMipmapped,
            importType == TextureImportType.NormalMap, resetDefaults: false);

        float summaryH = Math.Min(TexturePreviewSummaryHeight, Math.Max(0f, contentH));
        float viewH = Math.Max(0f, contentH - summaryH);
        Texture2D surface = _texturePreviewSurface.Resolve(tex, _texturePreview);
        SpriteImportSettings? spriteSettings = importType == TextureImportType.Sprite && tex.AssetID != Guid.Empty
            ? SpriteEditRegistry.Get(tex.AssetID).Settings
            : null;
        int mipLevel = _texturePreview.MipLevel;

        using (paper.Column("insp_pv_tex_col").Width(previewW).Height(contentH).Clip().Enter())
        {
            if (viewH >= 1f)
            {
                using (paper.Box("insp_pv_tex").Width(previewW).Height(viewH)
                    .BackgroundColor(EditorTheme.Neutral600)
                    .StopEventPropagation()
                    .Tooltip("Scroll to zoom; drag to pan. Click Frame or Reset View to restore the home view.")
                    .OnDragging(e => _texturePreview.PanBy(e.Delta))
                    .OnScroll(e => _texturePreview.ZoomBy(e.Delta))
                    .OnPostLayout((handle, r) => paper.Draw(ref handle, (canvas, rect) =>
                    {
                        DrawTexturePreview(canvas, rect, tex, surface, _texturePreview, spriteSettings);
                    })).Enter())
                {
                    if (mipLevel > 0)
                    {
                        paper.Box("insp_pv_tex_mip_badge")
                            .PositionType(PositionType.SelfDirected).Position(6, 6)
                            .Width(UnitValue.Auto).Height(18).Padding(6, 6, 0, 0).Rounded(3)
                            .BackgroundColor(Color.FromArgb(190, 20, 20, 24)).IsNotInteractable()
                            .Text(TexturePreviewState.FormatMipBadge(tex.Width, tex.Height, mipLevel), EditorTheme.DefaultFont!)
                            .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.Ink500)
                            .Alignment(TextAlignment.MiddleCenter);
                    }
                }
            }

            if (summaryH >= 1f && !tex.IsDisposed)
            {
                string info = TexturePreviewState.FormatInfoString(
                    tex.Width, tex.Height, tex.ImageFormat, tex.IsMipmapped, tex.GetSize(), importType);
                paper.Box("insp_pv_tex_summary").Width(previewW).Height(summaryH).Padding(6, 6, 0, 0)
                    .BackgroundColor(AnimationEditorChrome.PreviewHeader).IsNotInteractable()
                    .Text(info, EditorTheme.DefaultFont!)
                    .FontSize(EditorTheme.FontSizeSmall).TextColor(AnimationEditorChrome.PreviewTitleText)
                    .Alignment(TextAlignment.MiddleCenter).TextTruncate();
            }
        }
    }

    /// <summary>Renders a Texture2D with a checkerboard backdrop, aspect-fit, optional channel/mip/normal
    /// transformed surface, and the single sprite's pivot or multiple sprite outlines.</summary>
    private static void DrawTexturePreview(XEngine.Quill.Canvas canvas, XEngine.Vector.Rect rect,
        Runtime.Resources.Texture2D tex, Runtime.Resources.Texture2D surface, TexturePreviewState state,
        SpriteImportSettings? spriteSettings)
    {
        // The inspector holds a raw Texture2D across frames; the asset database's idle sweep can
        // dispose it between draws (crash: ObjectDisposedException on Width). Skip the preview
        // frame instead — the next selection refresh re-resolves the asset.
        if (tex == null || tex.IsDisposed || surface == null || surface.IsDisposed)
            return;

        float rx = (float)rect.Min.X, ry = (float)rect.Min.Y;
        float rw = (float)(rect.Max.X - rect.Min.X), rh = (float)(rect.Max.Y - rect.Min.Y);
        state.SetViewport(rw, rh, tex.Width, tex.Height);

        // Checkerboard so alpha reads clearly.
        const float cell = 10f;
        var ca = XEngine.Vector.Color32.FromArgb(255, 44, 40, 54);
        var cb = XEngine.Vector.Color32.FromArgb(255, 34, 30, 44);
        int cols = (int)MathF.Ceiling(rw / cell);
        int crows = (int)MathF.Ceiling(rh / cell);
        for (int cy = 0; cy < crows; cy++)
            for (int cx = 0; cx < cols; cx++)
            {
                float px = rx + cx * cell, py = ry + cy * cell;
                float cw = MathF.Min(cell, rx + rw - px), ch = MathF.Min(cell, ry + rh - py);
                canvas.RectFilled(px, py, cw, ch, ((cx + cy) & 1) == 0 ? ca : cb);
            }

        TexturePreviewLayout layout = state.GetLayout(rx, ry);
        float drawX = layout.X, drawY = layout.Y, drawW = layout.Width, drawH = layout.Height;
        if (drawW <= 0f || drawH <= 0f) return;

        // Brush-texture fill with Y-flip (textures are stored Y-up).
        canvas.SetBrushTexture(surface);
        canvas.SetBrushTextureTransform(
            XEngine.Vector.Spatial.Transform2D.CreateTranslation(drawX, drawY + drawH) *
            XEngine.Vector.Spatial.Transform2D.CreateScale(drawW, -drawH));
        canvas.RectFilled(drawX, drawY, drawW, drawH, XEngine.Vector.Color32.FromArgb(255, 255, 255, 255));
        canvas.ClearBrushTexture();

        if (spriteSettings is { Mode: SpriteMode.Single })
        {
            var pivot = spriteSettings.Slices.Count > 0
                ? spriteSettings.Slices[0].PivotIn(PivotUnitMode.Normalized)
                : Sprite.PivotFromAlignment(spriteSettings.GeneratedPivot, new XEngine.Vector.Float2(0.5f, 0.5f));
            SpriteEditorWindow.DrawPivotMarker(canvas, new(drawX + pivot.X * drawW, drawY + (1f - pivot.Y) * drawH));
        }

        // Unity's TextureInspector outlines each sliced sprite when Sprite Mode is Multiple.
        if (spriteSettings is { Mode: SpriteMode.Multiple, Slices.Count: > 0 } && tex.Width > 0 && tex.Height > 0)
        {
            float sx = drawW / tex.Width;
            float sy = drawH / tex.Height;
            var outline = XEngine.Vector.Color32.FromArgb(220, 120, 215, 255);
            canvas.SetStrokeColor(outline);
            canvas.SetStrokeWidth(1f);
            for (int i = 0; i < spriteSettings.Slices.Count; i++)
            {
                var def = spriteSettings.Slices[i];
                if (def.Rect.Width <= 0 || def.Rect.Height <= 0) continue;
                float x = drawX + def.Rect.X * sx;
                float y = drawY + (tex.Height - (def.Rect.Y + def.Rect.Height)) * sy;
                float w = def.Rect.Width * sx;
                float h = def.Rect.Height * sy;
                canvas.BeginPath();
                canvas.Rect(x, y, w, h);
                canvas.Stroke();
            }
        }
    }

    private void DrawEmpty(Paper paper, Scribe.FontFile font, float width)
    {
        paper.Box("insp_empty").Height(80)
            .Text(Loc.Get("inspector.nothing_selected"), font)
            .TextColor(EditorTheme.Ink300)
            .FontSize(EditorTheme.FontSize)
            .Alignment(TextAlignment.MiddleCenter);

        paper.Box("insp_hint").Height(30)
            .Text(Loc.Get("inspector.nothing_selected_hint"), font)
            .TextColor(EditorTheme.Ink300)
            .FontSize(EditorTheme.FontSizeSmall)
            .Alignment(TextAlignment.MiddleCenter);
    }

    internal static void DrawSelectionHeader(Paper paper, Scribe.FontFile font, object active,
        AssetSubAssetHeader? subAssetHeader = null)
    {
        if (subAssetHeader is { } header && active is ContentItem { IsSubAsset: true })
        {
            Texture2D? thumbnail = header.ThumbnailGuid == Guid.Empty
                ? null
                : EditorAssetBackend.Instance?.GetThumbnailTexture(header.ThumbnailGuid);
            DrawMeshSubAssetSelectionHeader(paper, font, header.Title, header.Style, thumbnail);
            return;
        }

        string icon;
        string name;
        string typeName;

        if (active is ContentItem ci)
        {
            icon = ci.IsFolder ? EditorIcons.Folder : GetExtensionIcon(Path.GetExtension(ci.Name).ToLowerInvariant());
            name = ci.Name;
            typeName = ci.IsFolder ? Loc.Get("inspector.folder") : ci.TypeLabel;
        }
        else if (active is EngineObject eo)
        {
            icon = EditorIcons.Cube;
            name = eo.Name;
            typeName = eo.GetType().Name;
        }
        else
        {
            icon = EditorIcons.CircleInfo;
            name = active.ToString() ?? Loc.Get("inspector.unknown");
            typeName = active.GetType().Name;
        }

        // Unity 7000.0.0a8 gives an imported asset's Inspector the title "<name> (<type>) Import Settings"
        // on one line (the audio importer's reference capture); the name alone keeps the two lines.
        bool importSettings = TryGetImportSettingsTitle(typeName, out string importType);

        using (paper.Row("insp_header")
            .Height(40).Padding(4, 0, 4, 4).RowBetween(8)
            .Enter())
        {
            // Large icon
            paper.Box("insp_h_icon")
                .Width(32).Height(32)
                .BackgroundColor(EditorTheme.Hover)
                .Rounded(6)
                .Text(icon, font)
                .TextColor(EditorTheme.Purple400)
                .FontSize(18f)
                .Alignment(TextAlignment.MiddleCenter);

            using (paper.Column("insp_h_info").Height(32).ColBetween(1).Enter())
            {
                // Next to the icon, as Unity's header has it; a title wider than the space left is cut
                // with an ellipsis instead of running over the icon.
                paper.Box("insp_h_name")
                    .Width(UnitValue.Stretch())
                    .Height(importSettings ? 32 : 18)
                    .Text(importSettings ? $"{name} ({importType}) Import Settings" : name, font)
                    .TextColor(EditorTheme.Ink500)
                    .FontSize(EditorTheme.FontSize)
                    .Alignment(TextAlignment.MiddleLeft)
                    .TextTruncate();

                if (!importSettings)
                    paper.Box("insp_h_type")
                        .Width(UnitValue.Stretch())
                        .Height(14)
                        .Text(typeName, font)
                        .TextColor(EditorTheme.Ink400)
                        .FontSize(EditorTheme.FontSizeSmall)
                        .Alignment(TextAlignment.MiddleLeft)
                        .TextTruncate();
            }
        }
    }

    /// <summary>The type name Unity shows for an imported asset whose Inspector is its importer's, for
    /// the asset types whose importer Inspector is aligned. False for every other type label.</summary>
    private static bool TryGetImportSettingsTitle(string? typeLabel, out string importType)
    {
        importType = string.Empty;
        if (string.IsNullOrWhiteSpace(typeLabel)) return false;
        int dot = typeLabel.LastIndexOf('.');
        string typeName = dot >= 0 ? typeLabel[(dot + 1)..] : typeLabel;
        if (typeName.Equals("Texture2D", StringComparison.OrdinalIgnoreCase))
        {
            importType = "Texture 2D";
            return true;
        }
        if (typeName.Equals("AudioClip", StringComparison.OrdinalIgnoreCase))
        {
            importType = "Audio Clip";
            return true;
        }
        return false;
    }

    internal static bool TryGetUnityMeshSubAssetHeader(ContentItem item, bool enabled,
        out string title, out AssetTypeStyle typeStyle, out Guid thumbnailGuid)
    {
        title = string.Empty;
        typeStyle = default;
        thumbnailGuid = Guid.Empty;
        if (!enabled || !item.IsSubAsset || !IsMeshTypeLabel(item.TypeLabel)) return false;

        title = $"{item.Name} (Mesh)";
        typeStyle = AssetTypeStyles.For(".mesh", "Mesh");
        thumbnailGuid = item.Guid;
        return true;
    }

    private static bool IsMeshTypeLabel(string? typeLabel)
    {
        if (string.IsNullOrWhiteSpace(typeLabel)) return false;
        int dot = typeLabel.LastIndexOf('.');
        string typeName = dot >= 0 ? typeLabel[(dot + 1)..] : typeLabel;
        return string.Equals(typeName, "Mesh", StringComparison.OrdinalIgnoreCase);
    }

    private static void DrawMeshSubAssetSelectionHeader(Paper paper, Scribe.FontFile font,
        string title, AssetTypeStyle typeStyle, Texture2D? thumbnail)
    {
        using (paper.Row("insp_header").Height(40).Padding(4, 0, 4, 4).RowBetween(8).Enter())
        {
            var icon = paper.Box("insp_h_icon").Width(32).Height(32)
                .BackgroundColor(System.Drawing.Color.FromArgb(255, 82, 82, 82))
                .IsNotInteractable();
            if (thumbnail is { IsDisposed: false })
                icon.OnPostLayout((handle, _) => DrawMeshSubAssetTitleThumbnail(paper, ref handle, thumbnail));
            else
                icon.Icon(paper, typeStyle.Icon ?? EditorIcons.Cubes_I, typeStyle.IconColor, size: 18f);
            paper.Box("insp_h_name").Width(UnitValue.Stretch()).Height(32)
                .Text(title, font).TextColor(EditorTheme.Ink500)
                .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleLeft).TextTruncate();
        }
    }

    private static void DrawMeshSubAssetTitleThumbnail(Paper paper, ref ElementHandle handle, Texture2D thumbnail)
    {
        const float size = 32f;
        paper.DrawVersioned(ref handle, "inspector.meshSubAssetTitle", (ulong)size, 0, thumbnail, null,
            (canvas, rect) =>
            {
                if (thumbnail.IsDisposed) return;
                float x = (float)rect.Min.X + ((float)rect.Size.X - size) * 0.5f;
                float y = (float)rect.Min.Y + ((float)rect.Size.Y - size) * 0.5f;
                canvas.DrawImage(thumbnail, x, y, size, size,
                    XEngine.Vector.Color32.FromArgb(255, 255, 255, 255));
            });
    }

    /// <summary>The title a sub-asset's editor puts in place of the Inspector's generic header, such as
    /// the name and thumbnail of a mesh inside a model; null keeps the generic one.</summary>
    internal static AssetSubAssetHeader? SubAssetHeader(ContentItem item)
        => item.IsSubAsset ? ResolveAssetEditor(item)?.SubAssetHeader(item) : null;

    /// <summary>The import-settings title at the top of <see cref="ModelAssetEditor"/> is the model's
    /// header: the Inspector leaves its own one out.</summary>
    internal static bool HasModelImporterInspectorTitle(ContentItem item)
    {
        if (item.IsFolder || item.IsSubAsset) return false;
        var entry = EditorAssetBackend.Instance?.GetEntry(item.RelativePath);
        return entry?.MainAssetType != null
            && entry.ImporterType == nameof(XEngine.Editor.Importers.EditorModelImporter)
            && EditorRegistries.GetAssetEditorForImporter(entry.ImporterType) is ModelAssetEditor;
    }

    private Paper? _materialSourcePaper;
    private Func<Paper, AssetEntry, bool>? _materialSourceOwner;
    private bool MatchesMaterialSourceOwner(Paper paper, AssetEntry entry)
    {
        if (!ReferenceEquals(_materialSourcePaper, paper) || _debugMode
            || (_locked && _lockedHasContentItem && !ReferenceEquals(_lockedContentProject, Project.Current))) return false;
        var selected = _locked ? (IReadOnlyList<object>)_lockedSelection : Selection.Selected;
        var active = _locked && _lockedSelection.Count > 0 ? _lockedSelection[0] : Selection.ActiveObject;
        // Clicks reach the editor before the Inspector's style scope of the draw is active again.
        return selected.Count == 1 && active is ContentItem item && item.RelativePath == entry.Path
            && (item.Guid == Guid.Empty || item.Guid == entry.Guid)
            && ResolveAssetEditor(item)?.DrawsOwnHeader(item, requireStyle: false) == true;
    }

    internal static bool HasStandaloneMaterialInspectorTitle(ContentItem item, bool requireStyle = true)
    {
        if ((requireStyle && !EditorGUI.UsesCompactInspectorStyle) || item.IsFolder || item.IsSubAsset) return false;
        var entry = EditorAssetBackend.Instance?.GetEntry(item.RelativePath);
        if (entry?.MainAssetType != typeof(Material) || (item.Guid != Guid.Empty && item.Guid != entry.Guid)) return false;
        var editor = EditorRegistries.GetAssetEditorForImporter(entry.ImporterType)
            ?? EditorRegistries.GetAssetEditor(entry.MainAssetType);
        return editor?.GetType() == typeof(MaterialAssetEditor);
    }

    /// <summary>A material stored inside another asset, such as a model's embedded material, gets the same
    /// material Inspector as a standalone one. Unity treats a sub-asset like a main asset here
    /// (<c>Editor.HasLargeHeader</c>); the XEngine rule that sub-assets are read-only still applies.</summary>
    internal static bool HasStandaloneMaterialSubAssetTitle(ContentItem item, bool requireStyle = true)
    {
        if ((requireStyle && !EditorGUI.UsesCompactInspectorStyle) || !item.IsSubAsset || item.Guid == Guid.Empty) return false;
        return IsMaterialTypeLabel(item.TypeLabel)
            && EditorRegistries.GetAssetEditor(typeof(XEngine.Runtime.Resources.Material))?.GetType() == typeof(MaterialAssetEditor);
    }

    private static bool IsMaterialTypeLabel(string? typeLabel)
    {
        if (string.IsNullOrWhiteSpace(typeLabel)) return false;
        int dot = typeLabel.LastIndexOf('.');
        string typeName = dot >= 0 ? typeLabel[(dot + 1)..] : typeLabel;
        return string.Equals(typeName, "Material", StringComparison.OrdinalIgnoreCase);
    }

    internal static void DrawAssetInspector(Paper paper, Scribe.FontFile font, ContentItem item, bool debug = false)
        => DrawAssetInspector(paper, font, item, debug, null);

    internal static void DrawAssetInspector(Paper paper, Scribe.FontFile font, ContentItem item, bool debug,
        ModelSourceUnitCaptionBinding? unitCaptionBinding, Func<Paper, AssetEntry, bool>? sourceOwner = null)
    {
        // All asset editors share the Unity 7 asset chrome scope. Import fields, previews and
        // root/sub-asset selection remain owned by each editor; only the surrounding presentation
        // profile is centralized here so package editors cannot drift apart visually.
        using var assetInspectorStyle = EditorGUI.PushInspectorStyleProfile(
            EditorGUI.InspectorStyleProfile.AssetUnity7);

        if (item.IsFolder)
        {
            DrawFolderInfo(paper, font, item);
            return;
        }

        var db = EditorAssetBackend.Instance;
        if (db == null) return;

        // Sub-asset: read-only view of the content its editor draws for a sub-asset.
        if (item.IsSubAsset)
        {
            DrawSubAssetInspector(paper, font, item, db, debug);
            return;
        }

        var entry = db.GetEntry(item.RelativePath);

        var registeredEditor = entry == null ? null : ResolveAssetEditor(entry);
        // Metadata-only editors also provide their own Debug information.
        if (debug && entry?.MainAssetType != null && registeredEditor?.InspectFromMetadata != true)
        {
            var dbgAsset = Runtime.AssetDatabase.Get(item.Guid != Guid.Empty ? item.Guid : entry.Guid);
            if (dbgAsset != null)
            {
                Origami.Header(paper, "insp_h_dbg_asset",
                    $"{Loc.Get("inspector.type")}: {dbgAsset.GetType().Name}  ({Loc.Get("inspector.debug_mode")})").Show();
                using (Origami.BeginReadOnlyScope())
                    Origami.PropertyGrid(paper, "insp_dbg_asset_grid", dbgAsset, EditorApplication.DebugGridConfig).Show();
                return;
            }
        }

        // The asset's editor draws the content; importer-keyed editors come first (Model Import
        // Settings), as a model imports as a plain PrefabAsset and an asset-type lookup alone would
        // hand .fbx/.gltf files the generic prefab editor.
        if (entry != null && registeredEditor is { } assetEditor)
        {
            var asset = assetEditor.InspectFromMetadata ? null
                : Runtime.AssetDatabase.Get(item.Guid != Guid.Empty ? item.Guid : entry.Guid);
            try
            {
                // A model's source-unit caption belongs to this draw, and to this item alone.
                var context = new AssetInspectorContext(item, debug,
                    item.Guid == Guid.Empty || item.Guid == entry.Guid ? unitCaptionBinding?.CaptionDelegate : null,
                    sourceOwner);
                assetEditor.OnInspectorGUI(paper, "insp_asset_editor", entry, asset, context);
            }
            catch (Exception ex)
            {
                Runtime.Debug.LogError($"[Inspector] Asset editor for {entry.MainAssetType?.Name ?? entry.ImporterType} threw and was skipped: {ex.Message}");
            }
            return;
        }

        // Fallback: generic asset info
        Origami.Header(paper, "insp_h_asset", Loc.Get("inspector.asset_info")).Show();

        Origami.Label(paper, "insp_path", $"{Loc.Get("inspector.path")}: {item.RelativePath}").Show();

        if (entry != null)
        {
            Origami.Label(paper, "insp_guid", $"{Loc.Get("inspector.guid")}: {entry.Guid}").Show();
            Origami.Label(paper, "insp_importer", $"{Loc.Get("inspector.importer")}: {entry.ImporterType}").Show();

            if (entry.MainAssetType != null)
                Origami.Label(paper, "insp_maintype", $"{Loc.Get("inspector.type")}: {entry.MainAssetType.Name}").Show();

            // Last modified
            var lastMod = new DateTime(entry.LastModifiedTicks, DateTimeKind.Utc).ToLocalTime();
            Origami.Label(paper, "insp_lastmod", $"{Loc.Get("inspector.modified")}: {lastMod:yyyy-MM-dd HH:mm:ss}").Show();

            // Dependencies
            if (entry.Dependencies.Length > 0)
            {
                Origami.Separator(paper, "insp_sep_deps").Show();
                Origami.Header(paper, "insp_h_deps", $"{Loc.Get("inspector.dependencies")} ({entry.Dependencies.Length})").Show();
                for (int i = 0; i < entry.Dependencies.Length && i < 20; i++)
                {
                    var depGuid = entry.Dependencies[i];
                    DrawAssetLink(paper, font, UiId.Cat("insp_dep_", i), depGuid, db);
                }
            }

            // Dependents (who references this asset)
            var dependents = db.Dependencies.GetDependents(entry.Guid);
            if (dependents.Count > 0)
            {
                Origami.Separator(paper, "insp_sep_refs").Show();
                Origami.Header(paper, "insp_h_refs", $"{Loc.Get("inspector.used_by")} ({dependents.Count})").Show();
                int count = 0;
                foreach (var depGuid in dependents)
                {
                    if (count >= 20) break;
                    DrawAssetLink(paper, font, UiId.Cat("insp_ref_", count), depGuid, db);
                    count++;
                }
            }
        }

        // Import Settings
        if (entry != null && Project.Current != null && Project.Current.TryGetEditableAssetPath(entry.Path, out string absPath))
        {
            string metaPath = MetaFile.GetMetaPath(absPath);

            if (File.Exists(metaPath))
            {
                // Re-reading + parsing the .meta from disk every rendered frame both cost I/O and
                // dropped un-saved import-setting edits on the next repaint. Cache the parsed file
                // keyed by path + on-disk timestamp (one stat per frame instead of read+parse);
                // widget callbacks mutate the cached Settings object so edits survive until Save.
                DateTime metaStamp = File.GetLastWriteTimeUtc(metaPath);
                if (_metaCache == null || _metaCachePath != metaPath || _metaCacheStamp != metaStamp)
                {
                    _metaCache = MetaFile.Read(metaPath);
                    _metaCachePath = metaPath;
                    _metaCacheStamp = metaStamp;
                }
                var meta = _metaCache;
                var importer = EditorRegistries.CreateImporterByName(entry.ImporterType);

                if (importer != null)
                {
                    // Ensure settings exist (use defaults if missing). Persist the resolved
                    // defaults onto the cached meta so edits accumulate on one object across
                    // frames instead of mutating a fresh throwaway DefaultSettings() per repaint.
                    var settings = meta.Settings ?? importer.DefaultSettings();
                    meta.Settings ??= settings;
                    if (settings != null && settings.TagType == Echo.EchoType.Compound)
                    {
                                                Origami.Header(paper, "insp_h_settings", $"{EditorIcons.Gear}  {Loc.Get("inspector.import_settings")}").Underline().Show();

                        foreach (var kvp in settings.Tags.ToList())
                        {
                            string key = kvp.Key;
                            var val = kvp.Value;
                            string setId = UiId.Cat("insp_set_", key);

                            switch (val.TagType)
                            {
                                case Echo.EchoType.Bool:
                                    Origami.Checkbox(paper, setId, val.BoolValue,
                                            v => { settings[key] = new Echo.EchoObject(v); })
                                        .LabelRight(PropertyGridUtils.NicifyName(key)).Show();
                                    break;

                                case Echo.EchoType.Int:
                                    EditorGUI.Row(paper, setId, PropertyGridUtils.NicifyName(key), () =>
                                        Origami.NumericField<int>(paper, UiId.Underscore(setId, "v"), val.IntValue,
                                            v => { settings[key] = new Echo.EchoObject(v); }).Show());
                                    break;

                                case Echo.EchoType.Float:
                                    EditorGUI.Row(paper, setId, PropertyGridUtils.NicifyName(key), () =>
                                        Origami.NumericField<float>(paper, UiId.Underscore(setId, "v"), val.FloatValue,
                                            v => { settings[key] = new Echo.EchoObject(v); }).Show());
                                    break;

                                case Echo.EchoType.String:
                                    EditorGUI.Row(paper, setId, PropertyGridUtils.NicifyName(key), () =>
                                        Origami.TextField(paper, UiId.Underscore(setId, "v"), val.StringValue,
                                            v => { settings[key] = new Echo.EchoObject(v); }).Show());
                                    break;
                            }
                        }

                        // Save & Reimport button
                        paper.Box("insp_set_sp").Height(4);
                        Origami.Button(paper, "insp_set_save", $"{EditorIcons.FloppyDisk}  {Loc.Get("inspector.save_and_reimport")}", () =>
                        {
                            meta.Settings = settings;
                            MetaFile.Write(metaPath, meta);
                            db.Reimport(entry.Guid);
                        }).Width(150).Show();
                    }
                }
            }
        }

        // Reimport button
        Origami.Separator(paper, "insp_sep_actions").Show();
        if (entry != null)
        {
            Origami.Button(paper, "insp_reimport", $"{EditorIcons.ArrowsRotate}  {Loc.Get("inspector.reimport")}", () => db.Reimport(entry.Guid)).Show();
        }
    }



    private static void DrawFolderInfo(Paper paper, Scribe.FontFile font, ContentItem item)
    {
        Origami.Header(paper, "insp_h_folder", Loc.Get("inspector.folder")).Show();
        Origami.Label(paper, "insp_folder_path", $"{Loc.Get("inspector.path")}: {item.RelativePath}").Show();

        var db = EditorAssetBackend.Instance;
        if (db != null && db.FolderExists(item.RelativePath))
        {
            // Immediate children from the same invalidated cache as Project; no periodic disk walk.
            Origami.Label(paper, "insp_folder_files", $"{Loc.Get("inspector.files")}: {db.GetFolderFiles(item.RelativePath).Count}").Show();
            Origami.Label(paper, "insp_folder_folders", $"{Loc.Get("inspector.subfolders")}: {db.GetSubFolders(item.RelativePath).Count}").Show();
        }
    }

    private static MetaFileData? _metaCache;
    private static string? _metaCachePath;
    private static DateTime _metaCacheStamp;

    private static void DrawSubAssetInspector(Paper paper, Scribe.FontFile font, ContentItem item,
        EditorAssetBackend db, bool debug)
    {
        // Find the parent entry
        AssetEntry? parentEntry = null;
        SubAssetEntry? subEntry = null;
        foreach (var e in db.GetAllEntries())
        {
            if (e.SubAssets == null) continue;
            var match = e.SubAssets.FirstOrDefault(s => s.Guid == item.Guid);
            if (match != null)
            {
                parentEntry = e;
                subEntry = match;
                break;
            }
        }

        bool showAssetExtras = ShouldDrawSubAssetExtras(EditorGUI.UsesCompactInspectorStyle, debug);
        // The normal Inspector selection header already shows the sub-asset name and type, matching
        // Unity's `Anbi_Body (Mesh)` header. Keep the XEngine badge/GUID/parent details available in
        // the default presentation and Debug mode without pushing Unity-style mesh statistics down.
        if (showAssetExtras)
        {
            // Header with sub-asset badge
            using (paper.Row("insp_sub_header").Height(28).ChildLeft(8).RowBetween(6).Enter())
            {
                paper.Box("insp_sub_badge")
                    .Width(UnitValue.Auto).Height(20)
                    .ChildLeft(6).ChildRight(6)
                    .BackgroundColor(EditorTheme.Selected)
                    .Rounded(4)
                    .Text(Loc.Get("inspector.sub_asset"), font)
                    .TextColor(EditorTheme.Ink500)
                    .FontSize(EditorTheme.FontSizeSmall)
                    .Alignment(TextAlignment.MiddleCenter);

                paper.Box("insp_sub_name")
                    .Height(28)
                    .Text(item.Name, font)
                    .TextColor(EditorTheme.Ink500)
                    .FontSize(EditorTheme.FontSize)
                    .Alignment(TextAlignment.MiddleLeft);
            }

            Origami.Separator(paper, "insp_sub_sep1").Show();

            // Info
            Origami.Label(paper, "insp_sub_type", $"{Loc.Get("inspector.type")}: {item.TypeLabel}").Show();
            Origami.Label(paper, "insp_sub_guid", $"{Loc.Get("inspector.guid")}: {item.Guid}").Show();
            if (parentEntry != null)
                Origami.Label(paper, "insp_sub_parent", $"{Loc.Get("inspector.parent")}: {parentEntry.Path}").Show();

            Origami.Separator(paper, "insp_sub_sep2").Show();
        }

        // A sub-asset uses the SAME custom editor as a main asset of its type, just wrapped in a read-only
        // scope so Origami widgets are disabled. Editors that draw non-Origami interactive elements gate them
        // on Origami.IsReadOnly themselves (e.g. TextureAssetEditor's Save button).
        var asset = Runtime.AssetDatabase.Get(item.Guid);
        if (asset != null)
        {
            var subEditor = parentEntry != null ? EditorRegistries.GetAssetEditor(asset.GetType()) : null;
            if (subEditor != null && parentEntry != null)
            {
                Origami.BeginReadOnly();
                try
                {
                    subEditor.OnSubAssetGUI(paper, "insp_sub_editor", parentEntry, subEntry, asset,
                        new AssetInspectorContext(item, debug, null, null));
                }
                finally { Origami.EndReadOnly(); }
            }
            else
            {
                // Generic read-only property grid for types without a custom editor.
                Origami.Header(paper, "insp_sub_h_props", Loc.Get("inspector.properties_readonly")).Show();
                var fields = GUI.PropertyGridUtils.GetSerializableFields(asset.GetType());
                foreach (var field in fields)
                {
                    object? val = field.GetValue(asset);
                    string label = GUI.PropertyGridUtils.NicifyName(field.Name);
                    Origami.Label(paper, UiId.Cat("insp_sub_prop_", field.Name), $"{label}: {val ?? "(null)"}").Show();
                }
            }
        }

        // Dependency lists remain available in the default/debug inspector, while the normal Unity 7
        // property view stays focused on the selected asset's own fields.
        if (showAssetExtras && subEntry?.Dependencies.Length > 0)
        {
            Origami.Separator(paper, "insp_sub_sep_deps").Show();
            Origami.Header(paper, "insp_sub_h_deps", $"{Loc.Get("inspector.dependencies")} ({subEntry.Dependencies.Length})").Show();
            for (int i = 0; i < subEntry.Dependencies.Length && i < 20; i++)
                DrawAssetLink(paper, font, UiId.Cat("insp_sub_dep_", i), subEntry.Dependencies[i], db);
        }

        // Dependents (who references this sub-asset directly, e.g. a UIImage pointing at this Sprite)
        if (showAssetExtras)
        {
            var subDependents = db.Dependencies.GetDependents(item.Guid);
            if (subDependents.Count > 0)
            {
                Origami.Separator(paper, "insp_sub_sep_refs").Show();
                Origami.Header(paper, "insp_sub_h_refs", $"{Loc.Get("inspector.used_by")} ({subDependents.Count})").Show();
                int refCount = 0;
                foreach (var depGuid in subDependents)
                {
                    if (refCount >= 20) break;
                    DrawAssetLink(paper, font, UiId.Cat("insp_sub_ref_", refCount), depGuid, db);
                    refCount++;
                }
            }
        }

        // XEngine-only metadata and extraction stay reachable in Debug mode, while the normal
        // Unity-style sub-asset Inspector keeps the statistics and preview as its visible content.
        if (showAssetExtras)
        {
            Origami.Separator(paper, "insp_sub_sep3").Show();
            Origami.Button(paper, "insp_sub_extract", $"{EditorIcons.FileExport}  {Loc.Get("inspector.extract_as_asset")}", () => ExtractSubAsset(item, parentEntry, subEntry, asset)).Show();
        }
    }

    internal static bool ShouldDrawSubAssetExtras(bool unity7Style, bool debugMode)
        => !unity7Style || debugMode;

    internal static bool ShouldDrawSubAssetLabels(bool unity7Style, bool debugMode)
        => !unity7Style || debugMode;

    private static void ExtractSubAsset(ContentItem item, AssetEntry? parentEntry, SubAssetEntry? subEntry, EngineObject? asset)
    {
        if (asset == null || parentEntry == null || Project.Current == null) return;

        var db = EditorAssetBackend.Instance;
        if (db == null) return;

        // Determine target path same folder as parent, with sub-asset name
        string parentDir = Path.GetDirectoryName(parentEntry.Path)?.Replace('\\', '/') ?? "";
        string ext = asset switch
        {
            XEngine.Runtime.Resources.Material => ".mat",
            XEngine.Runtime.Resources.Mesh => ".mesh",
            XEngine.Runtime.AnimationClip => ".anim",
            XEngine.Runtime.Resources.Texture2D => ".png",
            _ => ".asset"
        };

        string fileName = $"{item.Name}{ext}";
        string relativePath = string.IsNullOrEmpty(parentDir) ? fileName : $"{parentDir}/{fileName}";

        // Serialize the asset to the file
        try
        {
            // Clear the sub-asset's AssetID so it serializes as a full object, not a reference
            var originalId = asset.AssetID;
            asset.AssetID = Guid.Empty;

            var echo = Echo.Serializer.Serialize(typeof(object), asset);
            asset.AssetID = originalId; // Restore

            if (echo != null)
            {
                string absPath = Path.Combine(Project.Current.AssetsPath, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(absPath)!);
                File.WriteAllText(absPath, echo.WriteToString());
                Runtime.Debug.Log($"Extracted sub-asset '{item.Name}' to '{relativePath}'");
            }
        }
        catch (Exception ex)
        {
            Runtime.Debug.LogError($"Failed to extract sub-asset: {ex.Message}");
        }
    }

    internal static void DrawEngineObjectInspector(Paper paper, Scribe.FontFile font, EngineObject obj)
    {
        Origami.Header(paper, "insp_h_eo", obj.GetType().Name).Show();

        Origami.Label(paper, "insp_eo_name", $"{Loc.Get("inspector.name")}: {obj.Name}").Show();
        Origami.Label(paper, "insp_eo_id", $"{Loc.Get("inspector.instance_id")}: {obj.InstanceID}").Show();

        if (obj.AssetID != Guid.Empty)
            Origami.Label(paper, "insp_eo_assetid", $"{Loc.Get("inspector.asset_id")}: {obj.AssetID}").Show();
        if (!string.IsNullOrEmpty(obj.AssetPath))
            Origami.Label(paper, "insp_eo_assetpath", $"{Loc.Get("inspector.asset_path")}: {obj.AssetPath}").Show();

        // Use PropertyGrid for reflection-based editing
                Origami.Header(paper, "insp_h_props", Loc.Get("inspector.properties")).Underline().Show();
        PropertyGridUtils.Draw(paper, "insp_pg", obj);
    }

    internal static void DrawGenericInspector(Paper paper, Scribe.FontFile font, object obj)
    {
        Origami.Header(paper, "insp_h_generic", obj.GetType().Name).Show();
        Origami.Label(paper, "insp_generic_str", obj.ToString() ?? "null").Show();

                Origami.Header(paper, "insp_h_gprops", Loc.Get("inspector.properties")).Underline().Show();
        PropertyGridUtils.Draw(paper, "insp_gpg", obj);
    }

    private static string GetExtensionIcon(string ext) => EditorRegistries.GetFileIconForExtension(ext);

    private static void DrawAssetLink(Paper paper, Scribe.FontFile font, string id, Guid guid, EditorAssetBackend db)
    {
        string? path = db.GuidToPath(guid);
        bool isBuiltIn = Runtime.BuiltInAssets.IsBuiltIn(guid);
        string displayName;
        string icon;

        if (isBuiltIn)
        {
            var entries = Runtime.BuiltInAssets.Entries;
            displayName = entries.TryGetValue(guid, out var bi) ? bi.Name : guid.ToString()[..8];
            icon = EditorIcons.Star;
        }
        else if (path != null)
        {
            displayName = System.IO.Path.GetFileName(path);
            icon = GetExtensionIcon(System.IO.Path.GetExtension(path).ToLowerInvariant());
        }
        else
        {
            displayName = guid.ToString()[..8] + "...";
            icon = EditorIcons.CircleQuestion;
        }

        paper.Box(id)
            .Height(EditorTheme.RowHeight).ChildLeft(8).Rounded(3)
            .Hovered.BackgroundColor(EditorTheme.Ink200).End()
            .Text($"{icon}  {displayName}", font)
            .TextColor(EditorTheme.Ink500)
            .FontSize(EditorTheme.FontSizeSmall)
            .Alignment(PaperUI.TextAlignment.MiddleLeft)
            .OnClick(guid, (g, _) => Selection.Ping(g));
    }
}
