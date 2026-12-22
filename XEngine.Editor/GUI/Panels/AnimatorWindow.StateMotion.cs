using System;
using System.Collections.Generic;
using XEngine.Animation;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Popups;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimatorWindow
{
    // Share authored identity with runtime compilation, without loading or rewriting assets.
    internal static IAssetRef? InspectedMotion(AnimatorController.State state)
        => AnimatorMotionResources.SelectedMotion(state);

    internal static bool IsMotionType(Type type)
        => typeof(AnimationClip).IsAssignableFrom(type) || typeof(BlendTree).IsAssignableFrom(type);

    private sealed class StateMotionSnapshot
    {
        private readonly AssetRef<AnimationClip> _clip;
        private readonly AssetRef<BlendTree>? _tree;
        private readonly List<AssetRef<AnimationClip>> _list;
        private readonly AssetRef<AnimationClip>[] _items;
        internal StateMotionSnapshot(AnimatorController.State state)
        { _clip = state.Motion; _tree = state.BlendTree; _list = state.Motions; _items = state.Motions.ToArray(); }
        internal bool Matches(AnimatorController.State state)
        {
            if (_clip != state.Motion || _tree != state.BlendTree || !ReferenceEquals(_list, state.Motions) || _items.Length != state.Motions.Count) return false;
            for (int i = 0; i < _items.Length; i++) if (_items[i] != state.Motions[i]) return false;
            return true;
        }
    }

    private void DrawStateMotion(Paper paper, float width, StateInspectorTarget target)
    {
        var state = target.State;
        bool editable = !Origami.IsReadOnly;
        IAssetRef? reference = InspectedMotion(state);
        // GetInstance() may load synchronously. Use only weak instances for display.
        EngineObject? instance = reference is AssetRef<BlendTree> tree ? tree.ResWeak
            : reference is AssetRef<AnimationClip> clip ? clip.ResWeak : null;
        Guid guid = reference?.AssetID ?? Guid.Empty;
        if (instance == null && guid != Guid.Empty && AssetDatabase.GetCached(guid) is { IsDisposed: false } loaded
            && reference!.InstanceType.IsInstanceOfType(loaded)) instance = loaded;
        string type = reference?.InstanceType.Name ?? "Motion";
        string caption = instance != null ? instance.Name + " (" + type + ")"
            : reference != null ? "Unresolved (" + type + ")" : "None (Motion)";
        var snapshot = new StateMotionSnapshot(state);
        float body = Math.Max(0, width - 22), label = Math.Min(150, body * .45f);
        using (paper.Row("state_motion").Size(body, 18).Margin(18, 4, 4, 2).Clip().Enter())
        {
            paper.Box("motion_label").Size(label, 18).IsNotInteractable().Text("Motion", EditorTheme.DefaultFont!)
                .FontSize(12).TextColor(Color.FromArgb(196,196,196)).Alignment(TextAlignment.MiddleLeft);
            using (paper.Row("motion_field").Size(Math.Max(0, body - label), 18).Clip().Padding(3, 0, 0, 0)
                .BackgroundColor(Color.FromArgb(42,42,42)).BorderColor(Color.FromArgb(30,30,30)).BorderWidth(1).Rounded(2)
                .OnClick(0, (_, _) => { if (target.IsCurrent && snapshot.Matches(state) && !Modal.IsOpen && guid != Guid.Empty) Selection.Ping(guid); })
                .OnDoubleClick(0, (_, _) =>
                {
                    if (!target.IsCurrent || !snapshot.Matches(state) || Modal.IsOpen) return;
                    if (guid != Guid.Empty) Selection.Ping(guid);
                    else if (instance != null) Selection.Select(instance);
                    else if (editable) OpenPicker();
                }).Enter())
            {
                if (DragDrop.IsDragging && paper.IsParentHovered)
                    DragDrop.SetVisualMode(paper, DragDrop.Payload is AssetDragPayload { AssetType: { } t } && IsMotionType(t)
                        ? DragVisualMode.Link : DragVisualMode.Rejected);
                if (paper.IsParentHovered && DragDrop.IsDropFrameFor(paper) && DragDrop.Payload is AssetDragPayload payload
                    && editable && payload.AssetType != null && IsMotionType(payload.AssetType) && target.IsCurrent && snapshot.Matches(state) && !Modal.IsOpen)
                {
                    var asset = AssetDatabase.Get(payload.AssetGuid);
                    if (asset != null) RequestStateMotion(paper, target, snapshot, asset);
                    DragDrop.EndDrag();
                }
                paper.Box("motion_icon").Size(14,18).IsNotInteractable().Icon(paper, EditorIcons.Film_I, EditorTheme.Ink400, size: 12);
                paper.Box("motion_name").Width(UnitValue.Stretch()).Height(18).IsNotInteractable().Clip()
                    .Text(caption,EditorTheme.DefaultFont!).FontSize(12).TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleLeft)
                    .Tooltip(guid == Guid.Empty ? caption : caption + "\n" + guid);
                paper.Box("motion_pick").Size(18,18).Text(EditorIcons.CircleDot,EditorTheme.DefaultFont!).FontSize(12)
                    .TextColor(EditorTheme.Ink300).Alignment(TextAlignment.MiddleCenter).Hovered.BackgroundColor(EditorTheme.Hover).End()
                    .OnClick(0, (_, e) => { e.StopPropagation(); OpenPicker(); })
                    .OnDoubleClick(0, (_, e) => { e.StopPropagation(); OpenPicker(); });
            }
        }
        void OpenPicker()
        {
            if (!editable || Origami.IsReadOnly || !target.IsCurrent || !snapshot.Matches(state) || Modal.IsOpen) return;
            SelectorModal.OpenFiltered("Select Motion", "Motion", IsMotionType,
                value => RequestStateMotion(paper, target, snapshot, value), paper);
        }
    }

    private void RequestStateMotion(Paper paper, StateInspectorTarget target, StateMotionSnapshot snapshot, object? value)
    {
        if (Origami.IsReadOnly || !target.IsCurrent || !snapshot.Matches(target.State) || Modal.IsOpen
            || value != null && (value is not EngineObject asset || asset.IsDisposed || !IsMotionType(asset.GetType()))) return;
        var state = target.State;
        // Choosing the same canonical value does not create a spurious Undo entry.
        bool canonical = state.Motions.Count == 0 && (value switch
        {
            AnimationClip clip => state.BlendTree == null && state.Motion == new AssetRef<AnimationClip>(clip),
            BlendTree tree => state.Motion.IsExplicitNull && state.BlendTree == new AssetRef<BlendTree>(tree),
            _ => state.Motion.IsExplicitNull && state.BlendTree == null,
        });
        if (canonical) return;
        if (state.BlendTree is { IsExplicitNull: false } old && old.AssetID == Guid.Empty
            && !(value is BlendTree selected && old == new AssetRef<BlendTree>(selected)))
        {
            var dialog = new DialogModal { Title = "Replace Blend Tree?", Width = Math.Min(344, Math.Max(1, paper.Width - 16)),
                DrawContent = p => p.Box("motion_confirm").Width(UnitValue.Stretch()).Height(UnitValue.Auto).MinHeight(40)
                    .Text("Replace the current Blend Tree in this state? This change can be undone.", EditorTheme.DefaultFont!)
                    .FontSize(12).TextColor(EditorTheme.Ink500).Wrap(XEngine.Scribe.TextWrapMode.Wrap) };
            dialog.Button("Replace", () =>
            {
                if (!Modal.IsTopmost(dialog, paper)) return;
                Modal.Remove(dialog);
                Apply();
            }, OrigamiVariant.Primary);
            dialog.Button("Cancel", () => { if (Modal.IsTopmost(dialog, paper)) Modal.Remove(dialog); });
            Modal.Push(dialog, paper);
        }
        else Apply();

        void Apply()
        {
            if (!snapshot.Matches(state) || value is EngineObject { IsDisposed: true }) return;
            target.Change(() =>
            {
                state.Motion = value is AnimationClip clip ? new(clip) : default;
                state.BlendTree = value is BlendTree tree ? new AssetRef<BlendTree>(tree) : (AssetRef<BlendTree>?)null;
                // A legacy list may be shared by multiple states; detach this field only.
                state.Motions = new();
                _stateBindingEpoch++;
            });
        }
    }
}
