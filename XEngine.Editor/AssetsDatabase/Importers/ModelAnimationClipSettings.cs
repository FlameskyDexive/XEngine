using System;
using System.Collections.Generic;

using XEngine.Animation;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Importers;

/// <summary>
/// Persisted per-clip animation import definitions stored in a model's <c>.meta</c> under
/// <c>settings.clipSettings</c>. Supports splitting a source take into multiple clips, frame-range
/// trimming, LoopTime/LoopPose/CycleOffset, optional AvatarMask bone filtering, and authored events.
/// </summary>
public static class ModelAnimationClipSettings
{
    public const string SettingsKey = "clipSettings";

    public sealed class ModelClipImportDefinition
    {
        public string Name = "";
        public string TakeName = "";
        public float FirstFrame;
        public float LastFrame;
        public bool LoopTime = true;
        public bool LoopPose;
        public float CycleOffset;
        public Guid MaskGuid;
        public List<AnimationClipEvent> Events = new();

        public ModelClipImportDefinition Clone()
        {
            var copy = new ModelClipImportDefinition
            {
                Name = Name,
                TakeName = TakeName,
                FirstFrame = FirstFrame,
                LastFrame = LastFrame,
                LoopTime = LoopTime,
                LoopPose = LoopPose,
                CycleOffset = CycleOffset,
                MaskGuid = MaskGuid,
            };
            for (int i = 0; i < Events.Count; i++)
                copy.Events.Add(Events[i]);
            return copy;
        }
    }

    public static EchoObject ToEcho(IReadOnlyList<ModelClipImportDefinition> definitions)
    {
        var list = EchoObject.NewList();
        for (int i = 0; i < definitions.Count; i++)
        {
            var d = definitions[i];
            var node = EchoObject.NewCompound();
            node["name"] = new EchoObject(d.Name ?? "");
            node["takeName"] = new EchoObject(d.TakeName ?? "");
            node["firstFrame"] = new EchoObject(d.FirstFrame);
            node["lastFrame"] = new EchoObject(d.LastFrame);
            node["loopTime"] = new EchoObject(d.LoopTime);
            node["loopPose"] = new EchoObject(d.LoopPose);
            node["cycleOffset"] = new EchoObject(d.CycleOffset);
            if (d.MaskGuid != Guid.Empty)
                node["maskGuid"] = new EchoObject(d.MaskGuid.ToString());
            if (d.Events.Count > 0)
            {
                var evList = EchoObject.NewList();
                for (int j = 0; j < d.Events.Count; j++)
                {
                    var ev = d.Events[j];
                    var evNode = EchoObject.NewCompound();
                    evNode["time"] = new EchoObject(ev.Time);
                    evNode["functionName"] = new EchoObject(ev.FunctionName ?? "");
                    evNode["floatParam"] = new EchoObject(ev.FloatParam);
                    evNode["intParam"] = new EchoObject(ev.IntParam);
                    evNode["stringParam"] = new EchoObject(ev.StringParam ?? "");
                    evList.ListAdd(evNode);
                }
                node["events"] = evList;
            }
            list.ListAdd(node);
        }
        return list;
    }

    public static List<ModelClipImportDefinition> FromEcho(EchoObject? value)
    {
        var result = new List<ModelClipImportDefinition>();
        if (value == null || value.TagType != EchoType.List)
            return result;

        foreach (EchoObject item in value.List)
        {
            if (item.TagType != EchoType.Compound) continue;
            var def = new ModelClipImportDefinition
            {
                Name = item.Get("name")?.StringValue ?? "",
                TakeName = item.Get("takeName")?.StringValue ?? "",
                FirstFrame = item.Get("firstFrame")?.FloatValue ?? 0f,
                LastFrame = item.Get("lastFrame")?.FloatValue ?? 0f,
                LoopTime = item.Get("loopTime")?.BoolValue ?? true,
                LoopPose = item.Get("loopPose")?.BoolValue ?? false,
                CycleOffset = item.Get("cycleOffset")?.FloatValue ?? 0f,
            };
            string? maskStr = item.Get("maskGuid")?.StringValue;
            if (!string.IsNullOrEmpty(maskStr) && Guid.TryParse(maskStr, out Guid parsedMask))
                def.MaskGuid = parsedMask;

            if (item.Get("events") is { TagType: EchoType.List } evList)
            {
                foreach (EchoObject evNode in evList.List)
                {
                    if (evNode.TagType != EchoType.Compound) continue;
                    def.Events.Add(new AnimationClipEvent
                    {
                        Time = evNode.Get("time")?.FloatValue ?? 0f,
                        FunctionName = evNode.Get("functionName")?.StringValue ?? "",
                        FloatParam = evNode.Get("floatParam")?.FloatValue ?? 0f,
                        IntParam = evNode.Get("intParam")?.IntValue ?? 0,
                        StringParam = evNode.Get("stringParam")?.StringValue ?? "",
                    });
                }
            }
            result.Add(def);
        }
        return result;
    }

    public static List<ModelClipImportDefinition> BuildDefaultsFromClips(IReadOnlyList<AnimationClip> clips)
    {
        var list = new List<ModelClipImportDefinition>(clips.Count);
        for (int i = 0; i < clips.Count; i++)
        {
            AnimationClip c = clips[i];
            float fps = c.FrameRate > 0f ? c.FrameRate : 30f;
            float endFrame = MathF.Max(0f, c.Duration * fps);
            var def = new ModelClipImportDefinition
            {
                Name = string.IsNullOrWhiteSpace(c.Name) ? $"Take {i + 1:D3}" : c.Name,
                TakeName = c.Name ?? "",
                FirstFrame = 0f,
                LastFrame = MathF.Round(endFrame, 2),
                LoopTime = c.LoopTime,
                LoopPose = c.LoopPose,
                CycleOffset = c.CycleOffset,
            };
            for (int e = 0; e < c.Events.Count; e++)
                def.Events.Add(c.Events[e]);
            list.Add(def);
        }
        return list;
    }

    public static List<AnimationClip> ApplyClipDefinitions(
        IReadOnlyList<AnimationClip> sourceClips,
        EchoObject? settings,
        Func<Guid, AvatarMask?>? maskResolver = null)
    {
        if (sourceClips.Count == 0 || settings == null
            || !settings.TryGet(SettingsKey, out EchoObject? raw)
            || raw.TagType != EchoType.List || raw.List.Count == 0)
        {
            var passthrough = new List<AnimationClip>(sourceClips.Count);
            for (int i = 0; i < sourceClips.Count; i++) passthrough.Add(sourceClips[i]);
            return passthrough;
        }

        List<ModelClipImportDefinition> defs = FromEcho(raw);
        if (defs.Count == 0)
        {
            var passthrough = new List<AnimationClip>(sourceClips.Count);
            for (int i = 0; i < sourceClips.Count; i++) passthrough.Add(sourceClips[i]);
            return passthrough;
        }

        maskResolver ??= static guid => AssetDatabase.Get(guid) as AvatarMask;
        var output = new List<AnimationClip>(defs.Count);

        for (int i = 0; i < defs.Count; i++)
        {
            ModelClipImportDefinition def = defs[i];
            AnimationClip source = FindSourceTake(sourceClips, def.TakeName, i);
            AvatarMask? mask = def.MaskGuid != Guid.Empty ? maskResolver(def.MaskGuid) : null;
            output.Add(BuildClipFromDefinition(source, def, mask));
        }

        return output;
    }

    private static AnimationClip FindSourceTake(IReadOnlyList<AnimationClip> sourceClips, string takeName, int index)
    {
        if (!string.IsNullOrEmpty(takeName))
        {
            for (int i = 0; i < sourceClips.Count; i++)
                if (string.Equals(sourceClips[i].Name, takeName, StringComparison.Ordinal))
                    return sourceClips[i];
        }
        return sourceClips[Math.Clamp(index, 0, sourceClips.Count - 1)];
    }

    internal static AnimationClip BuildClipFromDefinition(
        AnimationClip source,
        ModelClipImportDefinition def,
        AvatarMask? mask)
    {
        float fps = source.FrameRate > 0f ? source.FrameRate : 30f;
        float sourceDuration = MathF.Max(0f, source.Duration);
        float startSec = Math.Clamp(def.FirstFrame / fps, 0f, sourceDuration);
        float endSec = def.LastFrame > def.FirstFrame
            ? Math.Clamp(def.LastFrame / fps, startSec, sourceDuration)
            : sourceDuration;
        float newDuration = MathF.Max(0f, endSec - startSec);
        bool fullRange = startSec <= 1e-5f && MathF.Abs(endSec - sourceDuration) <= 1e-4f;

        var clip = new AnimationClip
        {
            Name = string.IsNullOrWhiteSpace(def.Name) ? source.Name : def.Name,
            Duration = newDuration,
            TicksPerSecond = source.TicksPerSecond,
            FrameRate = source.FrameRate,
            DurationInTicks = newDuration * source.TicksPerSecond,
            Wrap = def.LoopTime ? AnimationWrapMode.Loop : AnimationWrapMode.Once,
            LoopTime = def.LoopTime,
            LoopPose = def.LoopPose,
            CycleOffset = def.CycleOffset,
            RootBonePath = source.RootBonePath,
            RootMotionPolicy = source.RootMotionPolicy,
            IsHumanoid = source.IsHumanoid,
            HumanoidSourceLegLength = source.HumanoidSourceLegLength,
        };

        for (int i = 0; i < source.Bones.Count; i++)
        {
            AnimationClip.AnimBone sb = source.Bones[i];
            if (mask != null && !IsPathAllowedByMask(mask, sb.BoneName ?? ""))
                continue;

            var nb = new AnimationClip.AnimBone
            {
                BoneName = sb.BoneName,
                HasSourceReferencePose = sb.HasSourceReferencePose,
                SourcePosition = sb.SourcePosition,
                SourceRotation = sb.SourceRotation,
                SourceScale = sb.SourceScale,
                PosX = SliceCurve(sb.PosX, startSec, endSec, fullRange),
                PosY = SliceCurve(sb.PosY, startSec, endSec, fullRange),
                PosZ = SliceCurve(sb.PosZ, startSec, endSec, fullRange),
                RotX = SliceCurve(sb.RotX, startSec, endSec, fullRange),
                RotY = SliceCurve(sb.RotY, startSec, endSec, fullRange),
                RotZ = SliceCurve(sb.RotZ, startSec, endSec, fullRange),
                RotW = SliceCurve(sb.RotW, startSec, endSec, fullRange),
                ScaleX = SliceCurve(sb.ScaleX, startSec, endSec, fullRange),
                ScaleY = SliceCurve(sb.ScaleY, startSec, endSec, fullRange),
                ScaleZ = SliceCurve(sb.ScaleZ, startSec, endSec, fullRange),
            };
            clip.AddBone(nb);
        }

        for (int i = 0; i < source.BlendShapes.Count; i++)
        {
            AnimationClip.BlendShapeAnim bs = source.BlendShapes[i];
            clip.AddBlendShape(new AnimationClip.BlendShapeAnim
            {
                Path = bs.Path,
                ShapeName = bs.ShapeName,
                Weight = SliceCurve(bs.Weight, startSec, endSec, fullRange)!,
            });
        }

        for (int i = 0; i < source.GenericCurves.Count; i++)
        {
            AnimationClip.GenericCurve gc = source.GenericCurves[i];
            clip.GenericCurves.Add(new AnimationClip.GenericCurve
            {
                Path = gc.Path,
                TypeName = gc.TypeName,
                Property = gc.Property,
                Curve = SliceCurve(gc.Curve, startSec, endSec, fullRange) ?? new AnimationCurve(),
            });
        }

        for (int i = 0; i < def.Events.Count; i++)
        {
            AnimationClipEvent ev = def.Events[i];
            ev.Time = Math.Clamp(ev.Time, 0f, newDuration);
            clip.Events.Add(ev);
        }

        return clip;
    }

    private static bool IsPathAllowedByMask(AvatarMask mask, string bonePath)
    {
        if (mask.Entries == null || mask.Entries.Count == 0)
            return false;

        // Exact match takes priority; otherwise inherit from the nearest ancestor prefix.
        int bestPrefixLen = -1;
        float weight = 0f;
        for (int i = 0; i < mask.Entries.Count; i++)
        {
            string entryPath = mask.Entries[i].Path ?? "";
            if (string.Equals(bonePath, entryPath, StringComparison.Ordinal))
                return mask.Entries[i].Weight > 0f;

            if (!string.IsNullOrEmpty(entryPath)
                && bonePath.StartsWith(entryPath + "/", StringComparison.Ordinal)
                && entryPath.Length > bestPrefixLen)
            {
                bestPrefixLen = entryPath.Length;
                weight = mask.Entries[i].Weight;
            }
        }
        return bestPrefixLen >= 0 && weight > 0f;
    }

    private static AnimationCurve? SliceCurve(AnimationCurve? curve, float startSec, float endSec, bool fullRange)
    {
        if (curve == null) return null;
        var sliced = new AnimationCurve();
        sliced.Keys.Clear();
        if (curve.KeyCount == 0)
            return sliced;

        if (fullRange)
        {
            for (int i = 0; i < curve.Keys.Count; i++)
            {
                KeyFrame k = curve.Keys[i];
                sliced.Keys.Add(new KeyFrame(k.Position, k.Value, k.TangentIn, k.TangentOut));
            }
            return sliced;
        }

        const float eps = 1e-4f;
        float span = MathF.Max(0f, endSec - startSec);
        bool hasStart = false;
        bool hasEnd = false;

        for (int i = 0; i < curve.Keys.Count; i++)
        {
            KeyFrame k = curve.Keys[i];
            if (k.Position < startSec - eps || k.Position > endSec + eps)
                continue;
            float shifted = Math.Clamp(k.Position - startSec, 0f, span);
            if (shifted <= eps) hasStart = true;
            if (MathF.Abs(shifted - span) <= eps) hasEnd = true;
            sliced.Keys.Add(new KeyFrame(shifted, k.Value, k.TangentIn, k.TangentOut));
        }

        if (!hasStart)
            sliced.Keys.Add(new KeyFrame(0f, curve.Evaluate(startSec)));
        if (span > eps && !hasEnd)
            sliced.Keys.Add(new KeyFrame(span, curve.Evaluate(endSec)));

        return sliced;
    }
}
