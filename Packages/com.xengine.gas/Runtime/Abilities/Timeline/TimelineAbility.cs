// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>
/// Data-driven frame-accurate combat skill asset persisted as Echo text.
/// Authored visually in the GAS Timeline Ability Editor or constructed in C#.
/// </summary>
[CreateAssetMenu("GAS/Timeline Ability")]
public sealed class TimelineAbilityAsset : AbilityAsset
{
    [TabGroup("Ability", "Timeline")]
    [Range(1f, 1000f)]
    public int FrameRate = 30;

    [TabGroup("Ability", "Timeline")]
    [Min(1f)]
    public int TotalFrames = 30;

    [TabGroup("Ability", "Timeline")]
    public bool ManualEndAbility;

    [TabGroup("Ability", "Timeline")]
    [Tooltip("Optional attribute (e.g. Combat.AttackSpeed) that scales timeline playback speed.")]
    public AttributeRef SpeedScaleAttribute;

    [TabGroup("Ability", "Timeline")]
    [Tooltip("Optional ability name automatically force-activated when this timeline finishes normally.")]
    public string AutoNextAbilityName = "";

    [TabGroup("Ability", "Timeline")]
    public List<TimelineTimeScaleWindow> TimeScaleWindows = new();

    [TabGroup("Ability", "Timeline")]
    [ListDrawerSettings(ShowItemCount = true)]
    public List<TimelineAbilityTrack> Tracks = new();

    public float DurationSeconds => FrameRate > 0 ? (float)TotalFrames / FrameRate : 1f;

    public override GameplayAbility CreateAbility() => new TimelineAbility(this);

    public override void OnValidate()
    {
        base.OnValidate();
        Tracks ??= new List<TimelineAbilityTrack>();
        TimeScaleWindows ??= new List<TimelineTimeScaleWindow>();
        if (FrameRate < 1) FrameRate = 1;
        if (FrameRate > 1000) FrameRate = 1000;
        if (TotalFrames < 1) TotalFrames = 1;
    }
}

/// <summary>Runtime <see cref="GameplayAbility"/> driving a <see cref="TimelineAbilityAsset"/>.</summary>
public sealed class TimelineAbility : GameplayAbility
{
    public TimelineAbility(TimelineAbilityAsset asset) : base(asset)
    {
        FrameRate = asset.FrameRate;
        TotalFrames = asset.TotalFrames;
        ManualEndAbility = asset.ManualEndAbility;
        SpeedScaleAttribute = asset.SpeedScaleAttribute;
        AutoNextAbilityName = asset.AutoNextAbilityName ?? string.Empty;
        TimeScaleWindows = asset.TimeScaleWindows != null
            ? new List<TimelineTimeScaleWindow>(asset.TimeScaleWindows)
            : new List<TimelineTimeScaleWindow>();
        Tracks = asset.Tracks ?? new List<TimelineAbilityTrack>();
    }

    public TimelineAbility(string name, int totalFrames = 30, int frameRate = 30, bool manualEnd = false)
        : base(name)
    {
        TotalFrames = Math.Max(1, totalFrames);
        FrameRate = Math.Clamp(frameRate, 1, 1000);
        ManualEndAbility = manualEnd;
        AutoNextAbilityName = string.Empty;
        TimeScaleWindows = new List<TimelineTimeScaleWindow>();
        Tracks = new List<TimelineAbilityTrack>();
    }

    public int FrameRate { get; set; }
    public int TotalFrames { get; set; }
    public bool ManualEndAbility { get; set; }
    public AttributeRef SpeedScaleAttribute { get; set; }
    public string AutoNextAbilityName { get; set; }
    public List<TimelineTimeScaleWindow> TimeScaleWindows { get; }
    public List<TimelineAbilityTrack> Tracks { get; }

    public override AbilitySpec CreateSpec(IAbilitySystemComponent owner)
        => new TimelineAbilitySpec(this, owner);
}

/// <summary>Per-actor runtime spec and deterministic frame player for <see cref="TimelineAbility"/>.</summary>
public sealed class TimelineAbilitySpec : AbilitySpec<TimelineAbility>
{
    private readonly struct ActiveBuffEntry
    {
        public readonly SelfBuffClip Clip;
        public readonly ActiveGameplayEffectHandle Handle;

        public ActiveBuffEntry(SelfBuffClip clip, ActiveGameplayEffectHandle handle)
        {
            Clip = clip;
            Handle = handle;
        }
    }

    private readonly struct ActiveOngoingEntry
    {
        public readonly OngoingTaskClip Clip;
        public readonly OngoingAbilityTask Task;

        public ActiveOngoingEntry(OngoingTaskClip clip, OngoingAbilityTask task)
        {
            Clip = clip;
            Task = task;
        }
    }

    private readonly List<IAbilitySystemComponent> _targetScratch = new(16);
    private readonly List<ActiveBuffEntry> _activeBuffs = new(4);
    private readonly List<ActiveOngoingEntry> _activeTasks = new(4);
    private readonly List<DurationalCueClip> _activeCues = new(4);

    private double _frameAccumulator;
    private int _currentFrame = -1;

    public TimelineAbilitySpec(TimelineAbility ability, IAbilitySystemComponent owner)
        : base(ability, owner)
    {
    }

    internal AttackWindow2D? GetCombo(int input)
    {
        if (input < 0 || Owner.HitStopRemaining > 0) return null;
        for (int i = _activeTasks.Count - 1; i >= 0; --i)
        {
            var entry = _activeTasks[i];
            if (entry.Task is not AttackWindow2D action) continue;
            int local = _currentFrame - entry.Clip.StartFrame;
            return local >= action.ComboStart && local < action.ComboEnd && action.ComboInput == input &&
                !string.IsNullOrEmpty(action.NextCombo) ? action : null;
        }
        return null;
    }

    public int CurrentFrame => _currentFrame;
    public int TotalFrames => TypedAbility.TotalFrames;
    public float NormalizedProgress => TypedAbility.TotalFrames > 0 ? Math.Clamp((float)(_currentFrame + 1) / TypedAbility.TotalFrames, 0f, 1f) : 1f;

    protected override void OnActivate(in AbilityActivationContext context)
    {
        _frameAccumulator = 0f;
        _currentFrame = -1;
        _activeBuffs.Clear();
        _activeTasks.Clear();
        _activeCues.Clear();

        // Execute frame 0 immediately on activation so wind-up animations/cues have zero 1-frame lag.
        StepFrame(0, 0f);
    }

    protected override void OnTick(float deltaTime)
    {
        if (deltaTime <= 0f)
            return;

        float speedScale = ResolveSpeedScale();
        double frameDuration = 1.0 / Math.Max(1, TypedAbility.FrameRate);
        _frameAccumulator += (double)deltaTime * speedScale;

        // Tick ongoing clips each simulation step.
        TickActiveClips(deltaTime * speedScale);

        const double epsilon = 1e-7;
        while (IsActive && _frameAccumulator + epsilon >= frameDuration)
        {
            _frameAccumulator = Math.Max(0.0, _frameAccumulator - frameDuration);
            int nextFrame = _currentFrame + 1;

            if (nextFrame >= TypedAbility.TotalFrames)
            {
                CloseAllActiveClips(wasCancelled: false);
                if (!TypedAbility.ManualEndAbility)
                {
                    string autoNext = TypedAbility.AutoNextAbilityName;
                    AbilityActivationContext savedCtx = CurrentContext;
                    EndAbility();
                    if (!string.IsNullOrEmpty(autoNext))
                        Owner.Abilities.TryForceActivateAbility(autoNext, in savedCtx, cancelActive: true);
                }
                return;
            }

            StepFrame(nextFrame, (float)frameDuration);
            if (IsActive && Owner.Abilities.ConsumeCombo(this, deltaTime - (float)(_frameAccumulator / Math.Max(.000001, speedScale))))
                return;
            if (Owner.HitStopRemaining > 0f)
            {
                // A contact on this frame freezes the current pose, even during a catch-up tick.
                _frameAccumulator = 0;
                return;
            }
        }
    }

    protected override void OnEnd()
    {
        CloseAllActiveClips(wasCancelled: false);
    }

    protected override void OnCancel()
    {
        CloseAllActiveClips(wasCancelled: true);
    }

    private float ResolveSpeedScale()
    {
        float scale = 1f;
        AttributeRef attrRef = TypedAbility.SpeedScaleAttribute;
        if (attrRef.IsValid && Owner.Attributes.TryGetAttribute(in attrRef, out GameplayAttribute? attr) && attr != null && attr.CurrentValue > 0.05f)
            scale = attr.CurrentValue;

        List<TimelineTimeScaleWindow> windows = TypedAbility.TimeScaleWindows;
        int count = windows.Count;
        if (count > 0)
        {
            float elapsed = ElapsedActiveSeconds;
            for (int i = 0; i < count; i++)
            {
                TimelineTimeScaleWindow w = windows[i];
                if (w != null && w.Scale > 0.05f && elapsed >= w.StartSeconds && (w.EndSeconds <= 0f || elapsed <= w.EndSeconds))
                {
                    scale *= w.Scale;
                    break;
                }
            }
        }
        return scale;
    }

    private void StepFrame(int frame, float stepDelta)
    {
        _currentFrame = frame;

        // 1. Close any clips whose EndFrame <= current frame.
        CloseFinishedClipsAtFrame(frame);

        // 2. Process all tracks in authored order.
        List<TimelineAbilityTrack> tracks = TypedAbility.Tracks;
        for (int t = 0; t < tracks.Count && IsActive; t++)
        {
            TimelineAbilityTrack track = tracks[t];
            if (track == null || track.Muted)
                continue;

            switch (track)
            {
                case InstantTaskTrack instantTasks:
                    ProcessInstantTasks(instantTasks, frame);
                    break;
                case OngoingTaskTrack ongoingTasks:
                    ProcessOngoingTasksStart(ongoingTasks, frame);
                    break;
                case SelfBuffTrack selfBuffs:
                    ProcessSelfBuffsStart(selfBuffs, frame);
                    break;
                case ReleaseEffectTrack releaseEffects:
                    ProcessReleaseEffects(releaseEffects, frame);
                    break;
                case InstantCueTrack instantCues:
                    ProcessInstantCues(instantCues, frame);
                    break;
                case DurationalCueTrack durationalCues:
                    ProcessDurationalCuesStart(durationalCues, frame);
                    break;
            }
        }

        // A slow render frame can cross an entire melee window. Sample each authored pose.
        for (int i = 0; i < _activeTasks.Count && IsActive; i++)
        {
            var entry = _activeTasks[i];
            entry.Task.OnFrame(this, frame, entry.Clip.StartFrame, entry.Clip.EndFrame);
        }
    }

    private void ProcessInstantTasks(InstantTaskTrack track, int frame)
    {
        for (int i = 0; i < track.Marks.Count && IsActive; i++)
        {
            InstantTaskMark mark = track.Marks[i];
            if (mark == null || mark.Frame != frame)
                continue;
            for (int k = 0; k < mark.Tasks.Count && IsActive; k++)
                mark.Tasks[k]?.Execute(this, frame);
        }
    }

    private void ProcessOngoingTasksStart(OngoingTaskTrack track, int frame)
    {
        for (int i = 0; i < track.Clips.Count && IsActive; i++)
        {
            OngoingTaskClip clip = track.Clips[i];
            if (clip?.Task == null || clip.StartFrame != frame)
                continue;
            // Register before startup. A frame-zero animation event may cancel synchronously.
            _activeTasks.Add(new ActiveOngoingEntry(clip, clip.Task));
            clip.Task.OnStart(this, clip.StartFrame, clip.EndFrame);
        }
    }

    private void ProcessSelfBuffsStart(SelfBuffTrack track, int frame)
    {
        for (int i = 0; i < track.Clips.Count && IsActive; i++)
        {
            SelfBuffClip clip = track.Clips[i];
            if (clip == null || clip.StartFrame != frame)
                continue;

            GameplayEffect? buff = clip.RuntimeBuff;
            if (buff == null && clip.BuffAsset.Res is { IsDisposed: false } asset)
                buff = asset.ToRuntimeEffect();
            if (buff == null)
                continue;

            ActiveGameplayEffectHandle handle = Owner.ApplyGameplayEffectToSelf(buff, Level, Owner.MakeEffectContext(this));
            if (handle.IsValid)
                _activeBuffs.Add(new ActiveBuffEntry(clip, handle));
        }
    }

    private void ProcessReleaseEffects(ReleaseEffectTrack track, int frame)
    {
        for (int i = 0; i < track.Marks.Count && IsActive; i++)
        {
            ReleaseEffectMark mark = track.Marks[i];
            if (mark == null || mark.Frame != frame || mark.TargetCatcher == null)
                continue;

            _targetScratch.Clear();
            mark.TargetCatcher.CatchTargets(Owner, CurrentContext.Target, _targetScratch);

            for (int targetIdx = 0; targetIdx < _targetScratch.Count && IsActive; targetIdx++)
            {
                IAbilitySystemComponent target = _targetScratch[targetIdx];

                for (int e = 0; e < mark.RuntimeEffects.Count; e++)
                    ApplyReleaseEffect(mark.RuntimeEffects[e], mark.SetByCallerValues, target);

                for (int a = 0; a < mark.EffectAssets.Count; a++)
                {
                    GameplayEffectAsset? asset = mark.EffectAssets[a].Res;
                    if (asset is not null && !asset.IsDisposed)
                        ApplyReleaseEffect(asset.ToRuntimeEffect(), mark.SetByCallerValues, target);
                }
            }

            _targetScratch.Clear();
        }
    }

    private void ApplyReleaseEffect(
        GameplayEffect? effect,
        List<SetByCallerOverrideEntry> setByCaller,
        IAbilitySystemComponent target)
    {
        if (effect == null)
            return;

        GameplayEffectContext ctx = Owner.MakeEffectContext(this, Owner.OwnerGameObject);
        if (target.OwnerGameObject is { IsDisposed: false } targetGo)
            ctx.SetHitResult(targetGo.Transform.Position, new XEngine.Vector.Float3(0f, 1f, 0f));

        GameplayEffectSpec spec = Owner.MakeOutgoingSpec(effect, Level, ctx);
        for (int i = 0; i < setByCaller.Count; i++)
        {
            SetByCallerOverrideEntry entry = setByCaller[i];
            if (entry != null && entry.DataTag.IsValid)
                spec.SetByCaller(entry.DataTag, entry.Value);
        }

        Owner.ApplyGameplayEffectSpecToTarget(spec, target);
    }

    private void ProcessInstantCues(InstantCueTrack track, int frame)
    {
        for (int i = 0; i < track.Marks.Count; i++)
        {
            InstantCueMark mark = track.Marks[i];
            if (mark == null || mark.Frame != frame)
                continue;

            GameplayTag[] tags = mark.CueTags.Tags;
            for (int t = 0; t < tags.Length; t++)
                Owner.NotifyAbilityCueTag(tags[t], this, GameplayCueTriggerPhase.OnExecute);

            for (int a = 0; a < mark.CueAssets.Count; a++)
            {
                ScriptableObject? cueAsset = mark.CueAssets[a].Res;
                if (cueAsset is not null && !cueAsset.IsDisposed)
                    Owner.NotifyAbilityCueAsset(cueAsset, this, GameplayCueTriggerPhase.OnExecute);
            }
        }
    }

    private void ProcessDurationalCuesStart(DurationalCueTrack track, int frame)
    {
        for (int i = 0; i < track.Clips.Count; i++)
        {
            DurationalCueClip clip = track.Clips[i];
            if (clip == null || clip.StartFrame != frame)
                continue;

            _activeCues.Add(clip);
            if (clip.CueTag.IsValid)
                Owner.NotifyAbilityCueTag(clip.CueTag, this, GameplayCueTriggerPhase.OnAdd);
            if (clip.CueAsset.Res is { IsDisposed: false } asset)
                Owner.NotifyAbilityCueAsset(asset, this, GameplayCueTriggerPhase.OnAdd);
        }
    }

    private void TickActiveClips(float deltaTime)
    {
        for (int i = 0; i < _activeTasks.Count && IsActive; i++)
        {
            ActiveOngoingEntry entry = _activeTasks[i];
            entry.Task.OnTick(this, _currentFrame, entry.Clip.StartFrame, entry.Clip.EndFrame, deltaTime);
        }

        for (int i = 0; i < _activeCues.Count && IsActive; i++)
        {
            DurationalCueClip clip = _activeCues[i];
            if (clip.CueTag.IsValid)
                Owner.NotifyAbilityCueTag(clip.CueTag, this, GameplayCueTriggerPhase.OnTick, deltaTime);
            if (clip.CueAsset.Res is { IsDisposed: false } asset)
                Owner.NotifyAbilityCueAsset(asset, this, GameplayCueTriggerPhase.OnTick, deltaTime);
        }
    }

    private void CloseFinishedClipsAtFrame(int frame)
    {
        for (int i = _activeTasks.Count - 1; i >= 0; i--)
        {
            ActiveOngoingEntry entry = _activeTasks[i];
            if (frame >= entry.Clip.EndFrame)
            {
                _activeTasks.RemoveAt(i);
                entry.Task.OnEnd(this, frame, wasCancelled: false);
            }
        }

        for (int i = _activeBuffs.Count - 1; i >= 0; i--)
        {
            ActiveBuffEntry entry = _activeBuffs[i];
            if (frame >= entry.Clip.EndFrame)
            {
                _activeBuffs.RemoveAt(i);
                Owner.Effects.RemoveActiveEffect(entry.Handle, isPremature: false);
            }
        }

        for (int i = _activeCues.Count - 1; i >= 0; i--)
        {
            DurationalCueClip clip = _activeCues[i];
            if (frame >= clip.EndFrame)
            {
                _activeCues.RemoveAt(i);
                NotifyDurationalCueRemoved(clip);
            }
        }
    }

    private void CloseAllActiveClips(bool wasCancelled)
    {
        for (int i = _activeTasks.Count - 1; i >= 0; i--)
            _activeTasks[i].Task.OnEnd(this, _currentFrame, wasCancelled);
        _activeTasks.Clear();

        for (int i = _activeBuffs.Count - 1; i >= 0; i--)
            Owner.Effects.RemoveActiveEffect(_activeBuffs[i].Handle, isPremature: wasCancelled);
        _activeBuffs.Clear();

        for (int i = _activeCues.Count - 1; i >= 0; i--)
            NotifyDurationalCueRemoved(_activeCues[i]);
        _activeCues.Clear();
    }

    private void NotifyDurationalCueRemoved(DurationalCueClip clip)
    {
        if (clip.CueTag.IsValid)
            Owner.NotifyAbilityCueTag(clip.CueTag, this, GameplayCueTriggerPhase.OnRemove);
        if (clip.CueAsset.Res is { IsDisposed: false } asset)
            Owner.NotifyAbilityCueAsset(asset, this, GameplayCueTriggerPhase.OnRemove);
    }
}
