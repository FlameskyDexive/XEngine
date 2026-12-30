using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Echo;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.GUI.PropertyEditors;
using XEngine.Editor.Importers;
using XEngine.Editor.Projects;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.AssetImporting;
using XEngine.Runtime.MeshFeatures.Generation;
using XEngine.Runtime.VirtualGeometry.Generation;
using XEngine.Runtime.Resources;
using XEngine.Rosetta;

using static XEngine.Editor.GUI.EditorGUI;

namespace XEngine.Editor.Inspector;

/// <summary>
/// Unity-shaped Model Import Settings: Model / Rig / Animation / Materials tabs.
/// The Inspector preview bar plays the selected Animation-tab clip on this model.
/// </summary>
// Targets the importer, not the asset type: a model imports into a PrefabAsset like any prefab,
// so keying on the asset would hand these files the generic prefab editor and drop the import settings.
[CustomAssetEditor(typeof(Importers.EditorModelImporter))]
public partial class ModelAssetEditor : AssetImporterEditor
{
    public override AssetInspectorCapabilities Capabilities => new(
        CanEdit: true,
        HasImporterSettings: true,
        SupportsSubAssets: true,
        SupportsMultiEdit: false,
        SupportsPreview: true,
        PreviewKind: AssetPreviewKind.Prefab,
        ThumbnailKind: AssetPreviewKind.Prefab);

    public ModelImportTab ActiveTab { get; private set; } = ModelImportTab.Model;

    private bool _generateNormals = true;
    private bool _generateSmoothNormals;
    private bool _recalculateNormals;
    // Null keeps the setting absent until the user explicitly chooses a mode.
    // Retain unknown tags verbatim so unrelated edits cannot repair them implicitly.
    private EchoObject? _normalImportMode;
    private int _normalImportValue = -1;
    private string _normalImportCaption = "Import";
    private string _normalImportNote = "";
    private static readonly int[] NormalImportOptions = [0, 1, 2];
    private EchoObject? _meshOptimizationFlags;
    private EchoObject? _meshOptimizationPolicy;
    private int _meshOptimizationFlagValue;
    private string _meshOptimizationCaption = "Nothing";
    private string _meshOptimizationNote = "";
    private EchoObject? _readWriteSetting;
    private bool _readWriteEnabled;
    private string _readWriteNote = "";
    private EchoObject? _indexFormat;
    private int _indexFormatValue;
    private string _indexFormatCaption = "Auto";
    private string _indexFormatNote = "";
    private EchoObject? _addColliders;
    private bool _generateColliders;
    private string _addCollidersNote = "";
    private EchoObject? _preBakeConvexCollisionSetting;
    private bool _preBakeConvexCollision;
    private string _preBakeConvexCollisionNote = "";
    private EchoObject? _preBakeTriangleCollisionSetting;
    private bool _preBakeTriangleCollision;
    private string _preBakeTriangleCollisionNote = "";
    private EchoObject? _importCamerasSetting;
    private bool _importCameras = true;
    private bool _importCamerasSupported;
    private string _importCamerasNote = "";
    private EchoObject? _importLightsSetting;
    private bool _importLights = true;
    private bool _importLightsSupported;
    private string _importLightsNote = "";
    private EchoObject? _importVisibilitySetting;
    private bool _importVisibility = true;
    private bool _importVisibilitySupported;
    private string _importVisibilityNote = "";
    private static readonly int[] MeshOptimizationOptions = [0, -1, 1, 2];
    private static readonly int[] IndexFormatOptions = [0, 1, 2];
    private static readonly int[] NoMeshOptimizationBits = [];
    private static readonly int[] NothingMeshOptimizationBits = [0];
    private static readonly int[] PolygonOrderOptimizationBits = [1];
    private static readonly int[] VertexOrderOptimizationBits = [2];
    private static readonly int[] EverythingMeshOptimizationBits = [-1, 1, 2];
    private bool _calculateTangents = true;
    private bool _weldVertices = true;
    private static readonly TooltipContent s_flipUvHelp = new("Flip the source UV orientation when the importer supports it.");
    private bool _flipUVs;
    private bool _globalScale;
    private bool _convertFileUnits = true;
    private float _unitScale = 1f;
    private bool _generateLightmapUVs;
    private bool _generateSDF;
    private bool _virtualGeometry;
    private int _clusterTriangles = 128;
    private int _sdfResolution = 64;
    private float _sdfPadding = 0.1f;
    private float _sdfMaxDistance = 0.25f;

    private bool _importAnimation = true;
    private bool _resampleCurves = true;
    private ModelAnimationType _animationType = ModelAnimationType.Generic;
    private ModelAvatarDefinition _avatarDefinition = ModelAvatarDefinition.NoAvatar;
    private int _skinBoneCount = 4;
    private static readonly int[] SkinInfluenceOptions = [1, 2, 4];
    private bool _stripBones;
    // Read-only capability captions are rebuilt on settings load, not on every draw.
    private string _unitsCapability = "";
    private string _skinCapability = "";
    private string _stripCapability = "";
    private string _resampleCapability = "";
    private string _avatarCapability = "";
    private bool _flipUvSupported;

    private bool _settingsLoaded;
    private bool _settingsDirty;
    private Guid _currentGuid;
    private ModelImportSettingsSession? _settingsSession;
    private Project? _settingsProject;
    private string? _settingsError;
    private string? _reimportError;
    private const string PendingReimportMessage = "The model needs to be reimported to apply its saved settings.";
    private bool _lastSettingsWrite;
    private int _selectedClipIndex;
    private readonly List<AnimationClip> _clips = new();
    private readonly List<Material> _materials = new();
    private EchoObject _materialRemaps = EchoObject.NewCompound();
    private static readonly AssetRefPropertyEditor s_materialField = new();

    /// <summary>Startup-only tab override (editor arg --select-asset-tab), consumed on the first
    /// OnGUI so acceptance captures can open e.g. the Animation tab without input automation.</summary>
    public static ModelImportTab? StartupTab;

    public bool TryGetPreviewClip(out AnimationClip clip)
    {
        clip = null!;
        if (!ModelImportEditorModel.ShouldPreviewClip(ActiveTab, _importAnimation, _clips.Count))
            return false;
        int i = ModelImportEditorModel.ClampClipIndex(_selectedClipIndex, _clips.Count);
        if (i < 0) return false;
        clip = _clips[i];
        return clip != null;
    }

    /// <summary>Guarded variant for the Inspector preview bar: only serves clips while this
    /// editor instance is tracking <paramref name="assetGuid"/>, so a stale clip list from a
    /// previously inspected model can never animate another prefab's preview.</summary>
    public bool TryGetPreviewClip(Guid assetGuid, out AnimationClip clip)
    {
        clip = null!;
        if (assetGuid == Guid.Empty || _currentGuid != assetGuid) return false;
        return TryGetPreviewClip(out clip);
    }

    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
        => OnGUI(paper, id, entry, asset, sourceUnitCaption: null);

    // ── What the Inspector draws around this editor (AssetImporterEditor) ────────────────────────────

    /// <summary>The import-settings title is this editor's header; the Inspector leaves its generic
    /// one out.</summary>
    public override bool DrawsOwnHeader(ContentItem item, bool requireStyle = true)
        => InspectorPanel.HasModelImporterInspectorTitle(item);

    /// <summary>Unity shows a model's labels as a disclosure under its import settings.</summary>
    public override AssetLabelsPlacement LabelsPlacement => AssetLabelsPlacement.Footer;

    public override void OnInspectorGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset, in AssetInspectorContext context)
    {
        if (GetType() != typeof(ModelAssetEditor))
        {
            // A derived editor may override the original virtual OnGUI. Do not bypass it by calling
            // the built-in model editor's non-virtual caption overload.
            OnGUI(paper, id, entry, asset);
            return;
        }
        OnGUI(paper, id, entry, asset, context.UnitCaption?.Invoke(Project.Current, entry));
    }

    // A caption belongs to this draw, not to this registry-cached editor instance.
    internal void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset, string? sourceUnitCaption)
    {
        if (_currentGuid != entry.Guid || _settingsProject != Project.Current
            || (_settingsSession != null && !_settingsSession.Matches(Project.Current?.AssetsPath ?? "", entry)))
        {
            _currentGuid = entry.Guid;
            _settingsLoaded = false;
            _settingsDirty = false;
            _settingsSession = null;
            _rigRootOptions = null;
            _settingsError = null;
            _reimportError = null;
            _settingsProject = Project.Current;
            ResetSettings();
            _selectedClipIndex = 0;
            ActiveTab = ModelImportTab.Model;
        }
        if (StartupTab != null)
        {
            ActiveTab = StartupTab.Value;
            StartupTab = null;
        }

        id = $"{id}_{entry.Guid:N}";

        // A different Inspector instance or selection can revisit an asset whose last import
        // failed. Reconstruct the pending indication from the asset database state.
        if (_reimportError == PendingReimportMessage && !entry.NeedsReimport)
        {
            _reimportError = null;
            if (_settingsError == PendingReimportMessage) _settingsError = null;
        }

        var font = EditorTheme.DefaultFont;
        if (font == null) return;
        var m = Origami.Current.Metrics;
        var model = asset as PrefabAsset;

        if (!_settingsLoaded)
        {
            LoadSettingsFromMeta(entry);
            _settingsLoaded = true;
        }

        var session = _settingsSession;
        if (session == null)
        {
            var targetProject = Project.Current;
            DrawSettingsError(paper, id);
            Origami.Button(paper, $"{id}_reload", "Reload Settings", () =>
            {
                if (_currentGuid == entry.Guid && ReferenceEquals(Project.Current, targetProject)) LoadSettingsFromMeta(entry);
            }).Show();
            return;
        }

        RefreshSubAssets(entry);

        DrawModelImporterTitle(paper, $"{id}_h",
            $"{Path.GetFileNameWithoutExtension(entry.Path)} Import Settings", entry);
        DrawImportDiagnosticsRow(paper, $"{id}_diagnostics", entry);

        Origami.Tabs(paper, $"{id}_tabs", (int)ActiveTab, v => { if (Owns(session)) ActiveTab = (ModelImportTab)v; })
            .Segmented().Centered()
            .Tab("Model")
            .Tab("Rig")
            .Tab("Animation")
            .Tab("Materials")
            .Show();

        switch (ActiveTab)
        {
            case ModelImportTab.Model:
                DrawModelTab(paper, id, session, sourceUnitCaption);
                break;
            case ModelImportTab.Rig:
                DrawRigTab(paper, id, model, session);
                break;
            case ModelImportTab.Animation:
                DrawAnimationTab(paper, id, m, session);
                break;
            case ModelImportTab.Materials:
                DrawMaterialsTab(paper, id, m, session);
                break;
        }

        DrawSettingsError(paper, id);
        DrawApplyRevert(paper, id, entry, font, m, session);
    }

    private void DrawModelImporterTitle(Paper paper, string id, string title, AssetEntry entry)
    {
        var font = EditorTheme.FontSemiBold ?? EditorTheme.DefaultFont;
        if (font == null) return;

        Texture2D? thumbnail = TryGetModelHeaderThumbnailGuid(entry, out Guid thumbnailGuid)
            ? EditorAssetBackend.Instance?.GetThumbnailTexture(thumbnailGuid)
            : null;

        bool canOpenSource = entry.Guid != Guid.Empty && !string.IsNullOrWhiteSpace(entry.Path);
        using (paper.Row(id).Width(UnitValue.Stretch()).Height(40).Padding(4, 4, 4, 4).RowBetween(8).Enter())
        {
            var icon = paper.Box(UiId.Underscore(id, "i")).Width(32).Height(32)
                .BackgroundColor(System.Drawing.Color.FromArgb(255, 82, 82, 82))
                .IsNotInteractable();
            if (thumbnail is { IsDisposed: false })
                icon.OnPostLayout((handle, _) => DrawModelTitleThumbnail(paper, ref handle, thumbnail));
            else
                icon.Text(EditorIcons.Cube, font).TextColor(EditorTheme.Ink400).FontSize(18)
                    .Alignment(TextAlignment.MiddleCenter);

            paper.Box(UiId.Underscore(id, "t")).Width(UnitValue.Stretch()).Height(32).IsNotInteractable()
                .Text(title, font).TextColor(EditorTheme.Ink500).FontSize(12)
                .Alignment(TextAlignment.MiddleLeft).TextTruncate();

            Origami.Button(paper, UiId.Underscore(id, "open"), Loc.Get("inspector.model_import.open"),
                    canOpenSource ? () => OpenModelSource(entry) : null)
                .Width(46).Small().Height(22).Disabled(!canOpenSource)
                .Tooltip(Loc.Get(canOpenSource
                    ? "inspector.model_import.open_source_tooltip"
                    : "inspector.model_import.open_source_unavailable"))
                .Show();
        }
    }

    internal static bool TryGetModelHeaderThumbnailGuid(AssetEntry entry, out Guid thumbnailGuid)
    {
        thumbnailGuid = entry.Guid;
        return thumbnailGuid != Guid.Empty;
    }

    private static void DrawModelTitleThumbnail(Paper paper, ref ElementHandle handle, Texture2D thumbnail)
    {
        const float size = 32f;
        paper.DrawVersioned(ref handle, "inspector.modelImporterTitle", (ulong)size, 0, thumbnail, null,
            (canvas, rect) =>
            {
                if (thumbnail.IsDisposed) return;
                float x = (float)rect.Min.X + ((float)rect.Size.X - size) * 0.5f;
                float y = (float)rect.Min.Y + ((float)rect.Size.Y - size) * 0.5f;
                canvas.DrawImage(thumbnail, x, y, size, size,
                    XEngine.Vector.Color32.FromArgb(255, 255, 255, 255));
            });
    }

    private void RefreshSubAssets(AssetEntry entry)
    {
        _clips.Clear();
        _materials.Clear();
        SubAssetEntry[] subs = entry.SubAssets;
        for (int i = 0; i < subs.Length; i++)
        {
            Type? t = subs[i].Type;
            if (t == null) continue;
            EngineObject? loaded = AssetDatabase.Get(subs[i].Guid);
            if (loaded is AnimationClip clip)
                _clips.Add(clip);
            else if (loaded is Material mat)
                _materials.Add(mat);
        }
        _selectedClipIndex = ModelImportEditorModel.ClampClipIndex(_selectedClipIndex, _clips.Count);
        if (_selectedClipIndex < 0) _selectedClipIndex = 0;
    }

    private void DrawModelTab(Paper paper, string id, ModelImportSettingsSession session, string? sourceUnitCaption)
    {
        EditorGUI.SectionHeader(paper, $"{id}_h_scene", "Scene", first: true);

        EditorGUI.Row(paper, $"{id}_unitScale", "Scale Factor", () =>
            Origami.NumericField<float>(paper, $"{id}_unitScale_v", _unitScale,
                v => { if (!Owns(session)) return; _unitScale = v; SettingsChanged(session); }).Show());

        InspectorFileUnitRow.Draw(paper, $"{id}_convertFileUnits", "Convert Units", _convertFileUnits,
            v => { if (!Owns(session)) return; _convertFileUnits = v; SettingsChanged(session); },
            sourceUnitCaption ?? "Source unit unavailable", _unitsCapability);

        // Unity places this importer option in its Scene group, before Meshes.
        DrawBakeAxisConversionSettings(paper, id, session);
        DrawBlendShapeImportSettings(paper, id, session);
        DrawBlendShapeDeformPercentSettings(paper, id, session);
        DrawImportVisibilitySettings(paper, id, session);
        DrawImportCamerasSettings(paper, id, session);
        DrawImportLightsSettings(paper, id, session);
        DrawPreserveHierarchySettings(paper, id, session);
        DrawSortHierarchyByNameSettings(paper, id, session);

        EditorGUI.SectionHeader(paper, $"{id}_h_meshes", "Meshes");

        DrawMeshCompressionSettings(paper, id, session);
        DrawReadWriteSettings(paper, id, session);

        EditorGUI.Row(paper, $"{id}_meshOptimizationFlags", "Optimize Mesh", () =>
            Origami.MultiDropdown<int>(paper, $"{id}_meshOptimizationFlags_v", SelectedMeshOptimizationBits(),
                values => SetMeshOptimizationFlags(session, values), MeshOptimizationOptions)
                .Display(static value => value switch
                {
                    -1 => "Everything",
                    0 => "Nothing",
                    1 => "Polygon Order",
                    _ => "Vertex Order",
                })
                .TriggerText(_meshOptimizationCaption)
                .PopupListStyle(EditorTheme.UnityFlagsPopupList)
                .PopoverWidth(125)
                .Show());
        if (!string.IsNullOrEmpty(_meshOptimizationNote))
            DrawImportNote(paper, $"{id}_meshOptimizationFlags_note", _meshOptimizationNote);

        EditorGUI.SectionHeader(paper, $"{id}_h_collision", "Collision");
        EditorGUI.SettingsToggle(paper, $"{id}_addColliders", "Generate Colliders", _generateColliders,
            v => SetGenerateColliders(session, v), separator: false);
        if (!string.IsNullOrEmpty(_addCollidersNote))
            DrawImportNote(paper, $"{id}_addColliders_note", _addCollidersNote);
        DrawPreBakeCollisionSettings(paper, id, session);

        EditorGUI.SectionHeader(paper, $"{id}_h_meshLods", "Mesh LODs");
        DrawUnsupportedImporterToggle(paper, $"{id}_generateMeshLods", "Generate Mesh LODs",
            "Model mesh LOD generation is not supported by the XEngine model importer.", separator: false);

        EditorGUI.SectionHeader(paper, $"{id}_h_geometry", "Geometry");
        DrawUnsupportedImporterToggle(paper, $"{id}_keepQuads", "Keep Quads",
            "The XEngine model importer triangulates polygon faces and cannot preserve quads.", separator: false);
        EditorGUI.SettingsToggle(paper, $"{id}_weldVertices", "Weld Vertices", _weldVertices,
            v => { if (!Owns(session)) return; _weldVertices = v; SettingsChanged(session); }, separator: false);

        EditorGUI.Row(paper, $"{id}_indexFormat", "Index Format", () =>
            Origami.Dropdown<int>(paper, $"{id}_indexFormat_v", _indexFormatValue,
                v => SetIndexFormat(session, v), IndexFormatOptions)
                .Display(static v => v switch { 0 => "Auto", 1 => "16 bit", _ => "32 bit" })
                .Placeholder(_indexFormatCaption)
                .PopupListStyle(EditorTheme.UnityInspectorPopupList)
                .PopoverWidth(EditorTheme.UnityInspectorPopupWidth).Show(), tooltip: _indexFormatNote);
        if (_indexFormat != null && _indexFormatValue < 0)
            DrawImportNote(paper, $"{id}_indexFormat_note", _indexFormatNote);

        DrawUnsupportedImporterToggle(paper, $"{id}_legacyBlendShapeNormals", "Legacy Blend Shape Normals",
            "Legacy blend shape normal recalculation is not supported. Use the Blend Shape Normals policy below.", separator: false);

        EditorGUI.Row(paper, $"{id}_normals", "Normals", () =>
            Origami.Dropdown<int>(paper, $"{id}_normals_v", _normalImportValue,
                v => SetNormalImportMode(session, v), NormalImportOptions)
                .Display(static v => v == 0 ? "Import" : v == 1 ? "Calculate" : "None")
                .Placeholder(_normalImportCaption)
                .PopupListStyle(EditorTheme.UnityInspectorPopupList)
                .PopoverWidth(EditorTheme.UnityInspectorPopupWidth).Show(), tooltip: _normalImportNote);
        if (_normalImportMode != null && _normalImportValue < 0)
            DrawImportNote(paper, $"{id}_normals_note", _normalImportNote);
        DrawBlendShapeNormalSettings(paper, id, session);
        DrawNormalWeightSettings(paper, id, session);
        DrawNormalSmoothingSettings(paper, id, session);

        DrawTangentImportSettings(paper, id, session);

        if (_flipUvSupported)
        {
            // Keep format-specific help available on the existing field without
            // adding a permanent row to other importers' Model page.
            using var help = paper.Column(UiId.Underscore(id, "flipUV_help")).Width(UnitValue.Stretch()).Height(UnitValue.Auto)
                .Tooltip(s_flipUvHelp).Enter();
            EditorGUI.SettingsToggle(paper, $"{id}_flipUV", "Flip UVs", _flipUVs,
                v => { if (!Owns(session)) return; _flipUVs = v; SettingsChanged(session); }, separator: false);
        }

        EditorGUI.SettingsToggle(paper, $"{id}_lightmapUVs", "Generate Lightmap UVs", _generateLightmapUVs,
            v => { if (!Owns(session)) return; _generateLightmapUVs = v; SettingsChanged(session); },
            "Generate lightmap UVs into UV1.", separator: false);

        if (UsesCompactInspectorStyle)
        {
            // This is an XEngine-only importer feature. Keep the Unity-facing Model page
            // focused on settings that Unity's ModelImporter exposes, with this group
            // available on demand like the Mesh inspector's XEngine Features foldout.
            Origami.Foldout(paper, $"{id}_xengine_features", "XEngine Features")
                .DefaultExpanded(false)
                .Body(() => DrawMeshFeatureSettings(paper, id, session, includeSectionHeader: false));
        }
        else
        {
            DrawMeshFeatureSettings(paper, id, session, includeSectionHeader: true);
        }
    }

    private void DrawMeshFeatureSettings(Paper paper, string id, ModelImportSettingsSession session, bool includeSectionHeader)
    {
        if (includeSectionHeader)
            EditorGUI.SectionHeader(paper, $"{id}_h_features", "Mesh Features");

        EditorGUI.SettingsToggle(paper, $"{id}_vg", "Virtual Geometry", _virtualGeometry,
            v => { if (!Owns(session)) return; _virtualGeometry = v; SettingsChanged(session); },
            "Bake automatic levels of detail and render static meshes through Virtual Geometry. Enable global illumination in Environment.", separator: false);
        if (_virtualGeometry)
            EditorGUI.Row(paper, $"{id}_vgSize", "Triangles per cluster", () =>
                Origami.NumericField<int>(paper, $"{id}_vgSize_v", _clusterTriangles,
                    v => { if (!Owns(session)) return; _clusterTriangles = Math.Clamp(v, 8, 256); SettingsChanged(session); })
                    .Min(8).Max(256).Show());

        EditorGUI.SettingsToggle(paper, $"{id}_genSDF", "Generate SDF (all meshes)", _generateSDF,
            v => { if (!Owns(session)) return; _generateSDF = v; SettingsChanged(session); }, separator: false);

        if (!_generateSDF) return;

        EditorGUI.Row(paper, $"{id}_sdfRes", "SDF Resolution", () =>
            Origami.NumericField<int>(paper, $"{id}_sdfRes_v", _sdfResolution,
                v => { if (!Owns(session)) return; _sdfResolution = System.Math.Clamp(v, 8, 256); SettingsChanged(session); })
                .Min(8).Max(256).Show());

        EditorGUI.Row(paper, $"{id}_sdfPad", "SDF Padding", () =>
            Origami.NumericField<float>(paper, $"{id}_sdfPad_v", _sdfPadding,
                v => { if (!Owns(session)) return; _sdfPadding = v; SettingsChanged(session); }).Show());

        EditorGUI.Row(paper, $"{id}_sdfMax", "SDF Max Distance", () =>
            Origami.NumericField<float>(paper, $"{id}_sdfMax_v", _sdfMaxDistance,
                v => { if (!Owns(session)) return; _sdfMaxDistance = v; SettingsChanged(session); }).Show());
    }

    private static void DrawUnsupportedImporterToggle(Paper paper, string id, string label, string tooltip,
        bool separator = true)
    {
        EditorGUI.SettingsRow(paper, id, label,
            () => Origami.Checkbox(paper, $"{id}_v", false, static _ => { }).NoLabel().Disabled().Show(),
            tooltip, separator);
    }

    private void DrawRigTab(Paper paper, string id, PrefabAsset? model, ModelImportSettingsSession session)
    {
        EditorGUI.SectionHeader(paper, $"{id}_h_rig", "Rig", first: true);

        EditorGUI.Row(paper, $"{id}_animType", "Animation Type", () =>
            Origami.EnumDropdown(paper, $"{id}_animType_v", _animationType, v =>
            {
                if (!Owns(session)) return;
                _animationType = v;
                SettingsChanged(session);
            }).PopupListStyle(EditorTheme.UnityInspectorPopupList)
                .PopoverWidth(EditorTheme.UnityInspectorPopupWidth).Show());

        if (_animationType == ModelAnimationType.Generic)
            DrawGenericRig(paper, id, model, session);
        else
        {
            DrawImportNote(paper, $"{id}_avatar", _avatarCapability);
            DrawImportNote(paper, $"{id}_avatar_support", _animationType == ModelAnimationType.Humanoid
                ? "Humanoid import uses the stored Avatar definition when an Animator is created. Avatar editing is unavailable here."
                : "Avatar definition is not applied for Legacy imports.");
        }
        EditorGUI.Row(paper, $"{id}_skinCount", "Skin Weights", () =>
            Origami.Dropdown<int>(paper, $"{id}_skinCount_v", _skinBoneCount, v =>
            {
                if (!Owns(session) || v is not (1 or 2 or 4)) return;
                _skinBoneCount = v;
                SettingsChanged(session);
            }, SkinInfluenceOptions).Display(static v => v == 1 ? "1 Bone" : v == 2 ? "2 Bones" : "4 Bones")
                .PopupListStyle(EditorTheme.UnityInspectorPopupList)
                .PopoverWidth(EditorTheme.UnityInspectorPopupWidth).Show());
        DrawImportNote(paper, $"{id}_skin", _skinCapability);
        EditorGUI.SettingsToggle(paper, $"{id}_stripBones", "Strip Bones", _stripBones,
            v => { if (!Owns(session)) return; _stripBones = v; SettingsChanged(session); }, separator: false);
        DrawImportNote(paper, $"{id}_strip", _stripCapability);
    }

    private void DrawAnimationTab(Paper paper, string id, OrigamiMetrics m, ModelImportSettingsSession session)
    {
        EditorGUI.SectionHeader(paper, $"{id}_h_anim", "Animations", first: true);

        EditorGUI.SettingsToggle(paper, $"{id}_importAnim", "Import Animation", _importAnimation,
            v => { if (!Owns(session)) return; _importAnimation = v; SettingsChanged(session); }, separator: false);

        if (!_importAnimation)
        {
            DrawImportNote(paper, $"{id}_noimp",
                "Animations will not be imported. Apply to remove imported clip subassets.");
            return;
        }

        DrawImportNote(paper, $"{id}_resample", _resampleCapability);
        DrawAnimationClipsSection(paper, id, m, session);
    }

    private void DrawMaterialsTab(Paper paper, string id, OrigamiMetrics m, ModelImportSettingsSession session)
    {
        EditorGUI.SectionHeader(paper, $"{id}_h_mats", "Materials", first: true);
        DrawImportNote(paper, $"{id}_mat_note",
            "Remap source slots to project Materials. None uses the importer default.");

        if (_materials.Count == 0)
        {
            Origami.Label(paper, $"{id}_nomats", "No materials in this model.").Show();
            return;
        }

        for (int i = 0; i < _materials.Count; i++)
        {
            Material mat = _materials[i];
            Guid sourceGuid = mat.AssetID;
            Guid targetGuid = Guid.Empty;
            if (_materialRemaps.TryGet(sourceGuid.ToString(), out var stored) && stored.TagType == EchoType.String)
                Guid.TryParse(stored.StringValue, out targetGuid);
            s_materialField.Draw(paper, $"{id}_mat_{sourceGuid:N}", mat.Name ?? $"Material_{i}",
                new AssetRef<Material>(targetGuid), value =>
                {
                    if (value is AssetRef<Material> target) SetMaterialRemap(session, sourceGuid, target);
                }, compact: true);
        }
    }

    private bool SetMaterialRemap(ModelImportSettingsSession session, Guid sourceGuid, AssetRef<Material> target)
    {
        if (!Owns(session)) return false;
        bool sourceExists = false;
        for (int i = 0; i < _materials.Count; i++)
            if (_materials[i].AssetID == sourceGuid) { sourceExists = true; break; }
        if (!sourceExists) return false;
        if (target.IsRuntimeResource || (target.AssetID != Guid.Empty && !ModelMaterialRemapping.IsExternalMaterial(target.AssetID)))
        {
            _settingsError = "Choose a standalone Material asset from this project.";
            return false;
        }
        // Absent and explicit None are both the importer default; don't create a draft for that no-op.
        if (target.AssetID == Guid.Empty && !_materialRemaps.Contains(sourceGuid.ToString()))
        {
            _settingsError = _reimportError;
            return true;
        }
        _materialRemaps[sourceGuid.ToString()] = new EchoObject(target.AssetID.ToString());
        SettingsChanged(session);
        return true;
    }

    private void DrawApplyRevert(Paper paper, string id, AssetEntry entry, XEngine.Scribe.FontFile font, OrigamiMetrics m, ModelImportSettingsSession session)
    {
        using (paper.Row($"{id}_btns").Height(UnitValue.Auto)
            .Margin(m.PaddingLarge, m.PaddingLarge, m.SpacingLarge, m.SpacingLarge)
            .RowBetween(m.SpacingMedium).Enter())
        {
            paper.Box($"{id}_btn_spacer").Height(1).IsNotInteractable();

            var revert = paper.Box($"{id}_revert").Width(UnitValue.Auto).Height(30).Rounded(8).Padding(16, 16, 0, 0)
                .BackgroundColor(EditorTheme.Glass).BorderColor(EditorTheme.BorderSoft).BorderWidth(1)
                .Text("Revert", EditorTheme.FontSemiBold ?? font).TextColor(EditorTheme.Ink400)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleCenter);
            if (_settingsDirty || _settingsError != null)
            {
                revert.Hovered.BackgroundColor(EditorTheme.Neutral300).End()
                    .OnClick(0, (_, _) =>
                    {
                        if (Owns(session)) LoadSettingsFromMeta(entry);
                    });
            }

            if (_settingsDirty)
            {
                paper.Box($"{id}_save").Width(UnitValue.Auto).Height(30).Rounded(8).Padding(16, 16, 0, 0)
                    .BackgroundColor(EditorTheme.Accent)
                    .Hovered.BackgroundColor(EditorTheme.AccentBright).End()
                    .Text("Apply", EditorTheme.FontSemiBold ?? font)
                    .TextColor(System.Drawing.Color.White).FontSize(EditorTheme.FontSizeSmall)
                    .Alignment(TextAlignment.MiddleCenter)
                    .OnClick(0, (_, _) =>
                    {
                        if (!Owns(session) || !SaveSettingsToMeta(entry)) return;
                        _settingsDirty = false;
                        if (_lastSettingsWrite) Reimport(entry, session);
                    });
            }
            else
            {
                paper.Box($"{id}_reimport").Width(UnitValue.Auto).Height(30).Rounded(8).Padding(16, 16, 0, 0)
                    .BackgroundColor(EditorTheme.Accent)
                    .Hovered.BackgroundColor(EditorTheme.AccentBright).End()
                    .Text($"{EditorIcons.ArrowsRotate}  Reimport", EditorTheme.FontSemiBold ?? font)
                    .TextColor(System.Drawing.Color.White).FontSize(EditorTheme.FontSizeSmall)
                    .Alignment(TextAlignment.MiddleCenter)
                    .OnClick(0, (_, _) => { if (Owns(session)) Reimport(entry, session); });
            }
        }
    }

    private void LoadSettingsFromMeta(AssetEntry entry)
    {
        var previous = BuildDisplayedSettings();
        bool previousSmoothingSupported = _smoothingSupported, previousFlipUvSupported = _flipUvSupported;
        bool previousBlendShapesSupported = _blendShapesSupported;
        bool previousImportCamerasSupported = _importCamerasSupported;
        bool previousImportLightsSupported = _importLightsSupported;
        bool previousImportVisibilitySupported = _importVisibilitySupported;
        bool previousShapeNormalsSupported = _blendShapeNormalsSupported;
        try
        {
            var project = Project.Current ?? throw new InvalidOperationException("No project is open.");
            var session = ModelImportSettingsSession.Load(project.AssetsPath, entry);
            string extension = Path.GetExtension(entry.Path);
            _blendShapeNormalsSupported = extension.Equals(".fbx", StringComparison.OrdinalIgnoreCase);
            _blendShapesSupported = extension.Equals(".fbx", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".gltf", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".glb", StringComparison.OrdinalIgnoreCase);
            _importCamerasSupported = extension.Equals(".fbx", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".gltf", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".glb", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".vrm", StringComparison.OrdinalIgnoreCase);
            _importLightsSupported = extension.Equals(".fbx", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".gltf", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".glb", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".vrm", StringComparison.OrdinalIgnoreCase);
            _importVisibilitySupported = extension.Equals(".fbx", StringComparison.OrdinalIgnoreCase);
            _smoothingSupported = extension.Equals(".fbx", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".obj", StringComparison.OrdinalIgnoreCase);
            _flipUvSupported = extension.Equals(".gltf", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".glb", StringComparison.OrdinalIgnoreCase);
            ReadDisplayedSettings(session.Settings);
            RefreshCapabilityCaptions(session.Settings);
            session.CaptureDisplay(BuildDisplayedSettings());
            _settingsSession = session;
            _settingsProject = project;
            _settingsDirty = false;
            if (entry.NeedsReimport && _reimportError == null) _reimportError = PendingReimportMessage;
            _settingsError = _reimportError;
        }
        catch (Exception ex)
        {
            _smoothingSupported = previousSmoothingSupported;
            _flipUvSupported = previousFlipUvSupported;
            _blendShapesSupported = previousBlendShapesSupported;
            _importCamerasSupported = previousImportCamerasSupported;
            _importLightsSupported = previousImportLightsSupported;
            _importVisibilitySupported = previousImportVisibilitySupported;
            _blendShapeNormalsSupported = previousShapeNormalsSupported;
            ReadDisplayedSettings(previous);
            _settingsError = "Could not load import settings: " + ex.Message;
        }
    }

    private bool SaveSettingsToMeta(AssetEntry entry)
    {
        _lastSettingsWrite = false;
        try
        {
            var session = _settingsSession;
            if (session == null || !Owns(session) || !session.Matches(Project.Current!.AssetsPath, entry))
                throw new InvalidOperationException("The selected model has changed. Reload its settings.");
            if (EditorAssetBackend.Instance == null)
                throw new InvalidOperationException("The project's asset database is unavailable.");
            _lastSettingsWrite = session.Apply(BuildDisplayedSettings());
            _settingsError = _reimportError;
            return true;
        }
        catch (Exception ex)
        {
            _settingsError = "Could not apply import settings: " + ex.Message;
            return false;
        }
    }

    private EchoObject BuildDisplayedSettings()
    {
        var s = EchoObject.NewCompound();
        if (_blendShapeImport != null) s["importBlendShapes"] = _blendShapeImport.Clone();
        AppendBlendShapeDeformPercentSetting(s);
        AppendBakeAxisConversionSetting(s);
        if (_blendShapeNormalImportMode != null) s["blendShapeNormalImportMode"] = _blendShapeNormalImportMode.Clone();
        if (_blendShapeNormalOrigin != null) s["calculateBlendShapeNormalsDeltaFromImportedNormals"] = _blendShapeNormalOrigin.Clone();
        s["generateNormals"] = new EchoObject(_generateNormals);
        s["generateSmoothNormals"] = new EchoObject(_generateSmoothNormals);
        s["recalculateNormals"] = new EchoObject(_recalculateNormals);
        if (_normalImportMode != null) s["normalImportMode"] = _normalImportMode.Clone();
        if (_meshOptimizationFlags != null) s[EditorModelImporter.MeshOptimizationFlagsKey] = _meshOptimizationFlags.Clone();
        if (_meshOptimizationPolicy != null) s[EditorModelImporter.MeshOptimizationPolicyKey] = _meshOptimizationPolicy.Clone();
        if (_readWriteSetting != null) s[EditorModelImporter.ReadWriteEnabledKey] = _readWriteSetting.Clone();
        if (_meshCompressionSetting != null) s["meshCompression"] = _meshCompressionSetting.Clone();
        if (_indexFormat != null) s["indexFormat"] = _indexFormat.Clone();
        if (_addColliders != null) s["addColliders"] = _addColliders.Clone();
        if (_preBakeConvexCollisionSetting != null)
            s[EditorModelImporter.PreBakeConvexCollisionKey] = _preBakeConvexCollisionSetting.Clone();
        if (_preBakeTriangleCollisionSetting != null)
            s[EditorModelImporter.PreBakeTriangleCollisionKey] = _preBakeTriangleCollisionSetting.Clone();
        if (_importCamerasSetting != null) s["importCameras"] = _importCamerasSetting.Clone();
        if (_importLightsSetting != null) s["importLights"] = _importLightsSetting.Clone();
        if (_importVisibilitySetting != null) s["importVisibility"] = _importVisibilitySetting.Clone();
        if (_preserveHierarchySetting != null) s["preserveHierarchy"] = _preserveHierarchySetting.Clone();
        if (_sortHierarchyByNameSetting != null) s["sortHierarchyByName"] = _sortHierarchyByNameSetting.Clone();
        if (_normalCalculationMode != null) s["normalCalculationMode"] = _normalCalculationMode.Clone();
        if (_normalSmoothingSource != null) s["normalSmoothingSource"] = _normalSmoothingSource.Clone();
        if (_normalSmoothingAngle != null) s["normalSmoothingAngle"] = _normalSmoothingAngle.Clone();
        if (_tangentImportMode != null) s["tangentImportMode"] = _tangentImportMode.Clone();
        s["calculateTangents"] = new EchoObject(_calculateTangents);
        s["weldVertices"] = new EchoObject(_weldVertices);
        s["flipUVs"] = new EchoObject(_flipUVs);
        s["globalScale"] = new EchoObject(_globalScale);
        s["convertFileUnits"] = new EchoObject(_convertFileUnits);
        s["unitScale"] = new EchoObject(_unitScale);
        s["generateLightmapUVs"] = new EchoObject(_generateLightmapUVs);
        s["importAnimation"] = new EchoObject(_importAnimation);
        s["resampleCurves"] = new EchoObject(_resampleCurves);
        s["animationType"] = new EchoObject((int)_animationType);
        s["avatarDefinition"] = new EchoObject((int)_avatarDefinition);
        s["genericRootPath"] = _genericRoot.Clone();
        s["skinBoneCount"] = new EchoObject(_skinBoneCount);
        s["stripBones"] = new EchoObject(_stripBones);

        var vg = EchoObject.NewCompound();
        vg[VirtualGeometryFeatureSpec.Key_Enabled] = new EchoObject(_virtualGeometry);
        vg[VirtualGeometryFeatureSpec.Key_ClusterTriangles] = new EchoObject(_clusterTriangles);
        s[VirtualGeometryFeatureSpec.KeyRoot] = vg;

        var sdf = EchoObject.NewCompound();
        sdf[SDFFeatureSpec.Key_Enabled] = new EchoObject(_generateSDF);
        sdf[SDFFeatureSpec.Key_Resolution] = new EchoObject(_sdfResolution);
        sdf[SDFFeatureSpec.Key_Padding] = new EchoObject(_sdfPadding);
        sdf[SDFFeatureSpec.Key_MaxDistance] = new EchoObject(_sdfMaxDistance);
        s[SDFFeatureSpec.KeyRoot] = sdf;
        s[ModelMaterialRemapping.SettingsKey] = _materialRemaps.Clone();
        WriteAnimationClipSettings(s);

        return s;
    }

    private void ResetSettings()
    {
        ReadDisplayedSettings(null);
        RefreshCapabilityCaptions(null);
    }

    private void ReadDisplayedSettings(EchoObject? settings)
    {
        var s = settings ?? EchoObject.NewCompound();
        _blendShapeImport = s.TryGet("importBlendShapes", out var blendShapes) ? blendShapes.Clone() : null;
        _blendShapeNormalImportMode = s.TryGet("blendShapeNormalImportMode", out var shapeNormals) ? shapeNormals.Clone() : null;
        _blendShapeNormalOrigin = s.TryGet("calculateBlendShapeNormalsDeltaFromImportedNormals", out var shapeOrigin) ? shapeOrigin.Clone() : null;
        RefreshBlendShapeImport();
        ReadBlendShapeDeformPercentSetting(s);
        ReadBakeAxisConversionSetting(s);
        _importCamerasSetting = s.TryGet("importCameras", out var importCameras) ? importCameras.Clone() : null;
        RefreshImportCamerasSetting();
        _importLightsSetting = s.TryGet("importLights", out var importLights) ? importLights.Clone() : null;
        RefreshImportLightsSetting();
        _importVisibilitySetting = s.TryGet("importVisibility", out var importVisibility) ? importVisibility.Clone() : null;
        RefreshImportVisibilitySetting();
        ReadPreserveHierarchySetting(s);
        ReadSortHierarchyByNameSetting(s);
        ReadAnimationClipSettings(s);
        _materialRemaps = EchoObject.NewCompound();
        if (s.TryGet(ModelMaterialRemapping.SettingsKey, out var remaps))
        {
            if (remaps.TagType != EchoType.Compound) throw new InvalidDataException("Material remaps must be a compound document.");
            _materialRemaps = remaps.Clone();
        }
        _generateNormals = !s.TryGet("generateNormals", out var gn) || gn.BoolValue;
        _generateSmoothNormals = !s.TryGet("generateSmoothNormals", out var gsn) || gsn.BoolValue;
        _normalImportMode = s.TryGet("normalImportMode", out var normalMode) ? normalMode.Clone() : null;
        _meshOptimizationFlags = s.TryGet(EditorModelImporter.MeshOptimizationFlagsKey, out var meshFlags) ? meshFlags.Clone() : null;
        _meshOptimizationPolicy = s.TryGet(EditorModelImporter.MeshOptimizationPolicyKey, out var meshPolicy) ? meshPolicy.Clone() : null;
        RefreshMeshOptimizationCaption();
        _readWriteSetting = s.TryGet(EditorModelImporter.ReadWriteEnabledKey, out var readWrite) ? readWrite.Clone() : null;
        RefreshReadWriteSetting();
        ReadMeshCompressionSetting(s);
        _indexFormat = s.TryGet("indexFormat", out var indexFormat) ? indexFormat.Clone() : null;
        RefreshIndexFormatCaption();
        _addColliders = s.TryGet("addColliders", out var addColliders) ? addColliders.Clone() : null;
        RefreshGenerateCollidersSetting();
        _preBakeConvexCollisionSetting = s.TryGet(EditorModelImporter.PreBakeConvexCollisionKey, out var preBakeConvex)
            ? preBakeConvex.Clone() : null;
        RefreshPreBakeConvexCollisionSetting();
        _preBakeTriangleCollisionSetting = s.TryGet(EditorModelImporter.PreBakeTriangleCollisionKey, out var preBakeTriangle)
            ? preBakeTriangle.Clone() : null;
        RefreshPreBakeTriangleCollisionSetting();
        _recalculateNormals = s.TryGet("recalculateNormals", out var rn) && rn.BoolValue;
        RefreshNormalImportCaption(_recalculateNormals);
        _normalCalculationMode = s.TryGet("normalCalculationMode", out var calculation) ? calculation.Clone() : null;
        _normalSmoothingSource = s.TryGet("normalSmoothingSource", out var smoothingSource) ? smoothingSource.Clone() : null;
        _normalSmoothingAngle = s.TryGet("normalSmoothingAngle", out var smoothingAngle) ? smoothingAngle.Clone() : null;
        RefreshNormalSmoothingCaption();
        RefreshNormalCalculationCaption();
        _calculateTangents = !s.TryGet("calculateTangents", out var ct) || ct.BoolValue;
        _tangentImportMode = s.TryGet("tangentImportMode", out var tangentMode) ? tangentMode.Clone() : null;
        RefreshTangentImportCaption();
        RefreshBlendShapeNormalCaption();
        _weldVertices = !s.TryGet("weldVertices", out var wv) || wv.BoolValue;
        _flipUVs = !s.TryGet("flipUVs", out var fu) || fu.BoolValue;
        _globalScale = s.TryGet("globalScale", out var gs) && gs.BoolValue;
        _convertFileUnits = !s.TryGet("convertFileUnits", out var cfu) || cfu.BoolValue;
        _unitScale = s.TryGet("unitScale", out var us) ? us.FloatValue : 1f;
        _generateLightmapUVs = s.TryGet("generateLightmapUVs", out var glu) && glu.BoolValue;
        _importAnimation = !s.TryGet("importAnimation", out var ia) || ia.BoolValue;
        _resampleCurves = !s.TryGet("resampleCurves", out var rc) || rc.BoolValue;
        _animationType = s.TryGet("animationType", out var at) ? (ModelAnimationType)at.IntValue : ModelAnimationType.Generic;
        _avatarDefinition = s.TryGet("avatarDefinition", out var ad) ? (ModelAvatarDefinition)ad.IntValue : ModelAvatarDefinition.NoAvatar;
        _genericRoot = s.TryGet("genericRootPath", out var root) ? root.Clone() : new EchoObject("");
        _skinBoneCount = s.TryGet("skinBoneCount", out var sb) && sb.IntValue is 1 or 2 or 4 ? sb.IntValue : 4;
        _stripBones = s.TryGet("stripBones", out var st) && st.BoolValue;
        _virtualGeometry = false;
        _clusterTriangles = 128;
        if (s.TryGet(VirtualGeometryFeatureSpec.KeyRoot, out var vg))
        {
            if (vg.TagType != EchoType.Compound)
                throw new InvalidDataException("Virtual Geometry settings must be a compound document.");
            _virtualGeometry = vg.TryGet(VirtualGeometryFeatureSpec.Key_Enabled, out var active) && active.BoolValue;
            if (vg.TryGet(VirtualGeometryFeatureSpec.Key_ClusterTriangles, out var size))
                _clusterTriangles = Math.Clamp(size.IntValue, 8, 256);
        }

        _generateSDF = false;
        _sdfResolution = 64;
        _sdfPadding = 0.1f;
        _sdfMaxDistance = 0.25f;
        if (s.TryGet(SDFFeatureSpec.KeyRoot, out var sdf))
        {
            if (sdf.TagType != EchoType.Compound) throw new InvalidDataException("SDF settings must be a compound document.");
            _generateSDF = sdf.TryGet(SDFFeatureSpec.Key_Enabled, out var en) && en.BoolValue;
            _sdfResolution = sdf.TryGet(SDFFeatureSpec.Key_Resolution, out var sr) ? sr.IntValue : 64;
            _sdfPadding = sdf.TryGet(SDFFeatureSpec.Key_Padding, out var sp) ? sp.FloatValue : 0.1f;
            _sdfMaxDistance = sdf.TryGet(SDFFeatureSpec.Key_MaxDistance, out var sm) ? sm.FloatValue : 0.25f;
        }
    }

    private void RefreshCapabilityCaptions(EchoObject? settings)
    {
        var s = settings ?? EchoObject.NewCompound();
        _unitsCapability = "File units: FBX uses its declared unit conversion; glTF/GLB uses meters and OBJ retains its assumed units. Scale Factor is applied separately."
            + $" Legacy globalScale preference: {StoredFlag(s, "globalScale")} (unused).";
        string storedWeights = s.TryGet("skinBoneCount", out var storedSkin) ? storedSkin.IntValue.ToString() : "Not set";
        string fallback = s.TryGet("skinBoneCount", out var skin) && skin.IntValue is not (1 or 2 or 4)
            ? " (unsupported; using 4)" : "";
        _skinCapability = $"Skin Weights: Keeps the strongest 1, 2 or 4 influences and normalizes their weights. Unweighted vertices stay unweighted. Stored limit: {storedWeights}{fallback}.";
        _stripCapability = $"Strip Bones: Removes unused renderer bone entries. All transforms, animation paths, attachments and Root Bone references remain. Default: Off. Stored preference: {StoredFlag(s, "stripBones")}.";
        _resampleCapability = $"Resample Curves: Unavailable. Sampling follows the source importer. Stored preference: {StoredFlag(s, "resampleCurves")}.";
        _avatarCapability = $"Avatar Definition: {_avatarDefinition} (read-only).";
        if (_avatarDefinition == ModelAvatarDefinition.CopyFromOtherAvatar)
            _avatarCapability += s.TryGet("avatarSourceGuid", out var sourceAvatar)
                ? $" Stored source: {sourceAvatar.StringValue}." : " Stored source: Not set.";
        if (_animationType == ModelAnimationType.Generic && _avatarDefinition == ModelAvatarDefinition.CreateFromThisModel)
            _avatarCapability += s.TryGet("genericRootPath", out var root)
                ? root.TagType == EchoType.String
                    ? $" Stored Root: {(string.IsNullOrEmpty(root.StringValue) ? "None" : root.StringValue)}."
                    : $" Stored Root: Invalid ({root.TagType})."
                : " Stored Root: None.";
    }

    private static string StoredFlag(EchoObject settings, string key)
        => settings.TryGet(key, out var flag) ? flag.BoolValue ? "On" : "Off" : "Not set";

    private void SetNormalImportMode(ModelImportSettingsSession session, int mode)
    {
        if (!Owns(session) || mode is < 0 or > 2) return;
        _normalImportMode = new EchoObject(mode);
        RefreshNormalImportCaption(false);
        RefreshNormalSmoothingCaption();
        RefreshNormalCalculationCaption();
        RefreshTangentImportCaption();
        RefreshBlendShapeNormalCaption();
        SettingsChanged(session);
    }

    private void SetIndexFormat(ModelImportSettingsSession session, int mode)
    {
        if (!Owns(session) || mode is < 0 or > 2 || mode == _indexFormatValue) return;
        _indexFormat = new EchoObject(mode);
        RefreshIndexFormatCaption();
        SettingsChanged(session);
    }

    private void SetGenerateColliders(ModelImportSettingsSession session, bool value)
    {
        if (!Owns(session) || (_addColliders?.TagType == EchoType.Bool && value == _generateColliders)) return;
        _generateColliders = value;
        _addColliders = new EchoObject(value);
        _addCollidersNote = "";
        SettingsChanged(session);
    }

    private void DrawPreBakeCollisionSettings(Paper paper, string id, ModelImportSettingsSession session)
    {
        EditorGUI.SettingsRow(paper, $"{id}_preBakeConvexCollision", "Pre-bake Convex Collision Mesh", () =>
            Origami.Checkbox(paper, $"{id}_preBakeConvexCollision_toggle", _preBakeConvexCollision,
                value => SetPreBakeConvexCollision(session, value))
                .NoLabel().Show(), _preBakeConvexCollisionNote, separator: false);
        EditorGUI.SettingsRow(paper, $"{id}_preBakeTriangleCollision", "Pre-bake Triangle Collision Mesh", () =>
            Origami.Checkbox(paper, $"{id}_preBakeTriangleCollision_toggle", _preBakeTriangleCollision,
                value => SetPreBakeTriangleCollision(session, value))
                .NoLabel().Show(), _preBakeTriangleCollisionNote, separator: false);
    }

    private void SetPreBakeConvexCollision(ModelImportSettingsSession session, bool value)
    {
        if (!Owns(session) || (_preBakeConvexCollisionSetting?.TagType == EchoType.Bool && value == _preBakeConvexCollision)) return;
        _preBakeConvexCollisionSetting = new EchoObject(value);
        RefreshPreBakeConvexCollisionSetting();
        SettingsChanged(session);
    }

    private void SetPreBakeTriangleCollision(ModelImportSettingsSession session, bool value)
    {
        if (!Owns(session) || (_preBakeTriangleCollisionSetting?.TagType == EchoType.Bool && value == _preBakeTriangleCollision)) return;
        _preBakeTriangleCollisionSetting = new EchoObject(value);
        RefreshPreBakeTriangleCollisionSetting();
        SettingsChanged(session);
    }

    private void RefreshPreBakeConvexCollisionSetting()
    {
        bool valid = _preBakeConvexCollisionSetting == null || _preBakeConvexCollisionSetting.TagType == EchoType.Bool;
        _preBakeConvexCollision = _preBakeConvexCollisionSetting?.TagType == EchoType.Bool
            && _preBakeConvexCollisionSetting.BoolValue;
        _preBakeConvexCollisionNote = valid
            ? "Stores cooked convex point-cloud data on each imported Mesh. Default: Off."
            : "Invalid preBakeConvexCollisionMesh retained: " + _preBakeConvexCollisionSetting!.WriteToString()
                + ". Choose the option to repair it.";
    }

    private void RefreshPreBakeTriangleCollisionSetting()
    {
        bool valid = _preBakeTriangleCollisionSetting == null || _preBakeTriangleCollisionSetting.TagType == EchoType.Bool;
        _preBakeTriangleCollision = _preBakeTriangleCollisionSetting?.TagType == EchoType.Bool
            && _preBakeTriangleCollisionSetting.BoolValue;
        _preBakeTriangleCollisionNote = valid
            ? "Stores cooked triangle adjacency and normals on each imported Mesh. Default: Off."
            : "Invalid preBakeTriangleCollisionMesh retained: " + _preBakeTriangleCollisionSetting!.WriteToString()
                + ". Choose the option to repair it.";
    }

    private void DrawImportCamerasSettings(Paper paper, string id, ModelImportSettingsSession session)
    {
        bool invalid = _importCamerasSetting != null && _importCamerasSetting.TagType != EchoType.Bool;
        if (!_importCamerasSupported && !invalid) return;
        EditorGUI.SettingsRow(paper, $"{id}_importCameras", "Import Cameras", () =>
            Origami.Checkbox(paper, $"{id}_importCameras_toggle", _importCameras,
                value => SetImportCameras(session, value))
                .NoLabel().Disabled(!_importCamerasSupported && !invalid).Show(),
            _importCamerasNote, separator: false);
        if (invalid)
            DrawImportNote(paper, $"{id}_importCameras_note", _importCamerasNote);
    }

    private void DrawImportVisibilitySettings(Paper paper, string id, ModelImportSettingsSession session)
    {
        bool invalid = _importVisibilitySetting != null && _importVisibilitySetting.TagType != EchoType.Bool;
        if (!_importVisibilitySupported && !invalid) return;
        EditorGUI.SettingsRow(paper, $"{id}_importVisibility", "Import Visibility", () =>
            Origami.Checkbox(paper, $"{id}_importVisibility_toggle", _importVisibility,
                value => SetImportVisibility(session, value))
                .NoLabel().Disabled(!_importVisibilitySupported && !invalid).Show(),
            _importVisibilityNote, separator: false);
        if (invalid)
            DrawImportNote(paper, $"{id}_importVisibility_note", _importVisibilityNote);
    }

    private void DrawImportLightsSettings(Paper paper, string id, ModelImportSettingsSession session)
    {
        bool invalid = _importLightsSetting != null && _importLightsSetting.TagType != EchoType.Bool;
        if (!_importLightsSupported && !invalid) return;
        EditorGUI.SettingsRow(paper, $"{id}_importLights", "Import Lights", () =>
            Origami.Checkbox(paper, $"{id}_importLights_toggle", _importLights,
                value => SetImportLights(session, value))
                .NoLabel().Disabled(!_importLightsSupported && !invalid).Show(),
            _importLightsNote, separator: false);
        if (invalid)
            DrawImportNote(paper, $"{id}_importLights_note", _importLightsNote);
    }

    private void DrawReadWriteSettings(Paper paper, string id, ModelImportSettingsSession session)
    {
        EditorGUI.SettingsRow(paper, $"{id}_readWriteEnabled", "Read/Write", () =>
            Origami.Checkbox(paper, $"{id}_readWriteEnabled_toggle", _readWriteEnabled,
                value => SetReadWriteEnabled(session, value))
                .NoLabel().Show(), _readWriteNote, separator: false);
    }

    private void SetImportLights(ModelImportSettingsSession session, bool value)
    {
        bool invalid = _importLightsSetting != null && _importLightsSetting.TagType != EchoType.Bool;
        if (!Owns(session) || (!_importLightsSupported && !invalid)
            || (_importLightsSetting?.TagType == EchoType.Bool && value == _importLights)) return;
        _importLightsSetting = new EchoObject(value);
        RefreshImportLightsSetting();
        SettingsChanged(session);
    }

    private void SetReadWriteEnabled(ModelImportSettingsSession session, bool value)
    {
        if (!Owns(session) || (_readWriteSetting?.TagType == EchoType.Bool && value == _readWriteEnabled)) return;
        _readWriteSetting = new EchoObject(value);
        RefreshReadWriteSetting();
        SettingsChanged(session);
    }

    private void SetImportVisibility(ModelImportSettingsSession session, bool value)
    {
        bool invalid = _importVisibilitySetting != null && _importVisibilitySetting.TagType != EchoType.Bool;
        if (!Owns(session) || (!_importVisibilitySupported && !invalid)
            || (_importVisibilitySetting?.TagType == EchoType.Bool && value == _importVisibility)) return;
        _importVisibilitySetting = new EchoObject(value);
        RefreshImportVisibilitySetting();
        SettingsChanged(session);
    }

    private void SetImportCameras(ModelImportSettingsSession session, bool value)
    {
        bool invalid = _importCamerasSetting != null && _importCamerasSetting.TagType != EchoType.Bool;
        if (!Owns(session) || (!_importCamerasSupported && !invalid)
            || (_importCamerasSetting?.TagType == EchoType.Bool && value == _importCameras)) return;
        _importCamerasSetting = new EchoObject(value);
        RefreshImportCamerasSetting();
        SettingsChanged(session);
    }

    private IReadOnlyList<int> SelectedMeshOptimizationBits() => _meshOptimizationFlagValue switch
    {
        -1 => EverythingMeshOptimizationBits,
        0 => NothingMeshOptimizationBits,
        1 => PolygonOrderOptimizationBits,
        2 => VertexOrderOptimizationBits,
        3 => EverythingMeshOptimizationBits,
        _ => NoMeshOptimizationBits,
    };

    private void SetMeshOptimizationFlags(ModelImportSettingsSession session, IReadOnlyList<int> selectedBits)
    {
        if (!Owns(session)) return;
        IReadOnlyList<int> previous = SelectedMeshOptimizationBits();
        // Unity leaves a checked Everything row unchanged when clicked. The
        // generic multi-select reports that click as removal of the sentinel.
        if (ContainsMeshOptimizationOption(previous, -1)
            && !ContainsMeshOptimizationOption(selectedBits, -1)
            && ContainsMeshOptimizationOption(selectedBits, 1)
            && ContainsMeshOptimizationOption(selectedBits, 2)) return;
        bool addedEverything = ContainsMeshOptimizationOption(selectedBits, -1)
            && !ContainsMeshOptimizationOption(previous, -1);
        bool addedNothing = ContainsMeshOptimizationOption(selectedBits, 0)
            && !ContainsMeshOptimizationOption(previous, 0);
        if (addedEverything)
        {
            SetMeshOptimizationValue(session, -1);
            return;
        }
        if (addedNothing)
        {
            SetMeshOptimizationValue(session, 0);
            return;
        }

        int flags = 0;
        for (int i = 0; i < selectedBits.Count; i++)
        {
            int bit = selectedBits[i];
            if (bit is 1 or 2) flags |= bit;
            else if (bit is not (-1 or 0)) return;
        }
        // Unity's autoSelectEverything maps the full defined mask to -1 when
        // toggling the last individual flag. Preserve an existing stored 3
        // until an actual edit, rather than normalizing on load.
        if (flags == 3) flags = -1;
        if (flags == _meshOptimizationFlagValue) return;
        SetMeshOptimizationValue(session, flags);
    }

    private void SetMeshOptimizationValue(ModelImportSettingsSession session, int flags)
    {
        var original = session.Settings;
        if (flags == 0 && (original == null || !original.TryGet(EditorModelImporter.MeshOptimizationPolicyKey, out _)))
        {
            // Nothing is the actual old behavior. Return the draft to its original raw fields,
            // including values that old editors ignored, when the user cancels an opt-in.
            _meshOptimizationPolicy = null;
            _meshOptimizationFlags = original != null && original.TryGet(EditorModelImporter.MeshOptimizationFlagsKey, out var oldFlags)
                ? oldFlags.Clone() : null;
        }
        else
        {
            _meshOptimizationPolicy = new EchoObject(EditorModelImporter.MeshOptimizationPolicyVersion);
            _meshOptimizationFlags = new EchoObject(flags);
        }
        RefreshMeshOptimizationCaption();
        SettingsChanged(session);
    }

    private static bool ContainsMeshOptimizationOption(IReadOnlyList<int> options, int value)
    {
        for (int i = 0; i < options.Count; i++)
            if (options[i] == value) return true;
        return false;
    }

    private void RefreshMeshOptimizationCaption()
    {
        if (_meshOptimizationPolicy == null)
        {
            _meshOptimizationFlagValue = 0;
            _meshOptimizationCaption = "Nothing";
            _meshOptimizationNote = "";
            return;
        }
        if (_meshOptimizationPolicy.TagType != EchoType.Int
            || _meshOptimizationPolicy.IntValue != EditorModelImporter.MeshOptimizationPolicyVersion
            || _meshOptimizationFlags == null || _meshOptimizationFlags.TagType != EchoType.Int
            || !IsSupportedMeshOptimizationFlags(_meshOptimizationFlags.IntValue))
        {
            _meshOptimizationFlagValue = int.MinValue;
            _meshOptimizationCaption = "Invalid setting";
            _meshOptimizationNote = "Unsupported mesh optimization policy or flags. Choose an option to repair.";
            return;
        }
        _meshOptimizationFlagValue = _meshOptimizationFlags.IntValue;
        _meshOptimizationCaption = _meshOptimizationFlagValue switch
        {
            -1 or 3 => "Everything", 0 => "Nothing", 1 => "Polygon Order", _ => "Vertex Order",
        };
        _meshOptimizationNote = "";
    }

    internal static bool IsSupportedMeshOptimizationFlags(int value) => value == -1 || value is >= 0 and <= 3;

    private void RefreshNormalImportCaption(bool legacyRecalculate)
    {
        _normalImportValue = _normalImportMode?.TagType == EchoType.Int
            && _normalImportMode.IntValue is >= 0 and <= 2 ? _normalImportMode.IntValue : -1;
        if (_normalImportMode == null)
        {
            _normalImportCaption = legacyRecalculate ? "Calculate" : "Import";
            _normalImportNote = $"Legacy normal settings retained: Generate {(_generateNormals ? "On" : "Off")}, Smooth {(_generateSmoothNormals ? "On" : "Off")}, Recalculate {(legacyRecalculate ? "On" : "Off")}. Choose a mode to replace this policy.";
        }
        else if (_normalImportValue < 0)
        {
            _normalImportCaption = "Invalid setting";
            _normalImportNote = "Unsupported normalImportMode: " + _normalImportMode.WriteToString()
                + ". Import requires 0, Calculate 1, or None 2. Choose a mode to repair.";
        }
        else
        {
            _normalImportCaption = _normalImportValue == 0 ? "Import" : _normalImportValue == 1 ? "Calculate" : "None";
            _normalImportNote = _normalImportValue == 2 ? "Normals and tangents are excluded from this model."
                : (_normalImportValue == 0 ? "Retains source normals and generates missing normals. " : "Replaces source normals. ")
                    + "Unweighted Legacy is unavailable.";
        }
    }

    private void RefreshIndexFormatCaption()
    {
        if (_indexFormat == null)
        {
            _indexFormatValue = 0;
            _indexFormatCaption = "Auto";
            _indexFormatNote = "";
            return;
        }
        if (_indexFormat.TagType != EchoType.Int || _indexFormat.IntValue is < 0 or > 2)
        {
            _indexFormatValue = -1;
            _indexFormatCaption = "Invalid setting";
            _indexFormatNote = "Unsupported indexFormat: " + _indexFormat.WriteToString()
                + ". Choose Auto, 16 bit, or 32 bit to repair it.";
            return;
        }
        _indexFormatValue = _indexFormat.IntValue;
        _indexFormatCaption = _indexFormatValue switch { 0 => "Auto", 1 => "16 bit", _ => "32 bit" };
        _indexFormatNote = "";
    }

    private void RefreshGenerateCollidersSetting()
    {
        if (_addColliders == null)
        {
            _generateColliders = false;
            _addCollidersNote = "";
            return;
        }
        if (_addColliders.TagType != EchoType.Bool)
        {
            _generateColliders = false;
            _addCollidersNote = "Invalid addColliders setting: " + _addColliders.WriteToString()
                + ". Choose Generate Colliders to repair it.";
            return;
        }
        _generateColliders = _addColliders.BoolValue;
        _addCollidersNote = "";
    }

    private void RefreshImportCamerasSetting()
    {
        bool valid = _importCamerasSetting == null || _importCamerasSetting.TagType == EchoType.Bool;
        _importCameras = _importCamerasSetting?.TagType == EchoType.Bool
            ? _importCamerasSetting.BoolValue : true;
        _importCamerasNote = !valid
            ? "Invalid importCameras retained: " + _importCamerasSetting!.WriteToString()
                + ". Choose Import Cameras to repair it."
            : "";
    }

    private void RefreshImportVisibilitySetting()
    {
        bool valid = _importVisibilitySetting == null || _importVisibilitySetting.TagType == EchoType.Bool;
        _importVisibility = _importVisibilitySetting?.TagType == EchoType.Bool
            ? _importVisibilitySetting.BoolValue : true;
        _importVisibilityNote = !valid
            ? "Invalid importVisibility retained: " + _importVisibilitySetting!.WriteToString()
                + ". Choose Import Visibility to repair it."
            : "Use FBX visibility animation to show or hide imported renderers.";
    }

    private void RefreshImportLightsSetting()
    {
        bool valid = _importLightsSetting == null || _importLightsSetting.TagType == EchoType.Bool;
        _importLights = _importLightsSetting?.TagType == EchoType.Bool
            ? _importLightsSetting.BoolValue : true;
        _importLightsNote = !valid
            ? "Invalid importLights retained: " + _importLightsSetting!.WriteToString()
                + ". Choose Import Lights to repair it."
            : "Imports point, directional, and spot lights when the source format provides them.";
    }

    private void RefreshReadWriteSetting()
    {
        bool valid = _readWriteSetting == null || _readWriteSetting.TagType == EchoType.Bool;
        _readWriteEnabled = _readWriteSetting?.TagType == EchoType.Bool && _readWriteSetting.BoolValue;
        _readWriteNote = !valid
            ? "Invalid isReadable retained: " + _readWriteSetting!.WriteToString()
                + ". Choose Read/Write to repair it."
            : "";
    }

    private static void DrawImportNote(Paper paper, string id, string text)
        => paper.Box(id).Height(UnitValue.Auto).Margin(8, 8, 2, 6)
            .Text(text, EditorTheme.DefaultFont!).FontSize(EditorTheme.FontSizeSmall)
            .TextColor(EditorTheme.Ink400).Wrap(XEngine.Scribe.TextWrapMode.Wrap).IsNotInteractable();

    private bool Owns(ModelImportSettingsSession session)
        => ReferenceEquals(_settingsSession, session) && ReferenceEquals(_settingsProject, Project.Current)
            && _currentGuid == session.AssetGuid;

    private void SettingsChanged(ModelImportSettingsSession session)
    {
        _settingsDirty = session.IsDirty(BuildDisplayedSettings());
        _settingsError = _reimportError;
    }

    private void Reimport(AssetEntry entry, ModelImportSettingsSession session)
    {
        if (!Owns(session) || !session.Matches(Project.Current!.AssetsPath, entry)) return;
        try
        {
            var backend = EditorAssetBackend.Instance ?? throw new InvalidOperationException("The asset database is unavailable.");
            // Detect external meta changes before the explicit clean-state Reimport too.
            session.RequireUnchanged();
            var result = backend.ReimportWithResult(entry.Guid);
            if (!result.Succeeded || result.Status != AssetReimportStatus.Imported || entry.NeedsReimport)
            {
                string reason = result.Error ?? (result.DependentFailures.Count > 0
                    ? $"Dependent '{result.DependentFailures[0].Path}' failed: {result.DependentFailures[0].Error}"
                    : entry.NeedsReimport ? "The model changed during import; retry Reimport."
                    : "The importer produced no runtime model.");
                _settingsError = _reimportError = "Settings are saved; reimport could not finish: " + reason;
                return;
            }
            _settingsError = _reimportError = null;
            _settingsLoaded = false;
        }
        catch (Exception ex)
        {
            _settingsError = _reimportError = "Settings are saved; reimport could not finish: " + ex.Message;
        }
    }

    private void DrawSettingsError(Paper paper, string id)
    {
        if (_settingsError == null) return;
        paper.Box($"{id}_settings_error").Height(UnitValue.Auto).Margin(8, 8, 6, 6).Padding(6)
            .Text(_settingsError, EditorTheme.DefaultFont!).FontSize(EditorTheme.FontSizeSmall)
            .TextColor(EditorTheme.Ink400).Wrap(XEngine.Scribe.TextWrapMode.Wrap).IsNotInteractable();
    }
}
