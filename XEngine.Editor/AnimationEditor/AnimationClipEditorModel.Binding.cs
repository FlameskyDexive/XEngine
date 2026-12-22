using System;
using System.Reflection;
using XEngine.Runtime;

namespace XEngine.Editor.AnimationEditor;

public partial class AnimationClipEditorModel
{
    /// <summary>Resolve an animation-relative path without allocating split strings.</summary>
    internal GameObject? ResolveTarget(string path)
    {
        var target = Root;
        if (target == null || target.IsDisposed) return null;
        ReadOnlySpan<char> remaining = path.AsSpan();
        while (!remaining.IsEmpty)
        {
            int slash = remaining.IndexOf('/');
            var part = slash < 0 ? remaining : remaining[..slash];
            GameObject? next = null;
            var children = target.Children;
            for (int i = 0; i < children.Count; i++)
                if (children[i].Name.AsSpan().SequenceEqual(part)) { next = children[i]; break; }
            if (next == null || next.IsDisposed) return null;
            target = next;
            remaining = slash < 0 ? ReadOnlySpan<char>.Empty : remaining[(slash + 1)..];
        }
        return target;
    }

    internal bool AddBoundProperty(AnimationPropertyCatalog.Entry entry, float time)
    {
        if (Clip == null || ClipIsReadOnly || !float.IsFinite(time)) return false;
        var target = ResolveTarget(entry.Path);
        if (target == null) return false;
        time = SnapToFrame(MathF.Max(0, time));
        if (entry.IsTransformChannel)
        {
            var bone = Clip.GetBone(entry.Path);
            if (bone != null && HasChannelCurves(bone, entry.Channel)) return false;
            if (bone == null) { bone = new AnimationClip.AnimBone { BoneName = entry.Path }; Clip.AddBone(bone); }
            EnsureCurves(bone, entry.Channel);
            if (!AddKeyframe(entry.Path, entry.Channel, time)) return false;
            var t = target.Transform;
            int count = ComponentCount(entry.Channel);
            for (int i = 0; i < count; i++)
            {
                float value = entry.Channel switch
                {
                    Channel.Rotation => i == 0 ? t.LocalRotation.X : i == 1 ? t.LocalRotation.Y : i == 2 ? t.LocalRotation.Z : t.LocalRotation.W,
                    Channel.Scale => i == 0 ? t.LocalScale.X : i == 1 ? t.LocalScale.Y : t.LocalScale.Z,
                    _ => i == 0 ? t.LocalPosition.X : i == 1 ? t.LocalPosition.Y : t.LocalPosition.Z,
                };
                SetKeyframeValue(entry.Path, entry.Channel, time, i, value);
            }
            return true;
        }
        if (entry.IsBlendShape)
        {
            if (Clip.FindBlendShapeTrack(entry.Path, entry.Property) != null) return false;
            var renderer = target.GetComponent<SkinnedMeshRenderer>();
            int index = renderer?.GetBlendShapeIndex(entry.Property) ?? -1;
            if (index < 0 || !AddBlendShapeProperty(entry.Path, entry.Property, time)) return false;
            Clip.FindBlendShapeTrack(entry.Path, entry.Property)!.Weight.Keys[0].Value = renderer!.GetBlendShapeWeight(index);
            return true;
        }
        if (Clip.FindGenericCurve(entry.Path, entry.TypeName, entry.Property) != null) return false;
        if (!AnimationScalarBinding.TryRead(target, entry.TypeName, entry.Property, out float sampled)
            || !AddGenericProperty(entry.Path, entry.TypeName, entry.Property, time)) return false;
        Clip.FindGenericCurve(entry.Path, entry.TypeName, entry.Property)!.Curve.Keys[0].Value = sampled;
        return true;
    }
}
