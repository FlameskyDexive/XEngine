// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using XEngine.Animation;
using XEngine.Editor.AnimationEditor;
using XEngine.Editor.Core;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.ParticleSystem;
using XEngine.Runtime.Rendering;
using XEngine.Vector;

namespace XEngine.Editor.GUI.Panels;

/// <summary>Replays the selected hierarchy in the Scene view without firing gameplay events.</summary>
public sealed class EffectsPreview2DWindow : DockPanel, IScriptReloadCleanup
{
    public override string Title => "2D Effects Preview";
    public override Float2 MinimumSize => new(354, 220);
    private readonly List<ParticleSystemComponent> _particles = [];
    private readonly List<EffectRibbon2D> _ribbons = [];
    private readonly List<BoneIK2D> _solvers = [];
    private readonly List<AnimationClip> _clips = [];
    private GameObject? _root;
    private int _clip, _frame, _goal;
    private bool _playing, _continuous;
    private float _speed = 1;
    private double _fraction;
    private long _tick;
    private const int MaxFrame = 60 * 60;

    [MenuItem("Window/2D/Effects Preview", priority: 42)]
    static void Open() => EditorApplication.Instance?.OpenPanel(typeof(EffectsPreview2DWindow));

    public override void OnClosed() => Release();
    public void OnScriptReloadCleanup() => Release();

    private void Release()
    {
        AnimationClipWindow.PublishContinuousPresent(false, ref _continuous);
        _playing = false;
        if (_root == null) return;
        if (AnimationPreviewSession.Instance.Target == _root) AnimationPreviewSession.Instance.Stop();
        for (int i = 0; i < _particles.Count; i++)
        {
            var ps = _particles[i];
            if (ps.IsDisposed) continue;
            ps.PreviewControlled = false;
            ps.Stop();
        }
        for (int i = 0; i < _ribbons.Count; i++)
        {
            var fx = _ribbons[i];
            if (fx.IsDisposed) continue;
            fx.PreviewControlled = false;
            fx.Clear();
        }
        _particles.Clear();
        _ribbons.Clear();
        _solvers.Clear();
        _clips.Clear();
        _root = null;
        _frame = _goal = _clip = 0;
    }

    internal void Bind(GameObject go)
    {
        Release();
        _root = go;
        foreach (var c in go.GetComponentsInChildren<MonoBehaviour>())
        {
            if (!c.Enabled) continue;
            switch (c)
            {
                case ParticleSystemComponent ps: _particles.Add(ps); ps.PreviewControlled = true; break;
                case EffectRibbon2D fx: _ribbons.Add(fx); fx.PreviewControlled = true; break;
                case BoneIK2D ik: _solvers.Add(ik); break;
                case IAnimationClipSource source when c.GameObject == go:
                    foreach (var item in source.GetAnimationClips())
                        if (item.Res is { IsDisposed: false } clip) _clips.Add(clip);
                    break;
            }
        }
        Reset();
    }

    private void Sample(int frame)
    {
        if (_clips.Count == 0) return;
        var clip = _clips[_clip];
        float seconds = frame / 60f;
        if (clip.Duration > 0 && clip.Wrap == AnimationWrapMode.Loop) seconds %= clip.Duration;
        AnimationPreviewSession.Instance.Sync(clip, MathF.Min(clip.Duration, seconds), _root);
        for (int i = 0; i < _solvers.Count; ++i)
            if (!_solvers[i].IsDisposed) _solvers[i].LateUpdate();
    }

    private void Reset()
    {
        _frame = _goal = 0;
        _fraction = 0;
        Sample(0);
        foreach (var ps in _particles)
            if (!ps.IsDisposed) { ps.Stop(); ps.Play(); ps.Pause(); }
        foreach (var fx in _ribbons)
            if (!fx.IsDisposed) { fx.Clear(); fx.Step(0); }
    }

    internal void Seek(int frame)
    {
        _playing = false;
        if (frame < _frame) Reset();
        _goal = Math.Clamp(frame, 0, MaxFrame);
    }

    // Cap replay work per repaint, including when seeking backwards through a long clip.
    internal void AdvancePreview()
    {
        for (int i = 0; i < 24 && _frame < _goal; ++i)
        {
            Sample(++_frame);
            foreach (var ps in _particles) if (!ps.IsDisposed) ps.StepPreview();
            foreach (var fx in _ribbons) if (!fx.IsDisposed) fx.Step(1f / 60);
        }
    }

    public override void OnGUI(Paper paper, float width, float height)
    {
        if (Application.IsPlaying || Selection.ActiveObject is not GameObject { IsDisposed: false } go)
        {
            Release();
            Origami.Label(paper, "fx_hint", "Select an actor in Edit mode. Preview appears in Scene.").Show();
            return;
        }
        if (_root != go)
        {
            Release();
            Origami.Button(paper, "fx_bind", "Preview selected hierarchy", () => Bind(go)).Show();
            return;
        }
        using (paper.Row("fx_row").Height(25).ChildLeft(4).Enter())
        {
            Origami.Button(paper, "fx_play", _playing ? "Pause" : "Play", () =>
            {
                _tick = Stopwatch.GetTimestamp();
                _playing = !_playing;
            }).Width(65).Show();
            Origami.Button(paper, "fx_step", "+1", () => Seek(_frame + 1)).Width(48).Show();
            Origami.Button(paper, "fx_back", "-1", () => Seek(_frame - 1)).Width(48).Show();
            Origami.Button(paper, "fx_reset", "Restart", Reset).Width(76).Show();
            Origami.Button(paper, "fx_stop", "Exit", Release).Width(60).Show();
        }
        if (_clips.Count > 0)
            Origami.Button(paper, "fx_clip", "Clip   " + _clips[_clip].Name, () =>
            {
                _clip = (_clip + 1) % _clips.Count;
                Reset();
            }).Show();
        using (paper.Row("fx_seek").Height(25).ChildLeft(5).Enter())
        {
            Origami.Label(paper, "fx_frame", "Frame  /  60 Hz").Show();
            Origami.NumericField<int>(paper, "fx_time", _goal, Seek).Width(70).Show();
            Origami.Label(paper, "fx_rate", "Speed").Show();
            Origami.NumericField<float>(paper, "fx_speed", _speed, v => _speed = Math.Clamp(v, .1f, 4)).Width(60).Show();
        }
        if (_playing)
        {
            long now = Stopwatch.GetTimestamp();
            _fraction += Math.Min(.1, Stopwatch.GetElapsedTime(_tick, now).TotalSeconds) * 60 * _speed;
            _tick = now;
            _goal = Math.Min(MaxFrame, _goal + (int)_fraction);
            _fraction -= (int)_fraction;
            if (_goal == MaxFrame) _playing = false;
        }
        AdvancePreview();
        AnimationClipWindow.PublishContinuousPresent(_playing || _frame < _goal, ref _continuous);
        int alive = 0, casts = 0, hits = 0;
        foreach (var ps in _particles)
            if (!ps.IsDisposed)
            {
                alive += ps.ParticleCount;
                casts += ps.Collision.CastCount2D;
                hits += ps.Collision.CollidedSeeds.Count;
            }
        var stats = RenderStats.Last;
        Origami.Label(paper, "fx_counts", $"Frame {_frame}   Particles {alive}   Casts {casts}   Hits {hits}").Show();
        Origami.Label(paper, "fx_gpu", $"All views   Batches {stats.SpriteParticleBatches}   Ribbon vertices {stats.EffectVertices2D}").Show();
        Origami.Label(paper, "fx_note", "Physics needs registered colliders. Set Random Seed for repeatable scrubbing.").Show();
    }
}
