// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>
/// Runtime definition of a GameplayEffect (instantiated from a <see cref="GameplayEffectAsset"/>
/// or built directly in C# via <see cref="GameplayEffectBuilder"/>).
/// </summary>
public sealed class GameplayEffect
{
    public string Name { get; set; } = "GameplayEffect";
    public string Description { get; set; } = "";

    public EffectsDurationPolicy DurationPolicy { get; set; } = EffectsDurationPolicy.Instant;
    public ScalableFloat Duration { get; set; } = new(0f);
    public ModifierMagnitudeCalculation? DurationCalculation { get; set; }

    public float Period { get; set; }
    public bool ExecutePeriodicEffectOnApplication { get; set; }
    public GameplayEffect? PeriodExecutionEffect { get; set; }

    public List<GameplayEffectModifier> Modifiers { get; } = new();
    public List<GameplayEffectExecutionCalculation> Executions { get; } = new();
    public GameplayEffectTagConfig Tags { get; set; } = new();
    public GameplayEffectStacking Stacking { get; set; } = new();
    public List<GrantedAbilityConfig> GrantedAbilities { get; } = new();

    public List<GameplayEffect> RoutineExpirationEffects { get; } = new();
    public List<GameplayEffect> PrematureExpirationEffects { get; } = new();

    /// <summary>Tag-routed GameplayCues triggered according to effect lifecycle (e.g. <c>GameplayCue.Combat.Burn</c>).</summary>
    public GameplayTagSet CueTags { get; set; } = GameplayTagSet.Empty;

    /// <summary>Optional direct cue asset objects attached via <see cref="GameplayEffectAsset"/>.</summary>
    public List<ScriptableObject> CueOnExecuteAssets { get; } = new();
    public List<ScriptableObject> CueOnAddAssets { get; } = new();
    public List<ScriptableObject> CueOnRemoveAssets { get; } = new();
    public List<ScriptableObject> CueOnActivateAssets { get; } = new();
    public List<ScriptableObject> CueOnDeactivateAssets { get; } = new();
    public List<ScriptableObject> CueOnImmunityAssets { get; } = new();
    public List<ScriptableObject> CueDurationalAssets { get; } = new();

    /// <summary>
    /// True when this Duration/Infinite effect executes its own Modifiers and Executions on each
    /// periodic tick (UE style) rather than adding continuous aggregator modifiers.
    /// </summary>
    public bool UsesPeriodicSelfExecution =>
        DurationPolicy != EffectsDurationPolicy.Instant && Period > 0f && PeriodExecutionEffect == null;

    public ulong StackKeyHash => Stacking.ComputeStackKeyHash(Name);

    public bool CanApply(IAbilitySystemComponent? source, IAbilitySystemComponent target)
    {
        if (!Tags.ApplicationSourceTags.IsEmpty && (source == null || !Tags.ApplicationSourceTags.RequirementsMet(source.Tags)))
            return false;
        if (!Tags.ApplicationTargetTags.IsEmpty && !Tags.ApplicationTargetTags.RequirementsMet(target.Tags))
            return false;
        return true;
    }

    public bool IsImmune(IAbilitySystemComponent target)
    {
        return !Tags.ApplicationImmunityTags.IsEmpty && target.Tags.HasAnyTags(in Tags.ApplicationImmunityTags);
    }

    public bool CanStayActive(IAbilitySystemComponent? source, IAbilitySystemComponent target)
    {
        if (!Tags.OngoingSourceTags.IsEmpty && (source == null || !Tags.OngoingSourceTags.RequirementsMet(source.Tags)))
            return false;
        if (!Tags.OngoingTargetTags.IsEmpty && !Tags.OngoingTargetTags.RequirementsMet(target.Tags))
            return false;
        return true;
    }

    public bool ShouldRemoveByTags(IAbilitySystemComponent target)
    {
        return !Tags.RemovalTargetTags.IsEmpty && Tags.RemovalTargetTags.RequirementsMet(target.Tags);
    }

    public bool StackEquals(GameplayEffect other)
    {
        if (ReferenceEquals(this, other))
            return true;
        if (Stacking.StackingType == StackingType.None || other.Stacking.StackingType == StackingType.None)
            return false;
        return StackKeyHash == other.StackKeyHash;
    }

    public float EvaluateDuration(GameplayEffectSpec spec)
    {
        if (DurationPolicy != EffectsDurationPolicy.Duration)
            return DurationPolicy == EffectsDurationPolicy.Infinite ? -1f : 0f;

        float baseDur = Duration.Evaluate(spec.Level);
        float computed = DurationCalculation != null
            ? DurationCalculation.CalculateMagnitude(spec, baseDur)
            : baseDur;
        return computed < 0f ? 0f : computed;
    }
}

/// <summary>Fluent code-first builder for authoring <see cref="GameplayEffect"/> definitions in C# or tests.</summary>
public sealed class GameplayEffectBuilder
{
    private readonly GameplayEffect _effect = new();

    public GameplayEffectBuilder(string name)
    {
        _effect.Name = name;
    }

    public GameplayEffectBuilder WithDescription(string description)
    {
        _effect.Description = description;
        return this;
    }

    public GameplayEffectBuilder Instant()
    {
        _effect.DurationPolicy = EffectsDurationPolicy.Instant;
        return this;
    }

    public GameplayEffectBuilder Duration(ScalableFloat duration, ModifierMagnitudeCalculation? durationMmc = null)
    {
        _effect.DurationPolicy = EffectsDurationPolicy.Duration;
        _effect.Duration = duration;
        _effect.DurationCalculation = durationMmc;
        return this;
    }

    public GameplayEffectBuilder Infinite()
    {
        _effect.DurationPolicy = EffectsDurationPolicy.Infinite;
        return this;
    }

    public GameplayEffectBuilder Periodic(float period, bool executeOnApplication = false, GameplayEffect? periodExecution = null)
    {
        _effect.Period = period;
        _effect.ExecutePeriodicEffectOnApplication = executeOnApplication;
        _effect.PeriodExecutionEffect = periodExecution;
        return this;
    }

    public GameplayEffectBuilder AddModifier(
        AttributeRef attribute,
        AttributeModifierOp op,
        ScalableFloat magnitude,
        ModifierMagnitudeCalculation? calculation = null)
    {
        _effect.Modifiers.Add(new GameplayEffectModifier
        {
            Attribute = attribute,
            Operation = op,
            Magnitude = magnitude,
            Calculation = calculation,
        });
        return this;
    }

    public GameplayEffectBuilder AddExecution(GameplayEffectExecutionCalculation execution)
    {
        if (execution != null)
            _effect.Executions.Add(execution);
        return this;
    }

    public GameplayEffectBuilder WithAssetTags(params GameplayTag[] tags)
    {
        _effect.Tags.AssetTags = new GameplayTagSet(tags);
        return this;
    }

    public GameplayEffectBuilder WithGrantedTags(params GameplayTag[] tags)
    {
        _effect.Tags.GrantedTags = new GameplayTagSet(tags);
        return this;
    }

    public GameplayEffectBuilder WithApplicationTargetTags(GameplayTagRequirements req)
    {
        _effect.Tags.ApplicationTargetTags = req;
        return this;
    }

    public GameplayEffectBuilder WithApplicationSourceTags(GameplayTagRequirements req)
    {
        _effect.Tags.ApplicationSourceTags = req;
        return this;
    }

    public GameplayEffectBuilder WithOngoingTargetTags(GameplayTagRequirements req)
    {
        _effect.Tags.OngoingTargetTags = req;
        return this;
    }

    public GameplayEffectBuilder WithRemovalTargetTags(GameplayTagRequirements req)
    {
        _effect.Tags.RemovalTargetTags = req;
        return this;
    }

    public GameplayEffectBuilder WithRemoveEffectsWithTags(params GameplayTag[] tags)
    {
        _effect.Tags.RemoveEffectsWithTags = new GameplayTagSet(tags);
        return this;
    }

    public GameplayEffectBuilder WithImmunityTags(params GameplayTag[] tags)
    {
        _effect.Tags.ApplicationImmunityTags = new GameplayTagSet(tags);
        return this;
    }

    public GameplayEffectBuilder WithStacking(
        StackingType type,
        int limitCount,
        string stackCode = "",
        StackDurationRefreshPolicy durationRefresh = StackDurationRefreshPolicy.RefreshOnSuccessfulApplication,
        StackPeriodResetPolicy periodReset = StackPeriodResetPolicy.NeverReset,
        StackExpirationPolicy expiration = StackExpirationPolicy.ClearEntireStack,
        bool denyOverflow = false,
        bool clearStackOnOverflow = false,
        params GameplayEffect[] overflowEffects)
    {
        _effect.Stacking = new GameplayEffectStacking
        {
            StackingType = type,
            LimitCount = Math.Max(1, limitCount),
            StackCode = stackCode,
            DurationRefreshPolicy = durationRefresh,
            PeriodResetPolicy = periodReset,
            ExpirationPolicy = expiration,
            DenyOverflowApplication = denyOverflow,
            ClearStackOnOverflow = clearStackOnOverflow,
        };
        for (int i = 0; i < overflowEffects.Length; i++)
            _effect.Stacking.RuntimeOverflowEffects.Add(overflowEffects[i]);
        return this;
    }

    public GameplayEffectBuilder WithRoutineExpirationEffect(GameplayEffect effect)
    {
        if (effect != null)
            _effect.RoutineExpirationEffects.Add(effect);
        return this;
    }

    public GameplayEffectBuilder WithPrematureExpirationEffect(GameplayEffect effect)
    {
        if (effect != null)
            _effect.PrematureExpirationEffects.Add(effect);
        return this;
    }

    public GameplayEffectBuilder WithCueTags(params GameplayTag[] cueTags)
    {
        _effect.CueTags = new GameplayTagSet(cueTags);
        return this;
    }

    public GameplayEffectBuilder GrantAbility(
        string abilityName,
        GrantedAbilityActivationPolicy activation = GrantedAbilityActivationPolicy.Manual,
        GrantedAbilityRemovePolicy remove = GrantedAbilityRemovePolicy.CancelAndRemoveOnEffectRemoved,
        int levelOverride = 0)
    {
        _effect.GrantedAbilities.Add(new GrantedAbilityConfig
        {
            AbilityName = abilityName,
            ActivationPolicy = activation,
            RemovePolicy = remove,
            LevelOverride = levelOverride,
        });
        return this;
    }

    public GameplayEffect Build() => _effect;
}
