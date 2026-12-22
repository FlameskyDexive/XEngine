using System;
using XEngine.Echo;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Inspector;

public partial class ModelAssetEditor
{
    private static readonly ModelAvatarDefinition[] GenericDefinitions =
        [ModelAvatarDefinition.NoAvatar, ModelAvatarDefinition.CreateFromThisModel, ModelAvatarDefinition.CopyFromOtherAvatar];
    // Keep malformed/unknown stored values intact until the user explicitly selects a root.
    private EchoObject _genericRoot = new("");
    private ModelRigRootOptions? _rigRootOptions;
    private ModelRigRootOptions? _rootPresentationOptions;
    private EchoObject? _rootPresentationValue;
    private string _rootPlaceholder = "";
    private string _rootDescription = "";
    private string _rootTriggerLabel = "";

    private static string DefinitionLabel(ModelAvatarDefinition definition) => definition switch
    {
        ModelAvatarDefinition.NoAvatar => "None",
        ModelAvatarDefinition.CreateFromThisModel => "Create From This Model",
        ModelAvatarDefinition.CopyFromOtherAvatar => "Copy From Other Avatar (unavailable)",
        _ => "Unsupported (" + (int)definition + ")",
    };

    private static string RootLabel(string path) => path.Length == 0 ? "None" : path == "." ? "Model Root (.)" : path;

    private void DrawGenericRig(Paper paper, string id, PrefabAsset? model, ModelImportSettingsSession session)
    {
        EditorGUI.Row(paper, $"{id}_avatarDefinition", "Avatar Definition", () =>
            Origami.Dropdown(paper, $"{id}_avatarDefinition_v", _avatarDefinition,
                v => SetGenericDefinition(session, v), GenericDefinitions)
                .Display(DefinitionLabel).Placeholder(DefinitionLabel(_avatarDefinition))
                .IsItemEnabled(static v => v != ModelAvatarDefinition.CopyFromOtherAvatar)
                .PopupListStyle(EditorTheme.UnityInspectorPopupList)
                .PopoverWidth(EditorTheme.UnityInspectorPopupWidth).Show());

        if (_avatarDefinition == ModelAvatarDefinition.CreateFromThisModel)
        {
            if (_rigRootOptions == null || !_rigRootOptions.Matches(model))
                _rigRootOptions = model is { IsDisposed: false } ? new ModelRigRootOptions(model) : null;
            var options = _rigRootOptions;
            if (options?.Error != null || options == null)
                DrawImportNote(paper, $"{id}_root_unavailable", options?.Error ?? "Root nodes are unavailable until this model has imported successfully.");
            else
            {
                RefreshRootPresentation(options);
                string path = _genericRoot.TagType == EchoType.String ? _genericRoot.StringValue ?? "" : "\0";
                EditorGUI.Row(paper, $"{id}_genericRoot", "Root node", () =>
                    Origami.Dropdown(paper, $"{id}_genericRoot_v", path,
                        v => SetGenericRoot(session, options, v), options.Paths)
                        .Display(RootLabel).Placeholder(_rootPlaceholder)
                        .TriggerText(_rootTriggerLabel)
                        .PopupListStyle(EditorTheme.UnityInspectorPopupList)
                        .ItemRender((value, ctx) =>
                        {
                            paper.Box($"{id}_root_item_{ctx.Index}").Width(UnitValue.Stretch()).Clip().IsNotInteractable()
                                .Text(options.GetLabel(value), ctx.Theme.Font!).FontSize(ctx.Theme.Metrics.FontSize)
                                .TextColor(ctx.TextColor).Alignment(TextAlignment.MiddleLeft);
                            if (paper.IsElementHovered(paper.CurrentParent.Data.ID))
                                Origami.ShowTooltip(paper.CurrentParent.Data.ID, RootLabel(value));
                        })
                        .Searchable("Find a root node...").MaxHeight(280).Show());
                DrawImportNote(paper, $"{id}_root_path", _rootDescription);
            }
        }

        // Stored capability text remains available for malformed roots, unsupported enums and
        // Copy. Showing a draft never rewrites these settings or invents a source dependency.
        if (_avatarDefinition is not (ModelAvatarDefinition.CreateFromThisModel or ModelAvatarDefinition.NoAvatar)
            || _genericRoot.TagType != EchoType.String)
            DrawImportNote(paper, $"{id}_avatar", _avatarCapability);
        DrawImportNote(paper, $"{id}_avatar_support",
            "Generic Avatar: Root node None disables root motion. Copy is unavailable.");
    }

    private void RefreshRootPresentation(ModelRigRootOptions options)
    {
        if (ReferenceEquals(_rootPresentationOptions, options) && ReferenceEquals(_rootPresentationValue, _genericRoot)) return;
        _rootPresentationOptions = options;
        _rootPresentationValue = _genericRoot;
        if (_genericRoot.TagType != EchoType.String)
        {
            _rootPlaceholder = "Invalid Root (" + _genericRoot.TagType + ")";
            _rootTriggerLabel = _rootPlaceholder;
            _rootDescription = "Choose a root node to replace the invalid stored Root value.";
            return;
        }
        string path = _genericRoot.StringValue ?? "";
        _rootPlaceholder = "Missing: " + path;
        bool hasCurrentPath = options.TryMapLegacyFlattenedPath(path, out string currentPath);
        _rootTriggerLabel = !hasCurrentPath ? _rootPlaceholder
            : currentPath.Length == 0 || currentPath == "." ? RootLabel(currentPath)
            : currentPath[(currentPath.LastIndexOf('/') + 1)..];
        _rootDescription = currentPath.Length == 0 ? "Root motion: None. Motion extraction is disabled."
            : currentPath == "." ? "Root path: . (model transform)."
            : "Root path: " + currentPath;
        if (!hasCurrentPath) _rootDescription += " This path is missing from the last successfully imported model.";
        else if (!string.Equals(path, currentPath, StringComparison.Ordinal))
            _rootDescription += " The stored path includes the flattened source root; choosing a root updates it.";
    }

    private bool SetGenericDefinition(ModelImportSettingsSession session, ModelAvatarDefinition value)
    {
        if (!Owns(session) || _animationType != ModelAnimationType.Generic
            || value is not (ModelAvatarDefinition.NoAvatar or ModelAvatarDefinition.CreateFromThisModel)) return false;
        _avatarDefinition = value;
        SettingsChanged(session);
        return true;
    }

    private bool SetGenericRoot(ModelImportSettingsSession session, ModelRigRootOptions options, string path)
    {
        if (!Owns(session) || _animationType != ModelAnimationType.Generic
            || _avatarDefinition != ModelAvatarDefinition.CreateFromThisModel
            || !ReferenceEquals(_rigRootOptions, options) || !options.IsCurrent || !options.Contains(path)) return false;
        _genericRoot = new EchoObject(path);
        SettingsChanged(session);
        return true;
    }

    public override void OnPreviewCleanup()
    {
        _rigRootOptions = null;
        _rootPresentationOptions = null;
        _rootPresentationValue = null;
        base.OnPreviewCleanup();
    }
}
