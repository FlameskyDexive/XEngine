// This file is part of the XEngine Game Engine (com.xengine.timeline package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Playables;
using XEngine.Runtime;

namespace XEngine.Timeline;

/// <summary>Serialized track→target binding entry preserved across scene save/reload.</summary>
[Serializable]
public sealed class DirectorBindingEntry
{
    public int TrackIndex;
    public string TrackName = string.Empty;
    public EngineObject? Target;
}

/// <summary>
/// Drives a <see cref="PlayableGraph"/> from a <see cref="TimelineAsset"/> using a scrubable
/// <see cref="ManualClock"/>. On <see cref="RebuildGraph"/>, each track builds its subgraph + output
/// into the graph (an Animation track drives a bound Animator's pose; audio / activation / camera /
/// particle / signal / volume / control tracks drive their bound targets). Tracks bind to scene
/// objects via <see cref="SetBinding{T}"/> and persist through <see cref="_serializedBindings"/>.
/// </summary>
[AddComponentMenu("Cutscene/Playable Director")]
[ExecuteAlways]
public class PlayableDirector : MonoBehaviour
{
    /// <summary>The timeline asset to play.</summary>
    public AssetRef<TimelineAsset> Timeline;

    /// <summary>Wrap behaviour at the timeline's end.</summary>
    public DirectorWrapMode Wrap = DirectorWrapMode.Hold;

    [SerializeField] private List<DirectorBindingEntry> _serializedBindings = new();

    private PlayableGraph? _graph;
    private ManualClock? _clock;
    private bool _playing;
    private readonly Dictionary<TimelineTrack, object> _bindings = new();

    public IReadOnlyList<DirectorBindingEntry> SerializedBindings => _serializedBindings;
    public bool IsPlaying => _playing;

    /// <summary>The director's playhead time in seconds. Set to scrub, then call <see cref="Evaluate"/>.</summary>
    public double Time
    {
        get => _clock?.CurrentTime ?? 0d;
        set
        {
            if (_clock == null) EnsureGraph();
            if (_clock != null) _clock.CurrentTime = value < 0d ? 0d : value;
        }
    }

    public double Duration => _clock?.Duration ?? -1d;

    public override void OnEnable() => RebuildGraph();

    public override void OnDisable()
    {
        _graph?.Destroy();
        _graph = null;
        _clock = null;
        _playing = false;
    }

    public override void Update()
    {
        if (!_playing || _graph == null) return;
        Step(XEngine.Runtime.Time.DeltaTime);
    }

    /// <summary>Advances the director deterministically by <paramref name="deltaTime"/> seconds.</summary>
    public void Step(double deltaTime)
    {
        EnsureGraph();
        if (_graph == null) return;
        _graph.Evaluate((float)(deltaTime < 0d ? 0d : deltaTime));
        if (Wrap == DirectorWrapMode.None && Duration > 0d && Time >= Duration)
            _playing = false;
    }

    public void Play()
    {
        EnsureGraph();
        if (Wrap == DirectorWrapMode.None && Duration > 0d && Time >= Duration)
            Time = 0d;
        _playing = true;
    }

    public void Pause() => _playing = false;

    public void Stop()
    {
        _playing = false;
        if (_clock != null) _clock.CurrentTime = 0d;
        _graph?.Sample();
    }

    /// <summary>Evaluate the graph at the current playhead without advancing (scrub / edit-mode preview).</summary>
    public void Evaluate()
    {
        EnsureGraph();
        _graph?.Sample();
    }

    /// <summary>Binds <paramref name="target"/> to <paramref name="track"/> (the Animator/AudioSource/GameObject/etc. the track drives).</summary>
    public void SetBinding<T>(TimelineTrack track, T? target) where T : class
    {
        if (target == null) _bindings.Remove(track);
        else _bindings[track] = target;

        TimelineAsset? ta = Timeline.Res;
        int trackIndex = ta != null ? ta.Tracks.IndexOf(track) : -1;
        if (trackIndex < 0) return;

        for (int i = _serializedBindings.Count - 1; i >= 0; i--)
        {
            if (_serializedBindings[i].TrackIndex == trackIndex)
                _serializedBindings.RemoveAt(i);
        }

        if (target is EngineObject engineObj)
        {
            _serializedBindings.Add(new DirectorBindingEntry
            {
                TrackIndex = trackIndex,
                TrackName = track.Name ?? string.Empty,
                Target = engineObj,
            });
        }
    }

    /// <summary>Rehydrates runtime track bindings from <see cref="_serializedBindings"/>.</summary>
    public void RestoreSerializedBindings()
    {
        TimelineAsset? ta = Timeline.Res;
        if (ta == null || _serializedBindings.Count == 0) return;
        for (int i = 0; i < _serializedBindings.Count; i++)
        {
            DirectorBindingEntry entry = _serializedBindings[i];
            if (entry.Target == null) continue;
            if (entry.TrackIndex >= 0 && entry.TrackIndex < ta.Tracks.Count)
            {
                TimelineTrack track = ta.Tracks[entry.TrackIndex];
                if (!_bindings.ContainsKey(track))
                    _bindings[track] = entry.Target;
            }
        }
    }

    /// <summary>Returns the binding for <paramref name="track"/> as <typeparamref name="T"/>, or null.</summary>
    public T? GetBinding<T>(TimelineTrack track) where T : class
        => _bindings.TryGetValue(track, out object? t) ? t as T : null;

    /// <summary>Untyped binding lookup for the Timeline window and Inspector.</summary>
    public object? GetBinding(TimelineTrack track)
        => _bindings.TryGetValue(track, out object? t) ? t : null;

    /// <summary>Rebuilds the graph + clock from the current <see cref="Timeline"/> asset and its tracks.</summary>
    public void RebuildGraph()
    {
        _graph?.Destroy();
        _clock = new ManualClock();
        TimelineAsset? ta = Timeline.Res;
        RestoreSerializedBindings();
        if (ta != null && ta.Duration > 0d)
            _clock.Duration = ta.Duration;
        _clock.Wrap = Wrap switch
        {
            DirectorWrapMode.Loop => ClockWrapMode.Loop,
            _ => ClockWrapMode.Clamp, // Hold and None both clamp; None stops in Update
        };
        _graph = new PlayableGraph(_clock);

        if (ta != null)
        {
            var tracks = ta.Tracks;
            for (int i = 0; i < tracks.Count; i++)
                tracks[i].BuildInto(_graph, this);
        }
    }

    private void EnsureGraph() { if (_graph == null) RebuildGraph(); }
}
