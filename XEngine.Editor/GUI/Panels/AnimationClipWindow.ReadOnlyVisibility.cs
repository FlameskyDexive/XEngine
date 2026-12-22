using System;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimationClipWindow
{
    private int _readOnlyVisibilityRevision = -1;
    private bool _observedReadOnlyPropertiesHidden, _observedClipReadOnly;

    public bool ShowReadOnlyProperties
    {
        get => EditorSettings.Instance.AnimationShowReadOnlyProperties;
        set
        {
            var settings = EditorSettings.Instance;
            if (settings.AnimationShowReadOnlyProperties == value) return;
            settings.AnimationShowReadOnlyProperties = value; settings.Save();
            ReconcileReadOnlyVisibility();
        }
    }

    private bool ReadOnlyPropertiesHidden => _model.ClipIsReadOnly && !ShowReadOnlyProperties;

    private void ReconcileReadOnlyVisibility()
    {
        int revision = EditorSettings.Instance.AnimationReadOnlyVisibilityRevision;
        bool readOnly = _model.ClipIsReadOnly, hidden = readOnly && !ShowReadOnlyProperties;
        if (_readOnlyVisibilityRevision == revision && _observedReadOnlyPropertiesHidden == hidden
            && _observedClipReadOnly == readOnly) return;
        // Publish the observed state first: retiring a gesture may query the current curves.
        _readOnlyVisibilityRevision = revision; _observedReadOnlyPropertiesHidden = hidden;
        _observedClipReadOnly = readOnly;
        ClearCurveBindings();
        _draggingKey = false; _draggingTangent = 0; _dragUndoArmed = false;
        _marquee = false; _marqueeAdditive = false; _skipNextClick = false;
        if (hidden)
        {
            _model.ClearKeyframeSelection(); _model.SelectedBonePath = null;
            _model.SelectedChannel = AnimationClipEditorModel.Channel.Position;
            _model.SelectedTypeName = _model.SelectedProperty = "";
            _propsScrollY = 0;
        }
        _model.BumpVisual();
    }

    private void DrawHiddenReadOnlyProperties(Paper paper, float width, float height)
    {
        if (height < 20) return;
        const string message = "Animation Clip is Read-Only";
        const string button = "Show Read-Only Properties";
        float buttonWidth = Math.Max(1, Math.Min(210, width - 8));
        int version = _toolbarBindingVersion, revision = _readOnlyVisibilityRevision;
        float buttonHeight = Math.Min(20, height);
        // Native uses an overflowing 210px button. Keep narrow sidebars usable inside their clip.
        using (paper.Column("animclip_readonly_hidden").Size(width, height).Enter())
        {
            if (height >= 40) paper.Box("message").PositionType(PositionType.SelfDirected)
                .Position(4, Math.Max(0, height * .5f - 20)).Size(Math.Max(1, width - 8), 18)
                .Text(message, EditorTheme.DefaultFont!).FontSize(12).TextColor(AnimationEditorChrome.Text)
                .Alignment(TextAlignment.MiddleCenter).TextTruncate().Tooltip(message).IsNotInteractable();
            using (paper.Box("button_position").PositionType(PositionType.SelfDirected)
                .Position((width - buttonWidth) * .5f, Math.Clamp(height * .5f + 1, 0, Math.Max(0, height - buttonHeight)))
                .Size(buttonWidth, buttonHeight).Enter())
                Origami.Button(paper, $"show_{version}_{revision}", buttonWidth >= 170 ? button : "Show Properties", () =>
                {
                    if (version == _toolbarBindingVersion && revision == EditorSettings.Instance.AnimationReadOnlyVisibilityRevision
                        && ReadOnlyPropertiesHidden && CanUseAnimationOptions) ShowReadOnlyProperties = true;
                }).Width(buttonWidth).Height(buttonHeight).Tooltip(button).Show();
        }
    }
}
