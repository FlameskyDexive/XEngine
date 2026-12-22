// This file is part of the XEngine Game Engine (com.xengine.timeline package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Playables;
using XEngine.Runtime;
using XEngine.Runtime.Audio;
using XEngine.Runtime.ParticleSystem;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;

namespace XEngine.Timeline;

// ───────────────────────── Audio ─────────────────────────

/// <summary>A scheduled audio clip on a bound <see cref="AudioSource"/>.</summary>
public class AudioTrackClip
{
    public AssetRef<AudioClip> Clip;
    public TimelineClipSchedule Schedule;
    public float Volume = 1f;
}

/// <summary>
/// Drives a bound <see cref="AudioSource"/>: plays the active clip, scales volume by fade weight,
/// stops cleanly when outside all clips, and only re-seeks PCM cursor on scrub jumps (> 0.15s drift)
/// to avoid per-frame audio stutter.
/// </summary>
public class AudioTrack : DirectDriveTrack<AudioSource>
{
    private const double CursorDriftToleranceSeconds = 0.15d;
    public List<AudioTrackClip> Clips = new();

    internal override void ApplyTarget(PlayableContext ctx, AudioSource? target, double time)
    {
        if (target == null) return;
        for (int i = 0; i < Clips.Count; i++)
        {
            var c = Clips[i];
            if (!c.Schedule.Contains(time)) continue;
            var clip = c.Clip.Res;
            if (clip == null) continue;
            if (!ReferenceEquals(target.Clip, clip))
                target.Clip = clip;
            target.Volume = c.Volume * c.Schedule.Weight(time);
            if (!target.IsPlaying) target.Play();
            int sr = AudioContext.SampleRate;
            if (sr > 0)
            {
                ulong desired = (ulong)(Math.Max(0d, c.Schedule.LocalTime(time)) * sr);
                ulong current = target.Cursor;
                ulong diff = current > desired ? current - desired : desired - current;
                if (diff > (ulong)(CursorDriftToleranceSeconds * sr))
                    target.Cursor = desired;
            }
            return;
        }
        if (target.IsPlaying)
            target.Stop();
    }
}

// ───────────────────────── Activation ─────────────────────────

/// <summary>A scheduled activation window on a bound <see cref="GameObject"/>.</summary>
public class ActivationTrackClip { public TimelineClipSchedule Schedule; public bool Active = true; }

/// <summary>Toggles a bound <see cref="GameObject"/>'s Enabled to match the active clip; disables when no clip is active.</summary>
public class ActivationTrack : DirectDriveTrack<GameObject>
{
    public List<ActivationTrackClip> Clips = new();

    internal override void ApplyTarget(PlayableContext ctx, GameObject? target, double time)
    {
        if (target == null) return;
        for (int i = 0; i < Clips.Count; i++)
            if (Clips[i].Schedule.Contains(time)) { target.Enabled = Clips[i].Active; return; }
        target.Enabled = false; // no active clip → hide.
    }
}

// ───────────────────────── Camera & Camera Rig Shot ─────────────────────────

/// <summary>A scheduled camera shot on a bound <see cref="Camera"/>. M12: cut only (enable/disable); blend is M12.1.</summary>
public class CameraTrackClip { public TimelineClipSchedule Schedule; public AssetRef<Camera> Camera; }

/// <summary>Enables the active clip's bound <see cref="Camera"/>; disables the others when its clip ends.</summary>
public class CameraTrack : DirectDriveTrack<Camera>
{
    public List<CameraTrackClip> Clips = new();

    internal override void ApplyTarget(PlayableContext ctx, Camera? defaultTarget, double time)
    {
        for (int i = 0; i < Clips.Count; i++)
        {
            var cam = Clips[i].Camera.Res;
            if (cam == null) continue;
            cam.Enabled = Clips[i].Schedule.Contains(time);
        }
    }
}

/// <summary>One virtual-camera shot window for <see cref="CameraRigShotTrack"/>.</summary>
public class CameraRigShotClip
{
    public TimelineClipSchedule Schedule;
    public GameObject? VirtualCameraObject;
}

/// <summary>
/// Cutscene camera track compatible with <c>CameraRigBrain</c>: activates each scheduled virtual
/// camera GameObject during its clip window and deactivates non-active shots so the brain blends
/// smoothly using its <c>DefaultBlend</c> / <c>CustomBlends</c>.
/// </summary>
public class CameraRigShotTrack : DirectDriveTrack<GameObject>
{
    public List<CameraRigShotClip> Clips = new();

    internal override void ApplyTarget(PlayableContext ctx, GameObject? defaultTarget, double time)
    {
        for (int i = 0; i < Clips.Count; i++)
        {
            GameObject? vcamGo = Clips[i].VirtualCameraObject ?? defaultTarget;
            if (vcamGo == null) continue;
            vcamGo.Enabled = Clips[i].Schedule.Contains(time);
        }
    }
}

// ───────────────────────── Volume Weight ─────────────────────────

/// <summary>A scheduled post-processing <see cref="Volume"/> weight clip (fade-in/out curves).</summary>
public class VolumeTrackClip
{
    public TimelineClipSchedule Schedule;
    public float PeakWeight = 1f;
}

/// <summary>Smoothly drives a bound <see cref="Volume"/>'s <see cref="Volume.Weight"/> across clip fades.</summary>
public class VolumeTrack : DirectDriveTrack<Volume>
{
    public List<VolumeTrackClip> Clips = new();

    internal override void ApplyTarget(PlayableContext ctx, Volume? target, double time)
    {
        if (target == null) return;
        float weight = 0f;
        for (int i = 0; i < Clips.Count; i++)
        {
            var c = Clips[i];
            if (!c.Schedule.Contains(time)) continue;
            weight = MathF.Max(weight, Math.Clamp(c.PeakWeight * c.Schedule.Weight(time), 0f, 1f));
        }
        target.Weight = weight;
    }
}

// ───────────────────────── Control Track ─────────────────────────

/// <summary>Controls a sub-object (nested <see cref="PlayableDirector"/>, particles, or activation).</summary>
public class ControlTrackClip
{
    public TimelineClipSchedule Schedule;
    public GameObject? TargetObject;
}

/// <summary>Activates a controlled GameObject and drives any child <see cref="PlayableDirector"/> in lockstep.</summary>
public class ControlTrack : DirectDriveTrack<GameObject>
{
    public List<ControlTrackClip> Clips = new();

    internal override void ApplyTarget(PlayableContext ctx, GameObject? defaultTarget, double time)
    {
        for (int i = 0; i < Clips.Count; i++)
        {
            GameObject? obj = Clips[i].TargetObject ?? defaultTarget;
            if (obj == null) continue;
            bool active = Clips[i].Schedule.Contains(time);
            obj.Enabled = active;
            if (active)
            {
                PlayableDirector? sub = obj.GetComponent<PlayableDirector>();
                if (sub != null)
                {
                    sub.Time = Clips[i].Schedule.LocalTime(time);
                    sub.Evaluate();
                }
            }
        }
    }
}

// ───────────────────────── Particle ─────────────────────────

/// <summary>A scheduled particle burst on a bound <see cref="ParticleSystemComponent"/>.</summary>
public class ParticleTrackClip { public TimelineClipSchedule Schedule; }

/// <summary>
/// Plays a bound <see cref="ParticleSystemComponent"/> while a clip is active; stops it when none is.
/// Stores active-transition state per director output so shared TimelineAssets stay isolated.
/// </summary>
public class ParticleTrack : TimelineTrack
{
    public List<ParticleTrackClip> Clips = new();

    public override void BuildInto(PlayableGraph graph, PlayableDirector director)
    {
        ParticleSystemComponent? target = director.GetBinding<ParticleSystemComponent>(this);
        graph.AddOutput(new ParticleOutputImpl(this, target));
    }

    private sealed class ParticleOutputImpl : PlayableOutput
    {
        private readonly ParticleTrack _track;
        private readonly ParticleSystemComponent? _target;
        private bool _wasActive;

        internal ParticleOutputImpl(ParticleTrack track, ParticleSystemComponent? target)
        {
            _track = track;
            _target = target;
        }

        [XEngine.HotPath]
        public override void Apply(PlayableContext ctx)
        {
            if (_target == null) return;
            double time = ctx.GlobalTime;
            bool active = false;
            var clips = _track.Clips;
            for (int i = 0; i < clips.Count; i++)
                if (clips[i].Schedule.Contains(time)) { active = true; break; }

            if (active && !_wasActive) _target.Play();
            else if (!active && _wasActive) _target.Stop();
            _wasActive = active;
        }
    }
}

// ───────────────────────── Base ─────────────────────────

/// <summary>
/// Base for tracks that drive a bound scene target directly from <see cref="PlayableOutput.Apply"/>
/// (no per-track playable subgraph): the output reads the clock time each frame and writes the target.
/// </summary>
public abstract class DirectDriveTrack<T> : TimelineTrack where T : class
{
    /// <summary>The track's single output: holds the bound target and forwards Apply to the subclass.</summary>
    internal sealed class DirectOutput : PlayableOutput
    {
        private readonly DirectDriveTrack<T> _track;
        private readonly T? _target;

        internal DirectOutput(DirectDriveTrack<T> track, T? target)
        {
            _track = track;
            _target = target;
        }

        [XEngine.HotPath]
        public override void Apply(PlayableContext ctx)
            => _track.ApplyTarget(ctx, _target, ctx.GlobalTime);
    }

    public override void BuildInto(PlayableGraph graph, PlayableDirector director)
    {
        T? target = director.GetBinding<T>(this);
        graph.AddOutput(new DirectOutput(this, target));
    }

    /// <summary>Called each frame with the clock time and the bound target (which may be null).</summary>
    internal abstract void ApplyTarget(PlayableContext ctx, T? target, double time);
}
