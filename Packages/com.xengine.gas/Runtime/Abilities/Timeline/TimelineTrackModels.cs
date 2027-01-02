// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>Base class for all frame-accurate tracks inside a <see cref="TimelineAbilityAsset"/>.</summary>
public abstract class TimelineAbilityTrack
{
    public string Name = "Track";
    public bool Muted;
}

/// <summary>Optional tag-keyed SetByCaller float override authored on a ReleaseEffect mark.</summary>
public sealed class SetByCallerOverrideEntry
{
    public GameplayTag DataTag;
    public float Value;
}

/// <summary>Time-windowed playback speed multiplier authored on a <see cref="TimelineAbility"/>.</summary>
public sealed class TimelineTimeScaleWindow
{
    public float StartSeconds;
    public float EndSeconds;
    public float Scale = 1f;
}

// ---- Mark Tracks (single-frame impulses) ------------------------------------------------

public sealed class InstantCueMark
{
    [Min(0f)]
    public int Frame;
    public string Label = "Cue";
    public GameplayTagSet CueTags = GameplayTagSet.Empty;
    public List<AssetRef<ScriptableObject>> CueAssets = new();
}

public sealed class InstantCueTrack : TimelineAbilityTrack
{
    public List<InstantCueMark> Marks = new();
    public InstantCueTrack() => Name = "Instant Cue";
}

public sealed class ReleaseEffectMark
{
    [Min(0f)]
    public int Frame;
    public string Label = "Release GE";
    public TargetCatcherBase TargetCatcher = new CatchSphere3D();
    public List<AssetRef<GameplayEffectAsset>> EffectAssets = new();

    [HideInInspector]
    public List<GameplayEffect> RuntimeEffects = new();

    public List<SetByCallerOverrideEntry> SetByCallerValues = new();
}

public sealed class ReleaseEffectTrack : TimelineAbilityTrack
{
    public List<ReleaseEffectMark> Marks = new();
    public ReleaseEffectTrack() => Name = "Release Effect";
}

public sealed class InstantTaskMark
{
    [Min(0f)]
    public int Frame;
    public string Label = "Task";
    public List<InstantAbilityTask> Tasks = new();
}

public sealed class InstantTaskTrack : TimelineAbilityTrack
{
    public List<InstantTaskMark> Marks = new();
    public InstantTaskTrack() => Name = "Instant Task";
}

// ---- Clip Tracks (startFrame..endFrame spans) -------------------------------------------

public sealed class DurationalCueClip
{
    [Min(0f)]
    public int StartFrame;
    [Min(1f)]
    public int EndFrame = 10;
    public string Label = "Durational Cue";
    public GameplayTag CueTag;
    public AssetRef<ScriptableObject> CueAsset;

    public int DurationFrames => Math.Max(1, EndFrame - StartFrame);
}

public sealed class DurationalCueTrack : TimelineAbilityTrack
{
    public List<DurationalCueClip> Clips = new();
    public DurationalCueTrack() => Name = "Durational Cue";
}

public sealed class SelfBuffClip
{
    [Min(0f)]
    public int StartFrame;
    [Min(1f)]
    public int EndFrame = 10;
    public string Label = "Self Buff";
    public AssetRef<GameplayEffectAsset> BuffAsset;

    [HideInInspector]
    public GameplayEffect? RuntimeBuff;
}

public sealed class SelfBuffTrack : TimelineAbilityTrack
{
    public List<SelfBuffClip> Clips = new();
    public SelfBuffTrack() => Name = "Self Buff";
}

public sealed class OngoingTaskClip
{
    [Min(0f)]
    public int StartFrame;
    [Min(1f)]
    public int EndFrame = 10;
    public string Label = "Ongoing Task";
    public OngoingAbilityTask? Task;
    /// <summary>Editable length in frames, including the first and excluding the last.</summary>
    public int DurationFrames => Math.Max(1, EndFrame - StartFrame);
}

public sealed class OngoingTaskTrack : TimelineAbilityTrack
{
    public List<OngoingTaskClip> Clips = new();
    public OngoingTaskTrack() => Name = "Ongoing Task";
}
