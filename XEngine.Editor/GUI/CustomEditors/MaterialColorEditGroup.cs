// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.
using System;
using System.Collections.Generic;

using XEngine.Editor.Core;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.Inspector;

/// <summary>
/// One color gesture on several materials selected together, as Unity's MaterialEditor treats its
/// targets: every material keeps a <see cref="MaterialColorEdit"/> of its own, the picker reads the first
/// one's color and writes to all of them, and the gesture ends in one undo step.
/// </summary>
internal sealed class MaterialColorEditGroup
{
    private readonly List<MaterialColorEdit> _edits;
    private readonly IReadOnlyList<Material> _materials;

    private MaterialColorEditGroup(List<MaterialColorEdit> edits, IReadOnlyList<Material> materials)
    {
        _edits = edits;
        _materials = materials;
    }

    /// <summary>Opens the gesture on every material. Null when one of them cannot be edited; the gestures
    /// already opened are then closed again.</summary>
    internal static MaterialColorEditGroup? Open(IReadOnlyList<Material> materials, string name, Func<bool>? canEdit,
        Action<Material>? changed)
    {
        var edits = new List<MaterialColorEdit>(materials.Count);
        try
        {
            for (int i = 0; i < materials.Count; i++)
                edits.Add(new MaterialColorEdit(materials[i], name, canEdit, changed));
        }
        catch (Exception) { return null; }
        return new MaterialColorEditGroup(edits, materials);
    }

    /// <summary>The color of the first material, as Unity reads a value from <c>targets[0]</c>.</summary>
    internal Color? Read() => _edits[0].Read();

    internal bool Change(Color color)
    {
        bool changed = false;
        for (int i = 0; i < _edits.Count; i++) changed |= _edits[i].Change(color);
        return changed;
    }

    /// <summary>Closes the gesture on all of the materials and records it as one step when any changed.</summary>
    internal void Complete(bool cancel)
    {
        List<Action>? undo = null, redo = null;
        bool inScene = false, reset = false;
        for (int i = 0; i < _edits.Count; i++)
        {
            var step = _edits[i].Finish(cancel);
            if (step == null) continue;
            (undo ??= new(_edits.Count)).Add(step.Value.Undo);
            (redo ??= new(_edits.Count)).Add(step.Value.Redo);
            inScene |= step.Value.InScene;
            reset |= _edits[i].IsReset;
        }
        if (undo == null || redo == null) return;
        Undo.RegisterAssetAction(MaterialTargets.StepName(reset ? "Reset" : "Modify", _edits[0].Label, _materials),
            () => { for (int i = undo.Count - 1; i >= 0; i--) undo[i](); },
            () => { for (int i = 0; i < redo.Count; i++) redo[i](); }, affectsScene: inScene);
    }

    /// <summary>The picker's popup counts as an asset modal on <paramref name="owner"/>: the Inspector
    /// then leaves the material's fields to this gesture instead of snapshotting a renderer around it.</summary>
    internal void OwnModal(Paper? owner)
    {
        if (owner != null) _edits[0].OwnModal(owner);
    }

    /// <summary>What the color picker drives: it reads the first material and writes to all of them.</summary>
    internal ColorFieldEditSession UiSession() => new(Read, color => Change(color), () => Complete(false));
}
