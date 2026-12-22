using System;
using System.Collections.Generic;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime.Rendering.Shaders;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.Inspector;

internal static class MaterialColorField
{
    private const string Key = "material.colorField";
    private sealed class State
    {
        internal WeakReference<Material>? Target;
        internal bool Editable;
        internal Action? Changed;
    }

    /// <param name="targets">Several materials selected together; <paramref name="material"/> is the
    /// first of them and the picker writes to all of them.</param>
    internal static void Draw(Paper paper, string id, string label, Material material, ShaderProperty prop, Color value, Action? changed,
        IReadOnlyList<Material>? targets = null)
    {
        var metrics = Origami.Current.Metrics;
        using (paper.Row(id).Height(metrics.RowHeight)
            .Padding(metrics.PaddingLarge + EditorGUI.CompactInspectorLeftGutterExtra,
                metrics.PaddingLarge + EditorGUI.CompactInspectorRightGutterExtra, 0, 0).RowBetween(metrics.Padding).Enter())
        {
            paper.Box(id + "_label").Width(UnitValue.Stretch(.43f)).Height(metrics.RowHeight)
                .Text(label, EditorTheme.DefaultFont!).FontSize(metrics.Fields?.FontSize ?? metrics.FontSize)
                .TextColor(Origami.Current.Ink.C300).TextTruncate().IsNotInteractable();
            var holder = paper.Box(id + "_color_owner").Width(UnitValue.Stretch(.57f)).Height(18)
                .Margin(0, 0, UnitValue.Stretch(), UnitValue.Stretch());
            var state = paper.GetElementStorage<State?>(holder._handle, Key);
            if (state == null) paper.SetElementStorage(holder._handle, Key, state = new State());
            if (state.Target == null) state.Target = new(material); else state.Target.SetTarget(material);
            state.Editable = !Origami.IsReadOnly && !material.IsDisposed; state.Changed = changed;
            var weakState = new WeakReference<State>(state); var owner = new WeakReference<Paper>(paper);
            var target = new WeakReference<Material>(material); Guid guid = material.AssetID;
            int field = holder._handle.Data.ID; string name = prop.Name;
            using (holder.Enter())
            {
                Origami.ColorField(paper, id + "_cf", value, _ => { }).UnityStyle().HDR(prop.IsHdr || value.R > 1 || value.G > 1 || value.B > 1)
                    .Palette(MaterialColorPalette.Get())
                    .EditSession(() => CreateSession(weakState, owner, target, guid, field, name, targets)).Show();
            }
        }
    }

    // Keep delayed delegates in a separate scope: do not retain the drawing closure's Material/Paper.
    private static ColorFieldEditSession CreateSession(WeakReference<State> weakState, WeakReference<Paper> owner,
        WeakReference<Material> target, Guid guid, int field, string name, IReadOnlyList<Material>? targets)
    {
        bool Current()
        {
            if (!weakState.TryGetTarget(out var s) || !s.Editable || !owner.TryGetTarget(out var p)
                || s.Target == null || !s.Target.TryGetTarget(out var current) || current.IsDisposed) return false;
            var element = p.FindElementByID(field);
            if (!element.IsValid || !ReferenceEquals(s, p.GetElementStorage<State?>(element, Key))) return false;
            return guid != Guid.Empty ? current.AssetID == guid : target.TryGetTarget(out var original) && ReferenceEquals(current, original);
        }
        try
        {
            if (!Current() || !weakState.TryGetTarget(out var s) || !s.Target!.TryGetTarget(out var current))
                return new(() => null, _ => { });
            if (MaterialTargets.Many(targets))
            {
                // Unity's targets: the picker reads the first material's color and writes to every selected one.
                var group = MaterialColorEditGroup.Open(targets, name, Current, m =>
                {
                    if (weakState.TryGetTarget(out var now) && now.Target!.TryGetTarget(out var visible) && ReferenceEquals(m, visible)) now.Changed?.Invoke();
                });
                if (group == null) return new(() => null, _ => { });
                group.OwnModal(owner.TryGetTarget(out var groupPaper) ? groupPaper : null);
                return group.UiSession();
            }
            return new MaterialColorEdit(current, name, Current, m =>
            {
                if (weakState.TryGetTarget(out var now) && now.Target!.TryGetTarget(out var visible) && ReferenceEquals(m, visible)) now.Changed?.Invoke();
            }).UiSession(owner.TryGetTarget(out var paper) ? paper : null);
        }
        catch { return new(() => null, _ => { }); }
    }

    internal static void Revert(Material material, ShaderProperty prop, Action? changed)
    {
        if (Origami.IsReadOnly || material.IsDisposed) return;
        try
        {
            var edit = new MaterialColorEdit(material, prop.Name);
            if (edit.Revert()) changed?.Invoke();
            edit.Complete(false);
        }
        catch { }
    }
}
