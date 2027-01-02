using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

using XEngine.Editor.Core;
using XEngine.Editor.Projects.Settings;
using XEngine.Editor.Theming;
using XEngine.Editor.UI;
using XEngine.Editor.UI.Rendering;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Rosetta;
using XEngine.Runtime;
using XEngine.Scribe;

using Color = System.Drawing.Color;
using TextAlignment = XEngine.PaperUI.TextAlignment;

namespace XEngine.Editor.GUI.Panels;

public class ProjectSettingsPanel : DockPanel, IScriptReloadCleanup
{
    [MenuItem("Window/General/Project Settings", priority: 8)]
    static void Open() => EditorApplication.Instance?.OpenPanel(typeof(ProjectSettingsPanel));

    internal static void OpenTagsAndLayers() => OpenTagLayerSection(TagLayerSection.Tags);
    internal static void OpenLayers() => OpenTagLayerSection(TagLayerSection.Layers);

    private static void OpenTagLayerSection(TagLayerSection section)
    {
        var app = EditorApplication.Instance;
        if (app == null) return;
        if (app.FindOpenPanel(typeof(ProjectSettingsPanel)) is ProjectSettingsPanel existing)
        {
            if (existing.SelectTagLayerSection(section))
            {
                app.OpenPanel(typeof(ProjectSettingsPanel));
                app.RequestContinuousRedraw(existing);
            }
            return;
        }
        var panel = new ProjectSettingsPanel();
        if (panel.SelectTagLayerSection(section)) app.OpenPanelInstance(panel);
    }

    internal bool SelectTagLayerSection(TagLayerSection section)
    {
        if (!SelectSettingsByName("Tags & Layers")) return false;
        if (EditorRegistries.SettingsEntries[_selectedIndex].Instance is not TagsAndLayersSettings settings) return false;
        settings.ExpandSection(section);
        _revealSettingsTop = true;
        return true;
    }

    /// <summary>
    /// Select the settings page by entry name (e.g. "Graphics"/"Quality") — used by
    /// <c>--panel-screenshot ProjectSettingsPanel:Graphics</c> capture flows.
    /// </summary>
    internal bool SelectSettingsByName(string name)
    {
        var entries = EditorRegistries.SettingsEntries;
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.Instance == null || !entry.Instance.DrawInProjectSettingsPanel
                || !string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase))
                continue;
            if (_selectedIndex != i) ReleaseTagEditor();
            _selectedIndex = i;
            return true;
        }
        return false;
    }

    public override bool SerializeState(JsonObject state)
    {
        var entries = EditorRegistries.SettingsEntries;
        if (!EnsureVisibleSelection(entries)) return false;

        var selected = entries[_selectedIndex];

        // Unity stores the selected provider path. Names are the stable identity available to
        // XEngine settings entries; saving an index would restore the wrong page if registration
        // order changes between editor versions.
        state["selectedSettingsPath"] = selected.Name;
        return true;
    }

    public override void RestoreState(JsonObject state)
    {
        if (state["selectedSettingsPath"] is JsonValue value
            && value.TryGetValue<string>(out var name)
            && !string.IsNullOrWhiteSpace(name))
            SelectSettingsByName(name);
    }

    public override string Title => Loc.Get("panel.project_settings");
    public override string Icon => EditorIcons.Gear;

    private int _selectedIndex;
    private string _settingsSearch = "";
    private bool _revealSettingsTop;
    private TagListEditor? _tagEditor;
    private LayerListEditor? _layerEditor;
    private readonly List<(string id, string label, string icon)> _catBuffer = new();
    private (string id, string label, string icon)[] _catArray = Array.Empty<(string, string, string)>();

    // ── Incremental paint (Program.SettingsPaintIncremental) ─────────────────────────────
    private UiPaperSubtreeRegion? _contentPaintRegion;
    private Paper? _paintRegionPaper;
    private readonly UiMemoryBudget _paintGeometryBudget = new(4 * 1024 * 1024);
    private readonly UiMemoryBudget _paintAtlasBudget = new(8 * 1024 * 1024);

    public void OnScriptReloadCleanup()
    {
        ReleaseTagEditor();
        _contentPaintRegion?.Dispose();
        _contentPaintRegion = null;
        _paintRegionPaper = null;
    }

    private void AttachPaintRegion(Paper paper)
    {
        if (!Program.SettingsPaintIncremental || !paper.Renderer.SupportsRenderLayers) return;
        if (!ReferenceEquals(_paintRegionPaper, paper))
        {
            _contentPaintRegion?.Dispose();
            _contentPaintRegion = null;
            _paintRegionPaper = paper;
        }
        if (_contentPaintRegion == null)
        {
            paper.StabilizeFontAtlasBeforeRender = true;
            paper.Canvas.EnableFontAtlasRetirement();
            _contentPaintRegion = new UiPaperSubtreeRegion(paper, _paintGeometryBudget, _paintAtlasBudget, 512,
                shareHostFonts: true, compareVisualState: true);
        }
        _contentPaintRegion.Attach(paper.CurrentParent);
    }

    internal bool IsTagPage(TagsAndLayersSettings settings)
        => IsOpen && (uint)_selectedIndex < (uint)EditorRegistries.SettingsEntries.Count
            && ReferenceEquals(EditorRegistries.SettingsEntries[_selectedIndex].Instance, settings);

    internal static bool MatchesSettingsSearch(string name, string search)
        => string.IsNullOrWhiteSpace(search)
            || name.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase);

    private void ReleaseTagEditor()
    {
        _tagEditor?.ReleaseTagEditor(this); _tagEditor = null;
        _layerEditor?.Release(); _layerEditor = null;
    }

    private bool EnsureVisibleSelection(IReadOnlyList<EditorRegistries.SettingsEntry> entries)
    {
        if ((uint)_selectedIndex < (uint)entries.Count
            && entries[_selectedIndex].Instance is { DrawInProjectSettingsPanel: true })
            return true;

        int previousIndex = _selectedIndex;
        _selectedIndex = -1;
        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i].Instance is not { DrawInProjectSettingsPanel: true }) continue;
            _selectedIndex = i;
            break;
        }

        if (_selectedIndex != previousIndex) ReleaseTagEditor();
        return _selectedIndex >= 0;
    }

    public override void OnClosed() => OnScriptReloadCleanup();

    // Shared with EditorRegistries.SaveSettings keeping the serializer options identical
    // means the before/after JSON comparison is stable field-by-field.
    private static readonly JsonSerializerOptions s_jsonOpts = new()
    {
        WriteIndented = false,
        IncludeFields = true,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// Register an undo record if <paramref name="instance"/> changed between the captured
    /// JSON and its current state. Used by the panel to wrap a settings OnGUI call so any
    /// widget mutation becomes undoable without each settings class needing to know
    /// about Undo.
    /// </summary>
    private static void DiffAndRegisterUndo(EditorRegistries.SettingsEntry entry, string beforeJson)
    {
        if (Application.IsPlaying) return;

        string afterJson;
        try { afterJson = JsonSerializer.Serialize(entry.Instance, entry.Type, s_jsonOpts); }
        catch { return; }

        if (beforeJson == afterJson) return;

        var capturedEntry = entry;
        Undo.RegisterCoalescableAction($"Modify {entry.Name}",
            undo: () => ApplyJsonToEntry(capturedEntry, beforeJson),
            redo: () => ApplyJsonToEntry(capturedEntry, afterJson),
            affectsScene: false);
    }

    private static void ApplyJsonToEntry(EditorRegistries.SettingsEntry entry, string json)
    {
        try
        {
            var loaded = (ProjectSettingsBase?)JsonSerializer.Deserialize(json, entry.Type, s_jsonOpts);
            if (loaded == null) return;
            EditorRegistries.CopySettingsFields(loaded, entry.Instance);
            entry.Instance.Apply();
            EditorRegistries.SaveSettings(entry);
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"ProjectSettings undo/redo failed for '{entry.Name}': {ex.Message}");
        }
    }

    public override void OnGUI(Paper paper, float width, float height)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null) return;

        var chrome = EditorTheme.SettingsChrome;
        DrawToolbar(paper, font, width, chrome);
        float contentHeight = MathF.Max(1f, height - chrome.ToolbarHeight);

        var entries = EditorRegistries.SettingsEntries;
        if (entries.Count == 0)
        {
            ReleaseTagEditor();
            paper.Box("ps_empty").Size(width, contentHeight)
                .Text(Loc.Get("projset.none"), font)
                .TextColor(EditorTheme.Ink300)
                .FontSize(EditorTheme.FontSize)
                .Alignment(TextAlignment.MiddleCenter);
            return;
        }

        if (!EnsureVisibleSelection(entries))
        {
            ReleaseTagEditor();
            paper.Box("ps_empty").Size(width, contentHeight)
                .Text(Loc.Get("projset.none"), font)
                .TextColor(EditorTheme.Ink300)
                .FontSize(EditorTheme.FontSize)
                .Alignment(TextAlignment.MiddleCenter);
            return;
        }

        // The entry index is used as the string id so the sidebar selection maps straight back to _selectedIndex.
        _catBuffer.Clear();
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            if (e.Instance == null || !e.Instance.DrawInProjectSettingsPanel
                || !MatchesSettingsSearch(e.Name, _settingsSearch)) continue;
            string icon = string.IsNullOrEmpty(e.Icon) ? EditorIcons.Gear : e.Icon;
            _catBuffer.Add((i.ToString(), e.Name, icon));
        }

        if (_catBuffer.Count == 0)
        {
            ReleaseTagEditor();
            paper.Box("ps_search_empty").Size(width, contentHeight)
                .Text("No project settings match the search.", font)
                .TextColor(chrome.EmptyText).FontSize(EditorTheme.FontSize)
                .Alignment(TextAlignment.MiddleCenter);
            return;
        }

        if (_catArray.Length != _catBuffer.Count)
            _catArray = new (string, string, string)[_catBuffer.Count];
        for (int i = 0; i < _catBuffer.Count; i++) _catArray[i] = _catBuffer[i];

        string selectedId = _selectedIndex.ToString();
        bool selectedVisible = false;
        for (int i = 0; i < _catBuffer.Count; i++)
        {
            if (_catBuffer[i].id == selectedId) { selectedVisible = true; break; }
        }
        if (!selectedVisible && int.TryParse(_catBuffer[0].id, out int firstVisible))
        {
            ReleaseTagEditor();
            _selectedIndex = firstVisible;
            selectedId = _selectedIndex.ToString();
        }

        using (paper.Row("ps_root").Size(width, contentHeight).Clip().Enter())
        {
            float side = EditorGUI.Sidebar(paper, "ps_side", _catArray, selectedId,
                c => { if (int.TryParse(c, out int idx)) { ReleaseTagEditor(); _selectedIndex = idx; } },
                width: chrome.RailWidth, rowHeight: chrome.RailRowHeight);
            paper.Box("ps_vdiv").Width(1).Height(contentHeight).BackgroundColor(chrome.Divider).IsNotInteractable();

            // TODO: Port to using Echo to serialize to match how Project Settings serialize
            float contentW = width - side - 1;
            var currentEntry = entries[_selectedIndex];
            if (!ReferenceEquals(_tagEditor?.Settings, currentEntry.Instance)) ReleaseTagEditor();
            if (currentEntry.Instance is TagsAndLayersSettings tagSettings)
            {
                _tagEditor = tagSettings.GetTagEditor(paper, this);
                _layerEditor = tagSettings.GetLayerEditor(paper, this);
            }
            long tagEditVersion = _tagEditor?.Settings.EditVersion ?? 0;
            string? beforeJson = null;
            if (!Application.IsPlaying)
            {
                try { beforeJson = JsonSerializer.Serialize(currentEntry.Instance, currentEntry.Type, s_jsonOpts); }
                catch { beforeJson = null; }
            }

            var scroll = Origami.ScrollView(paper, "ps_scroll", contentW, contentHeight)
                .SmoothScroll(currentEntry.Instance is not TagsAndLayersSettings);
            if (_revealSettingsTop)
            {
                scroll.RevealVerticalRange(0, 1);
                _revealSettingsTop = false;
            }
            scroll.Body(() =>
            {
                using (paper.Column("ps_content").Height(UnitValue.Auto).Padding(0, 0, 8, 12).Enter())
                {
                    AttachPaintRegion(paper);
                    EditorGUI.SectionHeader(paper, "ps_content_h", currentEntry.Name, first: true);
                    if (_tagEditor != null) _tagEditor.Settings.DrawTagPage(paper, contentW, _tagEditor, _layerEditor);
                    else currentEntry.Instance.OnGUI(paper, contentW);
                    paper.Box("ps_content_pad").Height(EditorTheme.Padding * 4);
                }
            });

            if (beforeJson != null && (_tagEditor == null || tagEditVersion == _tagEditor.Settings.EditVersion))
                DiffAndRegisterUndo(currentEntry, beforeJson);
        }
    }

    private void DrawToolbar(Paper paper, FontFile font, float width, OrigamiSettingsChromeStyle chrome)
    {
        using (paper.Row("ps_toolbar").Width(width).Height(chrome.ToolbarHeight)
            .Padding(chrome.RailPadding, chrome.RailPadding, 5, 5).RowBetween(8)
            .BackgroundColor(chrome.ToolbarBackground).Enter())
        {
            paper.Box("ps_toolbar_title").Width(150).Height(chrome.ToolbarHeight - 10)
                .Text("Project Settings", font).TextColor(chrome.Text)
                .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleLeft).IsNotInteractable();
            Origami.SearchField(paper, "ps_search", _settingsSearch,
                    value => _settingsSearch = value, "Search settings...")
                .Width(UnitValue.StretchOne).Height(chrome.ToolbarHeight - 10).Show();
            Origami.Button(paper, "ps_clear_search", EditorIcons.Xmark, () => _settingsSearch = "")
                .Width(24).Height(chrome.ToolbarHeight - 10).Ghost()
                .Disabled(string.IsNullOrWhiteSpace(_settingsSearch)).Tooltip("Clear search").Show();
        }
    }
}
