// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Editor;
using XEngine.Editor.Projects.Settings;
using XEngine.OrigamiUI;
using XEngine.PaperUI;

namespace XEngine.GAS.Editor;

/// <summary>Project Settings page for Game Ability System (GAS) paths, defaults, and quick tool launchers.</summary>
[ProjectSettings("GAS", icon: "\uf6e8", order: 230, exportToBuild: false)]
public sealed class GasProjectSettings : ProjectSettingsBase
{
    private GasSettingsAsset? _cachedSettings;

    public override void OnGUI(Paper paper, float width)
    {
        Origami.Header(paper, "gas_ps_hdr", "Game Ability System (GAS)").Underline().Show();
        Origami.Label(paper, "gas_ps_desc",
            "Author GAS GameplayTags, AttributeSets, GameplayEffects, Abilities, TimelineAbilities, and Cues as Echo text assets.").Show();

        if (_cachedSettings is null || _cachedSettings.IsDisposed)
            _cachedSettings = GasEditorUtil.FindFirstAsset<GasSettingsAsset>();

        if (_cachedSettings is null || _cachedSettings.IsDisposed)
        {
            Origami.Button(paper, "gas_ps_create", "Create GasSettings Asset", () =>
            {
                _cachedSettings = GasEditorUtil.FindOrCreateSettings();
                if (_cachedSettings is not null)
                    Toasts.Success("GAS", "Created Assets/GAS/GasSettings.asset");
            }).Show();
        }
        else
        {
            if (XEngine.Editor.Core.EditorApplication.PropertyGridConfig != null)
                Origami.PropertyGrid(paper, "gas_ps_grid", _cachedSettings, XEngine.Editor.Core.EditorApplication.PropertyGridConfig).Show();
            Origami.Button(paper, "gas_ps_save", "Save Settings", () =>
            {
                _cachedSettings.OnValidate();
                GasEditorUtil.SaveAsset(_cachedSettings);
                Toasts.Success("GAS", "Saved GasSettings.");
            }).Show();
        }

        Origami.Header(paper, "gas_ps_tools", "Tools").Underline().Show();
        using (paper.Row("gas_ps_btns").Height(28).RowBetween(6).Enter())
        {
            Origami.Button(paper, "gas_ps_wb", "Workbench", GasEditorUtil.OpenWorkbench).Show();
            Origami.Button(paper, "gas_ps_agg", "Asset Aggregator", GasEditorUtil.OpenAggregator).Show();
            Origami.Button(paper, "gas_ps_tl", "Timeline Editor", () => GasEditorUtil.OpenTimelineEditor()).Show();
            Origami.Button(paper, "gas_ps_dbg", "Runtime Debugger", GasEditorUtil.OpenDebugger).Show();
        }
    }
}
