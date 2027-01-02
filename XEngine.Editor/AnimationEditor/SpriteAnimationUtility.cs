// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Animation;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.AnimationEditor;

/// <summary>One exposure in seconds. A null sprite explicitly clears the renderer for that interval.</summary>
public readonly record struct SpriteAnimationFrame(AssetRef<Sprite> Sprite, float Duration);

/// <summary>Timing impact of replacing only the root sprite track. Times are in seconds.</summary>
public readonly record struct SpriteAnimationDuration(float Requested, float Saved, int Events, int Tracks)
{
    public bool PreservesDuration => Saved > Requested;
}

/// <summary>Shared by the Sprite Animation window and the Aseprite importer.</summary>
public static partial class SpriteAnimationUtility
{
    public static AnimationClip CreateClip(string name, IReadOnlyList<SpriteAnimationFrame> frames,
        float frameRate = 12f, bool loop = true)
    {
        var clip = new AnimationClip { Name = name, RootMotionPolicy = ClipRootMotionPolicy.Disabled };
        SetFrames(clip, frames, frameRate, loop);
        return clip;
    }

    public static AnimationClip.SpriteTrack? GetRootTrack(AnimationClip clip)
    {
        foreach (var track in clip.SpriteTracks)
        {
            if (string.IsNullOrEmpty(track.Path) &&
                (string.IsNullOrEmpty(track.TypeName) || track.TypeName == nameof(SpriteRenderer) ||
                 track.TypeName == typeof(SpriteRenderer).FullName))
                return track;
        }
        return null;
    }

    /// <summary>Check the same timing rules as SetFrames without changing the source asset.</summary>
    public static SpriteAnimationDuration AnalyzeDuration(AnimationClip clip, IReadOnlyList<SpriteAnimationFrame> frames)
        => AnalyzeDuration(clip, Measure(frames, null));

    private static SpriteAnimationDuration AnalyzeDuration(AnimationClip clip, float requested)
    {
        float original = clip.Duration;
        if (!(requested < original) || !float.IsFinite(original)) return new(requested, requested, 0, 0);
        int events = 0, tracks = 0;
        foreach (var e in clip.Events)
            if (e.Time > requested) events++;

        // A key exactly on the new loop boundary would have no time on screen.
        var root = GetRootTrack(clip);
        foreach (var track in clip.SpriteTracks)
        {
            if (ReferenceEquals(track, root)) continue;
            foreach (var key in track.Keys)
                if (key.Time >= requested) { tracks++; break; }
        }
        foreach (var channel in clip.GenericCurves) Check(channel.Curve);
        foreach (var shape in clip.BlendShapes) Check(shape.Weight);
        foreach (var muscle in clip.MuscleCurves) Check(muscle.Curve);
        foreach (var bone in clip.Bones)
        {
            Check(bone.PosX); Check(bone.PosY); Check(bone.PosZ);
            Check(bone.RotX); Check(bone.RotY); Check(bone.RotZ); Check(bone.RotW);
            Check(bone.ScaleX); Check(bone.ScaleY); Check(bone.ScaleZ);
        }
        return new(requested, events + tracks > 0 ? original : requested, events, tracks);

        void Check(XEngine.Runtime.AnimationCurve? curve)
        {
            if (curve?.Keys is { Count: > 0 } keys && keys[keys.Count - 1].Position >= requested) tracks++;
        }
    }

    private static float Measure(IReadOnlyList<SpriteAnimationFrame> frames, List<AnimationClip.SpriteKeyframe>? keys)
    {
        if (frames.Count == 0)
            throw new InvalidOperationException("Add at least one frame before saving.");
        double time = 0;
        for (int i = 0; i < frames.Count; i++)
        {
            var frame = frames[i];
            float start = (float)time;
            time += frame.Duration;
            if (!float.IsFinite((float)time) || (float)time <= start)
                throw new InvalidOperationException($"Invalid duration at frame {i + 1}.");
            keys?.Add(new AnimationClip.SpriteKeyframe(start, frame.Sprite));
        }
        return (float)time;
    }

    /// <summary>Hold the last sprite to the original end if shortening would hide other tracks or events.</summary>
    public static void SetFrames(AnimationClip clip, IReadOnlyList<SpriteAnimationFrame> frames,
        float frameRate, bool loop)
    {
        if (!float.IsFinite(frameRate) || frameRate <= 0)
            throw new InvalidOperationException("Frame rate must be positive.");
        var keys = new List<AnimationClip.SpriteKeyframe>(frames.Count);
        var timing = AnalyzeDuration(clip, Measure(frames, keys));
        var track = GetRootTrack(clip);
        if (track == null)
        {
            track = new AnimationClip.SpriteTrack();
            clip.SpriteTracks.Add(track);
        }
        track.Keys = keys;
        clip.FrameRate = frameRate;
        clip.Duration = timing.Saved;
        if (clip.TicksPerSecond <= 0f) clip.TicksPerSecond = 1f;
        clip.DurationInTicks = clip.TicksPerSecond * clip.Duration;
        clip.Wrap = loop ? AnimationWrapMode.Loop : AnimationWrapMode.Once;
        clip.LoopTime = loop;
    }
}
