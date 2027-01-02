// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>
/// Abstract ScriptableObject configuration asset for a <see cref="GameplayAbility"/>.
/// Subclass this to expose designer-editable parameters in Echo text and Inspector.
/// </summary>
public abstract class AbilityAsset : ScriptableObject
{
    [TabGroup("Ability", "General")]
    [Required]
    public string UniqueName = "NewAbility";

    [TabGroup("Ability", "General")]
    [TextArea(2, 4)]
    public string Description = "";

    [TabGroup("Ability", "General")]
    public AbilityActivationPolicy ActivationPolicy = AbilityActivationPolicy.OnInputTriggered;

    [TabGroup("Ability", "General")]
    public AssetRef<GameplayEffectAsset> CostEffect;

    [TabGroup("Ability", "General")]
    public AssetRef<GameplayEffectAsset> CooldownEffect;

    [TabGroup("Ability", "General")]
    [Min(0f)]
    [SuffixLabel("sec (0 = use GE)")]
    public float CooldownDurationOverride;

    [TabGroup("Ability", "Tags")]
    public AbilityTagConfig Tags = new();

    [TabGroup("Ability", "Triggers")]
    [ListDrawerSettings(ShowItemCount = true)]
    public List<AbilityTriggerData> Triggers = new();

    [TabGroup("Ability", "Triggers")]
    [ListDrawerSettings(ShowItemCount = true)]
    public List<AbilityCancelRule> CancelRules = new();

    /// <summary>Creates the paired runtime <see cref="GameplayAbility"/> definition from this asset.</summary>
    public abstract GameplayAbility CreateAbility();

    public override void OnValidate()
    {
        Tags ??= new AbilityTagConfig();
        Triggers ??= new List<AbilityTriggerData>();
        CancelRules ??= new List<AbilityCancelRule>();
        if (CooldownDurationOverride < 0f) CooldownDurationOverride = 0f;
        if (string.IsNullOrWhiteSpace(UniqueName)) UniqueName = Name;
    }
}

/// <summary>
/// Runtime definition of a GameplayAbility (either compiled from an <see cref="AbilityAsset"/>
/// or constructed directly in C#). Creates per-actor <see cref="AbilitySpec"/> instances.
/// </summary>
public abstract class GameplayAbility
{
    protected GameplayAbility(string name)
    {
        Name = string.IsNullOrWhiteSpace(name) ? GetType().Name : name;
        Tags = new AbilityTagConfig();
        Triggers = new List<AbilityTriggerData>();
        CancelRules = new List<AbilityCancelRule>();
    }

    protected GameplayAbility(AbilityAsset asset)
    {
        if (asset is null || asset.IsDisposed)
            throw new ArgumentNullException(nameof(asset));

        AssetReference = asset;
        Name = string.IsNullOrWhiteSpace(asset.UniqueName) ? asset.Name : asset.UniqueName;
        Description = asset.Description;
        ActivationPolicy = asset.ActivationPolicy;
        CooldownDurationOverride = asset.CooldownDurationOverride;
        Tags = asset.Tags ?? new AbilityTagConfig();
        Triggers = asset.Triggers != null ? new List<AbilityTriggerData>(asset.Triggers) : new List<AbilityTriggerData>();
        CancelRules = asset.CancelRules != null ? new List<AbilityCancelRule>(asset.CancelRules) : new List<AbilityCancelRule>();

        GameplayEffectAsset? costAsset = asset.CostEffect.Res;
        if (costAsset is not null && !costAsset.IsDisposed)
            CostEffect = costAsset.ToRuntimeEffect();

        GameplayEffectAsset? cdAsset = asset.CooldownEffect.Res;
        if (cdAsset is not null && !cdAsset.IsDisposed)
            CooldownEffect = cdAsset.ToRuntimeEffect();
    }

    public string Name { get; set; }
    public string Description { get; set; } = "";
    public AbilityAsset? AssetReference { get; }
    public AbilityActivationPolicy ActivationPolicy { get; set; } = AbilityActivationPolicy.OnInputTriggered;
    public GameplayEffect? CostEffect { get; set; }
    public GameplayEffect? CooldownEffect { get; set; }
    public float CooldownDurationOverride { get; set; }
    public AbilityTagConfig Tags { get; set; }
    public List<AbilityTriggerData> Triggers { get; }
    public List<AbilityCancelRule> CancelRules { get; }

    public abstract AbilitySpec CreateSpec(IAbilitySystemComponent owner);
}

/// <summary>Typed convenience base for abilities backed by a specific <typeparamref name="TAsset"/>.</summary>
public abstract class GameplayAbility<TAsset> : GameplayAbility where TAsset : AbilityAsset
{
    protected GameplayAbility(TAsset asset) : base(asset)
    {
        Asset = asset;
    }

    public TAsset Asset { get; }
}
