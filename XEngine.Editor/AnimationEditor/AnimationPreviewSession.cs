// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;

using XEngine.Animation;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.SceneView;
using XEngine.Playables;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Editor.AnimationEditor;

/// <summary>
/// Edit-mode scene preview of an <see cref="AnimationClip"/> on the selected
/// <see cref="Animator"/> / <see cref="SkinnedMeshRenderer"/> hierarchy (M22).
/// Samples through the existing <see cref="Animator.EvaluateGraph"/> /
/// <see cref="AnimationClipPlayable"/> path (same as Inspector M17b), then restores
/// captured local TRS so the scene file is not dirtied.
/// </summary>
public sealed partial class AnimationPreviewSession
{
    public static AnimationPreviewSession Instance { get; } = new();

    struct BoneSnap
    {
        public Transform Transform;
        public Float3 Position;
        public Quaternion Rotation;
        public Float3 Scale;
    }

    readonly List<BoneSnap> _bind = new();
    GameObject? _target;
    AnimationClip? _clip;
    Animator? _animator;
    AnimationClipPlayable? _playable;
    readonly PlayableEventQueue.Isolation _events = new();

    // Sampling borrows Transform targets only. Never register this instance as a scene component:
    // the real Animator keeps its graph, state identities, reference pose and serialized settings.
    sealed class SamplingAnimator : Animator
    {
        public override void OnDispose() => OnDisable();
    }

    public bool IsActive => _target != null;
    public GameObject? Target => _target;
    public AnimationClip? Clip => _clip;

    /// <summary>
    /// Drive preview from the Animation window playhead. No-ops (and restores bind pose)
    /// when play mode is on, the clip is missing, or no suitable scene object is selected.
    /// </summary>
    public void Sync(AnimationClip? clip, float time, GameObject? root = null)
    {
        bool wasDirty = EditorSceneManager.IsDirty;
        try { SyncCore(clip, time, root); }
        finally { if (EditorSceneManager.IsDirty != wasDirty) EditorSceneManager.IsDirty = wasDirty; }
    }

    private void SyncCore(AnimationClip? clip, float time, GameObject? root)
    {
        if (Application.IsPlaying || clip == null || clip.IsDisposed || root is { IsDisposed: true }
            || _animator?.SkeletonRoot?.GameObject.IsDisposed == true)
        {
            Stop();
            return;
        }

        GameObject? target = root ?? FindPreviewTarget();
        if (target == null || target.IsDisposed)
        {
            Stop();
            return;
        }

        if (_target != target || _clip != clip)
        {
            Stop();
            try { Begin(target, clip); }
            catch { Stop(); throw; }
        }

        try { Sample(time); }
        catch { Stop(); throw; }
    }

    public void Stop()
    {
        if (_target == null)
            return;

        bool wasDirty = EditorSceneManager.IsDirty;
        using var events = _events.Enter();
        try
        {
            _animator?.Dispose();
        }
        finally
        {
            try { try { RestoreBindPose(); } finally { RestoreValues(); } }
            finally
            {
                _bind.Clear(); ClearValues();
                _target = null; _clip = null; _animator = null; _playable = null;
                // Assigning true publishes an edit version; restoring an unchanged flag must not.
                if (EditorSceneManager.IsDirty != wasDirty) EditorSceneManager.IsDirty = wasDirty;
            }
        }
    }

    public static GameObject? FindPreviewTarget()
    {
        GameObject? go = Selection.ActiveObject as GameObject;
        if (go == null)
        {
            var selected = Selection.Selected;
            for (int i = 0; i < selected.Count; i++)
            {
                if (selected[i] is GameObject g)
                {
                    go = g;
                    break;
                }
            }
        }
        if (go == null) return null;
        return AnimationWindowBinding.FindPreviewTarget(go);
    }

    void Begin(GameObject target, AnimationClip clip)
    {
        _target = target;
        _clip = clip;
        CaptureBindPose(target);
        CaptureValues(target, clip);
        var existing = target.GetComponent<Animator>();
        _animator = new SamplingAnimator
        {
            HideFlags = HideFlags.HideAndDontSave,
            PlayAutomatically = false, ApplyRootMotion = false, Wrap = AnimationWrapMode.ClampForever,
            Avatar = existing?.Avatar ?? default,
            SkeletonRoot = existing?.SkeletonRoot,
        };
        _animator.AttachToGameObject(target);
        using var events = _events.Enter();
        _animator.RebuildGraph();
        _playable = _animator.Play(clip);
        _playable.Speed = 0f;
        _playable.Wrap = AnimationWrapMode.ClampForever;
    }

    void Sample(float time)
    {
        if (_playable == null || _animator == null) return;
        using var events = _events.Enter();
        bool wasDirty = EditorSceneManager.IsDirty;
        if (time < 0f) time = 0f;
        try
        {
            _playable.SetTime(time);
            _animator.EvaluateGraph(0f);
        }
        finally
        {
            if (EditorSceneManager.IsDirty != wasDirty) EditorSceneManager.IsDirty = wasDirty;
        }
    }

    void CaptureBindPose(GameObject root)
    {
        _bind.Clear();
        CaptureRecursive(root);
    }

    void CaptureRecursive(GameObject go)
    {
        Transform t = go.Transform;
        _bind.Add(new BoneSnap
        {
            Transform = t,
            Position = t.LocalPosition,
            Rotation = t.LocalRotation,
            Scale = t.LocalScale,
        });
        var children = go.Children;
        for (int i = 0; i < children.Count; i++)
            CaptureRecursive(children[i]);
    }

    void RestoreBindPose()
    {
        for (int i = 0; i < _bind.Count; i++)
        {
            BoneSnap s = _bind[i];
            if (s.Transform == null || s.Transform.GameObject.IsDisposed) continue;
            s.Transform.LocalPosition = s.Position;
            s.Transform.LocalRotation = s.Rotation;
            s.Transform.LocalScale = s.Scale;
        }
    }
}
