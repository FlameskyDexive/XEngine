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
/// Unified categorized browser and inline PropertyGrid editor for all GAS assets
/// (ASC Presets, GameplayEffects, Abilities, TimelineAbilities, AttributeSets, MMCs, Executions, Cues).
/// </summary>
public sealed class GasAssetAggregatorWindow : DockPanel, IScriptReloadCleanup
{
    private readonly struct CategoryDef
    {
        public readonly string Label;
        public readonly string SubFolder;
        public readonly Type BaseType;

        public CategoryDef(string label, string subFolder, Type baseType)
        {
            Label = label;
            SubFolder = subFolder;
            BaseType = baseType;
        }
    }

    private static readonly CategoryDef[] s_categories =
    {
        new("ASC Presets", "Presets", typeof(AbilitySystemComponentPreset)),
        new("Gameplay Effects", "Effects", typeof(GameplayEffectAsset)),
        new("Abilities", "Abilities", typeof(AbilityAsset)),
        new("Timeline Abilities", "Abilities", typeof(TimelineAbilityAsset)),
        new("Attribute Sets", "AttributeSets", typeof(AttributeSetDefinitionAsset)),
        new("MMCs", "MMCs", typeof(ModifierMagnitudeCalculationAsset)),
        new("Executions", "Executions", typeof(GameplayEffectExecutionAsset)),
        new("Gameplay Cues", "Cues", typeof(GameplayCueAsset)),
    };

    private int _categoryIndex = 1; // Gameplay Effects by default
    private string _search = "";
    private string _createName = "NewAsset";
    private readonly List<GasEditorUtil.AssetItem> _items = new();
    private ScriptableObject? _selectedAsset;
    private bool _loaded;

    public override string Title => "GAS Asset Aggregator";

    [MenuItem("Window/GAS/Asset Aggregator", priority: 31)]
    private static void Open() => GasEditorUtil.OpenAggregator();

    public void OnScriptReloadCleanup()
    {
        _selectedAsset = null;
        _items.Clear();
        _loaded = false;
    }

    public override void OnGUI(Paper paper, float width, float height)
    {
        if (!_loaded)
        {
            RefreshList();
            _loaded = true;
        }

        using (paper.Column("gas_agg_root").Size(width, height).Padding(8, 8, 6, 6).Enter())
        {
            using (paper.Row("gas_agg_tb").Height(28).RowBetween(6).Enter())
            {
                Origami.TextField(paper, "gas_agg_search", _search, v => _search = v ?? "").Show();
                Origami.TextField(paper, "gas_agg_newname", _createName, v => _createName = v ?? "").Show();
                Origami.Button(paper, "gas_agg_create", "+ Create", CreateInCurrentCategory).Show();
                Origami.Button(paper, "gas_agg_refresh", "Refresh", RefreshList).Show();
            }

            float bodyH = MathF.Max(120f, height - 46f);
            float catW = 148f;
            float listW = Math.Clamp(width * 0.24f, 160f, 260f);
            float inspW = MathF.Max(220f, width - catW - listW - 32f);

            using (paper.Row("gas_agg_body").Width(width - 16f).Height(bodyH).RowBetween(8).Enter())
            {
                // Left column: categories.
                using (paper.Column("gas_agg_cats").Width(catW).Height(bodyH).Enter())
                {
                    Origami.Header(paper, "gas_agg_ch", "Categories").Underline().Show();
                    for (int i = 0; i < s_categories.Length; i++)
                    {
                        int idx = i;
                        string lbl = idx == _categoryIndex ? $"> {s_categories[i].Label}" : s_categories[i].Label;
                        Origami.Button(paper, $"gas_agg_c{i}", lbl, () =>
                        {
                            _categoryIndex = idx;
                            _selectedAsset = null;
                            RefreshList();
                        }).Show();
                    }
                }

                // Middle column: matching assets.
                using (paper.Column("gas_agg_list").Width(listW).Height(bodyH).Enter())
                {
                    Origami.Header(paper, "gas_agg_lh", $"{s_categories[_categoryIndex].Label} ({_items.Count})").Underline().Show();
                    int drawn = 0;
                    for (int i = 0; i < _items.Count && drawn < 32; i++)
                    {
                        GasEditorUtil.AssetItem item = _items[i];
                        if (!string.IsNullOrWhiteSpace(_search)
                            && !item.Name.Contains(_search, StringComparison.OrdinalIgnoreCase))
                            continue;
                        drawn++;
                        Origami.Button(paper, $"gas_agg_i{i}", item.Name, () =>
                        {
                            _selectedAsset = AssetDatabase.Get(item.Guid) as ScriptableObject;
                        }).Show();
                    }
                }

                // Right column: rich native PropertyGrid inspector.
                using (paper.Column("gas_agg_ins").Width(inspW).Height(bodyH).Enter())
                {
                    if (_selectedAsset is not null && !_selectedAsset.IsDisposed)
                    {
                        using (paper.Row("gas_agg_ins_tb").Height(26).RowBetween(6).Enter())
                        {
                            Origami.Label(paper, "gas_agg_ins_n", $"{_selectedAsset.Name} ({_selectedAsset.GetType().Name})").Show();
                            Origami.Button(paper, "gas_agg_save", "Save", () =>
                            {
                                _selectedAsset.OnValidate();
                                GasEditorUtil.SaveAsset(_selectedAsset);
                                Toasts.Success("GAS", $"Saved {_selectedAsset.Name}");
                            }).Show();
                            if (_selectedAsset is TimelineAbilityAsset tlAsset)
                            {
                                Origami.Button(paper, "gas_agg_open_tl", "Edit Timeline", () =>
                                    GasEditorUtil.OpenTimelineEditor(tlAsset)).Show();
                            }
                        }

                        if (EditorApplication.PropertyGridConfig != null)
                            Origami.PropertyGrid(paper, "gas_agg_pg", _selectedAsset, EditorApplication.PropertyGridConfig).Show();
                    }
                    else
                    {
                        Origami.Label(paper, "gas_agg_empty", "Select an asset to inspect or click + Create.").Show();
                    }
                }
            }
        }
    }

    private void RefreshList()
    {
        GasEditorUtil.CollectAssetsOfType(s_categories[_categoryIndex].BaseType, _items);
        if ((_selectedAsset is null || _selectedAsset.IsDisposed) && _items.Count > 0)
            _selectedAsset = AssetDatabase.Get(_items[0].Guid) as ScriptableObject;
    }

    private void CreateInCurrentCategory()
    {
        GasSettingsAsset? settings = GasEditorUtil.FindFirstAsset<GasSettingsAsset>();
        string root = settings is not null && !settings.IsDisposed ? settings.ConfigRootPath : "Assets/GAS";
        string dir = root + "/" + s_categories[_categoryIndex].SubFolder;
        string name = string.IsNullOrWhiteSpace(_createName) ? "NewGasAsset" : _createName.Trim();

        ScriptableObject? created = _categoryIndex switch
        {
            0 => GasEditorUtil.CreateAsset<AbilitySystemComponentPreset>(dir, name),
            1 => GasEditorUtil.CreateAsset<GameplayEffectAsset>(dir, name),
            2 or 3 => GasEditorUtil.CreateAsset<TimelineAbilityAsset>(dir, name),
            4 => GasEditorUtil.CreateAsset<AttributeSetDefinitionAsset>(dir, name),
            5 => GasEditorUtil.CreateAsset<ModifierMagnitudeCalculationAsset>(dir, name),
            6 => GasEditorUtil.CreateAsset<GameplayEffectExecutionAsset>(dir, name),
            7 => GasEditorUtil.CreateAsset<CueVisualPulseAsset>(dir, name),
            _ => null,
        };

        if (created is not null)
        {
            _selectedAsset = created;
            RefreshList();
            Toasts.Success("GAS", $"Created {created.Name}");
        }
    }
}
