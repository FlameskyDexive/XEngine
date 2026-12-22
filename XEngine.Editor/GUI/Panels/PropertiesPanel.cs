// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.Text.Json.Nodes;

using XEngine.OrigamiUI;
using XEngine.Editor.Inspector;
using XEngine.PaperUI;
using XEngine.PaperUI.Events;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Projects;
using XEngine.Editor.GUI;

namespace XEngine.Editor.GUI.Panels;

/// <summary>
/// A focused, floating Inspector window pinned to one object (Unity 6 "Properties" / focused
/// inspector). Opened from the Window menu (Alt+P) or the Hierarchy / Project context menus;
/// keeps editing its target regardless of the current Selection, like an always-locked inspector.
/// GameObjects are tracked by identifier so the panel survives scene switches.
/// </summary>
public class PropertiesPanel : DockPanel, IScriptReloadCleanup
{
    // Unity 7 PropertyEditor inherits EditorWindow's 50px minimum height and sets its minimum width to 275px.
    public override XEngine.Vector.Float2 MinimumSize => new(275f, 50f);

    private Guid _goIdentifier;          // when the target was a GameObject
    private object? _pinnedTarget;       // ContentItem / EngineObject / any other object
    private Project? _pinnedContentProject;
    private string _title;
    private readonly ModelSourceUnitCaptionBinding _unitCaptionBinding;
    private bool _locked;
    private bool _previewExpanded = true;
    private float _previewHeight = 180f;
    private PreviewWidget? _previewWidget;
    private float _previewDragStartHeight;

    internal void SetModelSourceUnitCaptionProvider(IModelSourceUnitCaptionProvider? provider)
        => _unitCaptionBinding.SetProvider(provider);

    public void OnScriptReloadCleanup()
    {
        _previewWidget?.Dispose();
        _previewWidget = null;
        _unitCaptionBinding.Release();
    }

    public override void OnClosed() => OnScriptReloadCleanup();

    internal bool IsLocked => _locked;
    internal bool PreviewExpanded => _previewExpanded;
    internal float PreviewHeight => _previewHeight;
    internal Guid TargetIdentifier => _goIdentifier;
    internal static bool IsCompactWidth(float width) => width < 420f;

    public override string Title => _title;
    public override string Icon => EditorIcons.Sliders;

    public PropertiesPanel(object? target)
    {
        _unitCaptionBinding = new(this);
        _title = Loc.Get("panel.properties");
        if (target is GameObject go)
        {
            _goIdentifier = go.Identifier;
            _title = go.Name;
            _locked = true;
        }
        else
        {
            _pinnedTarget = target;
            if (target is ContentItem) _pinnedContentProject = Project.Current;
            _title = target switch
            {
                ContentItem ci => ci.Name,
                EngineObject eo => eo.Name,
                _ => target?.ToString() ?? _title,
            };
            _locked = target != null;
        }
    }

    public PropertiesPanel() : this(null) { }

    public override void OnGUI(Paper paper, float width, float height)
    {
        using var unitCaptionFrame = _unitCaptionBinding.BeginFrame();
        var font = EditorTheme.DefaultFont;
        if (font == null) return;
        // This floating window is a separate Inspector host; it cannot rely on InspectorPanel's
        // presentation scope being active when its content is drawn.
        using var inspectorStyle = GUI.EditorGUI.PushInspectorStyleProfile(GUI.EditorGUI.InspectorStyleProfile.Unity7);
        using var unitWidth = GUI.InspectorFileUnitRow.PushWidth(width);

        object? liveTarget = ResolveTarget(out GameObject? go);
        if (_pinnedTarget is ContentItem && !ReferenceEquals(_pinnedContentProject, Project.Current))
        {
            DrawChrome(paper, font, width, height, null, InspectorPanel.ForeignPinnedAssetMessage);
            return;
        }

        DrawChrome(paper, font, width, height, liveTarget, liveTarget == null ? null : null);
    }

    private void DrawChrome(Paper paper, Scribe.FontFile font, float width, float height,
        object? liveTarget, string? missingMessage)
    {
        float toolbarHeight = 30f;
        EngineObject? previewAsset = ResolvePreviewAsset(liveTarget);
        bool showPreview = previewAsset != null;
        float previewHeader = showPreview ? 26f : 0f;
        float previewBody = showPreview && _previewExpanded ? Math.Clamp(_previewHeight, 96f, Math.Max(96f, height - toolbarHeight - previewHeader - 80f)) : 0f;
        float previewFooter = showPreview ? previewHeader + previewBody : 0f;
        float bodyHeight = Math.Max(1f, height - toolbarHeight - previewFooter);

        using (paper.Column("props_root").Size(width, height).Clip().Enter())
        {
            DrawToolbar(paper, font, width, toolbarHeight, liveTarget);
            if (missingMessage != null || liveTarget == null)
            {
                DrawMissing(paper, font, width, bodyHeight, missingMessage);
            }
            else
            {
                Origami.ScrollView(paper, "props_scroll", width, bodyHeight).Body(() =>
                {
                    try
                    {
                        if (liveTarget is GameObject targetGo)
                            GameObjectInspector.Draw(paper, font, targetGo);
                        else if (liveTarget is ContentItem ci)
                        {
                            // The docked Inspector's asset presentation: an editor that brings its own
                            // header (a material's, a model's import settings) replaces the generic one.
                            if (InspectorPanel.ResolveAssetEditor(ci)?.DrawsOwnHeader(ci) != true)
                            {
                                InspectorPanel.DrawSelectionHeader(paper, font, ci, InspectorPanel.SubAssetHeader(ci));
                                Origami.Separator(paper, "props_sep_header").Show();
                            }
                            InspectorPanel.DrawAssetInspector(paper, font, ci, debug: false, _unitCaptionBinding);
                        }
                        else if (liveTarget is EngineObject eo)
                        {
                            InspectorPanel.DrawSelectionHeader(paper, font, eo);
                            Origami.Separator(paper, "props_sep_header").Show();
                            InspectorPanel.DrawEngineObjectInspector(paper, font, eo);
                        }
                        else
                        {
                            InspectorPanel.DrawSelectionHeader(paper, font, liveTarget);
                            Origami.Separator(paper, "props_sep_header").Show();
                            InspectorPanel.DrawGenericInspector(paper, font, liveTarget);
                        }
                    }
                    catch (Exception ex)
                    {
                        Runtime.Debug.LogError($"[Properties] Drawing threw and was skipped: {ex.Message}");
                        _pinnedTarget = null;
                        _goIdentifier = Guid.Empty;
                    }
                });
            }

            if (showPreview)
                DrawPreviewFooter(paper, width, previewBody, previewAsset!);
        }
    }

    private void DrawToolbar(Paper paper, Scribe.FontFile font, float width, float height, object? target)
    {
        using (paper.Row("props_toolbar").Width(width).Height(height).Padding(8, 6, 4, 4)
            .RowBetween(6).BackgroundColor(EditorTheme.SettingsChrome.ToolbarBackground).Enter())
        {
            paper.Box("props_toolbar_title").Width(UnitValue.Stretch()).Height(22)
                .Text($"{EditorIcons.Sliders}  {Loc.Get("panel.properties")}", font)
                .TextColor(EditorTheme.SettingsChrome.Text).FontSize(EditorTheme.FontSizeSmall)
                .Alignment(TextAlignment.MiddleLeft).TextTruncate().IsNotInteractable();
            paper.Box("props_toolbar_target").Width(IsCompactWidth(width) ? 80 : 150).Height(22)
                .Text(target == null ? Loc.Get("properties.no_target") : _title, font)
                .TextColor(target == null ? EditorTheme.Ink300 : EditorTheme.Ink400)
                .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleRight)
                .TextTruncate().IsNotInteractable();
            EditorToolbar.IconButton(paper, "props_toolbar_lock",
                _locked ? EditorIcons.Lock_I : EditorIcons.LockOpen_I,
                ToggleLock, height: 22f).Width(24).Show();
        }
    }

    private void DrawPreviewFooter(Paper paper, float width, float bodyHeight, EngineObject asset)
    {
        float headerHeight = 26f;
        using (paper.Column("props_preview").Width(width).Height(headerHeight + bodyHeight)
            .BackgroundColor(EditorTheme.AssetInspectorChrome.PreviewBackground).Enter())
        {
            using (paper.Row("props_preview_header").Width(width).Height(headerHeight).Padding(6, 4, 2, 2)
                .RowBetween(4).BackgroundColor(EditorTheme.AssetInspectorChrome.SectionBackground)
                .BorderColor(EditorTheme.AssetInspectorChrome.SectionBorder).BorderWidth(1)
                .OnDragStart(_ => _previewDragStartHeight = _previewHeight)
                .OnDragging(e => _previewHeight = Math.Clamp(_previewDragStartHeight - (float)e.TotalDelta.Y, 96f, 640f))
                .Enter())
            {
                paper.Box("props_preview_title").Width(UnitValue.Stretch()).Height(20)
                    .Text($"{EditorIcons.Cube}  {asset.Name}", EditorTheme.FontBold!)
                    .TextColor(EditorTheme.AssetInspectorChrome.SectionText).FontSize(EditorTheme.FontSizeSmall)
                    .Alignment(TextAlignment.MiddleLeft).TextTruncate().IsNotInteractable();
                Origami.Button(paper, "props_preview_toggle", _previewExpanded ? "▾" : "▸",
                    () => _previewExpanded = !_previewExpanded).Width(24).Height(20).Show();
            }
            if (!_previewExpanded || bodyHeight < 1f) return;

            var preview = GetPreview(asset, width, bodyHeight);
            if (preview != null)
            {
                preview.DrawPreview(paper, "props_preview_canvas", width, bodyHeight);
            }
            else
            {
                paper.Box("props_preview_empty").Width(width).Height(bodyHeight)
                    .Text(Loc.Get("properties.preview_unavailable"), EditorTheme.DefaultFont!)
                    .TextColor(EditorTheme.Ink300).FontSize(EditorTheme.FontSizeSmall)
                    .Alignment(TextAlignment.MiddleCenter).IsNotInteractable();
            }
        }
    }

    private PreviewRenderer? GetPreview(EngineObject asset, float width, float height)
    {
        _previewWidget ??= new PreviewWidget((int)MathF.Max(1, width), (int)MathF.Max(1, height));
        if (asset is not (Mesh or Material or PrefabAsset)) return null;
        PreviewRenderer preview = _previewWidget.Get(asset, p =>
        {
            switch (asset)
            {
                case Mesh mesh: p.SetupForMesh(mesh); break;
                case Material material: p.SetupForMaterial(material); break;
                case PrefabAsset prefab: p.SetupForModel(prefab); break;
            }
        });
        preview.Resize((int)MathF.Max(1, width), (int)MathF.Max(1, height));
        return preview;
    }

    private void ToggleLock()
    {
        if (_locked)
        {
            _locked = false;
            return;
        }
        object? active = Selection.ActiveObject;
        if (active == null) return;
        PinTarget(active);
        _locked = true;
    }

    private void PinTarget(object target)
    {
        _goIdentifier = target is GameObject go ? go.Identifier : Guid.Empty;
        _pinnedTarget = target is GameObject ? null : target;
        _pinnedContentProject = target is ContentItem ? Project.Current : null;
        _title = target switch
        {
            GameObject gameObject => gameObject.Name,
            ContentItem content => content.Name,
            EngineObject engineObject => engineObject.Name,
            _ => target.ToString() ?? Loc.Get("panel.properties"),
        };
    }

    private object? ResolveTarget(out GameObject? gameObject)
    {
        gameObject = null;
        if (_locked)
        {
            if (_goIdentifier != Guid.Empty)
            {
                gameObject = Runtime.Resources.Scene.Current?.FindObjectByIdentifier<GameObject>(_goIdentifier);
                if (gameObject != null) _title = gameObject.Name;
                return gameObject;
            }
            return _pinnedTarget;
        }

        object? active = Selection.ActiveObject;
        if (active is GameObject activeGo)
        {
            _title = activeGo.Name;
            gameObject = activeGo;
        }
        else if (active is ContentItem or EngineObject)
            _title = active is ContentItem ci ? ci.Name : ((EngineObject)active).Name;
        return active;
    }

    private static EngineObject? ResolvePreviewAsset(object? target)
    {
        if (target is EngineObject eo) return eo;
        if (target is not ContentItem ci || ci.IsFolder) return null;
        Guid guid = ci.Guid;
        if (guid == Guid.Empty)
            guid = EditorAssetBackend.Instance?.GetEntry(ci.RelativePath)?.Guid ?? Guid.Empty;
        return guid == Guid.Empty ? null : Runtime.AssetDatabase.Get(guid);
    }

    private void DrawMissing(Paper paper, Scribe.FontFile font, float width, float height, string? message = null)
    {
        using (paper.Column("props_missing").Size(width, height).Enter())
        {
            paper.Box("props_missing_spacer");
            paper.Box("props_missing_text")
                .Height(40)
                .Text(message ?? Loc.Get("properties.no_target"), font)
                .TextColor(EditorTheme.Ink300)
                .FontSize(EditorTheme.FontSize)
                .Alignment(TextAlignment.MiddleCenter);
            paper.Box("props_missing_spacer2");
        }
    }

    public override bool SerializeState(JsonObject state)
    {
        state["locked"] = _locked;
        state["previewExpanded"] = _previewExpanded;
        state["previewHeight"] = Math.Clamp(_previewHeight, 96f, 640f);
        if (_goIdentifier != Guid.Empty)
        {
            state["targetKind"] = "gameObject";
            state["gameObjectIdentifier"] = _goIdentifier.ToString("D");
        }
        else if (_pinnedTarget is ContentItem ci)
        {
            state["targetKind"] = "contentItem";
            state["contentGuid"] = ci.Guid.ToString("D");
            state["contentParentGuid"] = ci.ParentGuid.ToString("D");
            state["contentPath"] = ci.RelativePath;
            state["contentName"] = ci.Name;
            state["contentType"] = ci.TypeLabel;
            state["contentSubAsset"] = ci.IsSubAsset;
        }
        else if (_pinnedTarget is EngineObject eo)
        {
            state["targetKind"] = "engineObject";
            state["assetGuid"] = eo.AssetID.ToString("D");
            state["assetType"] = eo.GetType().AssemblyQualifiedName;
        }
        return true;
    }

    public override void RestoreState(JsonObject state)
    {
        if (state["locked"] is JsonValue locked && locked.TryGetValue<bool>(out bool isLocked)) _locked = isLocked;
        if (state["previewExpanded"] is JsonValue expanded && expanded.TryGetValue<bool>(out bool isExpanded)) _previewExpanded = isExpanded;
        if (state["previewHeight"] is JsonValue height)
        {
            float parsed = height.TryGetValue<float>(out float f) ? f : height.TryGetValue<double>(out double d) ? (float)d : _previewHeight;
            if (float.IsFinite(parsed)) _previewHeight = Math.Clamp(parsed, 96f, 640f);
        }

        string? kind = state["targetKind"]?.GetValue<string>();
        if (kind == "gameObject" && Guid.TryParse(state["gameObjectIdentifier"]?.GetValue<string>(), out Guid goId))
        {
            _goIdentifier = goId;
            _pinnedTarget = null;
            return;
        }
        if (kind == "contentItem")
        {
            Guid.TryParse(state["contentGuid"]?.GetValue<string>(), out Guid guid);
            Guid.TryParse(state["contentParentGuid"]?.GetValue<string>(), out Guid parent);
            _pinnedTarget = new ContentItem
            {
                Guid = guid,
                ParentGuid = parent,
                RelativePath = state["contentPath"]?.GetValue<string>() ?? string.Empty,
                Name = state["contentName"]?.GetValue<string>() ?? string.Empty,
                TypeLabel = state["contentType"]?.GetValue<string>() ?? string.Empty,
                IsSubAsset = state["contentSubAsset"]?.GetValue<bool>() ?? false,
            };
            _pinnedContentProject = Project.Current;
            _goIdentifier = Guid.Empty;
            return;
        }
        if (kind == "engineObject" && Guid.TryParse(state["assetGuid"]?.GetValue<string>(), out Guid assetGuid)
            && assetGuid != Guid.Empty)
        {
            _pinnedTarget = Runtime.AssetDatabase.Get(assetGuid);
            _goIdentifier = Guid.Empty;
        }
    }

    /// <summary>Open a focused Properties window for the given object.</summary>
    public static void Open(object? target)
    {
        if (target == null) return;
        var panel = new PropertiesPanel(target);
        EditorApplication.Instance?.OpenPanelInstance(panel, 360, 620);
    }

    [MenuItem("Window/General/Properties", priority: 3)]
    static void OpenMenu() => Open(Selection.ActiveObject);
}
