// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Editor;
using XEngine.Editor.Core;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;

namespace XEngine.GAS.Editor;

/// <summary>
/// Central GAS authoring workbench:
/// 1) Hierarchical GameplayTag Tree Manager + optional GasTags.g.cs codegen
/// 2) AttributeSet Schema Designer + optional GasAttributeSets.g.cs codegen
/// 3) GameplayCue Tag-to-Asset Routing Table
/// </summary>
public sealed class GasWorkbenchWindow : DockPanel, IScriptReloadCleanup
{
    private int _activeTab; // 0 = Tags, 1 = AttributeSets, 2 = Cue Table
    private GameplayTagRegistryAsset? _tagRegistry;
    private GameplayCueTableAsset? _cueTable;
    private readonly List<GasEditorUtil.AssetItem> _attrSetItems = new();
    private AttributeSetDefinitionAsset? _selectedAttrSet;

    private string _tagSearch = "";
    private string _newTagName = "";
    private string _newTagDesc = "";
    private string _selectedTagName = "";
    private string _newAttrSetName = "Combat";

    public override string Title => "GAS Workbench";

    [MenuItem("Window/GAS/Workbench", priority: 30)]
    private static void Open() => GasEditorUtil.OpenWorkbench();

    public void OnScriptReloadCleanup()
    {
        _tagRegistry = null;
        _cueTable = null;
        _selectedAttrSet = null;
        _attrSetItems.Clear();
    }

    public override void OnGUI(Paper paper, float width, float height)
    {
        using (paper.Column("gas_wb_root").Size(width, height).Padding(8, 8, 6, 6).Enter())
        {
            DrawTabBar(paper);

            float bodyHeight = MathF.Max(100f, height - 46f);
            switch (_activeTab)
            {
                case 0:
                    DrawTagsTab(paper, width - 16f, bodyHeight);
                    break;
                case 1:
                    DrawAttributeSetsTab(paper, width - 16f, bodyHeight);
                    break;
                default:
                    DrawCueTableTab(paper, width - 16f, bodyHeight);
                    break;
            }
        }
    }

    private void DrawTabBar(Paper paper)
    {
        using (paper.Row("gas_wb_tabs").Height(28).RowBetween(6).Enter())
        {
            Origami.Button(paper, "gas_wb_t0", _activeTab == 0 ? "[Tags]" : "Tags", () => _activeTab = 0).Show();
            Origami.Button(paper, "gas_wb_t1", _activeTab == 1 ? "[AttributeSets]" : "AttributeSets", () =>
            {
                _activeTab = 1;
                RefreshAttributeSets();
            }).Show();
            Origami.Button(paper, "gas_wb_t2", _activeTab == 2 ? "[Cue Table]" : "Cue Table", () => _activeTab = 2).Show();
            Origami.Button(paper, "gas_wb_agg", "Aggregator", GasEditorUtil.OpenAggregator).Show();
            Origami.Button(paper, "gas_wb_dbg", "Debugger", GasEditorUtil.OpenDebugger).Show();
        }
    }

    private void DrawTagsTab(Paper paper, float width, float height)
    {
        if (_tagRegistry is null || _tagRegistry.IsDisposed)
            _tagRegistry = GasEditorUtil.FindFirstAsset<GameplayTagRegistryAsset>();

        if (_tagRegistry is null || _tagRegistry.IsDisposed)
        {
            Origami.Label(paper, "gas_wb_no_reg", "No GameplayTagRegistryAsset found in project.").Show();
            Origami.Button(paper, "gas_wb_mk_reg", "Create GameplayTagRegistryAsset", () =>
            {
                _tagRegistry = GasEditorUtil.FindOrCreateTagRegistry();
                if (_tagRegistry is not null)
                    Toasts.Success("GAS", "Created GameplayTagRegistry.asset");
            }).Show();
            return;
        }

        using (paper.Row("gas_wb_tag_tb").Height(28).RowBetween(6).Enter())
        {
            Origami.TextField(paper, "gas_wb_tag_find", _tagSearch, v => _tagSearch = v ?? "").Show();
            Origami.Button(paper, "gas_wb_tag_save", "Save Registry", () =>
            {
                _tagRegistry.OnValidate();
                GasEditorUtil.SaveAsset(_tagRegistry);
                Toasts.Success("GAS", $"Saved {_tagRegistry.Tags.Count} tag(s).");
            }).Show();
            Origami.Button(paper, "gas_wb_tag_gen", "Generate GasTags.g.cs", GenerateTagsCode).Show();
        }

        using (paper.Row("gas_wb_tag_add").Height(28).RowBetween(6).Enter())
        {
            Origami.TextField(paper, "gas_wb_tag_in", _newTagName, v => _newTagName = v ?? "").Show();
            Origami.TextField(paper, "gas_wb_tag_desc", _newTagDesc, v => _newTagDesc = v ?? "").Show();
            Origami.Button(paper, "gas_wb_tag_btn_root", "+ Add Tag", () =>
            {
                if (_tagRegistry.AddTag(_newTagName, _newTagDesc))
                {
                    Undo.Snapshot(_tagRegistry);
                    _newTagName = "";
                    _newTagDesc = "";
                    GasEditorUtil.SaveAsset(_tagRegistry);
                }
            }).Show();
            if (!string.IsNullOrEmpty(_selectedTagName))
            {
                Origami.Button(paper, "gas_wb_tag_btn_child", $"+ Child of {_selectedTagName}", () =>
                {
                    string childName = string.IsNullOrWhiteSpace(_newTagName)
                        ? _selectedTagName + ".Child"
                        : _selectedTagName + "." + _newTagName.Trim('.');
                    if (_tagRegistry.AddTag(childName, _newTagDesc))
                    {
                        Undo.Snapshot(_tagRegistry);
                        _newTagName = "";
                        _newTagDesc = "";
                        GasEditorUtil.SaveAsset(_tagRegistry);
                    }
                }).Show();
            }
        }

        Origami.Header(paper, "gas_wb_tag_list_hdr", $"Registered Tags ({_tagRegistry.Tags.Count})").Underline().Show();

        // Sort view copy alphabetically so hierarchy reads as an indented tree.
        var sorted = new List<GameplayTagDefinition>(_tagRegistry.Tags.Count);
        for (int i = 0; i < _tagRegistry.Tags.Count; i++)
        {
            GameplayTagDefinition def = _tagRegistry.Tags[i];
            if (def == null || string.IsNullOrWhiteSpace(def.Name)) continue;
            if (!string.IsNullOrWhiteSpace(_tagSearch)
                && !def.Name.Contains(_tagSearch, StringComparison.OrdinalIgnoreCase))
                continue;
            sorted.Add(def);
        }
        sorted.Sort(static (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

        int visible = Math.Min(sorted.Count, 28);
        for (int i = 0; i < visible; i++)
        {
            GameplayTagDefinition def = sorted[i];
            int depth = CountDots(def.Name);
            string indent = depth > 0 ? new string(' ', depth * 3) + "└ " : "";
            string capturedName = def.Name;
            string label = string.IsNullOrWhiteSpace(def.Description)
                ? $"{indent}{def.Name}"
                : $"{indent}{def.Name}   — {def.Description}";

            using (paper.Row($"gas_wb_tr{i}").Height(24).RowBetween(4).Enter())
            {
                Origami.Button(paper, $"gas_wb_ts{i}", label, () => _selectedTagName = capturedName).Show();
                Origami.Button(paper, $"gas_wb_td{i}", "x", () =>
                {
                    Undo.Snapshot(_tagRegistry);
                    _tagRegistry.RemoveTag(capturedName, removeDescendants: true);
                    if (_selectedTagName == capturedName) _selectedTagName = "";
                    GasEditorUtil.SaveAsset(_tagRegistry);
                }).Show();
            }
        }
    }

    private void DrawAttributeSetsTab(Paper paper, float width, float height)
    {
        if (_attrSetItems.Count == 0)
            RefreshAttributeSets();

        using (paper.Row("gas_wb_as_tb").Height(28).RowBetween(6).Enter())
        {
            Origami.TextField(paper, "gas_wb_as_new_in", _newAttrSetName, v => _newAttrSetName = v ?? "").Show();
            Origami.Button(paper, "gas_wb_as_add", "+ Create AttributeSet", () =>
            {
                GasSettingsAsset? settings = GasEditorUtil.FindFirstAsset<GasSettingsAsset>();
                string dir = (settings is not null && !settings.IsDisposed ? settings.ConfigRootPath : "Assets/GAS") + "/AttributeSets";
                AttributeSetDefinitionAsset? created = GasEditorUtil.CreateAsset<AttributeSetDefinitionAsset>(dir, "AS_" + _newAttrSetName);
                if (created is not null)
                {
                    created.SetName = string.IsNullOrWhiteSpace(_newAttrSetName) ? "Combat" : _newAttrSetName.Trim();
                    GasEditorUtil.SaveAsset(created);
                    _selectedAttrSet = created;
                    RefreshAttributeSets();
                    Toasts.Success("GAS", $"Created {created.SetName}");
                }
            }).Show();
            Origami.Button(paper, "gas_wb_as_ref", "Refresh", RefreshAttributeSets).Show();
            Origami.Button(paper, "gas_wb_as_gen", "Generate GasAttributeSets.g.cs", GenerateAttributeSetsCode).Show();
        }

        float leftW = Math.Clamp(width * 0.30f, 160f, 260f);
        using (paper.Row("gas_wb_as_body").Width(width).Height(MathF.Max(100f, height - 40f)).RowBetween(8).Enter())
        {
            using (paper.Column("gas_wb_as_list").Width(leftW).Enter())
            {
                for (int i = 0; i < _attrSetItems.Count; i++)
                {
                    GasEditorUtil.AssetItem item = _attrSetItems[i];
                    Origami.Button(paper, $"gas_wb_asi{i}", item.Name, () =>
                    {
                        _selectedAttrSet = AssetDatabase.Get(item.Guid) as AttributeSetDefinitionAsset;
                    }).Show();
                }
            }

            using (paper.Column("gas_wb_as_ins").Width(MathF.Max(200f, width - leftW - 8f)).Enter())
            {
                if (_selectedAttrSet is not null && !_selectedAttrSet.IsDisposed)
                {
                    Origami.Button(paper, "gas_wb_as_save", $"Save {_selectedAttrSet.SetName}", () =>
                    {
                        _selectedAttrSet.OnValidate();
                        GasEditorUtil.SaveAsset(_selectedAttrSet);
                        Toasts.Success("GAS", $"Saved {_selectedAttrSet.SetName}");
                    }).Show();
                    if (EditorApplication.PropertyGridConfig != null)
                        Origami.PropertyGrid(paper, "gas_wb_as_pg", _selectedAttrSet, EditorApplication.PropertyGridConfig).Show();
                }
                else
                {
                    Origami.Label(paper, "gas_wb_as_none", "Select or create an AttributeSetDefinitionAsset.").Show();
                }
            }
        }
    }

    private void DrawCueTableTab(Paper paper, float width, float height)
    {
        if (_cueTable is null || _cueTable.IsDisposed)
            _cueTable = GasEditorUtil.FindFirstAsset<GameplayCueTableAsset>();

        if (_cueTable is null || _cueTable.IsDisposed)
        {
            Origami.Label(paper, "gas_wb_no_cue", "No GameplayCueTableAsset found in project.").Show();
            Origami.Button(paper, "gas_wb_mk_cue", "Create GameplayCueTableAsset", () =>
            {
                _cueTable = GasEditorUtil.FindOrCreateCueTable();
                if (_cueTable is not null)
                    Toasts.Success("GAS", "Created GameplayCueTable.asset");
            }).Show();
            return;
        }

        Origami.Button(paper, "gas_wb_cue_save", "Save & Apply Cue Table", () =>
        {
            _cueTable.OnValidate();
            GasEditorUtil.SaveAsset(_cueTable);
            Toasts.Success("GAS", $"Registered {_cueTable.Entries.Count} cue route(s).");
        }).Show();
        if (EditorApplication.PropertyGridConfig != null)
            Origami.PropertyGrid(paper, "gas_wb_cue_pg", _cueTable, EditorApplication.PropertyGridConfig).Show();
    }

    private void RefreshAttributeSets()
    {
        GasEditorUtil.CollectAssetsOfType(typeof(AttributeSetDefinitionAsset), _attrSetItems);
    }

    private void GenerateTagsCode()
    {
        if (_tagRegistry is null || _tagRegistry.IsDisposed) return;
        GasSettingsAsset? settings = GasEditorUtil.FindFirstAsset<GasSettingsAsset>();
        string dir = settings is not null && !settings.IsDisposed ? settings.GeneratedScriptsPath : "Assets/Scripts/GAS/Generated";
        string ns = settings is not null && !settings.IsDisposed ? settings.GeneratedNamespace : "Game.GAS";
        string src = GasCodeGenerator.BuildTagsSource(_tagRegistry, ns);
        string? written = GasCodeGenerator.WriteGeneratedFile(dir, "GasTags.g.cs", src);
        if (written != null)
            Toasts.Success("GAS", "Generated GasTags.g.cs");
    }

    private void GenerateAttributeSetsCode()
    {
        RefreshAttributeSets();
        var defs = new List<AttributeSetDefinitionAsset>(_attrSetItems.Count);
        for (int i = 0; i < _attrSetItems.Count; i++)
        {
            if (AssetDatabase.Get(_attrSetItems[i].Guid) is AttributeSetDefinitionAsset def && !def.IsDisposed)
                defs.Add(def);
        }
        GasSettingsAsset? settings = GasEditorUtil.FindFirstAsset<GasSettingsAsset>();
        string dir = settings is not null && !settings.IsDisposed ? settings.GeneratedScriptsPath : "Assets/Scripts/GAS/Generated";
        string ns = settings is not null && !settings.IsDisposed ? settings.GeneratedNamespace : "Game.GAS";
        string src = GasCodeGenerator.BuildAttributeSetsSource(defs, ns);
        string? written = GasCodeGenerator.WriteGeneratedFile(dir, "GasAttributeSets.g.cs", src);
        if (written != null)
            Toasts.Success("GAS", $"Generated GasAttributeSets.g.cs ({defs.Count} set(s))");
    }

    private static int CountDots(string s)
    {
        int n = 0;
        for (int i = 0; i < s.Length; i++)
            if (s[i] == '.') n++;
        return n;
    }
}
