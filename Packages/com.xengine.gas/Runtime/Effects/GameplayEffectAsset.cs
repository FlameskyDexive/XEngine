// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;
using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>
/// Echo-persisted ScriptableObject authoring asset for a <see cref="GameplayEffect"/>.
/// Uses XEngine's native rich Inspector attributes for zero-plugin categorized editing.
/// </summary>
[CreateAssetMenu("GAS/Gameplay Effect")]
public sealed class GameplayEffectAsset : ScriptableObject
{
    [TabGroup("GE", "General")]
    [Required]
    public string EffectName = "New Gameplay Effect";

    [TabGroup("GE", "General")]
    [TextArea(2, 4)]
    public string Description = "";

    [TabGroup("GE", "General")]
    [EnumToggleButtons]
    public EffectsDurationPolicy DurationPolicy = EffectsDurationPolicy.Instant;

    [TabGroup("GE", "General")]
    [ShowIf("@DurationPolicy == EffectsDurationPolicy.Duration")]
    public ScalableFloat Duration = new(5f);

    [TabGroup("GE", "General")]
    [ShowIf("@DurationPolicy == EffectsDurationPolicy.Duration")]
    public ModifierMagnitudeCalculation? DurationCalculation;

    [TabGroup("GE", "General")]
    [ShowIf("@DurationPolicy != EffectsDurationPolicy.Instant")]
    [Min(0f)]
    [SuffixLabel("sec")]
    public float Period;

    [TabGroup("GE", "General")]
    [ShowIf("@DurationPolicy != EffectsDurationPolicy.Instant && Period > 0f")]
    public bool ExecutePeriodicEffectOnApplication;

    [TabGroup("GE", "General")]
    [ShowIf("@DurationPolicy != EffectsDurationPolicy.Instant && Period > 0f")]
    public AssetRef<GameplayEffectAsset> PeriodExecutionEffect;

    [TabGroup("GE", "Modifiers")]
    [ListDrawerSettings(ShowItemCount = true)]
    public List<GameplayEffectModifier> Modifiers = new();

    [TabGroup("GE", "Modifiers")]
    [ListDrawerSettings(ShowItemCount = true)]
    public List<GameplayEffectExecutionCalculation> Executions = new();

    [TabGroup("GE", "Modifiers")]
    [ListDrawerSettings(ShowItemCount = true)]
    public List<AssetRef<GameplayEffectExecutionAsset>> ExecutionAssets = new();

    [TabGroup("GE", "Tags")]
    public GameplayEffectTagConfig Tags = new();

    [TabGroup("GE", "Stacking")]
    [ShowIf("@DurationPolicy != EffectsDurationPolicy.Instant")]
    public GameplayEffectStacking Stacking = new();

    [TabGroup("GE", "Cues")]
    public GameplayTagSet CueTags = GameplayTagSet.Empty;

    [TabGroup("GE", "Cues")]
    [ShowIf("@DurationPolicy == EffectsDurationPolicy.Instant")]
    public List<AssetRef<ScriptableObject>> CueOnExecute = new();

    [TabGroup("GE", "Cues")]
    [ShowIf("@DurationPolicy != EffectsDurationPolicy.Instant")]
    public List<AssetRef<ScriptableObject>> CueDurational = new();

    [TabGroup("GE", "Cues")]
    [ShowIf("@DurationPolicy != EffectsDurationPolicy.Instant")]
    public List<AssetRef<ScriptableObject>> CueOnAdd = new();

    [TabGroup("GE", "Cues")]
    [ShowIf("@DurationPolicy != EffectsDurationPolicy.Instant")]
    public List<AssetRef<ScriptableObject>> CueOnRemove = new();

    [TabGroup("GE", "Cues")]
    [ShowIf("@DurationPolicy != EffectsDurationPolicy.Instant")]
    public List<AssetRef<ScriptableObject>> CueOnActivate = new();

    [TabGroup("GE", "Cues")]
    [ShowIf("@DurationPolicy != EffectsDurationPolicy.Instant")]
    public List<AssetRef<ScriptableObject>> CueOnDeactivate = new();

    [TabGroup("GE", "Cues")]
    public List<AssetRef<ScriptableObject>> CueOnImmunity = new();

    [TabGroup("GE", "Expiration")]
    [ShowIf("@DurationPolicy == EffectsDurationPolicy.Duration")]
    public List<AssetRef<GameplayEffectAsset>> RoutineExpirationEffects = new();

    [TabGroup("GE", "Expiration")]
    [ShowIf("@DurationPolicy != EffectsDurationPolicy.Instant")]
    public List<AssetRef<GameplayEffectAsset>> PrematureExpirationEffects = new();

    [TabGroup("GE", "Expiration")]
    [ShowIf("@DurationPolicy != EffectsDurationPolicy.Instant")]
    public List<GrantedAbilityConfig> GrantedAbilities = new();

    private GameplayEffect? _compiledCache;

    public override void OnValidate()
    {
        Modifiers ??= new List<GameplayEffectModifier>();
        Executions ??= new List<GameplayEffectExecutionCalculation>();
        ExecutionAssets ??= new List<AssetRef<GameplayEffectExecutionAsset>>();
        Tags ??= new GameplayEffectTagConfig();
        Stacking ??= new GameplayEffectStacking();
        RoutineExpirationEffects ??= new List<AssetRef<GameplayEffectAsset>>();
        PrematureExpirationEffects ??= new List<AssetRef<GameplayEffectAsset>>();
        GrantedAbilities ??= new List<GrantedAbilityConfig>();
        if (Period < 0f) Period = 0f;
        _compiledCache = null;
    }

    /// <summary>Converts this Echo asset into a cached runtime <see cref="GameplayEffect"/>.</summary>
    public GameplayEffect ToRuntimeEffect()
    {
        if (_compiledCache != null)
            return _compiledCache;

        var ge = new GameplayEffect
        {
            Name = string.IsNullOrWhiteSpace(EffectName) ? Name : EffectName,
            Description = Description,
            DurationPolicy = DurationPolicy,
            Duration = Duration,
            DurationCalculation = DurationCalculation,
            Period = Period,
            ExecutePeriodicEffectOnApplication = ExecutePeriodicEffectOnApplication,
            Tags = Tags ?? new GameplayEffectTagConfig(),
            Stacking = Stacking ?? new GameplayEffectStacking(),
            CueTags = CueTags,
        };
        _compiledCache = ge; // assign before resolving nested refs to avoid infinite recursion on self-ref

        GameplayEffectAsset? periodAsset = PeriodExecutionEffect.Res;
        if (periodAsset is not null && !periodAsset.IsDisposed)
            ge.PeriodExecutionEffect = periodAsset.ToRuntimeEffect();

        for (int i = 0; i < Modifiers.Count; i++)
            if (Modifiers[i] != null) ge.Modifiers.Add(Modifiers[i]);

        for (int i = 0; i < Executions.Count; i++)
            if (Executions[i] != null) ge.Executions.Add(Executions[i]);

        for (int i = 0; i < ExecutionAssets.Count; i++)
        {
            GameplayEffectExecutionAsset? execAsset = ExecutionAssets[i].Res;
            if (execAsset is not null && !execAsset.IsDisposed && execAsset.Execution != null)
                ge.Executions.Add(execAsset.Execution);
        }

        for (int i = 0; i < GrantedAbilities.Count; i++)
            if (GrantedAbilities[i] != null) ge.GrantedAbilities.Add(GrantedAbilities[i]);

        ResolveEffectList(RoutineExpirationEffects, ge.RoutineExpirationEffects);
        ResolveEffectList(PrematureExpirationEffects, ge.PrematureExpirationEffects);

        ge.Stacking.RuntimeOverflowEffects.Clear();
        ResolveEffectList(ge.Stacking.OverflowEffectAssets, ge.Stacking.RuntimeOverflowEffects);

        ResolveAssetList(CueOnExecute, ge.CueOnExecuteAssets);
        ResolveAssetList(CueOnAdd, ge.CueOnAddAssets);
        ResolveAssetList(CueOnRemove, ge.CueOnRemoveAssets);
        ResolveAssetList(CueOnActivate, ge.CueOnActivateAssets);
        ResolveAssetList(CueOnDeactivate, ge.CueOnDeactivateAssets);
        ResolveAssetList(CueOnImmunity, ge.CueOnImmunityAssets);
        ResolveAssetList(CueDurational, ge.CueDurationalAssets);

        return ge;
    }

    private static void ResolveEffectList(List<AssetRef<GameplayEffectAsset>> source, List<GameplayEffect> target)
    {
        if (source == null) return;
        for (int i = 0; i < source.Count; i++)
        {
            GameplayEffectAsset? asset = source[i].Res;
            if (asset is not null && !asset.IsDisposed)
                target.Add(asset.ToRuntimeEffect());
        }
    }

    private static void ResolveAssetList(List<AssetRef<ScriptableObject>> source, List<ScriptableObject> target)
    {
        if (source == null) return;
        for (int i = 0; i < source.Count; i++)
        {
            ScriptableObject? obj = source[i].Res;
            if (obj is not null && !obj.IsDisposed)
                target.Add(obj);
        }
    }
}
