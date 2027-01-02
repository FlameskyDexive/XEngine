// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine;

namespace XEngine.GAS;

/// <summary>
/// Manages all active Duration and Infinite GameplayEffects on a single ASC, executes Instant
/// and Periodic effects (Modifiers + GEEC), maintains stacking/overflow, reacts to tag changes
/// (Ongoing/Removal), and rebuilds affected <see cref="AttributeAggregator"/>s.
/// </summary>
public sealed class GameplayEffectContainer
{
    private readonly IAbilitySystemComponent _owner;
    private readonly List<GameplayEffectSpec> _activeSpecs = new(16);
    private readonly List<GameplayEffectSpec> _tickScratch = new(16);
    private readonly List<GameplayEffectSpec> _removeScratch = new(8);
    private readonly GameplayEffectExecutionOutput _executionOutput = new();
    private readonly Action _onTagsChangedHandler;

    private int _nextHandleId = 1;
    private int _generation = 1;
    private bool _aggregatorsDirty;

    public GameplayEffectContainer(IAbilitySystemComponent owner)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _onTagsChangedHandler = RefreshEffectStatesFromTags;
    }

    public IReadOnlyList<GameplayEffectSpec> ActiveEffects => _activeSpecs;
    public int ActiveCount => _activeSpecs.Count;

    public event Action<GameplayEffectSpec>? OnEffectApplied;
    public event Action<GameplayEffectSpec, bool>? OnEffectRemoved; // (spec, isPremature)
    public event Action<GameplayEffectSpec>? OnEffectImmunity;
    public event Action<GameplayEffectSpec, int, int>? OnStackChanged;
    public event Action? OnContainerDirty;

    public void Enable()
    {
        _owner.Tags.RegisterAnyTagChanged(_onTagsChangedHandler);
    }

    public void Disable() => Disable(false);

    public void Disable(bool preserve)
    {
        _owner.Tags.UnregisterAnyTagChanged(_onTagsChangedHandler);
        if (!preserve) ClearAllEffects(triggerExpirationEffects: false);
    }

    /// <summary>Applies an outgoing <see cref="GameplayEffectSpec"/> to this container's owner.</summary>
    public ActiveGameplayEffectHandle ApplyEffectSpec(GameplayEffectSpec spec)
    {
        if (spec == null)
            return ActiveGameplayEffectHandle.Invalid;

        GameplayEffect effect = spec.Effect;

        // 1. Check Application Source/Target Tag requirements.
        if (!effect.CanApply(spec.Source, _owner))
            return ActiveGameplayEffectHandle.Invalid;

        // 2. Check Immunity tags.
        if (effect.IsImmune(_owner))
        {
            spec.BindTarget(_owner);
            OnEffectImmunity?.Invoke(spec);
            _owner.NotifyGameplayEffectCue(spec, GameplayCueTriggerPhase.OnImmunity);
            if (GasWorld.Current.HasDebugSink)
                GasWorld.Current.EmitDebug(GasDebugEventKind.EffectImmunity, _owner.DisplayName, spec.Source?.DisplayName ?? "", effect.Name, "Blocked by immunity tags");
            return ActiveGameplayEffectHandle.Invalid;
        }

        spec.BindTarget(_owner);

        // 3. Instant execution path (never stored in _activeSpecs).
        if (spec.DurationPolicy == EffectsDurationPolicy.Instant)
        {
            ExecuteInstantEffect(spec);
            return ActiveGameplayEffectHandle.Invalid;
        }

        // 4. Duration / Infinite stacking resolution.
        if (effect.Stacking.StackingType != StackingType.None)
        {
            GameplayEffectSpec? existing = FindStackingSpec(effect, spec.Source);
            if (existing != null)
            {
                HandleStackApplication(existing, spec);
                return existing.IsApplied ? existing.Handle : ActiveGameplayEffectHandle.Invalid;
            }
        }

        // 5. Add as a new active GameplayEffectSpec.
        return AddNewActiveSpec(spec);
    }

    /// <summary>Looks up an active effect by its versioned handle.</summary>
    public GameplayEffectSpec? FindByHandle(ActiveGameplayEffectHandle handle)
    {
        if (!handle.IsValid)
            return null;
        for (int i = 0; i < _activeSpecs.Count; i++)
        {
            if (_activeSpecs[i].Handle == handle)
                return _activeSpecs[i];
        }
        return null;
    }

    /// <summary>Removes an active effect by handle (premature removal by default).</summary>
    public bool RemoveActiveEffect(ActiveGameplayEffectHandle handle, bool isPremature = true)
    {
        GameplayEffectSpec? spec = FindByHandle(handle);
        if (spec == null)
            return false;
        RemoveSpecInternal(spec, isPremature, triggerExpirationEffects: true);
        return true;
    }

    /// <summary>Removes one specific spec instance.</summary>
    public bool RemoveEffectSpec(GameplayEffectSpec spec, bool isPremature = true)
    {
        if (spec == null || !spec.IsApplied)
            return false;
        RemoveSpecInternal(spec, isPremature, triggerExpirationEffects: true);
        return true;
    }

    /// <summary>Removes every active effect whose AssetTags or GrantedTags match any tag in <paramref name="tags"/>.</summary>
    public int RemoveEffectsWithAnyTags(in GameplayTagSet tags)
    {
        if (tags.IsEmpty || _activeSpecs.Count == 0)
            return 0;

        _removeScratch.Clear();
        for (int i = 0; i < _activeSpecs.Count; i++)
        {
            GameplayEffectSpec spec = _activeSpecs[i];
            GameplayEffectTagConfig cfg = spec.Effect.Tags;
            if ((!cfg.AssetTags.IsEmpty && cfg.AssetTags.HasAny(in tags))
                || (!cfg.GrantedTags.IsEmpty && cfg.GrantedTags.HasAny(in tags)))
            {
                _removeScratch.Add(spec);
            }
        }

        int removedCount = _removeScratch.Count;
        for (int i = 0; i < removedCount; i++)
        {
            GameplayEffectSpec candidate = _removeScratch[i];
            if (candidate.IsApplied)
                RemoveSpecInternal(candidate, isPremature: true, triggerExpirationEffects: true);
        }
        _removeScratch.Clear();
        return removedCount;
    }

    /// <summary>Removes all active effects (for death/disable/reset).</summary>
    public void ClearAllEffects(bool triggerExpirationEffects = false)
    {
        if (_activeSpecs.Count == 0)
            return;

        _removeScratch.Clear();
        for (int i = 0; i < _activeSpecs.Count; i++)
            _removeScratch.Add(_activeSpecs[i]);

        for (int i = 0; i < _removeScratch.Count; i++)
        {
            GameplayEffectSpec spec = _removeScratch[i];
            if (spec.IsApplied)
                RemoveSpecInternal(spec, isPremature: true, triggerExpirationEffects);
        }
        _removeScratch.Clear();
        FlushAggregatorRebuildIfDirty();
    }

    /// <summary>Queries the longest remaining cooldown across active effects granting any tag in <paramref name="cooldownTags"/>.</summary>
    [HotPath]
    public CooldownTimer GetCooldownRemaining(in GameplayTagSet cooldownTags)
    {
        if (cooldownTags.IsEmpty)
            return default;

        float longestRemaining = 0f;
        float matchingDuration = 0f;

        for (int i = 0; i < _activeSpecs.Count; i++)
        {
            GameplayEffectSpec spec = _activeSpecs[i];
            if (!spec.IsActive)
                continue;

            GameplayTagSet granted = spec.Effect.Tags.GrantedTags;
            if (granted.IsEmpty || !granted.HasAny(in cooldownTags))
                continue;

            if (spec.DurationPolicy == EffectsDurationPolicy.Infinite)
                return new CooldownTimer(-1f, 0f);

            float rem = spec.TimeRemaining;
            if (rem > longestRemaining)
            {
                longestRemaining = rem;
                matchingDuration = spec.Duration;
            }
        }

        return new CooldownTimer(longestRemaining, matchingDuration);
    }

    /// <summary>Advances durations, periodic executions, and durational cue ticks (zero-alloc steady state).</summary>
    [HotPath]
    public void Tick(float deltaTime)
    {
        int count = _activeSpecs.Count;
        if (count == 0 || deltaTime <= 0f)
            return;

        _tickScratch.Clear();
        for (int i = 0; i < count; i++)
            _tickScratch.Add(_activeSpecs[i]);

        int scratchCount = _tickScratch.Count;
        for (int i = 0; i < scratchCount; i++)
        {
            GameplayEffectSpec spec = _tickScratch[i];
            if (!spec.IsApplied)
                continue;

            if (spec.IsActive)
            {
                _owner.NotifyGameplayEffectCue(spec, GameplayCueTriggerPhase.OnTick, deltaTime);

                // Periodic tick advancement (supports sub-frame / catch-up ticks deterministically).
                float period = spec.Effect.Period;
                if (period > 0f)
                {
                    spec.PeriodElapsed += deltaTime;
                    while (spec.IsApplied && spec.IsActive && spec.PeriodElapsed >= period)
                    {
                        spec.PeriodElapsed -= period;
                        ExecutePeriodTick(spec);
                    }
                }
            }

            if (!spec.IsApplied)
                continue;

            // Duration countdown runs even while suspended (UE standard: duration keeps ticking while ongoing tags pause effect).
            if (spec.DurationPolicy == EffectsDurationPolicy.Duration)
            {
                spec.ElapsedTime += deltaTime;
                if (spec.ElapsedTime >= spec.Duration)
                    HandleDurationExpired(spec);
            }
        }

        _tickScratch.Clear();
        FlushAggregatorRebuildIfDirty();
    }

    // ---- Internal Lifecycle Helpers -----------------------------------------------------

    private ActiveGameplayEffectHandle AddNewActiveSpec(GameplayEffectSpec spec)
    {
        spec.Handle = new ActiveGameplayEffectHandle(_nextHandleId++, _generation);
        spec.IsApplied = true;
        spec.ElapsedTime = 0f;
        spec.PeriodElapsed = 0f;
        _activeSpecs.Add(spec);

        _owner.NotifyGameplayEffectCue(spec, GameplayCueTriggerPhase.OnAdd);

        if (spec.Effect.CanStayActive(spec.Source, _owner))
            ActivateSpec(spec, isInitialApplication: true);

        // Effect may have removed itself via RemoveEffectsWithTags or instant side effects.
        if (!spec.IsApplied)
            return ActiveGameplayEffectHandle.Invalid;

        MarkAggregatorsDirty();
        FlushAggregatorRebuildIfDirty();

        OnEffectApplied?.Invoke(spec);
        if (GasWorld.Current.HasDebugSink)
            GasWorld.Current.EmitDebug(GasDebugEventKind.EffectApplied, _owner.DisplayName, spec.Source?.DisplayName ?? "", spec.Effect.Name, $"Duration={spec.Duration:0.##}s Stacks={spec.StackCount}");

        return spec.Handle;
    }

    private void ActivateSpec(GameplayEffectSpec spec, bool isInitialApplication)
    {
        if (spec.IsActive)
            return;
        spec.IsActive = true;

        // Grant dynamic tags (re-entrancy guarded because tag change triggers RefreshEffectStatesFromTags).
        if (!spec.Effect.Tags.GrantedTags.IsEmpty)
            _owner.Tags.AddDynamicTags(spec, GameplayTagSourceKind.GameplayEffect, spec.Effect.Name, in spec.Effect.Tags.GrantedTags);

        // Remove competing effects matching RemoveEffectsWithTags.
        if (!spec.Effect.Tags.RemoveEffectsWithTags.IsEmpty)
            RemoveEffectsWithAnyTags(in spec.Effect.Tags.RemoveEffectsWithTags);

        if (!spec.IsApplied)
            return;

        _owner.NotifyGameplayEffectCue(spec, GameplayCueTriggerPhase.OnActivate);
        _owner.NotifyEffectGrantedAbilitiesApplied(spec);

        if (isInitialApplication && spec.Effect.Period > 0f && spec.Effect.ExecutePeriodicEffectOnApplication)
            ExecutePeriodTick(spec);

        MarkAggregatorsDirty();
    }

    private void DeactivateSpec(GameplayEffectSpec spec)
    {
        if (!spec.IsActive)
            return;
        spec.IsActive = false;

        _owner.Tags.RemoveDynamicTagsFromSource(spec);
        _owner.NotifyGameplayEffectCue(spec, GameplayCueTriggerPhase.OnDeactivate);
        _owner.NotifyEffectGrantedAbilitiesDeactivated(spec);
        MarkAggregatorsDirty();
    }

    private void RemoveSpecInternal(GameplayEffectSpec spec, bool isPremature, bool triggerExpirationEffects)
    {
        if (!spec.IsApplied)
            return;

        // Mark unapplied and detach BEFORE DeactivateSpec removes dynamic tags, so re-entrant
        // RefreshEffectStatesFromTags callbacks never reactivate the spec being removed.
        spec.IsApplied = false;
        _activeSpecs.Remove(spec);
        DeactivateSpec(spec);

        _owner.NotifyGameplayEffectCue(spec, GameplayCueTriggerPhase.OnRemove);
        _owner.NotifyEffectGrantedAbilitiesRemoved(spec);

        MarkAggregatorsDirty();
        FlushAggregatorRebuildIfDirty();

        OnEffectRemoved?.Invoke(spec, isPremature);
        if (GasWorld.Current.HasDebugSink)
            GasWorld.Current.EmitDebug(GasDebugEventKind.EffectRemoved, _owner.DisplayName, spec.Source?.DisplayName ?? "", spec.Effect.Name, isPremature ? "Premature" : "Routine");

        if (triggerExpirationEffects)
        {
            List<GameplayEffect> followUps = isPremature
                ? spec.Effect.PrematureExpirationEffects
                : spec.Effect.RoutineExpirationEffects;
            ApplySubEffects(followUps, spec);
        }
    }

    private void ExecuteInstantEffect(GameplayEffectSpec spec)
    {
        if (!spec.Effect.Tags.RemoveEffectsWithTags.IsEmpty)
            RemoveEffectsWithAnyTags(in spec.Effect.Tags.RemoveEffectsWithTags);

        bool suppressDefaultCues = ExecuteModifiersAndExecutionsOnBase(spec);

        if (!suppressDefaultCues)
            _owner.NotifyGameplayEffectCue(spec, GameplayCueTriggerPhase.OnExecute);

        if (GasWorld.Current.HasDebugSink)
            GasWorld.Current.EmitDebug(GasDebugEventKind.EffectExecuted, _owner.DisplayName, spec.Source?.DisplayName ?? "", spec.Effect.Name, $"Level={spec.Level:0.##}");
    }

    private void ExecutePeriodTick(GameplayEffectSpec spec)
    {
        GameplayEffect? periodGe = spec.Effect.PeriodExecutionEffect;
        if (periodGe != null)
        {
            var subSpec = new GameplayEffectSpec(periodGe, spec.Source, spec.Level, spec.Context.Clone());
            subSpec.StackCount = spec.StackCount;
            ApplyEffectSpec(subSpec);
            return;
        }

        // UE-style periodic self-execution: run this spec's own modifiers & executions directly on BaseValue.
        bool suppress = ExecuteModifiersAndExecutionsOnBase(spec);
        if (!suppress)
            _owner.NotifyGameplayEffectCue(spec, GameplayCueTriggerPhase.OnExecute);
    }

    private bool ExecuteModifiersAndExecutionsOnBase(GameplayEffectSpec spec)
    {
        List<GameplayEffectModifier> mods = spec.Effect.Modifiers;
        for (int i = 0; i < mods.Count; i++)
        {
            GameplayEffectModifier mod = mods[i];
            if (!mod.Attribute.IsValid || !mod.AreTagRequirementsMet(spec))
                continue;
            if (!_owner.Attributes.TryGetAttribute(in mod.Attribute, out GameplayAttribute? attr) || attr == null)
                continue;

            float mag = mod.EvaluateMagnitude(spec);
            _owner.Attributes.ApplyInstantModifier(attr, mod.Operation, mag, spec, spec.Context, _owner, spec.Source);
        }

        bool suppressDefaultCues = false;
        List<GameplayEffectExecutionCalculation> execs = spec.Effect.Executions;
        for (int i = 0; i < execs.Count; i++)
        {
            _executionOutput.Reset();
            var execParams = new GameplayEffectExecutionParameters(spec, spec.Source, _owner, spec.Context);
            execs[i].Execute(in execParams, _executionOutput);

            if (_executionOutput.SuppressDefaultCues)
                suppressDefaultCues = true;

            IReadOnlyList<EvaluatedExecutionModifier> outputs = _executionOutput.Modifiers;
            for (int m = 0; m < outputs.Count; m++)
            {
                EvaluatedExecutionModifier evalMod = outputs[m];
                if (!evalMod.TargetAttribute.IsValid)
                    continue;
                if (!_owner.Attributes.TryGetAttribute(in evalMod.TargetAttribute, out GameplayAttribute? attr) || attr == null)
                    continue;

                _owner.Attributes.ApplyInstantModifier(attr, evalMod.Operation, evalMod.Magnitude, spec, spec.Context, _owner, spec.Source);
            }

            IReadOnlyList<ConditionalCueEntry> condCues = _executionOutput.ConditionalCues;
            for (int c = 0; c < condCues.Count; c++)
                _owner.NotifyGameplayEffectCueTag(condCues[c].CueTag, spec, GameplayCueTriggerPhase.OnExecute, condCues[c].Magnitude);
        }

        return suppressDefaultCues;
    }

    private void HandleStackApplication(GameplayEffectSpec existing, GameplayEffectSpec incoming)
    {
        GameplayEffectStacking stacking = existing.Effect.Stacking;
        int limit = stacking.LimitCount < 1 ? 1 : stacking.LimitCount;
        int nextStack = existing.StackCount + 1;

        if (nextStack <= limit)
        {
            int oldStack = existing.StackCount;
            existing.StackCount = nextStack;

            if (stacking.DurationRefreshPolicy == StackDurationRefreshPolicy.RefreshOnSuccessfulApplication)
                existing.RefreshDuration();
            if (stacking.PeriodResetPolicy == StackPeriodResetPolicy.ResetOnSuccessfulApplication)
                existing.ResetPeriodTimer();

            MarkAggregatorsDirty();
            FlushAggregatorRebuildIfDirty();
            existing.RaiseStackChanged(oldStack, nextStack);
            OnStackChanged?.Invoke(existing, oldStack, nextStack);

            if (GasWorld.Current.HasDebugSink)
                GasWorld.Current.EmitDebug(GasDebugEventKind.EffectStackChanged, _owner.DisplayName, incoming.Source?.DisplayName ?? "", existing.Effect.Name, $"{oldStack} -> {nextStack}");
        }
        else
        {
            // Overflow triggered!
            ApplySubEffects(stacking.RuntimeOverflowEffects, existing);

            if (!existing.IsApplied)
                return;

            if (stacking.DenyOverflowApplication)
            {
                if (stacking.ClearStackOnOverflow)
                    RemoveSpecInternal(existing, isPremature: true, triggerExpirationEffects: false);
            }
            else
            {
                if (stacking.DurationRefreshPolicy == StackDurationRefreshPolicy.RefreshOnSuccessfulApplication)
                    existing.RefreshDuration();
                if (stacking.PeriodResetPolicy == StackPeriodResetPolicy.ResetOnSuccessfulApplication)
                    existing.ResetPeriodTimer();
            }
        }
    }

    private void HandleDurationExpired(GameplayEffectSpec spec)
    {
        GameplayEffectStacking stacking = spec.Effect.Stacking;
        if (stacking.StackingType != StackingType.None)
        {
            switch (stacking.ExpirationPolicy)
            {
                case StackExpirationPolicy.RemoveSingleStackAndRefreshDuration:
                {
                    if (spec.StackCount > 1)
                    {
                        int oldStack = spec.StackCount;
                        spec.StackCount = oldStack - 1;
                        spec.RefreshDuration();
                        MarkAggregatorsDirty();
                        spec.RaiseStackChanged(oldStack, spec.StackCount);
                        OnStackChanged?.Invoke(spec, oldStack, spec.StackCount);
                        return;
                    }
                    break;
                }
                case StackExpirationPolicy.RefreshDuration:
                    spec.RefreshDuration();
                    return;
            }
        }

        RemoveSpecInternal(spec, isPremature: false, triggerExpirationEffects: true);
    }

    private void ApplySubEffects(List<GameplayEffect> effects, GameplayEffectSpec parentSpec)
    {
        if (effects == null || effects.Count == 0)
            return;

        for (int i = 0; i < effects.Count; i++)
        {
            GameplayEffect sub = effects[i];
            if (sub == null) continue;
            var subSpec = new GameplayEffectSpec(sub, parentSpec.Source, parentSpec.Level, parentSpec.Context.Clone());
            ApplyEffectSpec(subSpec);
        }
    }

    private GameplayEffectSpec? FindStackingSpec(GameplayEffect effect, IAbilitySystemComponent? source)
    {
        StackingType type = effect.Stacking.StackingType;
        for (int i = 0; i < _activeSpecs.Count; i++)
        {
            GameplayEffectSpec existing = _activeSpecs[i];
            if (!existing.Effect.StackEquals(effect))
                continue;
            if (type == StackingType.AggregateByTarget)
                return existing;
            if (type == StackingType.AggregateBySource && ReferenceEquals(existing.Source, source))
                return existing;
        }
        return null;
    }

    private void RefreshEffectStatesFromTags()
    {
        if (_activeSpecs.Count == 0)
            return;

        bool changed = false;
        _removeScratch.Clear();

        for (int i = 0; i < _activeSpecs.Count; i++)
        {
            GameplayEffectSpec spec = _activeSpecs[i];
            if (!spec.IsApplied)
                continue;

            if (spec.Effect.ShouldRemoveByTags(_owner))
            {
                _removeScratch.Add(spec);
                continue;
            }

            bool canRun = spec.Effect.CanStayActive(spec.Source, _owner);
            if (!spec.IsActive && canRun)
            {
                ActivateSpec(spec, isInitialApplication: false);
                changed = true;
            }
            else if (spec.IsActive && !canRun)
            {
                DeactivateSpec(spec);
                changed = true;
            }
        }

        for (int i = 0; i < _removeScratch.Count; i++)
        {
            GameplayEffectSpec toRemove = _removeScratch[i];
            if (toRemove.IsApplied)
            {
                RemoveSpecInternal(toRemove, isPremature: true, triggerExpirationEffects: true);
                changed = true;
            }
        }
        _removeScratch.Clear();

        if (changed)
            FlushAggregatorRebuildIfDirty();
    }

    private void MarkAggregatorsDirty()
    {
        _aggregatorsDirty = true;
    }

    private void FlushAggregatorRebuildIfDirty()
    {
        if (!_aggregatorsDirty)
            return;
        _aggregatorsDirty = false;
        RebuildAllAggregators();
        OnContainerDirty?.Invoke();
    }

    private void RebuildAllAggregators()
    {
        IReadOnlyList<AttributeSet> sets = _owner.Attributes.Sets;
        for (int s = 0; s < sets.Count; s++)
        {
            IReadOnlyList<GameplayAttribute> attrs = sets[s].Attributes;
            for (int a = 0; a < attrs.Count; a++)
            {
                AttributeAggregator? agg = _owner.Attributes.GetAggregator(attrs[a]);
                agg?.BeginRebuild();
            }
        }

        for (int i = 0; i < _activeSpecs.Count; i++)
        {
            GameplayEffectSpec spec = _activeSpecs[i];
            if (!spec.IsActive || spec.Effect.UsesPeriodicSelfExecution)
                continue;

            List<GameplayEffectModifier> mods = spec.Effect.Modifiers;
            for (int m = 0; m < mods.Count; m++)
            {
                GameplayEffectModifier mod = mods[m];
                if (!mod.Attribute.IsValid || !mod.AreTagRequirementsMet(spec))
                    continue;
                if (!_owner.Attributes.TryGetAttribute(in mod.Attribute, out GameplayAttribute? attr) || attr == null)
                    continue;

                AttributeAggregator? agg = _owner.Attributes.GetAggregator(attr);
                if (agg == null)
                    continue;

                GameplayAttribute? tracked = mod.ResolveTrackedAttribute(spec);
                var entry = new AggregatorModifierEntry(
                    spec,
                    spec.Effect.Name,
                    mod.Operation,
                    staticMagnitude: 0f,
                    dynamicEvaluator: spec,
                    modifierIndex: m,
                    trackedDependency: tracked);
                agg.AddModifier(in entry, recalculateImmediately: false);
            }
        }

        for (int s = 0; s < sets.Count; s++)
        {
            IReadOnlyList<GameplayAttribute> attrs = sets[s].Attributes;
            for (int a = 0; a < attrs.Count; a++)
            {
                AttributeAggregator? agg = _owner.Attributes.GetAggregator(attrs[a]);
                agg?.EndRebuild();
            }
        }
    }
}
