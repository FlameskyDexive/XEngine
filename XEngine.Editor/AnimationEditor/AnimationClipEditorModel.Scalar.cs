using System;
using System.Collections.Generic;
using XEngine.Runtime;

namespace XEngine.Editor.AnimationEditor;

public partial class AnimationClipEditorModel
{
    // Property selection survives clearing the key selection. Scalar identities never come
    // from whichever multi-selected key happens to be first in the list.
    public string SelectedTypeName = "";
    public string SelectedProperty = "";

    public void SelectProperty(in PropertyRow row)
    {
        if (!IsPropertySelected(row)) ClearKeyframeSelection();
        SelectedBonePath = row.BonePath; SelectedChannel = row.Channel;
        SelectedComponentIndex = row.Component;
        SelectedTypeName = row.TypeName ?? ""; SelectedProperty = row.Property ?? "";
        BumpVisual();
    }

    public bool IsPropertySelected(in PropertyRow row) => SelectedBonePath == row.BonePath && SelectedChannel == row.Channel
        && (row.Kind != PropertyRowKind.Component || SelectedComponentIndex == row.Component)
        && (row.Channel is not (Channel.Generic or Channel.BlendShape)
            || (SelectedTypeName == (row.TypeName ?? "") && SelectedProperty == (row.Property ?? "")));

    internal AnimationCurve? ResolveScalar(string path, Channel channel, string typeName, string property)
        => channel == Channel.Generic ? Clip?.FindGenericCurve(path, typeName, property)?.Curve
            : channel == Channel.BlendShape ? Clip?.FindBlendShapeTrack(path, property)?.Weight : null;

    internal bool IsBooleanBinding(string path, string typeName, string property)
        => AnimationScalarBinding.IsBoolean(ResolveTarget(path), typeName, property);

    private bool CanEditSelectedTangent => Clip is { IsDisposed: false } && !ClipIsReadOnly
        && (SelectedChannel != Channel.Generic || !IsBooleanBinding(SelectedBonePath ?? "", SelectedTypeName, SelectedProperty));

    private readonly record struct ScalarObservation(object Track, AnimationCurve? Curve, string Path, string Type, string Property);
    private readonly List<ScalarObservation> _genericObserved = new(), _shapesObserved = new();
    internal int ScalarStructureRevision { get; private set; }

    // Compare exact identities during the row traversal which the window already performs.
    // No extra per-query resource scan, lossy hash, or unbounded global cache is needed.
    private static bool Observe(List<ScalarObservation> seen, int index, object track, AnimationCurve? curve,
        string path, string type, string property)
    {
        var next = new ScalarObservation(track, curve, path, type, property);
        if (index >= seen.Count) { seen.Add(next); return true; }
        var old = seen[index];
        if (ReferenceEquals(old.Track, track) && ReferenceEquals(old.Curve, curve)
            && old.Path == path && old.Type == type && old.Property == property) return false;
        seen[index] = next; return true;
    }

    private void FinishObserving(List<ScalarObservation> seen, int count, bool changed)
    {
        if (seen.Count > count) { seen.RemoveRange(count, seen.Count - count); changed = true; }
        if (changed) ScalarStructureRevision++;
    }
}
