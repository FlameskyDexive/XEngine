// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;

namespace XEngine.Editor.Inspector;

[CustomPropertyEditor(typeof(LayerMask))]
public class LayerMaskPropertyEditor : PropertyEditor
{
    public override void OnGUI(Paper paper, string id, string label, object? value, Action<object?> onChange, int depth)
    {
        var mask = value is LayerMask lm ? lm : LayerMask.Nothing;
        var font = EditorTheme.DefaultFont;
        if (font == null) return;
        var m = Origami.Current.Metrics;
        float rh = m.RowHeight;

        // Pull the named layers out of the tag/layer manager. Empty slots are skipped so
        // the popover only shows assignable layers (matches the legacy widget's behaviour).
        var layers = TagLayerManager.layers;
        var validIndices = new List<int>(layers.Length);
        for (int i = 0; i < layers.Length; i++)
            if (!string.IsNullOrEmpty(layers[i])) validIndices.Add(i);

        // Project the bitmask into the int-indexed selection set Origami expects.
        var selected = new List<int>();
        foreach (int i in validIndices)
            if (mask.HasLayer(i)) selected.Add(i);

        EditorGUI.Row(paper, id, label, () =>
            Origami.MultiDropdown<int>(paper, $"{id}_md", selected, picked =>
                {
                    var updated = LayerMask.Nothing;
                    foreach (int i in picked) updated.SetLayer(i);
                    onChange(updated);
                }, validIndices)
                .Display(i => layers[i])
                .Height(rh)
                .SummaryFormat("{0} layers")
                .Searchable()
                .Show());
    }
}

[CustomPropertyEditor(typeof(RenderingLayerMask))]
public class RenderingLayerMaskPropertyEditor : PropertyEditor
{
    private static readonly int[] s_allIndices = BuildIndices();

    private static int[] BuildIndices()
    {
        var arr = new int[RenderingLayerMask.Count];
        for (int i = 0; i < arr.Length; i++) arr[i] = i;
        return arr;
    }

    public override void OnGUI(Paper paper, string id, string label, object? value, Action<object?> onChange, int depth)
        => Draw(paper, id, label, value is RenderingLayerMask rlm ? rlm : RenderingLayerMask.Everything, onChange);

    internal static void Draw(Paper paper, string id, string label, RenderingLayerMask mask,
        Action<object?> onChange, bool mixed = false)
    {
        var m = Origami.Current.Metrics;
        float rh = m.RowHeight;
        var names = RenderingLayerMask.Names;
        var selected = new List<int>(RenderingLayerMask.Count);
        for (int i = 0; i < RenderingLayerMask.Count; i++)
            if (mask.HasLayer(i)) selected.Add(i);

        string summary = mixed ? "—"
            : selected.Count == 0 ? "Nothing"
            : selected.Count == RenderingLayerMask.Count ? "Everything"
            : selected.Count == 1 && selected[0] < names.Length ? names[selected[0]]
            : "Mixed...";

        EditorGUI.Row(paper, id, label, () =>
            Origami.MultiDropdown<int>(paper, $"{id}_md", selected, picked =>
                {
                    var updated = RenderingLayerMask.Nothing;
                    foreach (int i in picked) updated.SetLayer(i);
                    onChange(updated);
                }, s_allIndices)
                .Display(i => i < names.Length ? names[i] : $"Layer{i}")
                .Height(rh)
                .Placeholder(mixed ? "—" : "Nothing")
                .TriggerText(summary)
                .Show());
    }
}
