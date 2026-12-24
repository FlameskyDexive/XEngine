// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.
using System;
using System.IO;
using System.Text.Json.Nodes;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.GUI;
using XEngine.Editor.Importers;
using XEngine.Editor.Inspector;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.Events;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

public partial class InspectorPanel
{
    private readonly InspectorPreviewPaneState _previewPane = new();
    private Paper? _previewPanePaper;
    private EngineObject? _previewPaneSubject;
    private MonoBehaviour? _previewPaneComponent;
    private CustomEditor? _previewPaneComponentEditor;
    private float _previewFittedBody;
    private string _previewPaneTitle = "Preview";
    private string? _previewSourceName, _previewSourcePath;
    private Mesh? _meshPreviewSummaryMesh;
    private uint _meshPreviewSummaryVersion;
    private bool _meshPreviewSummaryHasSkinWeights;
    private string _meshPreviewSummary = string.Empty;
    private Func<IInputEditSession>? _previewResizeFactory;
    private Action? _previewGridClick, _previewPanClick, _previewFrameClick, _previewResetClick;
    private Action? _previewSettingsClick, _previewToggleClick;
    private Action<DragEvent>? _previewDrag;
    private Action<ClickEvent>? _previewClick;
    private Action<ContextBuilder>? _previewSettingsMenu;

    private void BindPreviewPane(Paper paper, EngineObject? subject, object? active)
        => BindPreviewPaneCore(paper, subject, component: null, componentEditor: null, active);

    private void BindPreviewPaneCore(Paper paper, EngineObject? subject, MonoBehaviour? component,
        CustomEditor? componentEditor, object? active)
    {
        bool paperChanged = !ReferenceEquals(_previewPanePaper, paper);
        bool subjectChanged = !ReferenceEquals(_previewPaneSubject, subject)
            || !ReferenceEquals(_previewPaneComponent, component);
        if (paperChanged || subjectChanged)
            CancelPreviewResize();
        if (subjectChanged)
        {
            _meshPreviewSummaryMesh = null;
            _meshPreviewSummary = string.Empty;
            _texturePreviewSurface.Dispose();
            _texturePreviewMetaGuid = Guid.Empty;
            _texturePreviewImportType = null;
            _texturePreview.ResetAll();
            if (subject is Texture2D boundTex && !boundTex.IsDisposed)
            {
                TextureImportType? importType = ResolveTextureImportType(boundTex);
                _texturePreview.SetTextureCapabilities(boundTex.Width, boundTex.Height, boundTex.IsMipmapped,
                    importType == TextureImportType.NormalMap, resetDefaults: true);
            }
        }
        bool changed = paperChanged || subjectChanged;
        _previewPanePaper = paper;
        _previewPaneSubject = subject;
        _previewPaneComponent = component;
        _previewPaneComponentEditor = componentEditor;
        // Unity gives the material pane its own height (200 pt with the toolbar): an editor may set the
        // default for its asset, other previews keep the XEngine default. A height the user dragged
        // always wins.
        float? editorHeight = subject != null
            ? ResolveAssetEditor(subject)?.PreviewBodyHeight(subject)
            : component != null ? componentEditor?.PreviewBodyHeight(component) : null;
        _previewPane.UseDefaultBodyHeight(editorHeight ?? InspectorPreviewPaneState.DefaultBodyHeight);
        _texturePreviewSubject = subject as Texture2D;
        if (component != null && componentEditor != null)
        {
            string title = componentEditor.GetPreviewTitle(component);
            _previewSourceName = title;
            _previewSourcePath = null;
            _previewPaneTitle = string.IsNullOrEmpty(title) ? component.GetType().Name : title;
            return;
        }
        string? sourceName = (active as ContentItem)?.Name ?? subject?.Name;
        string? sourcePath = (active as ContentItem)?.RelativePath;
        if (!changed && sourceName == _previewSourceName && sourcePath == _previewSourcePath) return;
        _previewSourceName = sourceName; _previewSourcePath = sourcePath;
        _previewPaneTitle = active is ContentItem ci
            ? ci.IsSubAsset ? ci.Name : Path.GetFileNameWithoutExtension(ci.Name)
            : subject?.Name ?? "Preview";
        if (string.IsNullOrEmpty(_previewPaneTitle)) _previewPaneTitle = subject?.GetType().Name ?? "Preview";
    }

    private void CancelPreviewResize()
    {
        var active = _previewPane.ActiveResize;
        if (active == null) return; // Do not cancel an unrelated numeric field session.
        if (_previewPanePaper != null) _previewPanePaper.CancelDragEdit();
        else active.Complete(cancel: true);
    }

    private void ReleasePreviewPaneBinding()
    {
        CancelPreviewResize();
        _previewPanePaper = null; _previewPaneSubject = null;
        _previewPaneComponent = null; _previewPaneComponentEditor = null;
        _previewSourceName = null; _previewSourcePath = null; _previewPaneTitle = "Preview";
        _meshPreviewSummaryMesh = null;
        _meshPreviewSummary = string.Empty;
        _texturePreviewSubject = null;
        _texturePreviewMetaGuid = Guid.Empty;
        _texturePreviewImportType = null;
        _texturePreviewSurface.Dispose();
        _texturePreview.ResetAll();
    }

    private IInputEditSession BeginPreviewResize() => _previewPane.BeginResize(_previewFittedBody);
    private void ApplyPreviewResize(DragEvent e) => _previewPane.ActiveResize?.MoveFromTotalDelta(e.TotalDelta.Y);
    private void TogglePreviewPane()
    { CancelPreviewResize(); _previewPane.SetPreferences(_previewPane.PreferredBodyHeight, !_previewPane.Expanded); }
    private void PreviewGripClick(ClickEvent _) => TogglePreviewPane();

    // Keep this method independent of assets/fonts/GPU for actual-Paper input tests.
    // It is used by the production grip, so reflection-based tests exercise this wiring.
    private ElementBuilder ConfigurePreviewResizeGrip(ElementBuilder grip)
        => grip.DragEditSession(_previewResizeFactory ??= BeginPreviewResize)
            .Cursor(PaperCursor.ResizeVertical).CursorDragging(PaperCursor.ResizeVertical)
            .OnDragging(_previewDrag ??= ApplyPreviewResize)
            // Paper invokes OnDragEnd before Complete(false); include release-frame movement.
            .OnDragEnd(_previewDrag)
            .OnClick(_previewClick ??= PreviewGripClick)
            .StopEventPropagation();

    private void DrawPreviewPaneHeader(Paper paper, float width, float height, EngineObject? asset,
        PreviewRenderer? meshPreview)
    {
        // FBX/root previews use a compact overflow action beside the title and resize grip.
        // Mesh sub-assets replace it with their own mode/wire controls. An editor may add buttons of
        // its own before the overflow menu, as the material's preview shape and light-mode buttons.
        bool meshActions = meshPreview != null;
        Texture2D? textureAsset = asset as Texture2D;
        bool textureActions = textureAsset is { IsDisposed: false } && !meshActions;
        PreviewRenderer? current = _previewWidget?.Current;
        AssetImporterEditor? editor = asset != null ? ResolveAssetEditor(asset) : null;
        float editorActions = asset != null ? editor?.PreviewHeaderActionsWidth(asset, current) ?? 0f : 0f;
        bool actions = ShouldDrawStandardPreviewSettingsButton(asset != null || _previewPaneComponent != null, meshActions);
        float settingsWidth = meshActions
            ? MeshPreviewHeaderControlsWidth(width, meshPreview!)
            : textureActions
                ? TexturePreviewHeaderControlsWidth(width, _texturePreview)
                : MathF.Min(width, (actions ? 24f : 0f) + editorActions);
        float titleWidth = MathF.Max(0f, width - settingsWidth);
        var assetChrome = EditorGUI.UsesAssetInspectorStyle
            ? EditorTheme.AssetInspectorChrome : (OrigamiAssetInspectorStyle?)null;
        var headerBackground = assetChrome?.SectionBackground ?? AnimationEditorChrome.PreviewHeader;
        var headerBorder = assetChrome?.SectionBorder ?? AnimationEditorChrome.PreviewHeaderBorder;
        var headerText = assetChrome?.SectionText ?? AnimationEditorChrome.PreviewTitleText;
        using (paper.Row("insp_preview_hdr").Width(width).Height(height).Clip()
            .BackgroundColor(headerBackground).Enter())
        {
            paper.Box("insp_preview_header_top").PositionType(PositionType.SelfDirected).Position(0, 0)
                .Size(width, MathF.Min(1f, height)).BackgroundColor(headerBorder).IsNotInteractable();
            paper.Box("insp_preview_header_bottom").PositionType(PositionType.SelfDirected).Position(0, MathF.Max(0f, height - 1f))
                .Size(width, MathF.Min(1f, height)).BackgroundColor(headerBorder).IsNotInteractable();
            var grip = ConfigurePreviewResizeGrip(paper.Row("insp_preview_title").Width(titleWidth).Height(height)
                .Padding(4, 4, 0, 0).ColBetween(4).Clip());
            using (grip.Enter())
            {
                paper.Box("insp_preview_title_text").Width(UnitValue.Auto).MaxWidth(MathF.Max(0f, titleWidth - 32f))
                    .Height(MathF.Min(20f, height)).Margin(0, 0, UnitValue.Stretch(), UnitValue.Stretch()).Padding(2, 2, 1, 3)
                    .IsNotInteractable().Text(_previewPaneTitle, EditorTheme.FontBold!)
                    .FontSize(12).TextColor(headerText).Alignment(TextAlignment.MiddleLeft).TextTruncate();
                // The ordinary title remains inside the drag target. The imported bitmap
                // stretches across the remaining strip; its decoded rows are constant across X.
                ConfigurePreviewGripBitmapLayout(paper.Box("insp_preview_grip_bitmap"), height)
                    .Icon(paper, GetPreviewGrip(paper.DisplayFramebufferScale.X), Color.White);
            }
            if (meshActions)
            {
                DrawMeshPreviewHeaderControls(paper, meshPreview!, width, height);
                return;
            }
            if (textureActions)
            {
                DrawTexturePreviewHeaderControls(paper, textureAsset!, width, height);
                return;
            }
            if (!actions && editorActions <= 0f) return;
            using (paper.Row("insp_preview_settings").Width(settingsWidth).Height(height).ColBetween(2).Clip().Enter())
            {
                if (editorActions > 0f && asset != null)
                    editor!.OnPreviewHeaderGUI(paper, "insp_preview", asset, current, height);
                if (actions)
                    EditorToolbar.IconButton(paper, "insp_preview_settings_button", EditorIcons.EllipsisVertical_I,
                        _previewSettingsClick ??= ShowPreviewSettings, height: height)
                        .Width(24).Show();
            }
        }
    }

    internal static bool ShouldDrawStandardPreviewSettingsButton(bool hasPreview, bool meshControlsInHeader)
        => hasPreview && !meshControlsInHeader;

    private static readonly TexturePreviewChannel[] TexturePreviewChannels =
    [
        TexturePreviewChannel.RGB,
        TexturePreviewChannel.R,
        TexturePreviewChannel.G,
        TexturePreviewChannel.B,
        TexturePreviewChannel.A,
    ];

    private static bool HasInlineTextureMipSlider(float width, TexturePreviewState state)
        => state.MaxMipLevel > 0 && width >= 270f;

    private static float TexturePreviewHeaderControlsWidth(float width, TexturePreviewState state)
    {
        const float gap = 2f;
        float total = 48f + 24f; // channel popup + overflow button
        int count = 2;
        if (state.IsNormalMapTexture)
        {
            total += 28f; count++; // Nm toggle
        }
        else
        {
            total += 34f; count++; // Gray toggle
        }
        if (HasInlineTextureMipSlider(width, state))
        {
            total += 64f + 22f; count += 2; // mip slider (with thumb padding) + M# label
        }
        total += gap * (count - 1);
        return MathF.Min(MathF.Max(0f, width), total);
    }

    private void DrawTexturePreviewHeaderControls(Paper paper, Texture2D tex, float width, float height)
    {
        TextureImportType? importType = ResolveTextureImportType(tex);
        _texturePreview.SetTextureCapabilities(tex.Width, tex.Height, tex.IsMipmapped,
            importType == TextureImportType.NormalMap, resetDefaults: false);

        float rowWidth = TexturePreviewHeaderControlsWidth(width, _texturePreview);
        float controlHeight = MathF.Min(20f, height);
        using (paper.Row("insp_preview_settings").Width(rowWidth).Height(height).ColBetween(2).Clip().Enter())
        {
            Origami.Dropdown(paper, "insp_preview_tex_channel", _texturePreview.Channel,
                c => _texturePreview.SetChannel(c), TexturePreviewChannels)
                .Display(TexturePreviewState.ChannelLabel)
                .Variant(OrigamiVariant.Subtle).Width(48f).Height(controlHeight).PopoverWidth(84f)
                .PopupListStyle(EditorTheme.UnityInspectorPopupList).Show();

            if (_texturePreview.IsNormalMapTexture)
            {
                bool active = _texturePreview.NormalVisualization;
                var nmBtn = Origami.Button(paper, "insp_preview_tex_normal", "Nm",
                    () => _texturePreview.SetNormalVisualization(!_texturePreview.NormalVisualization))
                    .Width(28f).Height(controlHeight)
                    .Tooltip("Visualize unpacked tangent-space normals");
                if (active) nmBtn.Primary(); else nmBtn.Ghost();
                nmBtn.Show();
            }
            else
            {
                bool canGray = _texturePreview.CanUseGrayscale;
                bool active = canGray && _texturePreview.Grayscale;
                var grayBtn = Origami.Button(paper, "insp_preview_tex_gray", "Gray",
                    () => _texturePreview.SetGrayscale(!_texturePreview.Grayscale))
                    .Disabled(!canGray).Width(34f).Height(controlHeight)
                    .Tooltip("Display isolated RGB channel as grayscale");
                if (active) grayBtn.Primary(); else grayBtn.Ghost();
                grayBtn.Show();
            }

            if (HasInlineTextureMipSlider(width, _texturePreview))
            {
                using (paper.Box("insp_preview_tex_mip_host").Width(64f).Height(controlHeight)
                    .Padding(7, 3, 0, 0).Tooltip("Inspect mipmap level").Enter())
                {
                    Origami.IntSlider(paper, "insp_preview_tex_mip", _texturePreview.MipLevel,
                        level => _texturePreview.SetMipLevel(level), 0, _texturePreview.MaxMipLevel)
                        .ShowValue(false).ShowTooltip(false).Width(54f).Height(controlHeight).Show();
                }
                paper.Box("insp_preview_tex_mip_label").Width(22f).Height(controlHeight).IsNotInteractable()
                    .Text($"M{_texturePreview.MipLevel}", EditorTheme.DefaultFont!)
                    .FontSize(EditorTheme.FontSizeSmall).TextColor(EditorTheme.Ink300)
                    .Alignment(TextAlignment.MiddleCenter);
            }

            EditorToolbar.IconButton(paper, "insp_preview_settings_button", EditorIcons.EllipsisVertical_I,
                _previewSettingsClick ??= ShowPreviewSettings, height: controlHeight)
                .Tooltip("Preview settings").Width(24f).Show();
        }
    }

    private static float MeshPreviewHeaderControlsWidth(float width, PreviewRenderer preview)
    {
        const float gap = 2f;
        bool inlineOptions = width >= 320f;
        float total = MeshPreviewModeControlWidth(preview, inlineOptions) + 24f + 24f; // mode, wire, overflow
        int count = 3;
        if (inlineOptions && (preview.MeshDisplayMode is MeshPreviewDisplayMode.UVChecker or MeshPreviewDisplayMode.UVLayout))
        {
            total += 84f; count++; // UV channel
            if (preview.MeshDisplayMode == MeshPreviewDisplayMode.UVChecker) { total += 60f; count++; }
        }
        if (inlineOptions && preview.IsMeshBlendShape)
        { total += Math.Clamp(width * 0.3f, 88f, 140f); count++; }
        total += gap * (count - 1);
        return Math.Min(Math.Max(0f, width), total);
    }

    private string GetMeshPreviewSummary(Mesh mesh)
    {
        uint version = mesh.Version;
        bool hasSkinWeights = mesh.HasBoneWeights || (mesh.BindPoses?.Length ?? 0) > 0;
        if (ReferenceEquals(_meshPreviewSummaryMesh, mesh)
            && _meshPreviewSummaryVersion == version
            && _meshPreviewSummaryHasSkinWeights == hasSkinWeights)
            return _meshPreviewSummary;

        _meshPreviewSummaryMesh = mesh;
        _meshPreviewSummaryVersion = version;
        _meshPreviewSummaryHasSkinWeights = hasSkinWeights;
        _meshPreviewSummary = BuildMeshPreviewSummary(mesh);
        return _meshPreviewSummary;
    }

    internal static string BuildMeshPreviewSummary(Mesh mesh)
    {
        long triangles = 0;
        int indexCount = mesh.IndexCount;
        for (int i = 0; i < mesh.SubMeshCount; i++)
        {
            SubMeshDescriptor sub = mesh.GetSubMesh(i);
            if (sub.IndexStart < 0 || sub.IndexCount < 0
                || (long)sub.IndexStart + sub.IndexCount > indexCount)
                continue;

            triangles += sub.Topology switch
            {
                Topology.Triangles => sub.IndexCount / 3,
                Topology.TriangleStrip or Topology.TriangleFan => Math.Max(0, sub.IndexCount - 2),
                Topology.Quads => sub.IndexCount / 4 * 2,
                _ => 0,
            };
        }

        string summary = FormattableString.Invariant($"{mesh.VertexCount:N0} Vertices, {triangles:N0} Triangles");
        string channels = string.Empty;
        if (mesh.HasUV) channels = "UV1";
        if (mesh.HasUV2) channels = channels.Length == 0 ? "UV2" : $"{channels}, UV2";
        if (mesh.HasBoneWeights || (mesh.BindPoses?.Length ?? 0) > 0)
            channels = channels.Length == 0 ? "Skin Weights" : $"{channels}, Skin Weights";
        return channels.Length == 0 ? summary : $"{summary} | {channels}";
    }

    private void ShowPreviewSettings()
        => Origami.ContextMenuAtPointer(_previewSettingsMenu ??= BuildPreviewSettingsMenu);

    private void BuildPreviewSettingsMenu(ContextBuilder menu)
    {
        menu.Item(_previewPane.Expanded ? "Minimize in Inspector" : "Restore in Inspector",
                _previewToggleClick ??= TogglePreviewPane)
            .Separator()
            .Toggle("Show Grid", _previewGridClick ??= TogglePreviewGrid,
                () => _previewWidget?.Current?.ShowGrid == true, CanPreviewSettingsAction(0))
            .Toggle("Pan", _previewPanClick ??= TogglePreviewPan,
                () => _previewWidget?.Current?.PanEnabled == true, CanPreviewSettingsAction(1))
            .Separator()
            .Item("Frame", _previewFrameClick ??= FramePreview, enabled: CanPreviewSettingsAction(2))
            .Item("Reset View", _previewResetClick ??= ResetPreview, enabled: CanPreviewSettingsAction(3));
    }

    private bool CanPreviewSettingsAction(int action)
    {
        if (!_previewPane.Expanded || _previewFittedBody < 1f) return false;
        if (_texturePreviewSubject != null) return action >= 2;
        if (_previewWidget?.Current is not { } preview) return false;
        if (action == 1 && preview.IsMaterialPreview) return false; // Unity's material preview only turns
        return action >= 2 || !preview.IsMeshUvLayout;
    }
    private void TogglePreviewGrid() { if (_previewWidget?.Current is { } p) p.ShowGrid = !p.ShowGrid; }
    private void TogglePreviewPan() { if (_previewWidget?.Current is { } p) p.PanEnabled = !p.PanEnabled; }
    private void FramePreview()
    {
        if (_texturePreviewSubject != null) _texturePreview.Reset();
        else _previewWidget?.Current?.FrameView();
    }
    private void ResetPreview()
    {
        if (_texturePreviewSubject != null) _texturePreview.Reset();
        else _previewWidget?.Current?.ResetView();
    }

    private void SavePreviewPane(JsonObject state)
    { var value = _previewPane.ForPersistence; state["previewHeight"] = value.PreferredBodyHeight; state["previewExpanded"] = value.Expanded; }
    private void RestorePreviewPane(JsonObject state)
    {
        CancelPreviewResize();
        float height = _previewPane.PreferredBodyHeight;
        bool expanded = _previewPane.Expanded;
        if (state["previewHeight"] is JsonValue value && TryFinitePreviewHeight(value, out float parsed)) height = parsed;
        if (state["previewExpanded"] is JsonValue fold && fold.TryGetValue<bool>(out bool isExpanded)) expanded = isExpanded;
        _previewPane.SetPreferences(height, expanded);
    }
    private static bool TryFinitePreviewHeight(JsonValue value, out float result)
    {
        result = 0f;
        // Handle both parsed JSON numbers and programmatically created typed JsonValues.
        if (value.TryGetValue<float>(out float f)) result = f;
        else if (value.TryGetValue<double>(out double d)) result = (float)d;
        else if (value.TryGetValue<int>(out int i)) result = i;
        else if (value.TryGetValue<long>(out long l)) result = l;
        else if (value.TryGetValue<decimal>(out decimal m)) result = (float)m;
        else return false;
        return float.IsFinite(result);
    }

    private static float MeshPreviewChromeHeight(PreviewRenderer preview, bool controlsInHeader)
        => (!controlsInHeader && (preview.MeshDisplayMode is MeshPreviewDisplayMode.UVChecker or MeshPreviewDisplayMode.UVLayout) ? 24f : 0f)
            + (!controlsInHeader && preview.IsMeshBlendShape ? 24f : 0f)
            + (preview.MeshBlendShapeUnavailable.Length != 0 ? 24f : 0f)
            + MeshPreviewSummaryHeight;

    private const float MeshPreviewSummaryHeight = 22f;

    private void DrawMeshPreviewSummary(Paper paper, Mesh mesh, float width, float height)
    {
        paper.Box("insp_preview_mesh_summary").Width(width).Height(height).Padding(7, 0, 0, 0)
            .BackgroundColor(AnimationEditorChrome.PreviewHeader).IsNotInteractable()
            .Text(GetMeshPreviewSummary(mesh), EditorTheme.DefaultFont!)
            .FontSize(EditorTheme.FontSizeSmall).TextColor(AnimationEditorChrome.PreviewTitleText)
            .Alignment(TextAlignment.MiddleLeft).TextTruncate();
    }

    private static IOrigamiIcon GetPreviewGrip(float dpi) => EditorPreviewIcons.Grip;

    // Unity 7 paints RL DragHandle at lastRect.y + (21 - 6) / 2 + 1: 8.5 px into
    // the normal 21 px resize band. Keep the same one-pixel paint offset when the
    // available header is shorter, while clamping the decorative bitmap to its bounds.
    internal static ElementBuilder ConfigurePreviewGripBitmapLayout(ElementBuilder bitmap, float height)
    {
        float availableHeight = float.IsFinite(height) ? MathF.Max(0f, height) : 0f;
        float gripHeight = MathF.Min(6f, availableHeight);
        float verticalSpace = availableHeight - gripHeight;
        float topInset = MathF.Min(verticalSpace, verticalSpace * 0.5f + 1f);
        float bottomInset = verticalSpace - topInset;
        return bitmap.Width(UnitValue.Stretch()).Height(gripHeight)
            .Margin(0, 0, UnitValue.Pixels(topInset), UnitValue.Pixels(bottomInset)).Clip().IsNotInteractable();
    }
}
