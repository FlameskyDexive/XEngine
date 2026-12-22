using System;
using System.Collections.Generic;
using System.IO;
using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using Color = System.Drawing.Color;

namespace XEngine.Editor.Inspector;

[CustomAssetEditor(typeof(Material))]
public class MaterialAssetEditor : AssetImporterEditor
{
    public override AssetInspectorCapabilities Capabilities => new(
        CanEdit: true,
        HasImporterSettings: false,
        SupportsSubAssets: true,
        SupportsMultiEdit: true,
        SupportsPreview: true,
        PreviewKind: AssetPreviewKind.Material,
        ThumbnailKind: AssetPreviewKind.Material);

    private MaterialShaderSource? _shaderSource;

    // ── What the Inspector draws around this editor (AssetImporterEditor) ────────────────────────────

    /// <summary>The material Inspector opens with its own header — thumbnail, name, Shader — so the
    /// Inspector leaves its generic one out. A material inside another asset gets the same: Unity
    /// gives a sub-asset a large header too. A derived editor keeps the generic header.</summary>
    public override bool DrawsOwnHeader(ContentItem item, bool requireStyle = true)
        => GetType() == typeof(MaterialAssetEditor)
            && (InspectorPanel.HasStandaloneMaterialInspectorTitle(item, requireStyle)
                || InspectorPanel.HasStandaloneMaterialSubAssetTitle(item, requireStyle));

    /// <summary>The Unity 7 material Inspector under its own header for a material that is an asset of
    /// its own; in Debug mode the flat list of <see cref="OnGUI"/>.</summary>
    public override void OnInspectorGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset, in AssetInspectorContext context)
    {
        if (context.Debug || !InspectorPanel.HasStandaloneMaterialInspectorTitle(context.Item))
        {
            OnGUI(paper, id, entry, asset);
            return;
        }
        OnStandaloneGUI(paper, id, entry, asset, context.SourceOwner);
    }

    public override void OnSubAssetGUI(Paper paper, string id, AssetEntry parent, SubAssetEntry? sub, EngineObject asset,
        in AssetInspectorContext context)
    {
        if (GetType() == typeof(MaterialAssetEditor) && InspectorPanel.HasStandaloneMaterialSubAssetTitle(context.Item))
            OnStandaloneGUI(paper, id, parent, asset, title: SubAssetTitle(context.Item.Name), thumbnailGuid: context.Item.Guid);
        else
            OnGUI(paper, id, parent, asset);
    }

    /// <summary>Unity's MaterialEditor edits several selected materials together, each of them
    /// saving on its own: only materials that are assets of their own, never one stored inside
    /// another asset.</summary>
    public override bool EditsTogether(IReadOnlyList<ContentItem> items, IReadOnlyList<EngineObject> assets)
    {
        if (GetType() != typeof(MaterialAssetEditor) || items.Count != assets.Count || assets.Count < 2) return false;
        var db = EditorAssetBackend.Instance;
        if (db == null) return false;
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] is not { IsFolder: false, IsSubAsset: false } || assets[i] is not Material material) return false;
            if (db.GetEntry(material.AssetID)?.MainAssetType != typeof(Material)) return false;
        }
        return true;
    }

    public override void OnMultiInspectorGUI(Paper paper, string id, AssetEntry entry, IReadOnlyList<EngineObject> assets,
        in AssetInspectorContext context)
    {
        var materials = new List<Material>(assets.Count);
        for (int i = 0; i < assets.Count; i++) materials.Add((Material)assets[i]);
        OnStandaloneGUI(paper, id, entry, materials[0], null, MultiTitle(materials.Count), materials[0].AssetID, materials);
    }

    /// <summary>Unity gives the material pane its own height: 200 pt with the toolbar.</summary>
    public override float? PreviewBodyHeight(EngineObject asset) => InspectorPreviewPaneState.MaterialBodyHeight;

    public override float PreviewHeaderActionsWidth(EngineObject asset, PreviewRenderer? current)
        => current is { IsMaterialPreview: true } ? MaterialPreviewActionsWidth : 0f;

    public override void OnPreviewHeaderGUI(Paper paper, string id, EngineObject asset, PreviewRenderer? current, float height)
    {
        if (current is { IsMaterialPreview: true } preview) DrawPreviewHeaderControls(paper, preview, height);
    }

    /// <summary>Unity's MaterialEditor toolbar: the current preview shape (click to step through sphere,
    /// cube, cylinder, torus, quad) and the light mode (click to drop or restore the fill light).</summary>
    private const float MaterialPreviewActionsWidth = 52f;
    private PreviewRenderer? _previewClickRenderer;
    private Action? _previewShapeClick, _previewLightClick;

    private void DrawPreviewHeaderControls(Paper paper, PreviewRenderer preview, float height)
    {
        string shape = preview.MaterialShape.ToString();
        int lightMode = PreviewRenderer.MaterialPreviewLightMode;
        // Paper runs a click at the start of the next frame, before anything is drawn, so each
        // callback takes the renderer that is on screen when its button is made.
        if (!ReferenceEquals(_previewClickRenderer, preview))
        {
            _previewClickRenderer = preview;
            _previewShapeClick = () => CyclePreviewShape(preview);
            _previewLightClick = () => TogglePreviewLight(preview);
        }
        EditorToolbar.IconButton(paper, "insp_preview_shape_button", EditorPreviewIcons.ForName(shape),
            _previewShapeClick!, height: height)
            .Width(24).Tooltip($"Preview Shape: {shape}").Show();
        EditorToolbar.IconButton(paper, "insp_preview_light_button",
            EditorPreviewIcons.ForName(lightMode == 0 ? "Light0" : "Light1"),
            _previewLightClick!, height: height)
            .Width(24).Tooltip(lightMode == 0 ? "Fill Light: Off" : "Fill Light: On").Show();
    }

    private static void CyclePreviewShape(PreviewRenderer preview)
    {
        if (!preview.IsMaterialPreview) return;
        // Unity steps through its mesh list and remembers the choice for the next material too.
        var next = (MaterialPreviewShape)(((int)PreviewRenderer.MaterialPreviewShape + 1) % 5);
        PreviewRenderer.MaterialPreviewShape = next;
        preview.SetMaterialPreviewShape(next);
    }

    private static void TogglePreviewLight(PreviewRenderer preview)
    {
        PreviewRenderer.MaterialPreviewLightMode = 1 - PreviewRenderer.MaterialPreviewLightMode;
        preview.RefreshMaterialPreviewLighting();
    }

    // Explicit main-Inspector entry point.
    // A material inside another asset, such as a model's embedded material, passes its own name and
    // thumbnail: Unity gives a sub-asset the same header and editor as a standalone material.
    /// <param name="targets">Several materials selected together, the first of them being
    /// <paramref name="asset"/>: Unity's MaterialEditor over <c>targets</c>. They share one header,
    /// "N Materials"; the Preset and the ⋮ menu are for one material and are left out.</param>
    internal void OnStandaloneGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset,
        Func<Paper, AssetEntry, bool>? sourceOwner = null, string? title = null, Guid thumbnailGuid = default,
        IReadOnlyList<Material>? targets = null)
    {
        MaterialEditorGUI.FlushDueSaves();
        if (thumbnailGuid == Guid.Empty) thumbnailGuid = entry.Guid;
        id = $"{id}_{thumbnailGuid:N}";
        var font = EditorTheme.DefaultFont;
        if (font == null) return;
        var material = asset as Material;
        // Unity's HasMultipleMixedShaderValues: the Shader field is mixed, Edit... is not drawn, nor is any property.
        bool sameShader = !MaterialTargets.MixedShaders(targets);
        var thumbnail = EditorAssetBackend.Instance?.GetThumbnailTexture(thumbnailGuid);
        using (paper.Row($"{id}_head").Height(50).Padding(6, 6, 6, 5).RowBetween(6)
            .BackgroundColor(Color.FromArgb(62, 62, 62)).Enter())
        {
            var icon = paper.Box($"{id}_ico").Size(32, 32).IsNotInteractable();
            if (thumbnail is { IsDisposed: false })
                icon.OnPostLayout((handle, _) => GameObjectInspector.DrawMaterialTitleThumbnail(paper, ref handle, thumbnail, 32));
            else
                icon.Text(EditorIcons.Palette, font).TextColor(EditorTheme.AccentText)
                    .FontSize(24).Alignment(TextAlignment.MiddleCenter);
            using (paper.Column($"{id}_content").Width(UnitValue.Stretch()).Height(39).Enter())
            {
                using (paper.Row($"{id}_title_row").Height(18).Enter())
                {
                    paper.Box($"{id}_title").Width(UnitValue.Stretch()).Height(18).Clip().IsNotInteractable()
                        .Text(title ?? StandaloneTitle(entry.Path), font).FontSize(12)
                        .TextColor(Color.FromArgb(210, 210, 210)).Alignment(TextAlignment.MiddleLeft).TextTruncate();
                    if (material is { IsDisposed: false } && !MaterialTargets.Many(targets))
                    {
                        bool readOnly = Origami.IsReadOnly || Application.IsPlaying;
                        var presetButton = paper.Box($"{id}_preset").Size(18, 18)
                            .Text(EditorIcons.Sliders, font).FontSize(12).TextColor(EditorTheme.Ink500)
                            .Alignment(TextAlignment.MiddleCenter).Hovered.BackgroundColor(Color.FromArgb(80, 80, 80)).End();
                        int trigger = presetButton._handle.Data.ID;
                        void OpenPreset()
                        {
                            if (readOnly || !paper.FindElementByID(trigger).IsValid || XEngine.OrigamiUI.Modal.IsOpen) return;
                            GUI.Popups.MaterialPresetSelector.Open(paper, material, entry,
                                sourceOwner == null ? null : PresetOwner(sourceOwner, paper, entry));
                        }
                        if (readOnly) presetButton.IsNotInteractable();
                        else presetButton.OnClick(e => { if (e.Button == PaperMouseBtn.Left) OpenPreset(); });
                        if (paper.IsElementFocused(trigger) && (paper.IsKeyPressed(PaperKey.Enter)
                            || paper.IsKeyPressed(PaperKey.KeypadEnter) || paper.IsKeyPressed(PaperKey.Space))) OpenPreset();
                    }
                }
                paper.Box($"{id}_gap").Height(3).IsNotInteractable();
                using (paper.Row($"{id}_controls").Height(18).StopEventPropagation().Enter())
                {
                    if (material is { IsDisposed: false })
                    {
                        MaterialEditorGUI.DrawShader(paper, id, material, headerControl: true, targets);
                        if (sameShader)
                        {
                            _shaderSource = MaterialShaderSource.Capture(material, entry, _shaderSource);
                            if (_shaderSource != null) DrawShaderEdit(paper, id, _shaderSource,
                                sourceOwner == null ? null : () => sourceOwner(paper, entry));
                        }
                        if (!MaterialTargets.Many(targets)) DrawInspectorMenu(paper, id, material);
                    }
                    else
                        paper.Box($"{id}_unavailable").Width(UnitValue.Stretch()).Height(18).Clip().IsNotInteractable()
                            .Text("Material unavailable", font).FontSize(12).TextColor(EditorTheme.Ink300)
                            .Alignment(TextAlignment.MiddleLeft);
                }
            }
        }
        if (material is { IsDisposed: false } && sameShader)
            MaterialEditorGUI.DrawProperties(paper, id, material, showHeading: false, targets);
    }

    // The menu beside Edit..., where Unity's material header keeps its Inspector commands. It switches the
    // material between its normal view and the Debug one (every property by reference name, then keywords).
    private static void DrawInspectorMenu(Paper paper, string id, Material material)
    {
        var button = paper.Box($"{id}_inspector_menu").Size(18, 18).Margin(3, 0, 0, 0)
            .Icon(paper, EditorIcons.EllipsisVertical_I, EditorTheme.Ink500)
            .Hovered.BackgroundColor(Color.FromArgb(80, 80, 80)).End()
            .Tooltip("Inspector commands");
        button.OnClick(e =>
        {
            if (e.Button != PaperMouseBtn.Left || XEngine.OrigamiUI.Modal.IsOpen || material.IsDisposed) return;
            bool debug = MaterialDebugView.IsDebug(material);
            Origami.ContextMenuAtPointer(menu => menu.Toggle("Debug Mode",
                () => MaterialDebugView.SetDebug(material, !debug), () => debug));
        });
    }

    // Separate closure scope from OpenPreset so a picker does not retain its Material.
    private static Func<bool> PresetOwner(Func<Paper, AssetEntry, bool> owner, Paper paper, AssetEntry entry)
        => () => owner(paper, entry);

    private static void DrawShaderEdit(Paper paper, string id, MaterialShaderSource source, Func<bool>? owner)
    {
        var button = paper.Box($"{id}_shader_edit").Size(43, 18).Margin(3, 0, 0, 0).Rounded(2)
            .BackgroundColor(Color.FromArgb(80, 80, 80)).BorderColor(Color.FromArgb(35, 35, 35)).BorderWidth(1)
            .Hovered.BackgroundColor(Color.FromArgb(96, 96, 96)).End()
            .Focused.BorderColor(Color.FromArgb(58, 121, 187)).End()
            .Text("Edit...", EditorTheme.DefaultFont!).FontSize(12).TextColor(EditorTheme.Ink500)
            .Alignment(TextAlignment.MiddleCenter);
        int triggerId = button._handle.Data.ID;
        void Open()
        {
            if (XEngine.OrigamiUI.Modal.IsOpen || !paper.FindElementByID(triggerId).IsValid) return;
            source.TryOpen(owner: owner);
        }
        button.OnClick(e => { if (e.Button == PaperMouseBtn.Left) Open(); });
        if (paper.IsElementFocused(triggerId) && (paper.IsKeyPressed(PaperKey.Enter)
            || paper.IsKeyPressed(PaperKey.KeypadEnter) || paper.IsKeyPressed(PaperKey.Space))) Open();
    }

    internal static string StandaloneTitle(string path)
    {
        string name = Path.GetFileName(path);
        if (name.EndsWith(".mat", System.StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return $"{(string.IsNullOrEmpty(name) ? "Material" : name)} (Material)";
    }

    /// <summary>The same title for a material that lives inside another asset, under its own name.</summary>
    internal static string SubAssetTitle(string name) => $"{(string.IsNullOrEmpty(name) ? "Material" : name)} (Material)";

    /// <summary>Unity's header for several selected materials (<c>MaterialEditor.targetTitle</c>).</summary>
    internal static string MultiTitle(int count) => $"{count} Materials";

    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
    {
        id = $"{id}_{entry.Guid:N}";

        Origami.Header(paper, $"{id}_h_info", $"{EditorIcons.Palette}  Material").Show();
        Origami.Label(paper, $"{id}_path", $"Path: {entry.Path}").Show();

        if (asset is not Material material) return;

        Origami.Separator(paper, $"{id}_sep_shader").Show();
        MaterialEditorGUI.Draw(paper, id, material);
    }
}
