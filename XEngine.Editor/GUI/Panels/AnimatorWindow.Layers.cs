using System;
using XEngine.Animation;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.Editor.Utils;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimatorWindow
{
    private Paper? _layerPaper;
    private LayerTarget? _renameLayer;
    private LayerTarget? _settingsLayer;
    private CustomDrawModal? _layerModal;
    private Animator? _settingsLiveAnimator;
    private readonly GUI.PropertyEditors.AssetRefPropertyEditor _layerMaskEditor = new();
    private object? _layerMenu;
    private long _layerSession;
    private int _layerKeyboardOwner, _renameFocusId;
    private int _layerFocusPending = -1;
    private string? _layerScrollId;
    private string LayerScrollId => _layerScrollId ??= "anim_layers_scroll_" + _inspectorIdentity;
    private bool _renameNeedsFocus;

    // Index and reference must both still match. A removed/reordered/Undo-replaced layer
    // cannot turn an old field or menu callback into an edit of its replacement.
    private sealed class LayerTarget(AnimatorWindow owner, Paper paper, int index)
    {
        internal readonly AnimatorController Controller = owner._controller!;
        internal AnimatorController.Layer? Layer = owner._controller!.Layers.Count == 0 ? null : owner._controller.Layers[index];
        internal readonly int Index = index, Epoch = owner._navigationEpoch;
        internal readonly float Dpi = paper.DpiScale;
        internal readonly bool Playing = Application.IsPlaying;
        internal bool IsCurrent => !owner._chromeClosed && owner._sidebarTab == 0 && Epoch == owner._navigationEpoch
            && ReferenceEquals(owner._controller, Controller) && !Controller.IsDisposed && ReferenceEquals(owner._layerPaper, paper)
            && Dpi == paper.DpiScale && Playing == Application.IsPlaying
            && (Layer == null ? Controller.Layers.Count == 0 && Index == 0
                : Index < Controller.Layers.Count && ReferenceEquals(Controller.Layers[Index], Layer));

        internal void Edit(Action<AnimatorController.Layer> edit)
        {
            if (!IsCurrent) return;
            Undo.Snapshot(Controller);
            Layer ??= AnimatorControllerEditGraph.MutableLayer(Controller, Index);
            edit(Layer); owner._graphDirty = true; owner.BumpContent(); owner.BumpVisual();
        }
    }

    private void RetireLayerInteraction()
    {
        if (DragDrop.Payload is LayerReorderPayload drag && ReferenceEquals(drag.Owner, this)) DragDrop.Cancel();
        _layerKeyboardOwner = 0; _layerFocusPending = -1;
        _renameLayer = null; _renameFocusId = 0; _renameNeedsFocus = false;
        _settingsLayer = null;
        _settingsLiveAnimator = null;
        if (_layerModal != null) { Modal.Remove(_layerModal); _layerModal = null; }
        if (_layerMenu != null) ContextMenu.CloseOwned(_layerMenu);
        _layerMenu = null; _layerSession++;
    }

    private void DrawLayersTab(Paper paper, float w, float h)
    {
        if (_controller is not { IsDisposed: false }) return;
        if (!ReferenceEquals(_layerPaper, paper)) { RetireLayerInteraction(); _layerPaper = paper; }
        if (_settingsLayer is { IsCurrent: false }) RetireLayerInteraction();
        if (_settingsLayer is { Playing: true } && !ReferenceEquals(_settingsLiveAnimator, ResolveLiveAnimator())) RetireLayerInteraction();
        if (_renameLayer != null && (!_renameLayer.IsCurrent || paper.IsKeyPressed(PaperKey.Escape)
            || !_renameNeedsFocus && _renameFocusId != 0 && !paper.IsElementFocused(_renameFocusId) && !paper.IsElementFocusWithin(_renameFocusId)))
        {
            if (_renameLayer.IsCurrent && paper.IsKeyPressed(PaperKey.Escape)) _layerFocusPending = _renameLayer.Index;
            _renameLayer = null; _renameFocusId = 0;
        }

        float toolbar = Math.Min(21, h), body = Math.Max(0, h - toolbar);
        using (paper.Row("anim_layers_toolbar").Size(w, toolbar).Clip().BackgroundColor(ToolbarSurface).Enter())
        {
            paper.Box("spring").Size(Math.Max(0, w - 24), toolbar).IsNotInteractable();
            var valid = NavigationGuard();
            paper.Box("anim_layer_add").Size(Math.Min(24, w), Math.Min(20, toolbar)).Tooltip("Add Layer")
                .Hovered.BackgroundColor(ToolbarHover).End().Icon(paper, LayerIcon(paper, "Add", EditorIcons.Plus_I), Color.White, size: 16)
                .OnClick(_ => { if (valid()) AddLayerFromList(paper, body); });
            DrawToolbarBottomLine(paper, w, toolbar);
        }
        if (body <= 0) return;
        var live = ResolveLiveAnimator();
        int count = AnimatorControllerEditGraph.EffectiveLayerCount(_controller);
        var list = paper.Column("layer_list").Size(w, body).Clip();
        list.OnPostLayout(_layerListGeometry, static (g, _, rect) => { g.X = rect.Min.X; g.Y = rect.Min.Y; g.Width = rect.Size.X; g.Height = rect.Size.Y; });
        using (list.Enter())
        {
            Origami.ScrollView(paper, LayerScrollId, w, body).Padding(0).ColSpacing(0).ContentHeight(count * 40)
                .AutoScrollOnDrag(DragDrop.Payload is LayerReorderPayload drag && ReferenceEquals(drag.Owner, this) && drag.IsCurrent)
                .SmoothScroll(false).Body(view =>
            {
                _layerListGeometry.Scroll = view.ScrollY;
                for (int i = 0; i < count; i++) DrawLayerRow(paper, Math.Max(0, view.Width), i, live, body);
            });
            DrawLayerReorder(paper, body);
        }
    }

    private static IOrigamiIcon LayerIcon(Paper paper, string name, IOrigamiIcon fallback)
        => EditorLayerIcons.For(name) ?? fallback;

    private bool LayersOwnKeyboard(Paper paper) => _sidebarTab == 0 && !_sidebarCollapsed
        && (_renameLayer != null || _layerModal != null || _layerKeyboardOwner != 0 && paper.FocusedElementId == _layerKeyboardOwner);

    private void DrawLayerRow(Paper paper, float w, int index, Animator? live, float listHeight)
    {
        var target = new LayerTarget(this, paper, index); var layer = target.Layer;
        string name = AnimatorControllerEditGraph.LayerName(_controller!, index);
        bool selected = index == _selectedLayerIndex;
        bool focused = _layerKeyboardOwner != 0 && paper.FocusedElementId == _layerKeyboardOwner;
        var row = paper.Column("anim_layer_" + index).Size(w, 40).Clip()
            .BackgroundColor(selected ? focused ? Color.FromArgb(44, 93, 135) : Color.FromArgb(77, 77, 77) : ToolbarSurface);
        var handle = row._handle;
        if (_layerFocusPending == index) { _layerFocusPending = -1; _layerKeyboardOwner = handle.Data.ID; paper.SetFocus(handle); }
        row.OnClick(_ =>
        {
            if (!target.IsCurrent) return;
            bool rename = selected && paper.FocusedElementId == handle.Data.ID;
            SelectLayer(index); _layerKeyboardOwner = handle.Data.ID; paper.SetFocus(handle);
            if (rename) BeginLayerRename(paper, index, listHeight);
        }).OnRightClick(_ =>
        {
            if (!target.IsCurrent) return;
            SelectLayer(index); _layerKeyboardOwner = handle.Data.ID; paper.SetFocus(handle); OpenLayerMenu(paper, index, listHeight);
        }).OnKeyPressed(e =>
        {
            if (!target.IsCurrent || _layerKeyboardOwner != handle.Data.ID || paper.FocusedElementId != handle.Data.ID || Modal.IsOpen) return;
            if (e.Key == PaperKey.F2) BeginLayerRename(paper, index, listHeight);
            else if (e.Key == PaperKey.Delete) DeleteLayerFromList(target);
            else if (e.Key is PaperKey.Up or PaperKey.Down)
            {
                SelectLayer(Math.Clamp(index + (e.Key == PaperKey.Up ? -1 : 1), 0, AnimatorControllerEditGraph.EffectiveLayerCount(target.Controller) - 1));
                _layerFocusPending = _selectedLayerIndex;
                Origami.ScrollTo(LayerScrollId, new Float2(0, Math.Max(0, (_selectedLayerIndex + 1) * 40 - listHeight)));
            }
        });
        using (row.Enter())
        {
            float right = Math.Max(4, w - 24);
            paper.Box("gear").PositionType(PositionType.SelfDirected).Position(right, 5).Size(16, 16).Rounded(2)
                .Tooltip("Layer Settings").Hovered.BackgroundColor(ToolbarChecked).End()
                .Icon(paper, LayerIcon(paper, "Settings", EditorIcons.Gear_I), Color.White, size: 16)
                .OnClick(_ => { if (target.IsCurrent) OpenLayerSettings(paper, index, handle.Data.X + right + 16, handle.Data.Y + 5); });
            Marker(layer?.SyncedLayerIndex >= 0 ? layer.SyncedLayerAffectsTiming ? "S+T" : "S" : "", "Synchronized layer");
            Marker(layer?.IKPass == true ? "IK" : "", "IK Pass");
            Marker(layer?.Blending == AnimatorLayerBlendingMode.Additive ? "A" : "", "Additive");
            Marker(layer != null && !layer.Mask.IsExplicitNull ? "M" : "", "Avatar Mask");
            float labelWidth = Math.Max(0, right - 8);
            using (paper.Row("name_area").PositionType(PositionType.SelfDirected).Position(4, 4).Size(labelWidth, 18).Enter())
            {
                if (_renameLayer is { } rename && rename.Index == index && rename.IsCurrent)
                {
                    bool focus = _renameNeedsFocus; _renameNeedsFocus = false;
                    Origami.TextField(paper, "rename_" + _layerSession, name, value => CommitLayerRename(rename, value))
                        .Toolbar(18, 12).Width(labelWidth).Delayed().FocusOnShow(focus).SelectAllOnFocus()
                        .FocusTarget(e => _renameFocusId = e.Data.ID).Show();
                }
                else
                {
                    var label = paper.Box("label").Size(labelWidth, 18).Text(name, EditorTheme.DefaultFont!).FontSize(12)
                        .TextColor(Color.FromArgb(210, 210, 210)).Alignment(TextAlignment.MiddleLeft).TextTruncate().Tooltip(name);
                    if (CanDragLayers && target.IsCurrent)
                        label.OnDragStart(_ =>
                        {
                            if (!CanDragLayers || !target.IsCurrent) return;
                            SelectLayer(index); _layerKeyboardOwner = handle.Data.ID; paper.SetFocus(handle);
                            DragDrop.StartDrag(new LayerReorderPayload(this, new LayerTarget(this, paper, index)));
                        }).OnDragEnd(e => FinishLayerReorder(paper, e.PointerPosition, listHeight));
                    else label.IsNotInteractable();
                }
            }
            float weight = index == 0 ? 1 : AnimatorLayerEditing.DisplayWeight(live?.GetLayerWeight(index) ?? layer?.Weight ?? 1);
            float barWidth = Math.Max(0, w - 12);
            paper.Box("weight_track").PositionType(PositionType.SelfDirected).Position(4, 25).Size(barWidth, 2)
                .BackgroundColor(Color.FromArgb(84, 84, 84)).IsNotInteractable();
            paper.Box("weight_fill").PositionType(PositionType.SelfDirected).Position(4, 25).Size(barWidth * weight, 2)
                .BackgroundColor(live == null ? Color.FromArgb(139, 139, 139) : Color.FromArgb(76, 178, 255)).IsNotInteractable();
            paper.Box("bottom_line").PositionType(PositionType.SelfDirected).Position(0, 39).Size(w, 1).BackgroundColor(ToolbarLine).IsNotInteractable();

            void Marker(string text, string tooltip)
            {
                if (text.Length == 0) return;
                float size = (float)paper.MeasureText(text, 10, EditorTheme.FontBold!).X;
                right = Math.Max(0, right - size - 4);
                paper.Box("mark_" + text).PositionType(PositionType.SelfDirected).Position(right, 4).Size(size, 16)
                    .Text(text, EditorTheme.FontBold!).FontSize(10).TextColor(Color.FromArgb(210, 210, 210))
                    .Alignment(TextAlignment.MiddleCenter).Tooltip(tooltip).IsNotInteractable();
            }
        }
    }

    private void AddLayerFromList(Paper paper, float height)
    {
        if (_controller is not { IsDisposed: false }) return;
        Undo.Snapshot(_controller); AnimatorControllerEditGraph.AddLayer(_controller);
        SelectLayer(_controller.Layers.Count - 1); _graphDirty = true; BumpContent();
        BeginLayerRename(paper, _selectedLayerIndex, height);
    }

    private void BeginLayerRename(Paper paper, int index, float height)
    {
        RetireLayerInteraction(); _renameLayer = new(this, paper, index); _renameNeedsFocus = true;
        Origami.ScrollTo(LayerScrollId, new Float2(0, Math.Max(0, (index + 1) * 40 - height)));
    }

    private void CommitLayerRename(LayerTarget target, string value)
    {
        if (!ReferenceEquals(_renameLayer, target) || !target.IsCurrent) return;
        string before = AnimatorControllerEditGraph.LayerName(target.Controller, target.Index);
        if (!string.IsNullOrWhiteSpace(value) && value.Trim() != before)
        { Undo.Snapshot(target.Controller); AnimatorLayerEditing.Rename(target.Controller, target.Index, value); _graphDirty = true; BumpContent(); }
        if (_layerPaper?.IsKeyPressed(PaperKey.Enter) == true) _layerFocusPending = target.Index;
        _renameLayer = null; _renameFocusId = 0;
    }

    private void DeleteLayerFromList(LayerTarget target)
    {
        if (!target.IsCurrent || target.Index <= 0) return;
        Undo.Snapshot(target.Controller);
        if (!AnimatorControllerEditGraph.RemoveLayer(target.Controller, target.Index)) return;
        RetireLayerInteraction(); SelectLayer(target.Index - 1); _graphDirty = true; BumpContent();
    }

    private void OpenLayerMenu(Paper paper, int index, float height)
    {
        RetireLayerInteraction(); var target = new LayerTarget(this, paper, index); var token = new object(); _layerMenu = token;
        bool Valid() => target.IsCurrent && ReferenceEquals(_layerMenu, token) && ContextMenu.IsDispatchingFor(token);
        ContextMenu.ShowOwned(paper, token, (float)paper.PointerPos.X, (float)paper.PointerPos.Y, menu =>
        {
            menu.Item("Rename", () => { if (Valid()) BeginLayerRename(paper, index, height); });
            menu.Item("Delete", () => { if (Valid()) DeleteLayerFromList(target); }, enabled: index > 0);
        });
    }

    private void OpenLayerSettings(Paper paper, int index, float anchorX, float anchorY)
    {
        SelectLayer(index); RetireLayerInteraction(); var target = new LayerTarget(this, paper, index); _settingsLayer = target;
        _settingsLiveAnimator = ResolveLiveAnimator();
        CustomDrawModal? modal = null;
        modal = new CustomDrawModal((p, layer, _) =>
        {
            if (!ReferenceEquals(_settingsLayer, target) || !ReferenceEquals(_layerModal, modal) || !target.IsCurrent || !ReferenceEquals(p, paper)
                || target.Playing && !ReferenceEquals(_settingsLiveAnimator, ResolveLiveAnimator()))
            { RetireLayerInteraction(); return; }
            DrawLayerSettings(p, target, layer, anchorX, anchorY);
        }) { BackdropAlpha = 0, CloseOnBackdrop = true, CloseOnEscape = true,
            Closed = () =>
            {
                if (!ReferenceEquals(_layerModal, modal)) return;
                bool restore = target.IsCurrent && paper.IsKeyPressed(PaperKey.Escape);
                RetireLayerInteraction(); if (restore) _layerFocusPending = index;
            } };
        _layerModal = modal; Modal.Push(modal, paper);
    }

    private void DrawLayerSettings(Paper paper, LayerTarget target, int layerIndex, float anchorX, float anchorY)
    {
        if (_layerModal == null || !Modal.IsTopmost(_layerModal, paper)) return;
        paper.CaptureKeyboard(); paper.SkipKeyboardNavigation = true;
        float w = Math.Min(270, Math.Max(1, paper.Width - 8)), h = Math.Min(148, Math.Max(1, paper.Height - 8));
        float x = anchorX + w <= paper.Width ? anchorX : Math.Max(0, anchorX - w - 16);
        x = Math.Clamp(x, 0, Math.Max(0, paper.Width - w)); float y = Math.Clamp(anchorY, 0, Math.Max(0, paper.Height - h));
        using var box = paper.Column("anim_layer_settings_" + _inspectorIdentity + "_" + _layerSession).PositionType(PositionType.SelfDirected)
            .Position(x, y).Size(w, h).Layer(layerIndex).Clip().BackgroundColor(Color.FromArgb(56, 56, 56))
            .BorderWidth(1).BorderColor(Color.FromArgb(99, 99, 99)).Padding(4).StopEventPropagation().Enter();
        float inner = Math.Max(0, w - 8), label = Math.Min(100, inner * .45f), field = Math.Max(0, inner - label);
        var authored = target.Layer; Animator? live = ResolveLiveAnimator();
        bool Valid() => target.IsCurrent && ReferenceEquals(_settingsLayer, target) && _layerModal != null && Modal.IsTopmost(_layerModal, paper);
        void Edit(Action<AnimatorController.Layer> change) { if (Valid()) target.Edit(change); }
        void Row(string id, string text, Action draw)
        {
            using var row = paper.Row(id).Size(inner, 18).Enter();
            paper.Box("label").Size(label, 18).Text(text, EditorTheme.DefaultFont!).FontSize(12).TextColor(Color.FromArgb(210, 210, 210)).Alignment(TextAlignment.MiddleLeft).IsNotInteractable();
            using var value = paper.Row("value").Size(field, 18).Enter(); draw();
        }
        Row("weight", "Weight", () =>
        {
            using var readOnly = Origami.BeginReadOnlyScope(target.Index == 0 || target.Playing && live == null);
            float weight = target.Index == 0 ? 1 : AnimatorLayerEditing.DisplayWeight(live?.GetLayerWeight(target.Index) ?? authored?.Weight ?? 1);
            Origami.Slider(paper, "weight_value", weight, v =>
            {
                if (!Valid() || target.Index == 0 || !float.IsFinite(v)) return;
                if (target.Playing) { if (live != null && ReferenceEquals(live, ResolveLiveAnimator())) live.SetLayerWeight(target.Index, Math.Clamp(v, 0, 1)); }
                else Edit(l => l.Weight = Math.Clamp(v, 0, 1));
            }, 0, 1).Small().Height(18).Width(field).ValueWidth(40).ShowTooltip(false).Show();
        });
        Row("mask", "Mask", () => _layerMaskEditor.Draw(paper, "mask_value", "", authored?.Mask ?? default(AssetRef<AvatarMask>),
            v => Edit(l => l.Mask = v is AssetRef<AvatarMask> mask ? mask : default), compact: true, rowHeight: 18));
        Row("blending", "Blending", () => Origami.EnumDropdown(paper, "blending_value", authored?.Blending ?? AnimatorLayerBlendingMode.Override,
            v => Edit(l => l.Blending = v)).Height(18).Width(field).Show());
        int[] sources = AnimatorLayerEditing.SyncSources(target.Controller, target.Index);
        var sourceRefs = new AnimatorController.Layer[sources.Length]; var sourceNames = new string[sources.Length];
        for (int i = 0; i < sources.Length; i++)
        { sourceRefs[i] = target.Controller.Layers[sources[i]]; sourceNames[i] = sourceRefs[i].Name; }
        bool synced = authored?.SyncedLayerIndex >= 0;
        using (paper.Row("sync_timing").Size(inner, 18).Enter())
        {
            paper.Box("sync_label").Size(label, 18).Text("Sync", EditorTheme.DefaultFont!).FontSize(12).TextColor(Color.FromArgb(210, 210, 210)).IsNotInteractable();
            using (Origami.BeginReadOnlyScope(sources.Length == 0))
                Origami.Toggle(paper, "sync", synced, v =>
                {
                    if (!Valid()) return;
                    int[] current = AnimatorLayerEditing.SyncSources(target.Controller, target.Index);
                    if (v && current.Length == 0) return;
                    Edit(l => l.SyncedLayerIndex = v ? current[0] : -1);
                }).Show();
            using (Origami.BeginReadOnlyScope(!synced || authored?.Blending == AnimatorLayerBlendingMode.Additive))
                Origami.Toggle(paper, "timing", authored?.SyncedLayerAffectsTiming ?? false, v =>
                { if (Valid() && target.Layer is { SyncedLayerIndex: >= 0, Blending: AnimatorLayerBlendingMode.Override }) Edit(l => l.SyncedLayerAffectsTiming = v); }).LabelRight("Timing").Show();
        }
        if (synced)
            Row("source", "Source Layer", () => Origami.Dropdown(paper, "source_value", authored!.SyncedLayerIndex,
                v =>
                {
                    if (!Valid()) return;
                    int offset = Array.IndexOf(sources, v);
                    if (offset >= 0 && AnimatorLayerEditing.IsSyncSource(target.Controller, target.Index, v, sourceRefs[offset])) Edit(l => l.SyncedLayerIndex = v);
                }, sources)
                .Display(i => Array.IndexOf(sources, i) is int offset && offset >= 0 ? sourceNames[offset] : "None").Height(18).Width(field).Show());
        Row("ik", "IK Pass", () => Origami.Toggle(paper, "ik_value", authored?.IKPass ?? false, v => Edit(l => l.IKPass = v)).Show());
        float space = Math.Max(0, 126 - 8 - (synced ? 6 : 5) * 18);
        paper.Box("extension_space").Size(inner, space).IsNotInteractable();
        Row("weight_parameter", "Weight Param", () => Origami.TextField(paper, "weight_parameter_value", authored?.WeightParameterName ?? "", v => Edit(l => l.WeightParameterName = v ?? ""))
            .Toolbar(18, 12).Width(field).Delayed().Show());
    }
}
