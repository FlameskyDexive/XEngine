using System;
using System.Collections.Generic;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Settings;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using TextWrapMode = XEngine.Scribe.TextWrapMode;
using XEngine.Vector;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI;

internal sealed class TagListEditor
{
    internal readonly TagsAndLayersSettings Settings;
    private readonly string _popupId = "tl_tag_popup_" + Guid.NewGuid().ToString("N");
    private readonly string _outsideId;
    internal TagListEditor(TagsAndLayersSettings settings, ProjectSettingsPanel? host)
    { Settings = settings; _tagHost = host; _outsideId = _popupId + "_outside"; }
    private List<string> Tags { get => Settings.Tags; set => Settings.Tags = value; }
    private const int BuiltinTagCount = 7;
    private int _selectedTagSlot = -1;
    private Paper? _tagPaper;
    private Project? _tagProject;
    private readonly ProjectSettingsPanel? _tagHost;
    private List<string>? _tagSource;
    private bool _tagEditable;
    private bool _wasRegistered;
    private int _tagTriggerId;
    private Rect _tagAnchor;
    private CustomDrawModal? _tagPopup;
    private string _tagDraft = "", _tagError = "";
    private bool _tagFocusPending;
    internal int SelectedTagSlot => _selectedTagSlot;
    internal bool HasTagPopup => _tagPopup != null;
    internal string TagDraft => _tagDraft;
    internal string TagError => _tagError;

    internal void ReleaseTagEditor(ProjectSettingsPanel? host = null)
    {
        if (host != null && !ReferenceEquals(_tagHost, host)) return;
        CloseTagPopup();
        _tagPaper = null; _tagProject = null; _tagSource = null;
        _tagTriggerId = 0; _tagEditable = false; _selectedTagSlot = -1;
    }

    internal void BindTagSurface(Paper paper)
    {
        if (!ReferenceEquals(_tagPaper, paper) || !ReferenceEquals(_tagProject, Project.Current)
            || !ReferenceEquals(_tagSource, Tags))
        {
            CloseTagPopup(); _selectedTagSlot = -1;
            _tagPaper = paper; _tagProject = Project.Current; _tagSource = Tags;
        }
        _tagEditable = !Origami.IsReadOnly;
        _wasRegistered |= IsRegistered();
        if (!_tagEditable || !Settings.TagsExpanded) CloseTagPopup();
        if (!IsCustomTagSlot(_selectedTagSlot)) _selectedTagSlot = -1;
    }

    private bool HasTagOwner(Paper paper)
        => ReferenceEquals(_tagPaper, paper) && ReferenceEquals(_tagProject, Project.Current)
            && ReferenceEquals(_tagSource, Tags) && _tagEditable && Settings.TagsExpanded
            && (!_wasRegistered || IsRegistered())
            && (_tagHost == null || (_tagHost.IsOpen && _tagHost.IsTagPage(Settings)))
            && paper.FindElementByID(_tagTriggerId) is var trigger && trigger.IsValid
            && ReferenceEquals(paper.GetElementStorage<TagListEditor?>(trigger, "tags.owner", null), this);

    internal bool IsCustomTagSlot(int slot)
        => slot >= BuiltinTagCount && slot < Tags.Count && !string.IsNullOrEmpty(Tags[slot]);

    private bool IsRegistered()
    {
        var entries = EditorRegistries.SettingsEntries;
        for (int i = 0; i < entries.Count; i++)
            if (ReferenceEquals(entries[i].Instance, Settings)) return true;
        return false;
    }

    internal void SelectTagSlot(int slot) => _selectedTagSlot = IsCustomTagSlot(slot) ? slot : -1;

    internal string NextTagName()
    {
        if (!ContainsTag("New tag")) return "New tag";
        for (int i = 1; ; i++)
        {
            string candidate = "New tag (" + i + ")";
            if (!ContainsTag(candidate)) return candidate;
        }
    }

    private bool ContainsTag(string value)
    {
        for (int i = 0; i < Tags.Count; i++)
            if (string.Equals(Tags[i], value, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    internal bool TryAddTag(string value, bool record = true)
    {
        _tagError = "";
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (ContainsTag(value)) { _tagError = "A tag with this name already exists."; return false; }
        if (record) CommitTagEdit(() => { Tags.Add(value); _selectedTagSlot = Tags.Count - 1; });
        else { Tags.Add(value); _selectedTagSlot = Tags.Count - 1; }
        return true;
    }

    internal bool TryRemoveTag(int slot, bool record = true)
    {
        _tagError = "";
        if (!IsCustomTagSlot(slot)) return false;
        var scene = XEngine.Runtime.Resources.Scene.Current;
        if (scene != null)
            foreach (var go in scene.AllObjects)
                if (!go.IsDisposed && go.TagIndex == slot)
                { _tagError = "This tag is in use and cannot be removed."; return false; }
        // GameObjects persist numeric indices. A tombstone preserves all other tags' meanings,
        // including unloaded scenes/prefabs. New tags append and never reuse a deleted index.
        if (record) CommitTagEdit(() => { Tags[slot] = ""; _selectedTagSlot = -1; });
        else { Tags[slot] = ""; _selectedTagSlot = -1; }
        return true;
    }

    private void CommitTagEdit(Action edit)
    {
        var project = Project.Current; long epoch = Settings.DataEpoch;
        var before = Tags.ToArray(); edit(); var after = Tags.ToArray();
        Settings.EditVersion++;
        Settings.Apply(); SaveTagSettings();
        if (!Application.IsPlaying)
            Undo.RegisterAssetAction("Modify Tags", () => RestoreTags(before, project, epoch), () => RestoreTags(after, project, epoch));
        EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.AssetData);
    }

    private void RestoreTags(string[] values, Project? project, long epoch)
    {
        if (!ReferenceEquals(Project.Current, project) || epoch != Settings.DataEpoch
            || (_wasRegistered && !IsRegistered())) return;
        CloseTagPopup(); Tags = new List<string>(values); _selectedTagSlot = -1;
        Settings.EditVersion++; Settings.Apply(); SaveTagSettings();
        EditorApplication.Instance?.InvalidateSurface(EditorSurfaceDirtyReason.AssetData);
    }

    private void SaveTagSettings()
    {
        var entries = EditorRegistries.SettingsEntries;
        for (int i = 0; i < entries.Count; i++)
            if (ReferenceEquals(entries[i].Instance, Settings)) { EditorRegistries.SaveSettings(entries[i]); return; }
    }

    internal void DrawTags(Paper paper)
    {
        var font = EditorTheme.DefaultFont!;
        var source = Tags;
        using (paper.Column("tl_tag_list").Width(UnitValue.Stretch()).Height(UnitValue.Auto)
            .MinHeight(22).Padding(1, 1, 1, 1).Rounded(2).Clip()
            .BackgroundColor(Color.FromArgb(66, 66, 66)).BorderColor(Color.FromArgb(32, 32, 32)).BorderWidth(1).Enter())
        {
            int displayIndex = 0;
            for (int i = BuiltinTagCount; i < source.Count; i++)
            {
                if (string.IsNullOrEmpty(source[i])) continue;
                int slot = i; string name = source[i];
                var row = paper.Row($"tl_tag_{slot}").Width(UnitValue.Stretch()).Height(20).Padding(2, 2, 0, 0).RowBetween(3)
                    .TabIndex(0).OnClick(e =>
                    {
                        if (ReferenceEquals(_tagPaper, paper) && ReferenceEquals(source, Tags)
                            && IsCustomTagSlot(slot) && Tags[slot] == name)
                        { _selectedTagSlot = slot; paper.SetFocus(e.Source); }
                    });
                if (_selectedTagSlot == slot) row.BackgroundColor(Color.FromArgb(44, 93, 135));
                using (row.Enter())
                {
                    paper.Box("title").Width(UnitValue.Auto).Height(20).Text("Tag " + displayIndex, font)
                        .FontSize(EditorTheme.FontSize).TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleLeft).IsNotInteractable();
                    paper.Box("value").Width(UnitValue.Stretch()).Height(20).Text(name, font)
                        .FontSize(EditorTheme.FontSize).TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleLeft).TextTruncate().IsNotInteractable();
                }
                displayIndex++;
            }
            if (displayIndex == 0)
                paper.Box("tl_tags_empty").Width(UnitValue.Stretch()).Height(24).Padding(4, 0, 0, 0)
                    .Text("List is empty", font).FontSize(EditorTheme.FontSize).TextColor(EditorTheme.Ink500)
                    .Alignment(TextAlignment.MiddleLeft).IsNotInteractable();
        }
        using (paper.Row("tl_tag_footer").Width(UnitValue.Stretch()).Height(22).Enter())
        {
            paper.Box("spacer").Width(UnitValue.Stretch());
            using (paper.Row("buttons").Size(52, 22).Padding(2, 2, 0, 0).RoundedBottom(2)
                .BackgroundColor(Color.FromArgb(60, 60, 60)).BorderColor(Color.FromArgb(32, 32, 32)).BorderWidth(1).Enter())
            {
                var plus = TagButton(paper, "tl_tag_add", "+", _tagEditable, () => OpenTagPopup(paper));
                paper.SetElementStorage(plus._handle, "tags.owner", this);
                plus.OnPostLayout((h, rect) => { _tagTriggerId = h.Data.ID; _tagAnchor = rect; });
                int removeSlot = _selectedTagSlot;
                if (!IsCustomTagSlot(removeSlot))
                    for (int i = Tags.Count - 1; i >= BuiltinTagCount; i--)
                        if (IsCustomTagSlot(i)) { removeSlot = i; break; }
                int capturedSlot = removeSlot;
                string? capturedName = IsCustomTagSlot(removeSlot) ? Tags[removeSlot] : null;
                TagButton(paper, "tl_tag_remove", "−", _tagEditable && capturedName != null, () =>
                {
                    if (HasTagOwner(paper) && ReferenceEquals(source, Tags) && IsCustomTagSlot(capturedSlot)
                        && Tags[capturedSlot] == capturedName) TryRemoveTag(capturedSlot);
                });
            }
        }
        if (_tagPopup == null && _tagError.Length > 0) DrawTagError(paper);
    }

    private static ElementBuilder TagButton(Paper paper, string id, string label, bool enabled, Action action)
    {
        var b = paper.Box(id).Size(24, 20).Text(label, EditorTheme.DefaultFont).FontSize(16)
            .TextColor(enabled ? EditorTheme.Ink500 : EditorTheme.Ink300).Alignment(TextAlignment.MiddleCenter);
        if (enabled) b.TabIndex(0).Hovered.BackgroundColor(Color.FromArgb(80, 80, 80)).End().OnClick(_ => action());
        return b;
    }

    internal void OpenTagPopup(Paper paper)
    {
        if (!HasTagOwner(paper)) return;
        CloseTagPopup(); _tagDraft = NextTagName(); _tagError = ""; _tagFocusPending = true;
        var popup = new CustomDrawModal(DrawTagPopup)
        { BackdropAlpha = 0, BackdropFocusable = false, CloseOnBackdrop = false, CloseOnEscape = false };
        _tagPopup = popup; Modal.Push(popup, paper);
    }

    internal void CloseTagPopup()
    {
        var popup = _tagPopup; _tagPopup = null;
        if (popup != null) Modal.Remove(popup);
        _tagFocusPending = false; _tagDraft = ""; _tagError = "";
    }

    internal void SetTagDraft(string value) { _tagDraft = value; _tagError = ""; }

    internal void SubmitTagPopup()
    {
        if (_tagPopup == null || _tagPaper == null || !HasTagOwner(_tagPaper)
            || !Modal.IsTopmost(_tagPopup, _tagPaper)) { CloseTagPopup(); return; }
        if (TryAddTag(_tagDraft)) CloseTagPopup();
    }

    private void DrawTagError(Paper paper)
        => paper.Box("tl_tag_error").Width(UnitValue.Stretch()).Height(34).Padding(4, 4, 2, 2)
            .BackgroundColor(Color.FromArgb(80, 53, 37)).Text(_tagError, EditorTheme.DefaultFont)
            .FontSize(EditorTheme.FontSize).TextColor(EditorTheme.Ink500).Wrap(TextWrapMode.Wrap);

    private void DrawTagPopup(Paper paper, int layer, int stackIndex)
    {
        var popup = _tagPopup;
        if (popup == null || !HasTagOwner(paper)) { CloseTagPopup(); return; }
        bool top = Modal.IsTopmost(popup, paper);
        if (top && paper.IsKeyPressed(PaperKey.Escape)) { CloseTagPopup(); return; }
        paper.Box(_outsideId).PositionType(PositionType.SelfDirected).Position(0, 0)
            .Size(UnitValue.Stretch(), UnitValue.Stretch()).Layer(layer).IsNotFocusable().StopEventPropagation()
            .OnPress(_ => { if (ReferenceEquals(_tagPopup, popup) && Modal.IsTopmost(popup, paper)) CloseTagPopup(); });
        float w = Math.Min(402, (float)paper.ScreenRect.Size.X);
        float h = _tagError.Length > 0 ? 88 : 53;
        float x = Math.Clamp(_tagAnchor.Min.X, 0, Math.Max(0, (float)paper.ScreenRect.Size.X - w));
        float y = _tagAnchor.Max.Y;
        if (y + h > paper.ScreenRect.Size.Y) y = Math.Max(0, _tagAnchor.Min.Y - h);
        using (paper.Column(_popupId).PositionType(PositionType.SelfDirected).Position(x, y)
            .Size(w, h).Padding(8, 8, 6, 6).BackgroundColor(Color.FromArgb(60, 60, 60))
            .BorderColor(Color.FromArgb(100, 100, 100)).BorderWidth(1).Layer(layer + 1).StopEventPropagation().Enter())
        {
            using (paper.Row("name").Width(UnitValue.Stretch()).Height(18).RowBetween(5).Enter())
            {
                paper.Box("label").Width(Math.Min(116, w * .35f)).Height(18).Text("New Tag Name", EditorTheme.DefaultFont)
                    .FontSize(EditorTheme.FontSize).TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleLeft).IsNotInteractable();
                var input = paper.Box("tl_tag_name_input").Width(UnitValue.Stretch()).Height(18).Padding(3, 3, 1, 1)
                    .TabIndex(0).FontSize(EditorTheme.FontSize).BackgroundColor(Color.FromArgb(42, 42, 42))
                    .BorderColor(Color.FromArgb(58, 121, 187)).BorderWidth(1);
                var inputSettings = ElementBuilder.TextInputSettings.Default;
                inputSettings.Font = EditorTheme.DefaultFont; inputSettings.TextColor = EditorTheme.Ink500;
                inputSettings.ReadOnly = !top; inputSettings.SelectAllOnFocus = true;
                if (_tagFocusPending)
                {
                    inputSettings.ForceValue = _tagDraft; inputSettings.ForceSelectAll = true;
                    paper.SetFocus(input._handle); _tagFocusPending = false;
                }
                input.TextField(_tagDraft, inputSettings, v =>
                { if (ReferenceEquals(_tagPopup, popup) && HasTagOwner(paper) && Modal.IsTopmost(popup, paper)) SetTagDraft(v ?? ""); });
            }
            paper.Box("gap").Height(3);
            bool valid = !string.IsNullOrWhiteSpace(_tagDraft);
            var save = paper.Box("tl_tag_save").Width(UnitValue.Stretch()).Height(18).Rounded(2)
                .BackgroundColor(Color.FromArgb(88, 88, 88)).BorderColor(Color.FromArgb(35, 35, 35)).BorderWidth(1)
                .Text("Save", EditorTheme.DefaultFont).FontSize(EditorTheme.FontSize).TextColor(valid ? EditorTheme.Ink500 : EditorTheme.Ink300)
                .Alignment(TextAlignment.MiddleCenter);
            if (valid) save.TabIndex(0).OnClick(_ => { if (ReferenceEquals(_tagPopup, popup)) SubmitTagPopup(); });
            if (_tagError.Length > 0) DrawTagError(paper);
        }
        if (top && (paper.IsKeyPressed(PaperKey.Enter) || paper.IsKeyPressed(PaperKey.KeypadEnter))) SubmitTagPopup();
    }
}
