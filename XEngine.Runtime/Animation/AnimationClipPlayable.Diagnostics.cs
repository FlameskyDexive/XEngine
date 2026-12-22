using System.Collections.Generic;
using XEngine.Runtime;

namespace XEngine.Animation;

// A snapshot of resolved keyed paths, not a claim about retargeting quality. No assets,
// components, delegates or curve buffers escape the playable through this value.
internal readonly record struct AnimationBindingDiagnostics(
    int TransformTracks, int BoundTransformTracks, int BlendShapeTracks, int BoundBlendShapeTracks,
    int PropertyTracks, int BoundPropertyTracks, int RootTracks, bool ModelRootMotionBound,
    bool Humanoid, string MissingExamples)
{
    internal int PathTracks => TransformTracks + BlendShapeTracks + PropertyTracks;
    internal int BoundPathTracks => BoundTransformTracks + BoundBlendShapeTracks + BoundPropertyTracks;
}

public partial class AnimationClipPlayable
{
    internal uint BindingRevision { get; private set; }

    /// <summary>Cold observer of the actual bind maps. Never reads editable AnimationCurve.Keys.</summary>
    internal AnimationBindingDiagnostics CaptureBindingDiagnostics()
    {
        if (Clip == null || Binding == null) return default;
        int transforms = 0, boundTransforms = 0, roots = 0;
        int shapes = 0, boundShapes = 0, properties = 0, boundProperties = 0;
        var missing = new List<string>(3);
        for (int i = 0; i < Clip.Bones.Count; i++)
        {
            AnimationClip.AnimBone bone = Clip.Bones[i];
            if (!(Keyed(bone.PosX) || Keyed(bone.PosY) || Keyed(bone.PosZ)
                || Keyed(bone.RotX) || Keyed(bone.RotY) || Keyed(bone.RotZ) || Keyed(bone.RotW)
                || Keyed(bone.ScaleX) || Keyed(bone.ScaleY) || Keyed(bone.ScaleZ))) continue;
            // Empty path is model-root motion, deliberately absent from the skeleton pose table.
            if (bone.BoneName == string.Empty) { roots++; continue; }
            transforms++;
            if (_boneMap != null && i < _boneMap.Length && _boneMap[i] >= 0) boundTransforms++;
            else AddMissingExample(missing, bone.BoneName);
        }
        for (int i = 0; i < Clip.BlendShapes.Count; i++)
        {
            AnimationClip.BlendShapeAnim shape = Clip.BlendShapes[i];
            if (!Keyed(shape.Weight)) continue;
            shapes++;
            if (_blendShapeMap != null && i < _blendShapeMap.Length && _blendShapeMap[i] >= 0) boundShapes++;
            else if (missing.Count < 3) AddMissingExample(missing, shape.Path + ": blendShape." + shape.ShapeName);
        }
        for (int i = 0; i < Clip.GenericCurves.Count; i++)
        {
            AnimationClip.GenericCurve curve = Clip.GenericCurves[i];
            if (!Keyed(curve.Curve)) continue;
            properties++;
            // Slot count includes unresolved fields and unknown transform channels.
            if (_genericSlots != null && i < _genericSlots.Length && (_genericSlots[i].SetFloat != null
                || (_genericSlots[i].Transform != null && _genericSlots[i].TransformChannel != 0)))
                boundProperties++;
            else if (missing.Count < 3) AddMissingExample(missing, curve.Path + ": " + curve.TypeName + "." + curve.Property);
        }
        return new(transforms, boundTransforms, shapes, boundShapes, properties, boundProperties,
            roots, BoundRootMotionUsesModelRoot, Clip.IsHumanoid, string.Join("\n", missing));
    }

    private static bool Keyed(AnimationCurve? curve) => curve != null && curve.KeyCount > 0;

    private static void AddMissingExample(List<string> samples, string path)
    {
        if (samples.Count == 3) return;
        const int limit = 160;
        samples.Add(path.Length <= limit ? path : path[..limit] + "...");
    }
}
