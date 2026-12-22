// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.
using System;
using System.Collections.Generic;

using XEngine.Editor.Core;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Inspector;

/// <summary>A gesture a control of the Inspector opened on a material field: on one material, or on
/// several materials selected together.</summary>
internal interface IMaterialFieldsGesture : IInputEditSession
{
    bool IsComplete { get; }

    /// <summary>The gesture that continues this one after its control was considered done.</summary>
    IMaterialFieldsGesture? Reopen();
}

/// <summary>
/// A gesture on the same fields of several materials selected together, as Unity's MaterialEditor treats
/// its targets: every material keeps a gesture of its own — its own deferred save and reimport — and all
/// of them end in one undo step, "Modify &lt;label&gt; of N Materials".
/// </summary>
internal sealed class MaterialFieldsEditGroup : IMaterialFieldsGesture
{
    private readonly List<MaterialFieldsEdit> _edits;
    private readonly Paper? _paper;
    private readonly string _label;
    private readonly string[] _fields;
    private readonly bool _titled, _pointer;

    private MaterialFieldsEditGroup(Paper? paper, string label, string[] fields, bool titled, bool pointer, int count)
    {
        _paper = paper; _label = label; _fields = fields; _titled = titled; _pointer = pointer;
        _edits = new(count);
    }

    internal string Description { get; private set; } = "";

    public bool IsComplete => _edits.Count == 0 || _edits[0].IsComplete;

    /// <summary>True while the control of the first material still holds the gesture: all of them were
    /// opened by the same control.</summary>
    internal bool InUse => _edits.Count > 0 && _edits[0].HeldByControl;

    internal bool OwnsField(string field) => Array.IndexOf(_fields, field) >= 0;

    /// <summary>Opens the gesture on every material. Null when one of them cannot be edited; the gestures
    /// already opened are then closed again.</summary>
    internal static MaterialFieldsEditGroup? Open(Paper? paper, IReadOnlyList<Material> materials, string label, string[] fields,
        bool titled = false, bool pointer = false)
    {
        var group = new MaterialFieldsEditGroup(paper, label, fields, titled, pointer, materials.Count);
        try
        {
            for (int i = 0; i < materials.Count; i++)
                group._edits.Add(MaterialFieldsEdit.Join(paper, materials[i], label, fields, titled, pointer, group));
        }
        catch (Exception ex)
        {
            for (int i = group._edits.Count - 1; i >= 0; i--) group._edits[i].Finish(true);
            Debug.LogWarning("Material values unchanged: " + ex.Message);
            return null;
        }
        group.Description = MaterialFieldsEdit.StepName("Modify", label, materials);
        return group;
    }

    /// <summary>The gesture a control of <paramref name="materials"/>[0] has open, when it is on all of them.</summary>
    internal static MaterialFieldsEditGroup? Active(IReadOnlyList<Material> materials) => MaterialFieldsEdit.Active(materials[0])?.Group;

    /// <summary>Applies a one-step change to every material and records it as one undo step.</summary>
    internal static bool Change(IReadOnlyList<Material> materials, string label, Action<Material> mutation, string[] fields, bool titled = false)
    {
        var group = Open(null, materials, label, fields, titled);
        if (group == null) return false;
        bool changed = group.Apply(mutation);
        group.Complete(false);
        return changed;
    }

    /// <summary>Applies a change to one field of every material. A gesture the field's control has open
    /// takes the change; on its own the change is one undo step.</summary>
    internal static bool Set(IReadOnlyList<Material> materials, string label, Action<Material> mutation, string field, bool titled = false)
    {
        var open = Active(materials);
        if (open != null && open.OwnsField(field) && open.InUse) return open.Apply(mutation);
        return Change(materials, label, mutation, [field], titled);
    }

    /// <summary>Closes the gesture the controls of these materials have open, recording it when it changed anything.</summary>
    internal static void End(IReadOnlyList<Material> materials) => MaterialFieldsEdit.End(materials[0]);

    /// <summary>Applies a step of the gesture to every material; true when any of them changed since the
    /// gesture began.</summary>
    internal bool Apply(Action<Material> mutation)
    {
        if (IsComplete) return false;
        bool changed = false;
        for (int i = 0; i < _edits.Count; i++) changed |= _edits[i].Apply(mutation);
        return changed;
    }

    /// <summary>Closes the gesture on all of the materials and records it as one step when any changed.</summary>
    public void Complete(bool cancel)
    {
        if (IsComplete) return;
        List<Action>? undo = null, redo = null;
        bool inScene = false;
        for (int i = 0; i < _edits.Count; i++)
        {
            var step = _edits[i].Finish(cancel);
            if (step == null) continue;
            (undo ??= new(_edits.Count)).Add(step.Value.Undo);
            (redo ??= new(_edits.Count)).Add(step.Value.Redo);
            inScene |= _edits[i].InScene;
        }
        if (undo == null || redo == null) return;
        Undo.RegisterAssetAction(Description, () => { for (int i = undo.Count - 1; i >= 0; i--) undo[i](); },
            () => { for (int i = 0; i < redo.Count; i++) redo[i](); }, affectsScene: inScene);
    }

    public void Apply(Action mutation) { if (!IsComplete) mutation(); }

    IMaterialFieldsGesture? IMaterialFieldsGesture.Reopen()
    {
        if (_paper == null) return null;
        var materials = new List<Material>(_edits.Count);
        for (int i = 0; i < _edits.Count; i++)
        {
            if (!_edits[i].TryGetMaterial(out var material)) return null;
            materials.Add(material);
        }
        return Open(_paper, materials, _label, _fields, _titled, _pointer);
    }
}
