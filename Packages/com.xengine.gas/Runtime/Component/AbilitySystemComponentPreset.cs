// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;
using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>Optional initial base-value override applied when initializing an ASC from a preset.</summary>
public sealed class InitialAttributeOverride
{
    public AttributeRef Attribute;
    public float Value;
}

/// <summary>Ability entry granted automatically by an <see cref="AbilitySystemComponentPreset"/>.</summary>
public sealed class PresetAbilityEntry
{
    public AssetRef<AbilityAsset> Ability;
    public int InputId = -1;
    public int LevelOverride;
}

/// <summary>
/// Echo-persisted archetype preset defining an actor's initial AttributeSets, attribute overrides,
/// innate GameplayTags, startup GameplayEffects, and granted Abilities.
/// Works cleanly with both data-driven <see cref="AttributeSetDefinitionAsset"/> and C# AttributeSet types.
/// </summary>
[CreateAssetMenu("GAS/ASC Preset")]
public sealed class AbilitySystemComponentPreset : ScriptableObject
{
    [BoxGroup("Identity")]
    public string PresetName = "Default Actor";

    [BoxGroup("Identity")]
    [Min(1f)]
    public int DefaultLevel = 1;

    [BoxGroup("Attributes")]
    [ListDrawerSettings(ShowItemCount = true)]
    public List<AssetRef<AttributeSetDefinitionAsset>> AttributeSetDefinitions = new();

    [BoxGroup("Attributes")]
    [Tooltip("Optional assembly-qualified or short C# AttributeSet type names (e.g. Game.GAS.CombatAttributeSet).")]
    public List<string> AttributeSetTypeNames = new();

    [BoxGroup("Attributes")]
    [ListDrawerSettings(ShowItemCount = true)]
    public List<InitialAttributeOverride> InitialAttributeOverrides = new();

    [BoxGroup("Tags")]
    public GameplayTagSet BaseTags = GameplayTagSet.Empty;

    [BoxGroup("Startup Effects")]
    [ListDrawerSettings(ShowItemCount = true)]
    public List<AssetRef<GameplayEffectAsset>> StartupEffects = new();

    [BoxGroup("Base Abilities")]
    [ListDrawerSettings(ShowItemCount = true)]
    public List<PresetAbilityEntry> BaseAbilities = new();

    public override void OnValidate()
    {
        if (DefaultLevel < 1) DefaultLevel = 1;
        AttributeSetDefinitions ??= new List<AssetRef<AttributeSetDefinitionAsset>>();
        AttributeSetTypeNames ??= new List<string>();
        InitialAttributeOverrides ??= new List<InitialAttributeOverride>();
        StartupEffects ??= new List<AssetRef<GameplayEffectAsset>>();
        BaseAbilities ??= new List<PresetAbilityEntry>();
    }
}
