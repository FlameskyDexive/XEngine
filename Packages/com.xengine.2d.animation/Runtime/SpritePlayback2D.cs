// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Animation;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime;

/// <summary>Sampling clock shared by Animator2D and edit-mode previews. Never invokes game code.</summary>
public struct SpritePlayback2D
{
    public AnimationClip? Clip { get; private set; }
    private AnimationClip.SpriteTrack? _track;
    private double _clock;
    public float Position { get; private set; }
    public int Frame { get; private set; }
    public int FrameCount => _track?.Keys.Count ?? 0;
    public bool Finished { get; private set; }
    public AssetRef<Sprite> Sprite => Frame < FrameCount ? _track!.Keys[Frame].Sprite : default;
    public float FrameProgress
    {
        get
        {
            if (Frame >= FrameCount || Clip is not { IsDisposed: false }) return 0;
            var keys = _track!.Keys;
            float start = keys[Frame].Time;
            float end = Frame + 1 < keys.Count ? keys[Frame + 1].Time : Clip.Duration;
            return end > start ? Math.Clamp((Position - start) / (end - start), 0f, 1f) : 0f;
        }
    }

    public bool Select(AnimationClip? clip)
    {
        if (clip is not { IsDisposed: false } || !float.IsFinite(clip.Duration) || clip.Duration <= 0) return false;
        if (clip.RootSpriteTrack() is { } track)
        {
            this = default;
            Clip = clip;
            _track = track;
            return true;
        }
        if (clip.Bones.Count == 0) return false;
        this = default;
        Clip = clip;
        return true;
    }

    public void SeekSeconds(float seconds)
    {
        if (Clip is not { IsDisposed: false } clip || !float.IsFinite(seconds)) return;
        _clock = Position = Math.Clamp(seconds, 0, clip.Duration);
        Finished = false;
        UpdateFrame();
    }

    public void SeekFrame(int index, float progress = 0)
    {
        if (FrameCount == 0) { SeekSeconds(0); return; }
        if (Clip is not { IsDisposed: false }) return;
        var keys = _track!.Keys;
        Frame = Math.Clamp(index, 0, keys.Count - 1);
        float start = keys[Frame].Time;
        float end = Frame + 1 < keys.Count ? keys[Frame + 1].Time : Clip.Duration;
        float t = float.IsFinite(progress) ? Math.Clamp(progress, 0, 1) : 0;
        _clock = Position = start + (end - start) * t;
        Finished = false;
    }

    /// <summary>Return true on crossing a loop boundary. One-shots hold the last exposure.</summary>
    public bool Advance(float seconds)
    {
        if (Clip is not { IsDisposed: false } clip ||
            !float.IsFinite(seconds) || seconds == 0 || !(clip.Duration > 0f)) return false;
        double duration = clip.Duration;
        double next = _clock + seconds;
        bool wrapped = false;
        Finished = false;
        if (clip.Wrap is AnimationWrapMode.Loop or AnimationWrapMode.PingPong)
        {
            double cycle = clip.Wrap == AnimationWrapMode.PingPong ? 2 * duration : duration;
            if (next >= cycle || next < 0)
            {
                next %= cycle;
                if (next < 0) next += cycle;
                wrapped = true;
            }
        }
        else
        {
            Finished = seconds > 0 ? next >= duration : next <= 0;
            next = Math.Clamp(next, 0, duration);
        }
        _clock = next;
        Position = (float)(next > duration ? 2 * duration - next : next);
        UpdateFrame();
        return wrapped;
    }

    private void UpdateFrame()
    {
        if (_track == null) return;
        Frame = Math.Max(0, _track.FrameAt(Position));
    }
}
