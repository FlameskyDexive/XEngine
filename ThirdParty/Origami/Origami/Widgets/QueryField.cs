using System;
using System.Collections.Generic;
using System.Drawing;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using Float2 = XEngine.Vector.Float2;

namespace XEngine.OrigamiUI;

/// <summary>Ordered query blocks with host-owned syntax, identity and mutation validation.</summary>
public sealed class QueryField : IDisposable
{
    public readonly record struct Block(long Id, string Label, string Value, string Kind, Color Color,
        bool Enabled = true, bool Inline = false, IOrigamiIcon? Icon = null);
    public readonly record struct Candidate(string Path, string Label, string Value, string Kind, Color Color,
        IOrigamiIcon? Icon = null);
    public enum Operation { Edit, Remove, Enable, Duplicate, Insert, Tail, CommitTail, Clear }
    public readonly record struct Change(Operation Operation, long Id = 0, string Value = "", string Kind = "", bool Enabled = true);
    private readonly record struct Choice(string Label, string Path, int Candidate);

    private static long s_next;
    private readonly string _id = "query_" + ++s_next;
    private readonly List<int> _focusIds = new();
    private readonly List<int> _popupFocusIds = new();
    private static float FontSize => Origami.Current.Metrics.FontSize;
    private readonly List<Choice> _choices = new();
    private Paper? _paper;
    private IReadOnlyList<Block> _blocks = Array.Empty<Block>();
    private IReadOnlyList<Candidate> _candidates = Array.Empty<Candidate>(), _types = Array.Empty<Candidate>();
    private Func<int, Change, bool>? _apply;
    private Func<bool>? _valid;
    private int _revision, _context, _tailId, _selectionId;
    private long _selected, _editing, _popupBlock;
    private string _tail = "", _path = "", _search = "", _choiceStamp = "";
    private int _activeChoice;
    private bool _revealChoice;
    private bool _focusTail, _focusEdit, _focusSearch, _focusSelected;
    private bool _forceTail;
    private CustomDrawModal? _modal;
    private object? _menuToken;
    private long _session;
    private int _generation;
    private float _retiredAt = float.NegativeInfinity;
    private int _popupRevision;
    private int _popupFocusId, _popupPreviousFocus;
    private float _anchorX, _anchorY, _anchorWidth, _anchorBottom;
    private XEngine.Vector.Rect _addAnchor;
    private XEngine.Vector.Rect _fieldRect;
    private readonly Dictionary<long, XEngine.Vector.Rect> _blockAnchors = new();
    public bool PopupOpen => _modal != null && Modal.Contains(_modal);
    public long SelectedBlock => _selected;
    public int TailFocusId => _tailId;
    public int AddFocusId { get; private set; }
    public IOrigamiIcon? AddIcon { get; set; }
    public IOrigamiIcon? DropdownIcon { get; set; }

    /// <summary>Call before the host's shortcuts, including on frames before rebuilding Paper.</summary>
    public bool OwnsKeyboard(Paper paper)
    {
        if (!ReferenceEquals(_paper, paper)) return false;
        if (paper.Time <= _retiredAt) return true;
        if (PopupOpen || (_menuToken != null && ContextMenu.IsOpenFor(_menuToken))) return true;
        for (int i = 0; i < _focusIds.Count; i++) if (paper.FocusedElementId == _focusIds[i]) return true;
        return false;
    }

    public void Reset()
    {
        bool owned = _paper != null && OwnsKeyboard(_paper);
        ClosePopup();
        if (_menuToken != null) ContextMenu.CloseOwned(_menuToken);
        if (owned && _paper != null) { _paper.ClearFocus(); _retiredAt = _paper.Time; }
        _menuToken = null; _selected = _editing = 0; _focusIds.Clear(); _context = int.MinValue;
        _session++; _generation++;
        _blockAnchors.Clear();
        _apply = null; _valid = null;
    }

    public void Dispose() { Reset(); _paper = null; _apply = null; _valid = null; }

    public void Draw(Paper paper, float width, int context, int revision, IReadOnlyList<Block> blocks,
        string tail, IReadOnlyList<Candidate> candidates, IReadOnlyList<Candidate> types,
        Func<int, Change, bool> apply, Func<bool> valid)
    {
        if (!ReferenceEquals(_paper, paper) || _context != context) Reset();
        if (_revision != revision) ClosePopup();
        _paper = paper; _context = context; _revision = revision; _blocks = blocks; _tail = tail;
        _candidates = candidates; _types = types; _apply = apply; _valid = valid;
        if (Find(_selected) < 0) _selected = 0;
        if (Find(_editing) < 0) _editing = 0;
        HandleMiddleRelease();
        HandleKeyboard();
        int drawContext = _context, drawRevision = _revision; long drawSession = _session;
        bool DrawLive() => drawContext == _context && drawRevision == _revision && drawSession == _session && _valid?.Invoke() == true;
        _focusIds.Clear();
        _blockAnchors.Clear();
        var theme = Origami.Current;
        using var root = paper.Row(_id + "_" + _generation).Size(width, 18).Margin(0, 0, 1, 1).BackgroundColor(theme.Field)
            .Rounded(2).OnPostLayout((_, rect) => _fieldRect = rect).Enter();
        float room = Math.Max(1, width - 16);
        float extent = 84;
        for (int i = 0; i < blocks.Count; i++) extent += BlockWidth(blocks[i]) + 4;
        if (_focusTail) Origami.ScrollTo(_id + "_scroll", new Float2(Math.Max(0, extent - room), 0));
        else if (_focusSelected)
        {
            float left = 0; for (int i = 0; i < blocks.Count && blocks[i].Id != _selected; i++) left += BlockWidth(blocks[i]) + 4;
            Origami.ScrollTo(_id + "_scroll", new Float2(left, 0));
        }
        Origami.ScrollView(paper, _id + "_scroll", room, 18).Vertical(false).Horizontal()
            .ScrollbarSize(2).SmoothScroll(false).ContentWidth(Math.Max(room, extent)).ContentHeight(18)
            .Body(() =>
            {
                using var row = paper.Row("content").Size(Math.Max(room, extent), 18).Enter();
                for (int i = 0; i < blocks.Count; i++) DrawBlock(blocks[i]);
                var add = paper.Box("add").Size(16, 18).FontSize(12)
                    .TextColor(theme.Ink.C600).Alignment(TextAlignment.MiddleCenter).Tooltip("Add search filter")
                    .OnPostLayout((_, rect) => { _addAnchor = rect; })
                    .OnClick(_ => { if (DrawLive()) OpenPopup(0); });
                if (AddIcon != null) add.Icon(paper, AddIcon, Color.White, size: 8); else add.Text("+", theme.Font!);
                using (add.Enter()) { RememberFocus(paper.CurrentParent); AddFocusId = paper.CurrentParent.Data.ID; }
                DrawInput("tail", _tail, Math.Max(68, room - (extent - 68)), theme.Ink.C700, theme.Field,
                    value => Request(new(Operation.Tail, Value: value)), _focusTail, out _tailId,
                    blocks.Count == 0 ? "Search" : "", _forceTail ? _tail : null);
                _focusTail = _forceTail = false;
            });
        var clear = paper.Box("clear").Size(16, 18).Text("×", theme.Font!).FontSize(12)
            .TextColor(theme.Ink.C600).Alignment(TextAlignment.MiddleCenter).Tooltip("Clear search")
            .OnClick(_ => { if (DrawLive() && Request(new(Operation.Clear))) { _selected = _editing = 0; _focusTail = true; } });
        using (clear.Enter()) RememberFocus(paper.CurrentParent);
    }

    private int Find(long id)
    { for (int i = 0; i < _blocks.Count; i++) if (_blocks[i].Id == id) return i; return -1; }

    private float BlockWidth(Block block)
    {
        var theme = Origami.Current;
        string text = _editing == block.Id || block.Inline ? block.Value : block.Label;
        return Math.Clamp((float)_paper!.MeasureText(text, FontSize, theme.Font!).X + (block.Icon != null ? 16 : 0) + 24, 35, 260);
    }

    private bool Request(Change change)
    {
        if (_valid?.Invoke() != true || _apply?.Invoke(_revision, change) != true) return false;
        _revision++;
        // A focused Paper input retains its draft until an explicit value is pushed.
        // Committing the tail consumes that draft; subsequent typing starts empty.
        if (change.Operation is Operation.CommitTail or Operation.Clear) { _tail = ""; _forceTail = true; }
        if (PopupOpen) _popupRevision = _revision;
        return true;
    }

    private void RememberFocus(ElementHandle handle)
    { _focusIds.Add(handle.Data.ID); }

    private void DrawInput(string name, string value, float width, Color ink, Color background,
        Action<string> changed, bool focus, out int focusId, string placeholder = "", string? forceValue = null)
    {
        var paper = _paper!;
        var settings = ElementBuilder.TextInputSettings.Default;
        settings.Font = Origami.Current.Font!; settings.TextColor = ink;
        settings.Placeholder = placeholder; settings.PlaceholderColor = Origami.Current.Ink.C300;
        settings.MaxLength = 4096;
        settings.IgnoreTab = true;
        settings.ForceValue = forceValue;
        int revision = _revision, context = _context; long session = _session;
        var field = paper.Box(name).Size(width, 15).Margin(0, 0, 1, 1).FontSize(FontSize).BackgroundColor(background)
            .TextField(value, settings, v =>
            {
                if (session == _session && context == _context && revision == _revision && _valid?.Invoke() == true)
                { changed(v); revision = _revision; }
            }, intID: (_id + name).GetHashCode());
        using var scope = field.Enter();
        var handle = paper.CurrentParent; RememberFocus(handle); focusId = handle.Data.ID;
        if (focus) paper.SetFocus(handle);
    }

    private void DrawBlock(Block block)
    {
        var paper = _paper!; var theme = Origami.Current;
        int revision = _revision, context = _context; long session = _session;
        bool Live() => revision == _revision && context == _context && session == _session && Find(block.Id) >= 0 && _valid?.Invoke() == true;
        Color color = block.Enabled ? block.Color : Color.FromArgb(95, block.Color);
        Color hover = Color.FromArgb(color.A, Math.Min(255, (int)(color.R * 1.3f)), Math.Min(255, (int)(color.G * 1.2f)), Math.Min(255, (int)(color.B * 1.3f)));
        var chip = paper.Row("b_" + block.Id).Size(BlockWidth(block), 16).Margin(2, 2, 1, 1)
            .Padding(6, 6, 0, 0).Rounded(8).BackgroundColor(_selected == block.Id ? hover : color)
            .Hovered.BackgroundColor(hover).End().StopEventPropagation()
            .OnPostLayout((_, rect) => _blockAnchors[block.Id] = rect)
            .OnClick(e =>
            {
                if (!Live() || e.Button != PaperMouseBtn.Left) return;
                if (paper.IsKeyDown(PaperKey.LeftAlt) || paper.IsKeyDown(PaperKey.RightAlt)) { Request(new(Operation.Enable, block.Id, Enabled: !block.Enabled)); return; }
                _selected = block.Id;
                if (block.Inline) { _editing = block.Id; _focusEdit = true; }
                else if (block.Kind == "name") OpenPopup(block.Id);
            })
            .OnRelease(e => { if (Live() && e.Button == PaperMouseBtn.Middle) Request(new(Operation.Remove, block.Id)); })
            .OnRightClick(_ =>
            {
                if (!Live()) return;
                var token = new object(); _menuToken = token;
                Action Guard(Change change) => () => { if (Live() && ReferenceEquals(_menuToken, token) && ContextMenu.IsDispatchingFor(token)) Request(change); };
                ContextMenu.ShowOwned(paper, token, (float)paper.PointerPos.X, (float)paper.PointerPos.Y, b =>
                { b.Item("Enable", Guard(new(Operation.Enable, block.Id, Enabled: !block.Enabled)), on: block.Enabled); b.Item("Delete", Guard(new(Operation.Remove, block.Id))); });
            });
        using var scope = chip.Enter();
        var handle = paper.CurrentParent; RememberFocus(handle);
        if (_selected == block.Id) { _selectionId = handle.Data.ID; if (_focusSelected) { paper.SetFocus(handle); _focusSelected = false; } }
        if (block.Icon != null) paper.Box("icon").Size(16, 16).IsNotInteractable().Icon(paper, block.Icon, Color.FromArgb(9, 9, 9), size: 12);
        if (block.Inline || _editing == block.Id)
        {
            if (block.Inline) paper.Box("prefix").Size(10, 16).Text("p", theme.Font!).FontSize(FontSize).TextColor(Color.FromArgb(9, 9, 9)).IsNotInteractable();
            DrawInput("edit", block.Value, Math.Max(1, BlockWidth(block) - 12 - (block.Inline ? 10 : 0) - (block.Icon != null ? 16 : 0)),
                Color.FromArgb(9, 9, 9), Color.Transparent, v => Request(new(Operation.Edit, block.Id, v)), _focusEdit && _editing == block.Id, out _);
            if (_editing == block.Id) _focusEdit = false;
        }
        else
        {
            paper.Box("label").Size(UnitValue.Stretch(), 16).IsNotInteractable().Text(block.Label, theme.Font!)
                .FontSize(FontSize).TextColor(Color.FromArgb(9, 9, 9)).Alignment(TextAlignment.MiddleLeft).TextTruncate();
            if (!block.Inline && block.Kind != "name")
            {
                var arrow = paper.Box("arrow").Size(10, 16).StopEventPropagation().OnClick(_ => { if (Live()) OpenPopup(block.Id); });
                if (DropdownIcon != null) arrow.Icon(paper, DropdownIcon, Color.FromArgb(9, 9, 9), size: 8);
                else arrow.Text("v", theme.Font!).FontSize(9).TextColor(Color.FromArgb(9, 9, 9));
            }
        }
    }

    private void HandleKeyboard()
    {
        var paper = _paper!;
        if (!OwnsKeyboard(paper) || PopupOpen || (_menuToken != null && ContextMenu.IsOpenFor(_menuToken))) return;
        paper.SkipKeyboardNavigation = true;
        bool tail = paper.FocusedElementId == _tailId;
        bool ctrl = paper.IsKeyDown(PaperKey.LeftControl) || paper.IsKeyDown(PaperKey.RightControl)
            || paper.IsKeyDown(PaperKey.LeftSuper) || paper.IsKeyDown(PaperKey.RightSuper);
        bool editor = !tail && paper.FocusedElementId != _selectionId;
        if (editor)
        {
            if (paper.IsKeyPressed(PaperKey.Enter) || paper.IsKeyPressed(PaperKey.Escape)) { _editing = 0; _focusTail = true; }
            return;
        }
        if (ctrl && paper.IsKeyPressed(PaperKey.Space)) { Request(new(Operation.CommitTail)); _focusTail = true; return; }
        if (tail && _tail.Length > 0)
        {
            var handle = paper.FindElementByID(_tailId);
            var input = handle.IsValid ? paper.GetElementStorage(handle, "TextInputState", default(ElementBuilder.TextInputState)) : default;
            int caret = input.Value == null ? _tail.Length : Math.Clamp(input.CursorPosition, 0, _tail.Length);
            bool boundary = caret == 0 || caret == _tail.Length || char.IsWhiteSpace(_tail[caret - 1]) || char.IsWhiteSpace(_tail[caret]);
            if (paper.IsKeyPressed(PaperKey.Tab) && boundary && !input.HasSelection) { OpenPopup(0); return; }
            if (!paper.IsKeyPressed(PaperKey.Left) || caret != 0 || input.HasSelection || ctrl) return;
        }
        if (paper.IsKeyPressed(PaperKey.Tab))
        {
            int index = Find(_selected);
            if (index < 0) OpenPopup(0);
            else if (_blocks[index].Inline) { _editing = _selected; _focusEdit = true; }
            else OpenPopup(_selected);
            return;
        }
        if (_selected != 0 && !tail)
        {
            if (paper.IsKeyPressed(PaperKey.Delete) || paper.IsKeyPressed(PaperKey.Backspace)) { Request(new(Operation.Remove, _selected)); _selected = 0; _focusTail = true; return; }
            if (ctrl && paper.IsKeyPressed(PaperKey.D)) { Request(new(Operation.Duplicate, _selected)); return; }
        }
        int next = Find(_selected);
        if (paper.IsKeyPressed(PaperKey.Home)) next = 0;
        else if (paper.IsKeyPressed(PaperKey.Left)) next = tail ? _blocks.Count - 1 : next - 1;
        else if (paper.IsKeyPressed(PaperKey.Right)) next++;
        else return;
        if (next < 0 || next >= _blocks.Count) { _selected = 0; _focusTail = true; }
        else
        {
            _editing = 0; _selected = _blocks[next].Id;
            // Focus this block after it is rebuilt, using its stable identity.
            _focusSelected = true;
        }
    }

    private void HandleMiddleRelease()
    {
        var paper = _paper!;
        if (!paper.IsPointerReleased(PaperMouseBtn.Middle) || Modal.IsOpen || _valid?.Invoke() != true) return;
        var pointer = paper.PointerPos;
        if (pointer.X < _fieldRect.Min.X || pointer.X >= _fieldRect.Max.X - 16 || pointer.Y < _fieldRect.Min.Y || pointer.Y >= _fieldRect.Max.Y) return;
        for (int i = 0; i < _blocks.Count; i++)
            if (_blockAnchors.TryGetValue(_blocks[i].Id, out var rect) && pointer.X >= rect.Min.X && pointer.X < rect.Max.X && pointer.Y >= rect.Min.Y && pointer.Y < rect.Max.Y)
            { Request(new(Operation.Remove, _blocks[i].Id)); return; }
    }

    private void OpenPopup(long block)
    {
        var paper = _paper!;
        if (_valid?.Invoke() != true) return;
        ClosePopup(); _popupBlock = block; _popupRevision = _revision;
        _popupPreviousFocus = MenuFocusRestore.PreviousFocus(paper);
        _path = _search = _choiceStamp = ""; _activeChoice = 0; _focusSearch = true;
        var anchor = block != 0 && _blockAnchors.TryGetValue(block, out var rect) ? rect : _addAnchor;
        _anchorX = anchor.Min.X; _anchorY = anchor.Min.Y;
        _anchorWidth = anchor.Size.X; _anchorBottom = anchor.Max.Y;
        long session = ++_session; CustomDrawModal? modal = null;
        modal = new CustomDrawModal((p, layer, _) =>
        {
            if (session != _session || !ReferenceEquals(_modal, modal) || _popupRevision != _revision || _valid?.Invoke() != true) { ClosePopup(); return; }
            DrawPopup(p, layer);
        }) { CloseOnBackdrop = true, CloseOnEscape = true, BackdropAlpha = 0, Closed = () => { if (ReferenceEquals(_modal, modal)) ClosePopup(); } };
        _modal = modal; Modal.Push(modal, paper);
    }

    private void ClosePopup()
    {
        if (_modal == null) return;
        if (_paper != null)
        {
            _retiredAt = _paper.Time;
            int focused = _paper.FocusedElementId;
            if (focused == _popupFocusId || _popupFocusIds.Contains(focused))
                MenuFocusRestore.Queue(_paper, _popupPreviousFocus, focused);
        }
        Modal.Remove(_modal); _modal = null; _popupFocusId = 0; _popupFocusIds.Clear(); _session++;
    }

    private IReadOnlyList<Candidate> PopupCandidates => _popupBlock == 0 ? _candidates : _types;

    private void BuildChoices()
    {
        string stamp = _path + "\n" + _search;
        if (_choiceStamp == stamp) return;
        _choiceStamp = stamp; _choices.Clear();
        _revealChoice = true;
        var candidates = PopupCandidates;
        var categories = new HashSet<string>(StringComparer.Ordinal);
        var words = _search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < candidates.Count; i++)
        {
            var item = candidates[i]; string full = item.Path.Length == 0 ? item.Label : item.Path + "/" + item.Label;
            bool match = true;
            for (int w = 0; w < words.Length; w++) if (!full.Contains(words[w], StringComparison.OrdinalIgnoreCase)) { match = false; break; }
            if (!match) continue;
            if (_search.Length == 0)
            {
                string prefix = _path.Length == 0 ? "" : _path + "/";
                if (!full.StartsWith(prefix, StringComparison.Ordinal)) continue;
                string relative = full[prefix.Length..]; int slash = relative.IndexOf('/');
                if (slash >= 0)
                {
                    string category = relative[..slash];
                    if (categories.Add(category)) _choices.Add(new(category, prefix + category, -1));
                    continue;
                }
            }
            _choices.Add(new(item.Label, full, i));
        }
        _activeChoice = Math.Clamp(_activeChoice, 0, Math.Max(0, _choices.Count - 1));
    }

    private void Pick(int index, long session)
    {
        if ((uint)index >= (uint)_choices.Count || !PopupOpen || session != _session || _modal == null || !Modal.IsTopmost(_modal, _paper!) || _popupRevision != _revision || _valid?.Invoke() != true) return;
        var choice = _choices[index];
        if (choice.Candidate < 0) { _path = choice.Path; _choiceStamp = ""; _activeChoice = 0; return; }
        var item = PopupCandidates[choice.Candidate]; long block = _popupBlock;
        ClosePopup(); Request(new(block == 0 ? Operation.Insert : Operation.Edit, block, item.Value, item.Kind));
        _focusTail = true;
    }

    private void DrawPopup(Paper paper, int layer)
    {
        if (_modal == null || !Modal.IsTopmost(_modal, paper)) return;
        long session = _session;
        _popupFocusIds.Clear();
        paper.CaptureKeyboard(); paper.SkipKeyboardNavigation = true;
        int blockIndex = Find(_popupBlock);
        if (blockIndex >= 0 && _blocks[blockIndex].Kind == "name") { DrawWordPopup(paper, layer, _blocks[blockIndex]); return; }
        BuildChoices();
        var theme = Origami.Current;
        float width = Math.Min(Math.Max(250, _anchorWidth), Math.Max(1, paper.Width - 8));
        float height = Math.Min(350, Math.Max(1, paper.Height - 8));
        float x = Math.Clamp(_anchorX, 0, Math.Max(0, paper.Width - width));
        float y = _anchorBottom + height <= paper.Height ? _anchorBottom : Math.Max(0, _anchorY - height);
        using var popup = paper.Column(_id + "_popup").PositionType(PositionType.SelfDirected).Position(x, y)
            .Size(width, height).Layer(layer).BackgroundColor(theme.Popover).BorderColor(theme.BorderStrong)
            .BorderWidth(1).Padding(4).StopEventPropagation().Enter();
        _popupFocusIds.Add(paper.CurrentParent.Data.ID);
        Origami.SearchField(paper, "search", _search, v => { if (session != _session || _modal == null || !Modal.IsTopmost(_modal, paper)) return; _search = v; _choiceStamp = ""; _activeChoice = 0; }, "Search")
            .Toolbar(20, FontSize).IgnoreTab().FocusTarget(h => _popupFocusId = h.Data.ID).FocusOnShow(_focusSearch).Show(); _focusSearch = false;
        var parent = paper.Box("parent").Size(width - 8, 22).Text(_path.Length == 0 ? "Search filters" : "< " + _path, theme.Font!)
            .FontSize(FontSize).TextColor(theme.Ink.C600).OnClick(_ => { if (session == _session && _modal != null && Modal.IsTopmost(_modal, paper)) Parent(); });
        using (parent.Enter()) _popupFocusIds.Add(paper.CurrentParent.Data.ID);
        var list = Origami.ScrollView(paper, _id + "_choices", width - 8, Math.Max(1, height - 50)).ContentHeight(_choices.Count * 22).SmoothScroll(false);
        if (_revealChoice) { list.RevealVerticalRange(_activeChoice * 22, 22); _revealChoice = false; }
        list.Body(view =>
            {
                int start = Math.Max(0, (int)(view.ScrollY / 22)); int end = Math.Min(_choices.Count, start + (int)(view.Height / 22) + 2);
                paper.Box("spacer").Size(1, start * 22).IsNotInteractable();
                for (int i = start; i < end; i++)
                {
                    int index = i; var choice = _choices[i]; bool leaf = choice.Candidate >= 0;
                    var item = leaf ? PopupCandidates[choice.Candidate] : default;
                    var row = paper.Row("choice_" + i).Size(width - 16, 22).Padding(4, 4, 3, 3)
                        .BackgroundColor(!leaf && i == _activeChoice ? theme.Selected : Color.Transparent)
                        .Hovered.BackgroundColor(leaf ? Color.Transparent : theme.Hover).End().OnClick(_ => { if ((uint)index < (uint)_choices.Count && _choices[index] == choice) Pick(index, session); });
                    using var scope = row.Enter();
                    _popupFocusIds.Add(paper.CurrentParent.Data.ID);
                    if (leaf && item.Icon != null) paper.Box("icon").Size(16, 16).Icon(paper, item.Icon, Color.White, size: 16).IsNotInteractable();
                    bool highlighted = i == _activeChoice || paper.IsParentHovered;
                    Color chip = leaf ? item.Color : Color.Transparent;
                    if (leaf && highlighted) chip = Color.FromArgb(Math.Min(255, (int)(chip.R * 1.3f)), Math.Min(255, (int)(chip.G * 1.2f)), Math.Min(255, (int)(chip.B * 1.3f)));
                    float pill = leaf ? Math.Min((float)paper.MeasureText(choice.Label, FontSize, theme.Font!).X + 10, width - 24 - (item.Icon != null ? 16 : 0)) : width - 24;
                    paper.Box("label").Size(Math.Max(1, pill), 16).Rounded(leaf ? 8 : 0)
                        .BackgroundColor(chip).BorderWidth(leaf && highlighted ? 1 : 0).BorderColor(Color.FromArgb(32, 36, 39))
                        .Text(choice.Label + (leaf ? "" : "  >"), theme.Font!).Alignment(leaf ? TextAlignment.MiddleCenter : TextAlignment.MiddleLeft)
                        .FontSize(FontSize).TextColor(leaf ? Color.FromArgb(32, 36, 39) : theme.Ink.C700).TextTruncate().IsNotInteractable();
                }
                if (_choices.Count == 0) paper.Box("empty").Size(width - 16, 22).Text("No results", theme.Font!).FontSize(11).TextColor(theme.Ink.C400);
            });
        if (!Modal.IsTopmost(_modal!, paper)) return;
        if (paper.IsKeyPressed(PaperKey.Down)) { _activeChoice = Math.Min(_choices.Count - 1, _activeChoice + 1); _revealChoice = true; }
        if (paper.IsKeyPressed(PaperKey.Up)) { _activeChoice = Math.Max(0, _activeChoice - 1); _revealChoice = true; }
        if (paper.IsKeyPressed(PaperKey.Enter)) Pick(_activeChoice, session);
        // Text editors own Left/Backspace. Folder traversal uses these keys only after row focus.
        var focused = paper.FindElementByID(paper.FocusedElementId);
        bool editing = focused.IsValid && (focused.Data.OnTextInput != null || focused.Data.IsAHookedParent);
        if (!editing && _search.Length == 0)
        {
            if (paper.IsKeyPressed(PaperKey.Left) || paper.IsKeyPressed(PaperKey.Backspace)) Parent();
            if (paper.IsKeyPressed(PaperKey.Right) && (uint)_activeChoice < (uint)_choices.Count && _choices[_activeChoice].Candidate < 0) Pick(_activeChoice, session);
        }
    }

    private void Parent()
    { int slash = _path.LastIndexOf('/'); _path = slash < 0 ? "" : _path[..slash]; _choiceStamp = ""; _activeChoice = 0; }

    private void DrawWordPopup(Paper paper, int layer, Block block)
    {
        float width = Math.Min(200, paper.Width), height = 27;
        float x = Math.Clamp(_anchorX, 0, Math.Max(0, paper.Width - width));
        float y = _anchorBottom + height <= paper.Height ? _anchorBottom : Math.Max(0, _anchorY - height);
        using var scope = paper.Row(_id + "_word").PositionType(PositionType.SelfDirected).Position(x, y).Size(width, height)
            .Layer(layer).Padding(4).BackgroundColor(Origami.Current.Popover).BorderWidth(1).BorderColor(Origami.Current.BorderStrong).StopEventPropagation().Enter();
        DrawInput("word", block.Value, Math.Max(1, width - 8), Origami.Current.Ink.C700, Origami.Current.Field,
            value => Request(new(Operation.Edit, block.Id, value)), _focusSearch, out _popupFocusId);
        _focusSearch = false;
        if (paper.IsKeyPressed(PaperKey.Enter)) ClosePopup();
    }
}
