using System;
using System.Collections.Generic;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.Events;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimationClipWindow
{
    private string _addSearch = "";
    private readonly List<AnimationPropertyCatalog.Entry> _addCatalog = new();
    private readonly List<AnimationPropertyCatalog.Entry> _addAllCatalog = new();
    private readonly AnimationPropertyTree _addTree = new();
    private Paper? _addPropertyPaper;
    private int _addPropertyTrigger;
    private Rect _addPropertyAnchor;
    private CustomDrawModal? _addPropertyModal;
    private object? _addPropertyContextToken;
    private readonly string _addPropertyPopupId = "animation_properties_" + Guid.NewGuid().ToString("N");
    private TreeBuilder? _addTreeBuilder;
    private OrigamiTheme? _addTreeTheme;
    private Action<Paper, TreeNode, bool, bool>? _drawAddTreeRow;
    private Action<TreeNodeEvent, bool, bool>? _selectAddTreeRow;
    private Action<TreeNodeEvent>? _rightClickAddTreeRow;
    private Func<TreeNode, bool>? _isAddTreeRowSelected;
    private readonly AnimationPropertySelection _addSelection = new();
    private int _addCatalogStamp = -1;
    private long _addSceneStamp = -1;
    private string? _addCatalogSearch;
    private string? _addCatalogRootName;
    private bool _addSearchFocusPending;
    private ElementHandle _addTreeFocus;
    private ElementHandle _addSearchFocus;
    private Action<KeyEvent>? _addPropertyTab;
    internal int AddPropertyRowsBuilt { get; private set; }
    internal int AddPropertyCatalogRefreshes { get; private set; }
    internal AnimationPropertyTree PropertyTree => _addTree;
    internal string? SelectedAddPropertyId => _addSelection.Cursor;
    internal IReadOnlyList<string> SelectedAddPropertyIds => _addSelection.Ordered;

    public bool AddPropertyPopupOpen
    {
        get { ReconcileAddPropertyPopup(); return _showAddProperty; }
        set { if (value) _showAddProperty = true; else CloseAddPropertyPopup(); }
    }
    public string AddPropertySearch { get => _addSearch; set => _addSearch = value ?? ""; }
    public IReadOnlyList<AnimationPropertyCatalog.Entry> AddPropertyEntries => _addCatalog;
    private bool CanAddProperty => _model.Clip is { IsDisposed: false } && _model.Root is { IsDisposed: false }
        && !_model.ClipIsReadOnly && !AnimationWindowBinding.IsReadOnlyClip(_model.Clip) && !XEngine.Runtime.Application.IsPlaying;

    public bool TryAddCatalogEntry(int index, float time)
    {
        if (!CanAddProperty || index < 0 || index >= _addCatalog.Count || !float.IsFinite(time)) return false;
        var entry = _addCatalog[index]; var clip = _model.Clip!;
        var before = CapturePropertyBinding(clip, entry);
        if (!_model.AddBoundProperty(entry, time)) return false;
        RegisterPropertyChange(clip, entry, before, CapturePropertyBinding(clip, entry));
        _addCatalogStamp = -1;
        return true;
    }

    private void ObserveAddPropertyTrigger(Paper paper, ElementBuilder trigger)
    {
        if (_addPropertyPaper != null && (!ReferenceEquals(_addPropertyPaper, paper) || _addPropertyTrigger != trigger._handle.Data.ID)) CloseAddPropertyPopup(release: true);
        _addPropertyPaper = paper; _addPropertyTrigger = trigger._handle.Data.ID;
        trigger.OnPostLayout((_, rect) => _addPropertyAnchor = rect);
    }

    private bool HasAddPropertyOwner(Paper paper) => ReferenceEquals(_addPropertyPaper, paper) && CanAddProperty
        && paper.FindElementByID(_addPropertyTrigger).IsValid && _addPropertyAnchor.Size.X > 0
        && _addPropertyAnchor.Max.X > 0 && _addPropertyAnchor.Max.Y > 0
        && _addPropertyAnchor.Min.X < paper.Width && _addPropertyAnchor.Min.Y < paper.Height;

    private void ToggleAddPropertyPopup()
    {
        ReconcileAddPropertyPopup();
        if (_showAddProperty) { CloseAddPropertyPopup(); return; }
        _showAddProperty = true; OpenAddPropertyPopup();
    }

    private void ReconcileAddPropertyPopup()
    {
        if (_addPropertyModal != null && !Modal.Contains(_addPropertyModal)) CloseAddPropertyPopup();
    }

    private void OpenAddPropertyPopup()
    {
        if (_addPropertyModal != null || _addPropertyPaper is not { } paper || !HasAddPropertyOwner(paper)) return;
        _addSearch = ""; _addCatalogStamp = -1; _addCatalogSearch = null; _addTree.Reset(); _addSelection.Clear(); _addSearchFocusPending = true;
        var modal = new CustomDrawModal(DrawAddPropertyPopup)
        { BackdropAlpha = 0, BackdropFocusable = false, CloseOnBackdrop = false, CloseOnEscape = false };
        _addPropertyModal = modal;
        _addPropertyTab = e => TransferAddPropertyFocus(paper, modal, e);
        modal.OnDismissed = reason => { if (ReferenceEquals(_addPropertyModal, modal)) CloseAddPropertyPopup(reason == ModalDismissReason.OwnerReleased); };
        Modal.Push(modal, paper);
    }

    private void CloseAddPropertyPopup(bool release = false)
    {
        _showAddProperty = false;
        _addTreeFocus = default;
        _addSearchFocus = default; _addPropertyTab = null;
        _addSearchFocusPending = false;
        var modal = _addPropertyModal; _addPropertyModal = null;
        var contextToken = _addPropertyContextToken; _addPropertyContextToken = null;
        if (contextToken != null) ContextMenu.CloseOwned(contextToken);
        if (modal != null) Modal.Remove(modal);
        _addTreeBuilder?.Dispose(); _addTreeBuilder = null; _addTreeTheme = null;
        if (release)
        {
            _addPropertyPaper = null; _addPropertyTrigger = 0; _addPropertyAnchor = default;
            _addCatalog.Clear(); _addAllCatalog.Clear(); _addTree.Reset(); _addCatalogStamp = -1;
        }
    }

    private void DrawAddPropertyPopup(Paper paper, int layer, int stackIndex)
    {
        if (_addPropertyModal is not { } modal || !HasAddPropertyOwner(paper)) { CloseAddPropertyPopup(); return; }
        // Keep the full-Paper fallback out of the popup even while covered. A higher modal
        // can still process its own focused controls' key events after this draw.
        paper.SkipKeyboardNavigation = true;
        if (Modal.IsTopmost(modal, paper))
        {
            paper.CaptureKeyboard();
            if (paper.IsKeyPressed(PaperKey.Escape)) { CloseAddPropertyPopup(); return; }
        }
        bool contentChanged = _addCatalogStamp != _model.ContentStamp || _addSceneStamp != EditorSceneManager.ChangeVersion;
        if (contentChanged)
        {
            AnimationPropertyCatalog.Collect(_model.Root, _model.Clip, null, _addAllCatalog);
            _addCatalogStamp = _model.ContentStamp; _addSceneStamp = EditorSceneManager.ChangeVersion;
            AddPropertyCatalogRefreshes++;
        }
        if (contentChanged || _addCatalogSearch != _addSearch || _addCatalogRootName != _model.Root!.Name)
        {
            bool searchChanged = _addCatalogSearch != _addSearch;
            _addTree.Rebuild(_model.Root!.Name, _addAllCatalog, _addSearch, _addCatalog);
            _addCatalogSearch = _addSearch; _addCatalogRootName = _model.Root.Name;
            if (searchChanged) Origami.ScrollTo(_addPropertyPopupId + "_tree_scroll", Float2.Zero);
        }
        paper.Box(_addPropertyPopupId + "_outside").PositionType(PositionType.SelfDirected).Position(0, 0)
            .Size(UnitValue.Stretch(), UnitValue.Stretch()).Layer(layer).IsNotFocusable().StopEventPropagation()
            .OnPress(0, (_, e) => { if (e.Button == PaperMouseBtn.Left && ReferenceEquals(_addPropertyModal, modal) && Modal.IsTopmost(modal, paper)) CloseAddPropertyPopup(); });
        var rect = SceneDebugModePopup.Place(_addPropertyAnchor, paper.Width, paper.Height, 250, 320);
        using (paper.Column(_addPropertyPopupId).PositionType(PositionType.SelfDirected).Position(rect.Min.X, rect.Min.Y)
            .Size(rect.Size.X, rect.Size.Y).Layer(layer + 1).BackgroundColor(AnimationEditorChrome.TimeAreaHeader)
            .BorderWidth(1).BorderColor(Color.FromArgb(99, 99, 99)).Padding(3).Clip().StopEventPropagation().Enter())
        {
            int searchStart = paper.ElementCount;
            Origami.SearchField(paper, "animclip_addsearch", _addSearch, v => _addSearch = v ?? "", "Search properties")
                .Width((float)rect.Size.X - 8).Height(22).ReadOnly(!Modal.IsTopmost(modal, paper)).FocusOnShow(_addSearchFocusPending).Show();
            _addSearchFocus = default;
            // Restrict discovery to the just-built field subtree; its hooked input's parent is
            // the actual focus target. Do not infer ownership from whole-Paper layout positions.
            for (int i = searchStart; i < paper.ElementCount; i++)
                if (paper.GetElementData(i).IsAHookedParent) { _addSearchFocus = new ElementHandle(paper, i); break; }
            _addSearchFocusPending = false;
            using (paper.Column(_addPropertyPopupId + "_focus").Width((float)rect.Size.X - 8)
                .Height(Math.Max(1, (float)rect.Size.Y - 30)).TabIndex(0).Enter())
            {
                _addTreeFocus = paper.CurrentParent;
                DrawAddPropertyTree(paper, (float)rect.Size.X - 8, Math.Max(1, (float)rect.Size.Y - 30));
            }
            if (_addSearchFocus.IsValid) _addSearchFocus.Data.OnKeyPressed += _addPropertyTab;
            if (_addTreeFocus.IsValid) _addTreeFocus.Data.OnKeyPressed += _addPropertyTab;
        }
    }

    private void TransferAddPropertyFocus(Paper paper, CustomDrawModal modal, KeyEvent e)
    {
        if (e.Key != PaperKey.Tab || !ReferenceEquals(_addPropertyModal, modal)
            || !e.Source.IsValid || !ReferenceEquals(e.Source.Owner, paper) || !HasAddPropertyOwner(paper) || !Modal.IsTopmost(modal, paper)
            || !_addSearchFocus.IsValid || !_addTreeFocus.IsValid || paper.FocusedElementId != e.Source.Data.ID) return;
        bool fromSearch = e.Source.Data.ID == _addSearchFocus.Data.ID;
        if (!fromSearch && e.Source.Data.ID != _addTreeFocus.Data.ID) return;
        // With two destinations forward and reverse Tab share the same target. Dispatch from
        // the source row before its hooked input, so the same Tab cannot edit either input.
        paper.SetFocus(fromSearch ? _addTreeFocus : _addSearchFocus);
        paper.RequestFollowUpFrame();
    }

    private void DrawAddPropertyTree(Paper paper, float width, float height)
    {
        if (_addTreeBuilder == null || !ReferenceEquals(_addTreeTheme, Origami.Current))
        {
            _addTreeBuilder?.Dispose(); _addTreeTheme = Origami.Current;
            _addTreeBuilder = Origami.Tree(paper, _addPropertyPopupId + "_tree", width, height);
        }
        _drawAddTreeRow ??= DrawAddPropertyTreeRow;
        _selectAddTreeRow ??= (e, ctrl, shift) =>
        {
            if (_addPropertyPaper is not { } owner || _addPropertyModal is not { } modal || !Modal.IsTopmost(modal, owner)) return;
            _addSelection.Select(_addTree, e.Node.Id, ctrl, shift); owner.SetFocus(_addTreeFocus);
        };
        _rightClickAddTreeRow ??= OpenAddPropertyContext;
        _isAddTreeRowSelected ??= node => _addSelection.Ids.Contains(node.Id);
        AddPropertyRowsBuilt = 0;
        if (paper.IsParentFocusWithin && _addPropertyModal is { } active && Modal.IsTopmost(active, paper))
        {
            PaperKey? key = paper.IsKeyPressedOrRepeating(PaperKey.Down) ? PaperKey.Down
                : paper.IsKeyPressedOrRepeating(PaperKey.Up) ? PaperKey.Up
                : paper.IsKeyPressed(PaperKey.Home) ? PaperKey.Home
                : paper.IsKeyPressed(PaperKey.End) ? PaperKey.End
                : paper.IsKeyPressedOrRepeating(PaperKey.PageUp) ? PaperKey.PageUp
                : paper.IsKeyPressedOrRepeating(PaperKey.PageDown) ? PaperKey.PageDown
                : paper.IsKeyPressedOrRepeating(PaperKey.Left) ? PaperKey.Left
                : paper.IsKeyPressedOrRepeating(PaperKey.Right) ? PaperKey.Right : null;
            if (key.HasValue)
            {
                bool folding = key.Value is PaperKey.Left or PaperKey.Right;
                if (folding && _addSelection.Ordered.Count > 1)
                { _addSelection.Fold(_addTree, key.Value == PaperKey.Right); }
                string? target = folding ? (_addSelection.Ordered.Count == 1 ? _addSelection.Ordered[0] : null) : _addSelection.Cursor;
                int oldRank = target == null ? -1 : _addTree.Index!.GetVisibleRank(target);
                int rank = folding && (target == null || oldRank < 0) ? -1
                    : _addTree.Navigate(target, key.Value, Math.Max(1, (int)(height / 20)));
                bool navigate = !folding || (rank != oldRank && rank >= 0);
                if (folding && navigate)
                {
                    int cursorRank = _addSelection.Cursor == null ? -1 : _addTree.Index!.GetVisibleRank(_addSelection.Cursor);
                    rank = Math.Clamp(cursorRank + rank - oldRank, 0, _addTree.Index!.Count - 1);
                }
                if (rank >= 0)
                {
                    if (navigate)
                        _addSelection.Select(_addTree, _addTree.Nodes[_addTree.Index!.GetNodeIndex(rank)].Id, false,
                            paper.IsKeyDown(PaperKey.LeftShift) || paper.IsKeyDown(PaperKey.RightShift)
                            || paper.IsKeyDown(PaperKey.LeftControl) || paper.IsKeyDown(PaperKey.RightControl),
                            key.Value is PaperKey.Up or PaperKey.Down);
                    _addTreeBuilder.RevealVisibleRow(rank);
                    paper.SetFocus(_addTreeFocus);
                }
            }
        }
        _addTreeBuilder.Size(width, height).Nodes(_addTree.Nodes).RowIndex(_addTree.Index)
            .RowHeight(20).BaseIndent(0).IndentSize(12).ArrowWidth(16).Padding(0).TopPadding(0)
            .ThemeFoldoutIcons(keyboard: false).ExpandStateStore(_addTree.Expansion).MultiSelect().OnSelectModified(_selectAddTreeRow).OnRightClick(_rightClickAddTreeRow)
            .IsSelected(_isAddTreeRowSelected).SelectionFocused(paper.IsParentFocusWithin).CustomRowContent(_drawAddTreeRow)
            .EmptyMessage(_addSearch.Length == 0 ? "All animatable properties have been added" : $"No results found for \"{_addSearch}\"").Show();
    }

    private void OpenAddPropertyContext(TreeNodeEvent e)
    {
        if (_addPropertyPaper is not { } paper || _addPropertyModal is not { } modal || !Modal.IsTopmost(modal, paper)) return;
        bool ctrl = paper.IsKeyDown(PaperKey.LeftControl) || paper.IsKeyDown(PaperKey.RightControl);
        bool shift = paper.IsKeyDown(PaperKey.LeftShift) || paper.IsKeyDown(PaperKey.RightShift);
        // Native right MouseDown keeps a selected target, replaces an unselected plain target,
        // or extends with Ctrl/Shift; the following context event unions its target once more.
        if (shift || (!ctrl && !_addSelection.Ids.Contains(e.Node.Id)))
            _addSelection.Select(_addTree, e.Node.Id, false, shift);
        _addSelection.Union(e.Node.Id); paper.SetFocus(_addTreeFocus);
        var clip = _model.Clip; var root = _model.Root;
        var entries = new List<AnimationPropertyCatalog.Entry>();
        AnimationPropertyTree.CollectSelectedBindings(_addAllCatalog, _addSelection.Ids, entries);
        var contextToken = new object(); _addPropertyContextToken = contextToken;
        ContextMenu.ShowOwned(paper, contextToken, (float)paper.PointerPos.X, (float)paper.PointerPos.Y,
            menu => menu.Item("Add Properties", () =>
            {
                // Desktop menus close before action dispatch. Validate the captured parent session,
                // including when the same clip/root has been closed and reopened in the meantime.
                if (!ContextMenu.IsDispatchingFor(contextToken) || !ReferenceEquals(_addPropertyContextToken, contextToken)
                    || !ReferenceEquals(_addPropertyModal, modal) || !ReferenceEquals(_model.Clip, clip)
                    || !ReferenceEquals(_model.Root, root) || !HasAddPropertyOwner(paper)
                    || !Modal.IsTopmost(modal, paper)) return;
                TryAddPropertyBatch(entries, (float)_playbackTime);
            }, entries.Count > 0));
    }

    private void DrawAddPropertyTreeRow(Paper paper, TreeNode node, bool selected, bool expanded)
    {
        AddPropertyRowsBuilt++;
        paper.Box("name").Size(UnitValue.Stretch(), 20).Text(node.Label, EditorTheme.DefaultFont!).FontSize(12)
            .TextColor(AnimationEditorChrome.Text).Alignment(TextAlignment.MiddleLeft).TextTruncate().IsNotInteractable();
        if (node.UserData is int index)
        {
            paper.Box("add").Size(17, 20).Hovered.BackgroundColor(AnimationEditorChrome.Selection).End()
                .Tooltip("Add Property (Shift: keep open)")
                .Icon(paper, AnimationIcons.Create, AnimationIcons.ChromeInk(255), size: 16)
                .OnClick(0, (_, _) =>
                {
                    if (_addPropertyModal is not { } active || !Modal.IsTopmost(active, paper) || !TryAddCatalogEntry(index, (float)_playbackTime)) return;
                    if (!paper.IsKeyDown(PaperKey.LeftShift) && !paper.IsKeyDown(PaperKey.RightShift)) CloseAddPropertyPopup();
                });
        }
    }
}
