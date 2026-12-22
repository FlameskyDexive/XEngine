using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using XEngine.Animation;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimatorWindow
{
    private readonly AnimatorParameterQuery _parameterQuery = new();
    private string _parameterSearch = "";
    private AnimatorParameterFilter _parameterFilter;
    private Paper? _parameterPaper;
    private AnimatorController? _parameterController;
    private Animator? _parameterLive;
    private AnimatorControllerRuntime? _parameterRuntime;
    private bool _parameterPlaying;
    private float _parameterDpi;
    private long _parameterSession;
    private int _parameterRootId, _parameterKeyboardOwner, _parameterFocusPending = -1, _parameterRenameFocus, _parameterSearchFocus;
    private bool _parameterRenameNeedsFocus;
    private ParameterTarget? _parameterRename;
    private object? _parameterMenu;
    private DialogModal? _parameterConfirm;
    private ParameterTarget? _parameterConfirmTarget;
    private readonly ConditionalWeakTable<AnimatorController, HashSet<EngineObject>> _parameterReferencedAssets = new();
    private string ParameterScrollId => "anim_params_scroll_" + _inspectorIdentity;

    private sealed class ParameterTarget(AnimatorWindow owner, Paper paper, int index)
    {
        internal readonly AnimatorController Controller = owner._controller!;
        internal readonly AnimatorController.Parameter Parameter = owner._controller!.Parameters[index];
        internal readonly int Index = index, Epoch = owner._navigationEpoch;
        internal readonly long Session = owner._parameterSession;
        internal readonly string Name = owner._controller!.Parameters[index].Name, Search = owner._parameterSearch;
        internal readonly AnimatorParameterType Type = owner._controller!.Parameters[index].Type;
        internal readonly AnimatorParameterFilter Filter = owner._parameterFilter;
        internal readonly Animator? Live = owner._parameterLive;
        internal readonly AnimatorControllerRuntime? Runtime = owner._parameterLive?.Runtime;
        internal readonly bool Playing = Application.IsPlaying;
        internal readonly bool CurveControlled = Application.IsPlaying && owner._parameterLive?.IsParameterControlledByCurve(owner._controller!.Parameters[index].Name) == true;
        internal readonly float Dpi = paper.DpiScale;
        internal bool IsCurrent => !owner._chromeClosed && owner._sidebarTab == 1 && !owner._sidebarCollapsed
            && Epoch == owner._navigationEpoch && Session == owner._parameterSession && Dpi == paper.DpiScale
            && ReferenceEquals(owner._parameterPaper, paper) && ReferenceEquals(owner._controller, Controller) && !Controller.IsDisposed
            && Index < Controller.Parameters.Count && ReferenceEquals(Controller.Parameters[Index], Parameter)
            && Name == Parameter.Name && Type == Parameter.Type && Search == owner._parameterSearch && Filter == owner._parameterFilter
            && Playing == Application.IsPlaying && ReferenceEquals(Live, owner.ResolveLiveAnimator())
            && ReferenceEquals(Runtime, Live?.Runtime)
            && CurveControlled == (Playing && Live?.IsParameterControlledByCurve(Name) == true);
        internal bool CanAuthor => IsCurrent && !Playing;
    }

    private void RetireParameterInteraction()
    {
        if (DragDrop.Payload is ParameterReorderPayload drag && ReferenceEquals(drag.Owner, this)) DragDrop.Cancel();
        _parameterSession++; _parameterRename = null; _parameterRenameFocus = 0; _parameterRenameNeedsFocus = false;
        _parameterKeyboardOwner = 0; _parameterFocusPending = -1; _parameterRootId = 0;
        if (_parameterMenu != null) ContextMenu.CloseOwned(_parameterMenu);
        _parameterMenu = null;
        var confirm = _parameterConfirm; _parameterConfirm = null;
        _parameterConfirmTarget = null;
        if (confirm != null) Modal.Remove(confirm);
    }

    private bool ParametersOwnKeyboard(Paper paper) => _sidebarTab == 1 && !_sidebarCollapsed
        && (_parameterRename != null || _parameterConfirm != null || _parameterRootId != 0
            && (paper.IsElementFocused(_parameterRootId) || paper.IsElementFocusWithin(_parameterRootId)));

    private void DrawParametersTab(Paper paper, float w, float h)
    {
        if (_controller is not { IsDisposed: false }) return;
        var live = ResolveLiveAnimator();
        if (!ReferenceEquals(_parameterPaper, paper) || !ReferenceEquals(_parameterController, _controller)
            || !ReferenceEquals(_parameterLive, live) || !ReferenceEquals(_parameterRuntime, live?.Runtime)
            || _parameterPlaying != Application.IsPlaying || _parameterDpi != paper.DpiScale)
        {
            RetireParameterInteraction();
            if (!ReferenceEquals(_parameterController, _controller)) { _parameterSearch = ""; _parameterFilter = AnimatorParameterFilter.Name; }
            _parameterPaper = paper; _parameterController = _controller; _parameterLive = live;
            _parameterRuntime = live?.Runtime;
            _parameterPlaying = Application.IsPlaying; _parameterDpi = paper.DpiScale;
        }
        if (_parameterRename is { } rename && (!rename.CanAuthor || paper.IsKeyPressed(PaperKey.Escape)
            || !_parameterRenameNeedsFocus && _parameterRenameFocus != 0 && !paper.IsElementFocused(_parameterRenameFocus) && !paper.IsElementFocusWithin(_parameterRenameFocus)))
        {
            if (rename.IsCurrent && paper.IsKeyPressed(PaperKey.Escape)) _parameterFocusPending = rename.Index;
            _parameterRename = null; _parameterRenameFocus = 0;
        }
        if (_parameterConfirmTarget is { IsCurrent: false }) RetireParameterInteraction();
        using var root = paper.Column("anim_parameters_root_" + _parameterSession).Size(w, h).Clip().Enter();
        _parameterRootId = paper.CurrentParent.Data.ID;
        float toolbar = Math.Min(21, h), body = Math.Max(0, h - toolbar);
        using (paper.Row("toolbar").Size(w, toolbar).Clip().BackgroundColor(ToolbarSurface).Enter())
        {
            var valid = NavigationGuard(); long session = _parameterSession;
            float searchWidth = Math.Max(0, w - 34);
            using (paper.Row("search_wrap").Size(searchWidth, toolbar).Padding(2, 0, 2, 0).Enter())
            {
                GUI.EditorToolbar.Search(paper, "search", _parameterSearch, value =>
                { if (valid() && session == _parameterSession) { _parameterSearch = value; _parameterRename = null; BumpVisual(); } }, Math.Max(0, searchWidth - 2), "Search")
                    .SearchStyle(ProjectSearchFieldChrome.Style, ProjectSearchFieldChrome.SearchIcon, ProjectSearchFieldChrome.ClearIcon)
                    .SearchIconClick(() => { if (valid() && session == _parameterSession) OpenParameterMenu(paper, false, body); })
                    .FocusTarget(e => _parameterSearchFocus = e.Data.ID).Show();
                if (!Modal.IsOpen && paper.IsKeyPressed(PaperKey.Escape) && (paper.IsElementFocused(_parameterSearchFocus) || paper.IsElementFocusWithin(_parameterSearchFocus)))
                { _parameterSearch = ""; _parameterFocusPending = _selectedParamIndex; BumpVisual(); }
            }
            paper.Box("gap").Size(Math.Min(10, w), toolbar).IsNotInteractable();
            var add = paper.Box("add").Size(Math.Min(24, w), Math.Min(20, toolbar)).Tooltip("Add Parameter")
                .Icon(paper, LayerIcon(paper, "Add", EditorIcons.Plus_I), Application.IsPlaying ? Color.FromArgb(90, 90, 90) : Color.White, size: 16);
            if (Application.IsPlaying) add.IsNotInteractable();
            else add.OnClick(_ => { if (valid() && session == _parameterSession && !Application.IsPlaying) OpenParameterMenu(paper, true, body); });
            DrawToolbarBottomLine(paper, w, toolbar);
        }
        var results = _parameterQuery.Prepare(_controller, _parameterSearch, _parameterFilter);
        if (_parameterFocusPending >= 0)
        {
            bool visible = false;
            for (int i = 0; i < results.Count; i++) if (results[i].Index == _parameterFocusPending) { visible = true; break; }
            if (!visible) { _parameterFocusPending = -1; _parameterKeyboardOwner = _parameterRootId; paper.SetFocus(paper.CurrentParent); }
        }
        if (body <= 0) return;
        var list = paper.Column("parameter_list").Size(w, body).Clip();
        var geometry = _parameterListGeometry;
        list.OnPostLayout(geometry, static (g, _, rect) => { g.X = rect.Min.X; g.Y = rect.Min.Y; g.Width = rect.Size.X; g.Height = rect.Size.Y; });
        using (list.Enter())
        {
            float scroll = 0;
            Origami.ScrollView(paper, ParameterScrollId, w, body).Padding(0, 0, 2, 3).ColSpacing(0).SmoothScroll(false)
                .AutoScrollOnDrag(DragDrop.Payload is ParameterReorderPayload drag && ReferenceEquals(drag.Owner, this) && drag.IsCurrent)
                .ContentHeight(results.Count * 24).Body(view =>
            {
                scroll = view.ScrollY;
                for (int i = 0; i < results.Count; i++) DrawParameterRow(paper, Math.Max(0, view.Width), body, results, i);
            });
            DrawParameterReorder(paper, geometry, scroll, body);
        }
    }

    private void DrawParameterRow(Paper paper, float w, float listHeight, IReadOnlyList<AnimatorParameterQuery.Entry> entries, int position)
    {
        var entry = entries[position]; var target = new ParameterTarget(this, paper, entry.Index); var parameter = target.Parameter;
        float valueWidth = Math.Min(66, Math.Max(0, w - 8)), labelWidth = Math.Max(0, w - valueWidth - 8);
        var row = paper.Row("parameter_" + entry.Index + "_" + _parameterQuery.Revision).Size(w, 24).Padding(4, 2, 3, 3).ColBetween(2);
        var handle = row._handle;
        bool focused = paper.IsElementFocused(handle.Data.ID) || paper.IsElementFocusWithin(handle.Data.ID);
        if (_selectedParamIndex == entry.Index) row.BackgroundColor(focused ? Color.FromArgb(44, 93, 135) : Color.FromArgb(77, 77, 77));
        if (_parameterFocusPending == entry.Index) { _parameterFocusPending = -1; _parameterKeyboardOwner = handle.Data.ID; paper.SetFocus(handle); }
        row.OnClick(_ =>
        {
            if (!target.IsCurrent) return;
            bool label = paper.PointerPos.X < handle.Data.X + labelWidth + 4;
            bool rename = label && _selectedParamIndex == entry.Index && paper.IsElementFocused(handle.Data.ID);
            _selectedParamIndex = entry.Index;
            if (label) { _parameterKeyboardOwner = handle.Data.ID; paper.SetFocus(handle); }
            if (rename && target.CanAuthor) BeginParameterRename(target, listHeight);
        }).OnRightClick(_ =>
        {
            if (!target.IsCurrent) return;
            _selectedParamIndex = entry.Index; _parameterKeyboardOwner = handle.Data.ID; paper.SetFocus(handle);
            OpenParameterRowMenu(paper, target, listHeight);
        }).OnKeyPressed(e =>
        {
            if (!target.IsCurrent || Modal.IsOpen || _parameterKeyboardOwner != handle.Data.ID || !paper.IsElementFocused(handle.Data.ID)) return;
            if (e.Key == PaperKey.F2 && target.CanAuthor) BeginParameterRename(target, listHeight);
            else if (e.Key == PaperKey.Delete && target.CanAuthor) ConfirmDeleteParameter(target);
            else if (e.Key is PaperKey.Up or PaperKey.Down)
            {
                int next = Math.Clamp(position + (e.Key == PaperKey.Up ? -1 : 1), 0, entries.Count - 1);
                _selectedParamIndex = entries[next].Index; _parameterFocusPending = _selectedParamIndex;
                Origami.ScrollTo(ParameterScrollId, new Float2(0, Math.Max(0, (next + 1) * 24 + 5 - listHeight)));
            }
        });
        using (row.Enter())
        {
            if (_parameterRename is { } rename && ReferenceEquals(rename.Parameter, parameter) && rename.CanAuthor)
            {
                bool focus = _parameterRenameNeedsFocus; _parameterRenameNeedsFocus = false;
                Origami.TextField(paper, "rename_" + _parameterSession, parameter.Name, value => CommitParameterRename(rename, value))
                    .Toolbar(18, 12).Width(labelWidth).Delayed().FocusOnShow(focus).SelectAllOnFocus().FocusTarget(e => _parameterRenameFocus = e.Data.ID).Show();
            }
            else
            {
                var name = paper.Box("name").Size(labelWidth, 18).Text(parameter.Name, EditorTheme.DefaultFont!).FontSize(12)
                    .Alignment(TextAlignment.MiddleLeft).TextColor(Color.FromArgb(210, 210, 210)).TextTruncate().Tooltip(parameter.Name + " (" + parameter.Type + ")");
                if (CanDragParameters && target.CanAuthor)
                    name.OnDragStart(_ =>
                    {
                        if (!CanDragParameters || !target.CanAuthor) return;
                        _selectedParamIndex = target.Index; _parameterKeyboardOwner = handle.Data.ID; paper.SetFocus(handle);
                        DragDrop.StartDrag(new ParameterReorderPayload(this, target));
                    }).OnDragEnd(e => FinishParameterReorder(paper, e.PointerPosition, listHeight));
                else name.IsNotInteractable();
            }
            using (paper.Row(target.CurveControlled ? "value_curve" : "value_manual").Size(valueWidth, 18).Enter()) DrawParameterValue(paper, target, valueWidth);
        }
    }

    private void DrawParameterValue(Paper paper, ParameterTarget target, float width)
    {
        var p = target.Parameter; var live = target.Live;
        bool Valid() => target.IsCurrent && !Modal.IsOpen
            && (!target.Playing || live != null && !live.IsParameterControlledByCurve(target.Name));
        void Authored(Action change) { if (!Valid() || target.Playing) return; Undo.Snapshot(target.Controller); change(); BumpContent(); }
        bool disabled = target.Playing && (live == null || target.CurveControlled);
        using var readOnly = Origami.BeginReadOnlyScope(disabled);
        switch (p.Type)
        {
            case AnimatorParameterType.Float:
                Origami.NumericField(paper, "value_float", live?.GetFloat(target.Name) ?? p.DefaultFloat, value =>
                { if (!Valid() || !float.IsFinite(value)) return; if (target.Playing) live!.SetFloat(target.Name, value); else Authored(() => p.DefaultFloat = value); })
                    .Toolbar().Height(18).Width(width).Disabled(disabled).Format("g4").Show(); break;
            case AnimatorParameterType.Int:
                Origami.NumericField(paper, "value_int", live?.GetInteger(target.Name) ?? p.DefaultInt, value =>
                { if (!Valid()) return; if (target.Playing) live!.SetInteger(target.Name, value); else Authored(() => p.DefaultInt = value); })
                    .Toolbar().Height(18).Width(width).Disabled(disabled).Show(); break;
            default:
                void Set(bool value)
                {
                    if (!Valid()) return;
                    if (!target.Playing) Authored(() => p.DefaultBool = value);
                    else if (p.Type == AnimatorParameterType.Trigger) { if (value) live!.SetTrigger(target.Name); else live!.ResetTrigger(target.Name); }
                    else live!.SetBool(target.Name, value);
                }
                bool current = live?.GetBool(target.Name) ?? p.DefaultBool;
                var toggle = p.Type == AnimatorParameterType.Trigger ? Origami.Radio(paper, "value_trigger", current, Set) : Origami.Toggle(paper, "value_bool", current, Set);
                if (p.Type == AnimatorParameterType.Trigger)
                    toggle.Size(16).CustomVisual(context =>
                    {
                        var icon = EditorRadioIcons.Get(context.Value, context.IsPressed, paper.DpiScale);
                        paper.Box("trigger_radio_art").Size(16, 16).IsNotInteractable()
                            .Icon(paper, icon, context.Interactive ? Color.White : Color.FromArgb(110, 110, 110), size: 16);
                    });
                toggle.StopPropagationOnClick().Show(); break;
        }
    }

    private void OpenParameterMenu(Paper paper, bool add, float listHeight)
    {
        if (_controller == null) return;
        if (_parameterMenu != null) ContextMenu.CloseOwned(_parameterMenu);
        var token = new object(); _parameterMenu = token; var valid = NavigationGuard(); long session = _parameterSession;
        ContextMenu.ShowOwned(paper, token, (float)paper.PointerPos.X, (float)paper.PointerPos.Y, menu =>
        {
            for (int i = add ? 1 : 0; i < 5; i++)
            {
                var filter = (AnimatorParameterFilter)i;
                menu.Item(filter.ToString(), () =>
                {
                    if (!valid() || session != _parameterSession || !ReferenceEquals(_parameterMenu, token) || !ContextMenu.IsDispatchingFor(token)) return;
                    if (!add) { _parameterSearch = ""; _parameterFilter = filter; _parameterRename = null; BumpVisual(); }
                    else if (!Application.IsPlaying)
                    {
                        Undo.Snapshot(_controller); var p = new AnimatorController.Parameter { Name = AnimatorParameterEditing.UniqueName(_controller, null, "New " + filter), Type = Enum.Parse<AnimatorParameterType>(filter.ToString()) };
                        _controller.Parameters.Add(p); _parameterSearch = ""; _parameterFilter = AnimatorParameterFilter.Name;
                        _selectedParamIndex = _controller.Parameters.Count - 1; BumpContent();
                        BeginParameterRename(new(this, paper, _selectedParamIndex), listHeight);
                    }
                }, on: !add && _parameterFilter == filter, enabled: !add || !Application.IsPlaying);
            }
        });
    }

    private void OpenParameterRowMenu(Paper paper, ParameterTarget target, float listHeight)
    {
        if (_parameterMenu != null) ContextMenu.CloseOwned(_parameterMenu);
        var token = new object(); _parameterMenu = token;
        ContextMenu.ShowOwned(paper, token, (float)paper.PointerPos.X, (float)paper.PointerPos.Y, menu =>
        {
            bool Valid() => target.CanAuthor && ReferenceEquals(_parameterMenu, token) && ContextMenu.IsDispatchingFor(token);
            menu.Item("Rename", () => { if (Valid()) BeginParameterRename(target, listHeight); }, enabled: target.CanAuthor);
            menu.Item("Delete", () => { if (Valid()) ConfirmDeleteParameter(target); }, enabled: target.CanAuthor);
        });
    }

    private void BeginParameterRename(ParameterTarget target, float listHeight)
    {
        if (!target.CanAuthor) return;
        _parameterRename = target; _parameterRenameNeedsFocus = true; _parameterRenameFocus = 0;
        var entries = _parameterQuery.Prepare(target.Controller, _parameterSearch, _parameterFilter);
        for (int i = 0; i < entries.Count; i++)
            if (ReferenceEquals(entries[i].Parameter, target.Parameter))
            { Origami.ScrollTo(ParameterScrollId, new Float2(0, Math.Max(0, (i + 1) * 24 + 5 - listHeight))); break; }
    }

    private void CommitParameterRename(ParameterTarget target, string value)
    {
        if (!ReferenceEquals(_parameterRename, target) || !target.CanAuthor || Modal.IsOpen) return;
        string requested = value.Trim();
        if (requested.Length > 0)
        {
            string name = AnimatorParameterEditing.UniqueName(target.Controller, target.Parameter, requested);
            if (target.Name != name)
            {
                var references = AnimatorParameterEditing.References(target.Controller, target.Name);
                var owners = new HashSet<EngineObject> { target.Controller }; Undo.Snapshot(target.Controller);
                for (int i = 0; i < references.Count; i++)
                {
                    var reference = references[i];
                    if (owners.Add(reference.Owner))
                    {
                        Undo.Snapshot(reference.Owner);
                        if (reference.Owner.AssetID != Guid.Empty) _parameterReferencedAssets.GetOrCreateValue(target.Controller).Add(reference.Owner);
                    }
                    reference.Set(name);
                }
                target.Parameter.Name = name; _graphDirty = true; BumpContent();
            }
        }
        if (_parameterPaper?.IsKeyPressed(PaperKey.Enter) == true) _parameterFocusPending = target.Index;
        _parameterRename = null; _parameterRenameFocus = 0;
    }

    private void ConfirmDeleteParameter(ParameterTarget target)
    {
        if (!target.CanAuthor || _parameterPaper == null) return;
        var refs = AnimatorParameterEditing.References(target.Controller, target.Name);
        if (refs.Count == 0)
        {
            DeleteParameter(target);
            return;
        }
        string message = "Delete parameter '" + target.Name + "'?";
        message += "\nReferenced by:";
        for (int i = 0; i < refs.Count; i++) message += "\n- " + refs[i].Label;
        DialogModal? modal = null;
        modal = new DialogModal { Title = "Delete Parameter", Width = 380, CloseOnEscape = true,
            DrawContent = p => Origami.Label(p, "parameter_delete_message", message).Show() };
        modal.Button("Yes", () =>
        {
            if (!ReferenceEquals(_parameterConfirm, modal) || !target.CanAuthor || !Modal.IsTopmost(modal, _parameterPaper)) return;
            _parameterConfirm = null; _parameterConfirmTarget = null; Modal.Remove(modal);
            DeleteParameter(target);
        }, OrigamiVariant.Primary);
        modal.Button("No", () => { if (ReferenceEquals(_parameterConfirm, modal) && Modal.IsTopmost(modal, _parameterPaper)) { _parameterConfirm = null; _parameterConfirmTarget = null; Modal.Remove(modal); _parameterFocusPending = target.Index; } });
        modal.OnDismissed = _ => { if (ReferenceEquals(_parameterConfirm, modal)) { _parameterConfirm = null; _parameterConfirmTarget = null; _parameterFocusPending = target.Index; } };
        _parameterConfirm = modal; _parameterConfirmTarget = target; Modal.Push(modal, _parameterPaper);
    }

    private void DeleteParameter(ParameterTarget target)
    {
        if (!target.CanAuthor || _parameterPaper is not { } paper) return;
        Undo.Snapshot(target.Controller);
        target.Controller.Parameters.RemoveAt(target.Index);
        _selectedParamIndex = -1;
        _parameterFocusPending = target.Index;
        if (_parameterRootId != 0) paper.SetFocus(paper.FindElementByID(_parameterRootId));
        BumpContent();
    }

    // The weak controller key gives the edited external owners the same lifetime as
    // their controller. Retain the set after Save so a later Undo + Save also persists.
    private bool SaveParameterReferencedAssets(AnimatorController controller)
    {
        if (!_parameterReferencedAssets.TryGetValue(controller, out var assets)) return true;
        foreach (var asset in assets)
        {
            if (asset.IsDisposed) continue;
            var entry = EditorAssetBackend.Instance?.GetEntry(asset.AssetID);
            if (entry != null && Projects.Project.Current != null)
            { if (!AnimationAssetEditorUtil.Save(asset, entry)) return false; continue; }
            string? path = asset.AssetPath;
            if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path) || !File.Exists(path))
            { Runtime.Debug.LogError("[Animator] Cannot save referenced asset: " + path); return false; }
            Guid id = asset.AssetID;
            try
            {
                asset.AssetID = Guid.Empty;
                var echo = XEngine.Echo.Serializer.Serialize(typeof(object), asset);
                File.WriteAllText(path, echo.WriteToString());
            }
            finally { asset.AssetID = id; }
        }
        return true;
    }
}
