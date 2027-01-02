// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.OrigamiUI;
using XEngine.PaperUI;

namespace XEngine.GAS.Editor;

[CustomEditor(typeof(AbilitySystemComponent))]
public sealed class AbilitySystemComponentEditor : CustomEditor
{
    public override void OnGUI(Paper paper, string id, object target)
    {
        var asc = (AbilitySystemComponent)target;
        if (EditorApplication.PropertyGridConfig != null)
            DrawDefaultInspector(paper, id, asc);

        Origami.Header(paper, id + "_gas_hdr", "GAS Tools").Underline().Show();
        using (paper.Row(id + "_gas_row").Height(26).RowBetween(6).Enter())
        {
            Origami.Button(paper, id + "_gas_dbg", "Open Runtime Debugger", () =>
            {
                GasEditorUtil.OpenDebugger();
                if (EditorApplication.Instance?.FindOpenPanel(typeof(GasRuntimeDebuggerWindow)) is GasRuntimeDebuggerWindow dbg)
                    dbg.PinTarget(asc);
            }).Show();
            Origami.Button(paper, id + "_gas_wb", "Workbench", GasEditorUtil.OpenWorkbench).Show();
        }
    }
}

[CustomEditor(typeof(TimelineAbilityAsset))]
public sealed class TimelineAbilityAssetEditor : CustomEditor
{
    public override void OnGUI(Paper paper, string id, object target)
    {
        var asset = (TimelineAbilityAsset)target;
        Origami.Button(paper, id + "_open_tl", "Open Timeline Ability Editor", () =>
            GasEditorUtil.OpenTimelineEditor(asset)).Show();

        if (EditorApplication.PropertyGridConfig != null)
            DrawDefaultInspector(paper, id, asset);
    }
}
