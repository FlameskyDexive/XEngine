using System;
using System.Collections.Generic;
using System.IO;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Runtime.AssetImporting;
using XEngine.Runtime.Resources;
using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI.Popups;

/// <summary>Owner-surface Shader chooser. Inventory is a lightweight snapshot for one open session.</summary>
internal static class ShaderSelectionPopup
{
    internal sealed record Choice(Guid Guid, string Path, string Source);
    internal sealed record Row(string Label, string Category, Choice? Choice, string Detail = "");
    private static CustomDrawModal? s_modal;
    private static Paper? s_owner;
    private static int s_triggerId;
    private static List<Choice> s_choices = new();
    private static List<Row> s_rows = new();
    private static string s_category = "", s_search = "";
    private static Guid s_current;
    private static Shader? s_runtimeCurrent;
    private static Action<Shader>? s_select;
    private static Func<bool>? s_valid;
    private static EditorAssetBackend? s_backend;
    private static float s_x, s_y, s_width;
    private static int s_highlight;
    private static bool s_focusSearch, s_ignoreOpeningKeyboard;
    private const string EditableKey = "shader_chooser_editable";
    private const string BoundsKey = "shader_chooser_bounds";

    internal static bool IsOpen => s_modal != null && Modal.Contains(s_modal);
    internal static string DisplayName(Shader? shader) => shader == null || shader.IsDisposed
        ? "No Shader Selected" : string.IsNullOrWhiteSpace(shader.ArtifactName) ? shader.Name : shader.ArtifactName;

    internal static void Observe(Paper paper, ElementBuilder field, bool editable)
    {
        var h = field._handle;
        if (paper.GetElementStorage(h, EditableKey, false) != editable)
            paper.SetElementStorage(h, EditableKey, editable);
        field.OnPostLayout(static (handle, bounds) => handle.Owner.SetElementStorage(handle, BoundsKey, bounds));
        if (IsOpen && ReferenceEquals(s_owner, paper) && s_triggerId == h.Data.ID && !editable) Close();
    }

    internal static void Open(Paper paper, int triggerId, Shader? current, Action<Shader> select,
        Func<bool>? valid = null, IReadOnlyList<Choice>? inventory = null)
    {
        var trigger = paper.FindElementByID(triggerId);
        if (!trigger.IsValid || !paper.GetElementStorage(trigger, EditableKey, false) || valid?.Invoke() == false) return;
        Close();
        s_owner = paper; s_triggerId = triggerId; s_current = current?.AssetID ?? Guid.Empty;
        s_runtimeCurrent = current; s_select = select; s_valid = valid; s_backend = EditorAssetBackend.Instance;
        s_choices = inventory == null ? Snapshot(current) : new List<Choice>(inventory);
        s_category = s_search = ""; s_highlight = -1; s_focusSearch = s_ignoreOpeningKeyboard = true;
        s_rows = BuildRows(s_choices, s_category, s_search);
        var rect = paper.GetElementStorage(trigger, BoundsKey, default(XEngine.Vector.Rect));
        s_width = MathF.Min(MathF.Max(270, (float)rect.Size.X), MathF.Max(1, paper.Width - 8));
        s_x = Math.Clamp((float)rect.Min.X, 4, MathF.Max(4, paper.Width - s_width - 4));
        s_y = (float)rect.Max.Y;
        s_modal = new CustomDrawModal(static (p, layer, _) => Draw(p, layer))
        {
            BackdropAlpha = 0, CloseOnBackdrop = true, CloseOnEscape = true, Closed = Close
        };
        Modal.Push(s_modal, paper);
    }

    [OnAssemblyUnload]
    internal static void Close()
    {
        if (s_modal != null) Modal.Remove(s_modal);
        s_modal = null; s_owner = null; s_select = null; s_valid = null; s_runtimeCurrent = null; s_backend = null;
        s_choices.Clear(); s_rows.Clear(); s_category = s_search = "";
    }

    internal static List<Choice> Snapshot(Shader? current)
    {
        var choices = new List<Choice>(); var ids = new HashSet<Guid>();
        var db = EditorAssetBackend.Instance;
        // Enumerating metadata and reading declarations creates no Shader/GPU resources.
        foreach (var pair in BuiltInAssets.Entries)
        {
            var item = pair.Value;
            if (!typeof(Shader).IsAssignableFrom(item.AssetType) || !ids.Add(item.Guid)) continue;
            string path = item.Path;
            if (item.Path.StartsWith("$Default:Shader/", StringComparison.Ordinal))
            {
                try
                {
                    string source = EmbeddedResources.ReadAllText($"Assets/Defaults/{item.Path[16..]}.shader");
                    if (ShaderParser.TryReadDeclaredName(source, out var authored)) path = authored;
                }
                catch (IOException) { }
                catch (InvalidOperationException) { }
            }
            choices.Add(new Choice(item.Guid, path, item.Path));
        }
        if (db != null)
        {
            foreach (var item in db.FindAllOfType(typeof(Shader)))
            {
                if (!ids.Add(item.guid)) continue;
                string path = item.parentPath;
                var entry = db.GetEntry(item.guid);
                if (entry != null)
                {
                    try
                    {
                        string absolute = db.GetEntryAbsolutePath(entry);
                        if (string.Equals(System.IO.Path.GetExtension(absolute), ".shader", StringComparison.OrdinalIgnoreCase)
                            && ShaderParser.TryReadDeclaredName(File.ReadAllText(absolute), out var authored)) path = authored;
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                choices.Add(new Choice(item.guid, path, item.parentPath));
            }
        }
        if (current != null && !current.IsDisposed)
        {
            string authored = DisplayName(current);
            int index = choices.FindIndex(c => c.Guid == current.AssetID);
            var choice = new Choice(current.AssetID, authored, current.AssetPath ?? "Runtime Shader");
            if (index >= 0) choices[index] = choice;
            else choices.Add(choice);
        }
        return choices;
    }

    internal static List<Row> BuildRows(IReadOnlyList<Choice> choices, string category, string search)
    {
        var rows = new List<Row>(); var categories = new HashSet<string>(StringComparer.Ordinal);
        var duplicates = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < choices.Count; i++)
        {
            string key = choices[i].Path; duplicates.TryGetValue(key, out int n); duplicates[key] = n + 1;
        }
        string[] words = search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string prefix = category.Length == 0 ? "" : category + "/";
        for (int i = 0; i < choices.Count; i++)
        {
            Choice item = choices[i]; string path = string.Join("/", item.Path.Split('/', StringSplitOptions.RemoveEmptyEntries));
            if (path.Length == 0) path = "Unnamed Shader";
            if (search.Length > 0)
            {
                string matchPath = path.Replace(" ", ""); bool match = true;
                for (int w = 0; w < words.Length; w++)
                    if (!matchPath.Contains(words[w], StringComparison.OrdinalIgnoreCase)) { match = false; break; }
                if (match)
                {
                    int last = path.LastIndexOf('/');
                    string detail = last < 0 ? "" : " (" + path[..last] + ")";
                    if (duplicates[item.Path] > 1) detail += "  " + item.Source;
                    rows.Add(new Row(path[(last + 1)..], "", item, detail));
                }
                continue;
            }
            if (!path.StartsWith(prefix, StringComparison.Ordinal)) continue;
            string remaining = path[prefix.Length..];
            int slash = remaining.IndexOf('/');
            if (slash >= 0)
            {
                string name = remaining[..slash];
                if (categories.Add(name)) rows.Add(new Row(name, prefix + name, null));
            }
            else rows.Add(new Row(remaining, "", item, duplicates[item.Path] > 1 ? item.Source : ""));
        }
        rows.Sort(static (a, b) =>
        {
            int group = (a.Choice != null).CompareTo(b.Choice != null);
            if (group != 0) return group;
            int name = StringComparer.OrdinalIgnoreCase.Compare(a.Label, b.Label);
            if (name != 0) return name;
            return StringComparer.Ordinal.Compare(a.Choice?.Source ?? a.Category, b.Choice?.Source ?? b.Category);
        });
        return rows;
    }

    private static void Rebuild()
    {
        s_rows = BuildRows(s_choices, s_category, s_search); s_highlight = s_search.Length > 0 && s_rows.Count > 0 ? 0 : -1;
        Origami.ScrollTo("shader_choices", new XEngine.Vector.Float2(0, 0));
    }
    private static void Back()
    {
        int slash = s_category.LastIndexOf('/'); s_category = slash < 0 ? "" : s_category[..slash]; Rebuild();
    }
    private static bool Valid()
    {
        if (s_runtimeCurrent?.IsDisposed == true || s_owner == null || !ReferenceEquals(s_backend, EditorAssetBackend.Instance) || s_valid?.Invoke() == false) return false;
        var h = s_owner.FindElementByID(s_triggerId);
        return h.IsValid && s_owner.GetElementStorage(h, EditableKey, false);
    }
    private static void Activate(Row row)
    {
        if (!Valid()) { Close(); return; }
        if (row.Choice == null) { s_category = row.Category; Rebuild(); return; }
        var item = row.Choice;
        Shader? shader = item.Guid == s_current ? s_runtimeCurrent : AssetDatabase.Get(item.Guid) as Shader;
        if (shader == null || shader.IsDisposed) return;
        bool same = ReferenceEquals(shader, s_runtimeCurrent);
        var select = s_select; Close(); if (!same) select?.Invoke(shader);
    }

    private static void Draw(Paper paper, int layer)
    {
        if (!Valid()) { Close(); return; }
        var font = EditorTheme.DefaultFont; if (font == null) return;
        paper.CaptureKeyboard();
        float height = MathF.Min(MathF.Max(200, 50 + s_rows.Count * 17), MathF.Min(300, MathF.Max(1, paper.Height - 8)));
        float y = s_y + height <= paper.Height - 4 ? s_y : MathF.Max(4, s_y - height - 18);
        using (paper.Column("shader_chooser").PositionType(PositionType.SelfDirected).Position(s_x, y)
            .Size(s_width, height).BackgroundColor(Color.FromArgb(56, 56, 56))
            .BorderColor(Color.FromArgb(28, 28, 28)).BorderWidth(1).Layer(layer).StopEventPropagation().Enter())
        {
            using (paper.Box("shader_search_row").Height(24).Padding(5, 5, 4, 4).Enter())
            {
                using (paper.Row("shader_search").Height(16).Width(UnitValue.Stretch()).TabIndex(0)
                    .BackgroundColor(Color.FromArgb(38, 38, 38)).Rounded(3).Padding(4, 4, 0, 0).Enter())
                {
                    if (s_focusSearch && !s_ignoreOpeningKeyboard) { paper.SetFocus(paper.CurrentParent); s_focusSearch = false; }
                    paper.Box("shader_search_icon").Size(18, 16).IsNotInteractable().Text(EditorIcons.MagnifyingGlass, font)
                        .FontSize(10).TextColor(EditorTheme.Ink300).Alignment(TextAlignment.MiddleCenter);
                    paper.Box("shader_search_input").Height(16).Width(UnitValue.Stretch()).HookToParent().IsNotInteractable()
                        .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleLeft).TextField(s_search, font,
                            onChange: value => { s_search = value ?? ""; Rebuild(); }, textColor: EditorTheme.Ink500,
                            placeholder: "Search", placeholderColor: EditorTheme.Ink300);
                }
            }
            var header = paper.Row("shader_category").Height(24).BackgroundColor(Color.FromArgb(69, 69, 69));
            if (s_category.Length > 0 && s_search.Length == 0) header.OnClick(0, static (_, e) => { e.StopPropagation(); Back(); });
            using (header.Enter())
            {
                if (s_category.Length > 0 && s_search.Length == 0)
                    paper.Box("shader_back").Size(24, 24).IsNotInteractable().Text(EditorIcons.ChevronLeft, font)
                        .FontSize(10).TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleCenter);
                paper.Box("shader_category_title").Height(24).Width(UnitValue.Stretch()).IsNotInteractable()
                    .Text(s_search.Length > 0 || s_category.Length == 0 ? "Shaders" : s_category[(s_category.LastIndexOf('/') + 1)..], font)
                    .FontSize(EditorTheme.FontSize).TextColor(Color.FromArgb(210, 210, 210)).Alignment(TextAlignment.MiddleCenter).TextTruncate();
            }
            bool navigate = !s_ignoreOpeningKeyboard; s_ignoreOpeningKeyboard = false;
            int oldHighlight = s_highlight;
            if (navigate && paper.IsKeyPressed(PaperKey.Down)) s_highlight = Math.Min(s_rows.Count - 1, s_highlight + 1);
            if (navigate && paper.IsKeyPressed(PaperKey.Up)) s_highlight = Math.Max(0, s_highlight - 1);
            if (navigate && paper.IsKeyPressed(PaperKey.Left) && s_category.Length > 0 && s_search.Length == 0) Back();
            if (navigate && s_highlight >= 0 && s_rows.Count > 0 && (paper.IsKeyPressed(PaperKey.Enter) || paper.IsKeyPressed(PaperKey.KeypadEnter)
                || paper.IsKeyPressed(PaperKey.Right) && s_rows[s_highlight].Choice == null))
                Activate(s_rows[s_highlight]);
            if (!IsOpen) return;
            if (s_highlight != oldHighlight)
                Origami.ScrollTo("shader_choices", new XEngine.Vector.Float2(0, MathF.Max(0, s_highlight * 17 - (height - 50) / 2)));
            Origami.ScrollView(paper, "shader_choices", s_width - 2, MathF.Max(1, height - 50)).SmoothScroll(false).Body(() =>
            {
                for (int i = 0; i < s_rows.Count; i++)
                {
                    var row = s_rows[i];
                    var box = paper.Row($"shader_choice_{i}").Height(17).Padding(5, 5, 0, 0)
                        .BackgroundColor(i == s_highlight ? Color.FromArgb(62, 95, 150) : Color.Transparent)
                        .OnHover(i, static (index, e) => { if (e.Source.Owner.IsPointerMoving) s_highlight = index; })
                        .OnClick(row, static (r, e) => { e.StopPropagation(); Activate(r); });
                    using (box.Enter())
                    {
                        paper.Box($"shader_check_{i}").Width(9).Height(17).IsNotInteractable()
                            .Text(row.Choice?.Guid == s_current ? EditorIcons.Check : "", font)
                            .FontSize(11).TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleCenter);
                        paper.Box($"shader_label_{i}").Width(row.Detail.Length > 0 ? UnitValue.Auto : UnitValue.Stretch()).MaxWidth(s_width - 50).Height(17).IsNotInteractable()
                            .Text(row.Label, font).FontSize(EditorTheme.FontSize).TextColor(Color.FromArgb(210, 210, 210))
                            .Alignment(TextAlignment.MiddleLeft).TextTruncate();
                        if (row.Choice == null)
                            paper.Box($"shader_next_{i}").Size(16, 17).IsNotInteractable().Text(EditorIcons.ChevronRight, font)
                                .FontSize(10).TextColor(EditorTheme.Ink500).Alignment(TextAlignment.MiddleCenter);
                        else
                        {
                            if (row.Detail.Length > 0)
                                paper.Box($"shader_detail_{i}").Width(UnitValue.Stretch()).Height(17).IsNotInteractable()
                                    .Text(row.Detail, font).FontSize(EditorTheme.FontSize).TextColor(Color.FromArgb(128, 128, 128))
                                    .Alignment(TextAlignment.MiddleLeft).TextTruncate();
                            box.Tooltip($"{row.Choice.Path}\n{row.Choice.Source}");
                        }
                    }
                }
                if (s_rows.Count == 0) paper.Box("shader_no_results").Height(24).Text("No results", font)
                    .FontSize(EditorTheme.FontSize).TextColor(Color.FromArgb(128, 128, 128)).Alignment(TextAlignment.MiddleCenter);
            });
        }
    }
}
