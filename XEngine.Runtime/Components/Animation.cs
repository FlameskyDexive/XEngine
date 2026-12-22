// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

using XEngine.Animation;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>
/// Plays AnimationClips by driving bone Transforms, blend shapes, generic property curves,
/// sprite frame tracks, and clip-authored events in the hierarchy.
/// Simple legacy-style animation one clip at a time.
/// Bones are found by path from the hierarchy root (e.g. "Armature/Hips/Spine").
/// Paths match those stored in AnimationClip.AnimBone.BoneName.
/// </summary>
[AddComponentMenu("Animation/Animation")]
[ComponentIcon("\uf008")] // Film
public class AnimationComponent : MonoBehaviour
{
    /// <summary>Default animation clip to play on start.</summary>
    public AssetRef<AnimationClip> DefaultClip;

    /// <summary>All available animation clips for this model.</summary>
    public List<AssetRef<AnimationClip>> Clips = new();

    /// <summary>Auto-play the default clip on enable.</summary>
    public bool PlayAutomatically = true;

    /// <summary>Playback speed multiplier.</summary>
    public float Speed = 1f;

    /// <summary>Whether the current animation is playing.</summary>
    [NonSerialized] public bool IsPlaying;

    /// <summary>Current playback time in seconds.</summary>
    [NonSerialized] public float Time;

    /// <summary>The currently playing clip.</summary>
    [NonSerialized] public AnimationClip? CurrentClip;

    // Bone path → Transform lookup (cached on first use)
    [System.NonSerialized] private Dictionary<string, Transform>? _boneCache;

    // Renderer-path → SkinnedMeshRenderer lookup for blend-shape tracks (cached on first use)
    [System.NonSerialized] private Dictionary<string, SkinnedMeshRenderer?>? _blendShapeTargets;

    // The root the bone cache (and blend-shape paths) are resolved against. A blend-shape track
    // path of "" targets this root itself (e.g. a single-mesh model whose root is the mesh node).
    [System.NonSerialized] private Transform? _boneCacheRoot;

    // Cold-bound slots for GenericCurves, SpriteTracks, and clip-authored Events (0 alloc per frame).
    [System.NonSerialized] private AnimationClip? _boundClip;
    [System.NonSerialized] private GenericCurveBinder.Slot[]? _genericSlots;
    [System.NonSerialized] private GenericCurveBinder.SpriteSlot[]? _spriteSlots;
    [System.NonSerialized] private AnimationClipEvent[]? _clipEvents;

    // Set when PlayAutomatically wanted to start but the clip was still streaming in (async
    // loading); Update starts it once the clip arrives.
    [System.NonSerialized] private bool _pendingAutoPlay;

    public override void OnEnable()
    {
        _boneCache = null; // Force rebuild on enable
        _blendShapeTargets = null;
        _boundClip = null;
        _genericSlots = null;
        _spriteSlots = null;
        _clipEvents = null;

        if (PlayAutomatically)
        {
            var clip = ResolveAutoPlayClip();
            if (clip != null)
                Play(clip);
            else
                _pendingAutoPlay = true; // clip still streaming in defer to Update
        }
    }

    /// <summary>The clip PlayAutomatically should start: the default clip, else the first clip.</summary>
    private AnimationClip? ResolveAutoPlayClip()
    {
        var clip = DefaultClip.Res;
        // CollectionsMarshal.AsSpan: List<T>'s indexer would copy the value-type element, so
        // AssetRef.Res's internal caching would mutate a throwaway copy and never actually stick.
        if (clip == null && Clips.Count > 0)
            clip = CollectionsMarshal.AsSpan(Clips)[0].Res;
        return clip;
    }

    public override void Update()
    {
        // Deferred auto-play: the clip was still streaming in at OnEnable; start it now.
        if (_pendingAutoPlay)
        {
            var clip = ResolveAutoPlayClip();
            if (clip != null)
            {
                _pendingAutoPlay = false;
                Play(clip);
            }
        }

        if (!IsPlaying || CurrentClip == null) return;

        float duration = CurrentClip.Duration;
        if (duration <= 0f)
        {
            ApplyPose(CurrentClip, 0f);
            return;
        }

        float prevTime = Time;
        float unwrapped = prevTime + XEngine.Runtime.Time.DeltaTime * Speed;
        Time = unwrapped;

        // Handle wrap mode
        switch (CurrentClip.Wrap)
        {
            case AnimationWrapMode.Once:
                if (Time >= duration)
                {
                    Time = duration;
                    IsPlaying = false;
                }
                else if (Time < 0f)
                {
                    Time = 0f;
                    IsPlaying = false;
                }
                break;
            case AnimationWrapMode.Loop:
                Time %= duration;
                if (Time < 0f)
                    Time += duration;
                break;
            case AnimationWrapMode.PingPong:
            {
                float absT = MathF.Abs(Time);
                float cycle = absT / duration;
                int wholeCycles = (int)cycle;
                float frac = cycle - wholeCycles;
                Time = (wholeCycles % 2 == 0) ? frac * duration : (1f - frac) * duration;
                break;
            }
            case AnimationWrapMode.ClampForever:
                if (Time >= duration)
                    Time = duration;
                else if (Time < 0f)
                    Time = 0f;
                break;
        }

        ApplyPose(CurrentClip, Time);
        FireEvents(CurrentClip, prevTime, Time, unwrapped, duration);
    }

    /// <summary>Play a specific animation clip from the beginning.</summary>
    public void Play(AnimationClip clip)
    {
        CurrentClip = clip;
        Time = 0f;
        IsPlaying = true;
        if (!ReferenceEquals(_boundClip, clip))
            InvalidateClipBindings();
    }

    /// <summary>Play a clip by name (searches the Clips list).</summary>
    public void Play(string clipName)
    {
        // foreach over List<T> copies each element by value - .Res's caching would mutate the
        // throwaway copy and never stick, so use CollectionsMarshal to resolve against the real
        // backing elements (same reasoning as the DefaultClip.Res resolve above).
        var clips = CollectionsMarshal.AsSpan(Clips);
        for (int i = 0; i < clips.Length; i++)
        {
            var clip = clips[i].Res;
            if (clip != null && clip.Name == clipName)
            {
                Play(clip);
                return;
            }
        }
        Debug.LogWarning($"[Animation] Clip '{clipName}' not found.");
    }

    /// <summary>Stop playback and reset to the beginning.</summary>
    public void Stop()
    {
        IsPlaying = false;
        Time = 0f;
    }

    /// <summary>Pause playback at the current time.</summary>
    public void Pause() => IsPlaying = false;

    /// <summary>Resume playback from the current time.</summary>
    public void Resume() => IsPlaying = true;

    /// <summary>Samples the active clip at <paramref name="time"/> immediately (bones, blend shapes, generic curves, sprites).</summary>
    public void Sample(float time)
    {
        if (CurrentClip == null)
            return;
        Time = time;
        ApplyPose(CurrentClip, time);
    }

    private void InvalidateClipBindings()
    {
        _boundClip = null;
        _genericSlots = null;
        _spriteSlots = null;
        _clipEvents = null;
    }

    private void EnsureClipBindings(AnimationClip clip)
    {
        if (ReferenceEquals(_boundClip, clip))
            return;

        Transform root = Transform;
        _boundClip = clip;
        _genericSlots = GenericCurveBinder.Bind(clip, root);
        _spriteSlots = GenericCurveBinder.BindSprites(clip, root);
        _clipEvents = AnimationEventBinder.Bind(clip, root);
    }

    private void ApplyPose(AnimationClip clip, float time)
    {
        EnsureClipBindings(clip);

        if (clip.Bones.Count > 0 || clip.BlendShapes.Count > 0)
        {
            EnsureBoneCache();
            if (_boneCache != null && _boneCache.Count > 0)
            {
                for (int i = 0; i < clip.Bones.Count; i++)
                {
                    AnimationClip.AnimBone animBone = clip.Bones[i];
                    if (!_boneCache.TryGetValue(animBone.BoneName, out Transform? bone) || bone == null)
                        continue;

                    bone.LocalPosition = animBone.EvaluatePositionAt(time);
                    bone.LocalRotation = animBone.EvaluateRotationAt(time);
                    bone.LocalScale = animBone.EvaluateScaleAt(time);
                }
            }

            ApplyBlendShapes(clip, time);
        }

        GenericCurveBinder.Slot[]? gen = _genericSlots;
        if (gen != null && gen.Length > 0)
            GenericCurveBinder.Apply(gen, time);

        GenericCurveBinder.SpriteSlot[]? sprites = _spriteSlots;
        if (sprites != null && sprites.Length > 0)
            GenericCurveBinder.ApplySprites(sprites, time);
    }

    private void FireEvents(AnimationClip clip, float prevTime, float curTime, float unwrappedTime, float duration)
    {
        AnimationClipEvent[]? events = _clipEvents;
        if (events == null || events.Length == 0 || duration <= 0f)
            return;

        double prevNorm = prevTime / (double)duration;
        double curNorm = curTime / (double)duration;

        if (curNorm >= prevNorm)
        {
            FireInRange(events, prevNorm, curNorm);
        }
        else if (unwrappedTime >= prevTime && clip.Wrap == AnimationWrapMode.Loop)
        {
            FireInRange(events, prevNorm, 1.0);
            FireInRange(events, 0.0, curNorm);
        }
    }

    private static void FireInRange(AnimationClipEvent[] events, double fromNorm, double toNorm)
    {
        const double boundaryEpsilon = 1e-5;
        int n = events.Length;
        for (int i = 0; i < n; i++)
        {
            AnimationClipEvent e = events[i];
            if (e.NormalizedTime > fromNorm + boundaryEpsilon
                && e.NormalizedTime <= toNorm + boundaryEpsilon)
                e.Callback?.Invoke();
        }
    }

    private void ApplyBlendShapes(AnimationClip clip, float time)
    {
        if (clip.BlendShapes.Count == 0) return;
        _blendShapeTargets ??= new Dictionary<string, SkinnedMeshRenderer?>();

        foreach (var track in clip.BlendShapes)
        {
            if (!_blendShapeTargets.TryGetValue(track.Path, out SkinnedMeshRenderer? smr))
            {
                // Resolve the renderer once. An empty path targets the cache root itself; otherwise
                // look it up via the bone-path cache (same relative-path convention).
                Transform? target = string.IsNullOrEmpty(track.Path)
                    ? _boneCacheRoot
                    : (_boneCache != null && _boneCache.TryGetValue(track.Path, out Transform? t) ? t : null);
                smr = target?.GameObject.GetComponent<SkinnedMeshRenderer>();
                _blendShapeTargets[track.Path] = smr;
            }
            smr?.SetBlendShapeWeight(track.ShapeName, track.EvaluateAt(time));
        }
    }

    private void EnsureBoneCache()
    {
        if (_boneCache != null) return;
        _boneCache = new Dictionary<string, Transform>();

        // Find the correct search root try ancestors until bone paths resolve.
        // This handles reparenting (model placed under another GO).
        Transform root = FindBoneCacheRoot();
        _boneCacheRoot = root;

        // Cache all descendants by their relative path from root (excluding root's name)
        foreach (var child in root.GameObject.Children)
            CacheBonesRecursive(child.Transform, "");
    }

    private Transform FindBoneCacheRoot()
    {
        // Walk up to absolute root
        Transform root = Transform;
        while (root.Parent != null) root = root.Parent;

        // If the clip has bones, verify the first bone path resolves from this root
        var clip = CurrentClip ?? DefaultClip.Res;
        if (clip != null && clip.Bones.Count > 0)
        {
            string testPath = clip.Bones[0].BoneName;
            // Try each ancestor from top down until the path resolves
            var ancestors = new List<Transform>();
            Transform current = Transform;
            while (current != null) { ancestors.Add(current); current = current.Parent; }

            for (int i = ancestors.Count - 1; i >= 0; i--)
            {
                // Build cache from this ancestor and check if test path exists
                foreach (var child in ancestors[i].GameObject.Children)
                {
                    if (child.Name == testPath.Split('/')[0])
                        return ancestors[i];
                }
            }
        }

        return root;
    }

    private void CacheBonesRecursive(Transform t, string parentPath)
    {
        string path = string.IsNullOrEmpty(parentPath)
            ? t.GameObject.Name
            : parentPath + "/" + t.GameObject.Name;

        // Don't overwrite first occurrence wins
        _boneCache.TryAdd(path, t);

        foreach (var child in t.GameObject.Children)
            CacheBonesRecursive(child.Transform, path);
    }
}
