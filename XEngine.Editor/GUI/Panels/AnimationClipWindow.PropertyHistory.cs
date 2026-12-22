using System;
using System.Collections.Generic;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.Runtime;

namespace XEngine.Editor.GUI.Panels;

public partial class AnimationClipWindow
{
    private sealed record PropertyBindingState(AnimationClip.AnimBone? Bone, AnimationCurve?[] Curves,
        AnimationClip.GenericCurve? Generic, AnimationClip.BlendShapeAnim? Shape, float Duration);

    internal int TryAddPropertyBatch(IReadOnlyList<AnimationPropertyCatalog.Entry> entries, float time)
    {
        if (!CanAddProperty || !float.IsFinite(time)) return 0;
        var clip = _model.Clip!;
        var changes = new List<(AnimationPropertyCatalog.Entry Entry, PropertyBindingState Before, PropertyBindingState After)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i]; if (!seen.Add(AnimationPropertyTree.BindingId(entry))) continue;
                var before = CapturePropertyBinding(clip, entry);
                if (_model.AddBoundProperty(entry, time)) changes.Add((entry, before, CapturePropertyBinding(clip, entry)));
            }
        }
        finally
        {
            // A user property getter may fail after earlier entries succeeded. Keep those edits undoable.
            if (changes.Count > 0)
            {
                var clipRef = new WeakReference<AnimationClip>(clip); var windowRef = new WeakReference<AnimationClipWindow>(this);
                Undo.RegisterAssetAction("Add Animation Properties",
                    () => { for (int i = changes.Count - 1; i >= 0; i--) { var c = changes[i]; RestorePropertyBinding(clipRef, windowRef, c.Entry, c.After, c.Before); } },
                    () => { for (int i = 0; i < changes.Count; i++) { var c = changes[i]; RestorePropertyBinding(clipRef, windowRef, c.Entry, c.Before, c.After); } });
                _addCatalogStamp = -1;
            }
        }
        return changes.Count;
    }

    private static PropertyBindingState CapturePropertyBinding(AnimationClip clip, AnimationPropertyCatalog.Entry entry)
    {
        var bone = entry.IsTransformChannel ? clip.GetBone(entry.Path) : null;
        var curves = new AnimationCurve?[4];
        if (bone != null) AnimationClipEditorModel.FillCurves(bone, entry.Channel, curves);
        return new(bone, curves,
            !entry.IsTransformChannel && !entry.IsBlendShape ? clip.FindGenericCurve(entry.Path, entry.TypeName, entry.Property) : null,
            entry.IsBlendShape ? clip.FindBlendShapeTrack(entry.Path, entry.Property) : null, clip.Duration);
    }

    private void RegisterPropertyChange(AnimationClip clip, AnimationPropertyCatalog.Entry entry,
        PropertyBindingState before, PropertyBindingState after)
    {
        var clipRef = new WeakReference<AnimationClip>(clip);
        var windowRef = new WeakReference<AnimationClipWindow>(this);
        Undo.RegisterAssetAction("Add Animation Property",
            () => RestorePropertyBinding(clipRef, windowRef, entry, after, before),
            () => RestorePropertyBinding(clipRef, windowRef, entry, before, after));
    }

    private static void RestorePropertyBinding(WeakReference<AnimationClip> clipRef, WeakReference<AnimationClipWindow> windowRef,
        AnimationPropertyCatalog.Entry entry, PropertyBindingState expected, PropertyBindingState state)
    {
        if (!clipRef.TryGetTarget(out var clip) || clip.IsDisposed || AnimationWindowBinding.IsReadOnlyClip(clip)) return;
        if (entry.IsTransformChannel)
        {
            var current = clip.GetBone(entry.Path);
            // Undo can retain a newly created bone when another channel was added later.
            if (!ReferenceEquals(current, expected.Bone)
                && !(expected.Bone == null && ReferenceEquals(current, state.Bone))) return;
            if (current != null)
            {
                var actual = new AnimationCurve?[4]; AnimationClipEditorModel.FillCurves(current, entry.Channel, actual);
                for (int i = 0; i < actual.Length; i++) if (!ReferenceEquals(actual[i], expected.Curves[i])) return;
            }
            if (state.Bone == null)
            {
                if (current != null)
                {
                    SetBindingCurves(current, entry.Channel, state.Curves);
                    if (!AnimationClipEditorModel.HasChannelCurves(current, AnimationClipEditorModel.Channel.Position)
                        && !AnimationClipEditorModel.HasChannelCurves(current, AnimationClipEditorModel.Channel.Rotation)
                        && !AnimationClipEditorModel.HasChannelCurves(current, AnimationClipEditorModel.Channel.Scale))
                    { clip.Bones.Remove(current); clip.RebuildBoneMap(); }
                }
            }
            else
            {
                if (current == null) { current = state.Bone; clip.AddBone(current); }
                SetBindingCurves(current, entry.Channel, state.Curves);
            }
        }
        else if (entry.IsBlendShape)
        {
            if (!ReferenceEquals(clip.FindBlendShapeTrack(entry.Path, entry.Property), expected.Shape)) return;
            if (expected.Shape != null) clip.BlendShapes.Remove(expected.Shape);
            if (state.Shape != null) clip.BlendShapes.Add(state.Shape);
        }
        else
        {
            if (!ReferenceEquals(clip.FindGenericCurve(entry.Path, entry.TypeName, entry.Property), expected.Generic)) return;
            if (expected.Generic != null) clip.GenericCurves.Remove(expected.Generic);
            if (state.Generic != null) clip.GenericCurves.Add(state.Generic);
        }
        if (clip.Duration == expected.Duration) clip.Duration = state.Duration;
        if (windowRef.TryGetTarget(out var window) && ReferenceEquals(window._model.Clip, clip))
        {
            window._model.ClearKeyframeSelection(); window._model.BumpContent(); window._model.BumpVisual();
        }
    }

    private static void SetBindingCurves(AnimationClip.AnimBone bone, AnimationClipEditorModel.Channel channel, AnimationCurve?[] curves)
    {
        switch (channel)
        {
            case AnimationClipEditorModel.Channel.Position:
                bone.PosX = curves[0]; bone.PosY = curves[1]; bone.PosZ = curves[2]; break;
            case AnimationClipEditorModel.Channel.Rotation:
                bone.RotX = curves[0]; bone.RotY = curves[1]; bone.RotZ = curves[2]; bone.RotW = curves[3]; break;
            case AnimationClipEditorModel.Channel.Scale:
                bone.ScaleX = curves[0]; bone.ScaleY = curves[1]; bone.ScaleZ = curves[2]; break;
        }
    }
}
