// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine;
using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>
/// Core GAS MonoBehaviour component attached to any combatant/actor GameObject.
/// Hosts <see cref="GameplayTagCountContainer"/>, <see cref="AttributeSetContainer"/>,
/// <see cref="GameplayEffectContainer"/>, <see cref="AbilityContainer"/>, and
/// <see cref="GameplayEventRouter"/>.
/// </summary>
[AddComponentMenu("GAS/Ability System Component")]
[ComponentIcon("\uf6e8")]
public class AbilitySystemComponent : MonoBehaviour, IAbilitySystemComponent, IGasTickable
{
    private readonly struct EffectGrantedAbilityEntry
    {
        public readonly GameplayEffectSpec SourceSpec;
        public readonly GrantedAbilityConfig Config;
        public readonly AbilitySpecHandle Handle;

        public EffectGrantedAbilityEntry(GameplayEffectSpec sourceSpec, GrantedAbilityConfig config, AbilitySpecHandle handle)
        {
            SourceSpec = sourceSpec;
            Config = config;
            Handle = handle;
        }
    }

    [BoxGroup("Configuration")]
    public AssetRef<AbilitySystemComponentPreset> Preset;

    [BoxGroup("Configuration")]
    public GasUpdateMode UpdateMode = GasUpdateMode.Update;

    [BoxGroup("Configuration")]
    public bool AutoInitializeOnEnable = true;

    [BoxGroup("Configuration")]
    [Min(1f)]
    public int InitialLevel = 1;

    [BoxGroup("Configuration")]
    public GameplayTagSet InnateTags = GameplayTagSet.Empty;

    private GameplayTagCountContainer? _tags;
    private AttributeSetContainer? _attributes;
    private GameplayEffectContainer? _effects;
    private AbilityContainer? _abilities;
    private GameplayEventRouter? _events;
    private readonly List<EffectGrantedAbilityEntry> _effectGrantedAbilities = new(4);

    private int _level = 1;
    private bool _prepared;
    private bool _initializedFromPreset;
    private float _hitStopRemaining;

    public event Action<bool>? OnHitStopChanged;

    public string DisplayName => GameObject is { IsDisposed: false } go ? go.Name : Name;
    public string DebugDisplayName => DisplayName;
    public int Level => _level;
    public GameObject? OwnerGameObject => GameObject is { IsDisposed: false } ? GameObject : null;
    public float HitStopRemaining => _hitStopRemaining;
    GasUpdateMode IGasTickable.UpdateMode => UpdateMode;

    public GameplayTagCountContainer Tags { get { EnsurePrepared(); return _tags!; } }
    public AttributeSetContainer Attributes { get { EnsurePrepared(); return _attributes!; } }
    public GameplayEffectContainer Effects { get { EnsurePrepared(); return _effects!; } }
    public AbilityContainer Abilities { get { EnsurePrepared(); return _abilities!; } }
    public GameplayEventRouter Events { get { EnsurePrepared(); return _events!; } }

    [ShowInInspector(ReadOnly = true), HideInEditorMode, BoxGroup("Runtime Status")]
    public int ActiveEffectCount => _effects?.ActiveCount ?? 0;

    [ShowInInspector(ReadOnly = true), HideInEditorMode, BoxGroup("Runtime Status")]
    public int GrantedAbilityCount => _abilities?.Count ?? 0;

    /// <summary>Idempotent lazy initialization — safe to call before OnEnable or in headless tests.</summary>
    public void EnsurePrepared()
    {
        if (_prepared)
            return;

        _level = InitialLevel < 1 ? 1 : InitialLevel;
        _tags = new GameplayTagCountContainer();
        _attributes = new AttributeSetContainer();
        _effects = new GameplayEffectContainer(this);
        _events = new GameplayEventRouter();
        _abilities = new AbilityContainer(this);
        _prepared = true;

        if (!InnateTags.IsEmpty)
            _tags.SetInnateTags(in InnateTags);
    }

    public override void OnEnable()
    {
        base.OnEnable();
        EnsurePrepared();
        _attributes!.Enable();
        _effects!.Enable();
        GasWorld.Current.Register(this);

        if (AutoInitializeOnEnable && !_initializedFromPreset)
        {
            AbilitySystemComponentPreset? preset = Preset.Res;
            if (preset is not null && !preset.IsDisposed)
                InitFromPreset(preset, InitialLevel);
        }
    }

    public override void Update()
    {
        if (UpdateMode == GasUpdateMode.Update && !GasWorld.Current.IsPaused)
            TickSimulation(Time.DeltaTime);
    }

    public override void FixedUpdate()
    {
        if (UpdateMode == GasUpdateMode.FixedUpdate && !GasWorld.Current.IsPaused)
            TickSimulation(Time.FixedDeltaTime);
    }

    /// <summary>Opt-in for temporarily parked actors. Removal from a scene still clears all effects.</summary>
    public bool SuspendEffectsOnDisable { get; set; }

    public override void OnDisable()
    {
        ClearHitStop();
        GasWorld.Current.Projectiles.CancelOwnedBy(this);
        GasWorld.Current.Unregister(this);
        if (_prepared)
        {
            _abilities!.CancelAllAbilities();
            _effects!.Disable(SuspendEffectsOnDisable);
            _attributes!.Disable();
            if (!SuspendEffectsOnDisable) _effectGrantedAbilities.Clear();
        }
        base.OnDisable();
    }

    public override void OnRemovedFromScene()
    {
        GasWorld.Current.Unregister(this);
        if (_prepared)
        {
            _abilities!.ClearAllAbilities();
            _effects!.Disable();
            _attributes!.Clear();
            _events!.Clear();
            _tags!.ClearAll();
            _effectGrantedAbilities.Clear();
            _initializedFromPreset = false;
        }
        base.OnRemovedFromScene();
    }

    public void SetLevel(int level)
    {
        _level = level < 1 ? 1 : level;
    }

    /// <summary>Initializes AttributeSets, initial overrides, BaseTags, StartupEffects, and BaseAbilities from a preset asset.</summary>
    public void InitFromPreset(AbilitySystemComponentPreset preset, int? levelOverride = null)
    {
        if (preset is null || preset.IsDisposed)
            return;

        EnsurePrepared();
        _attributes!.Enable();
        _effects!.Enable();
        SetLevel(levelOverride ?? preset.DefaultLevel);

        // 1. Add data-driven AttributeSets.
        for (int i = 0; i < preset.AttributeSetDefinitions.Count; i++)
        {
            AttributeSetDefinitionAsset? def = preset.AttributeSetDefinitions[i].Res;
            if (def is not null && !def.IsDisposed)
                _attributes.AddSetInstance(new DynamicAttributeSet(def));
        }

        // 2. Add C# AttributeSets by type name.
        for (int i = 0; i < preset.AttributeSetTypeNames.Count; i++)
        {
            string typeName = preset.AttributeSetTypeNames[i];
            if (string.IsNullOrWhiteSpace(typeName))
                continue;
            Type? type = ResolveAttributeSetType(typeName);
            if (type != null)
                _attributes.AddSet(type);
            else
                Debug.LogWarning($"[GAS] Preset '{preset.PresetName}' could not resolve AttributeSet type '{typeName}'.");
        }

        // 3. Apply initial attribute overrides.
        for (int i = 0; i < preset.InitialAttributeOverrides.Count; i++)
        {
            InitialAttributeOverride ov = preset.InitialAttributeOverrides[i];
            if (ov != null && ov.Attribute.IsValid && _attributes.TryGetAttribute(in ov.Attribute, out GameplayAttribute? attr) && attr != null)
                attr.InitValue(ov.Value);
        }

        // 4. Add innate tags.
        GameplayTag[] baseTags = preset.BaseTags.Tags;
        for (int i = 0; i < baseTags.Length; i++)
            _tags!.AddInnateTag(baseTags[i]);

        // 5. Grant base abilities.
        for (int i = 0; i < preset.BaseAbilities.Count; i++)
        {
            PresetAbilityEntry entry = preset.BaseAbilities[i];
            if (entry == null) continue;
            AbilityAsset? abAsset = entry.Ability.Res;
            if (abAsset is not null && !abAsset.IsDisposed)
                _abilities!.GrantAbility(abAsset, entry.LevelOverride > 0 ? entry.LevelOverride : _level, entry.InputId);
        }

        // 6. Apply startup GameplayEffects.
        for (int i = 0; i < preset.StartupEffects.Count; i++)
        {
            GameplayEffectAsset? geAsset = preset.StartupEffects[i].Res;
            if (geAsset is not null && !geAsset.IsDisposed)
                ApplyGameplayEffectToSelf(geAsset.ToRuntimeEffect(), _level);
        }

        _initializedFromPreset = true;
    }

    // ---- Simulation Tick ----------------------------------------------------------------

    /// <summary>Optional actor clock shared by visuals and ability simulation.</summary>
    public ActionClock2D? ActionClock;

    public void TriggerHitStop(float seconds)
    {
        if (seconds <= 0f)
            return;
        bool wasFrozen = _hitStopRemaining > 0f;
        if (seconds > _hitStopRemaining)
            _hitStopRemaining = seconds;
        if (ActionClock is { IsDisposed: false }) ActionClock.SimulationPaused = true;
        if (!wasFrozen)
            OnHitStopChanged?.Invoke(true);
    }

    public void ClearHitStop()
    {
        if (_hitStopRemaining <= 0f)
            return;
        _hitStopRemaining = 0f;
        if (ActionClock is { IsDisposed: false }) ActionClock.SimulationPaused = false;
        OnHitStopChanged?.Invoke(false);
    }

    [HotPath]
    public void TickSimulation(float deltaTime)
    {
        if (!_prepared || deltaTime < 0f)
            return;

        if (_hitStopRemaining > 0f)
        {
            if (deltaTime >= _hitStopRemaining) ClearHitStop();
            else _hitStopRemaining -= deltaTime;
            return;
        }

        deltaTime *= ActionClock2D.Rate(ActionClock);
        _abilities!.Tick(deltaTime);
        _effects!.Tick(deltaTime);
    }

    // ---- Convenience Facade API ---------------------------------------------------------

    [HotPath]
    public bool HasTag(GameplayTag tag) => Tags.HasTag(tag);

    [HotPath]
    public bool HasTagExact(GameplayTag tag) => Tags.HasTagExact(tag);

    [HotPath]
    public bool HasAllTags(in GameplayTagSet set) => Tags.HasAllTags(in set);

    [HotPath]
    public bool HasAnyTags(in GameplayTagSet set) => Tags.HasAnyTags(in set);

    public T AddAttributeSet<T>() where T : AttributeSet, new() => Attributes.AddSet<T>();

    public T? GetAttributeSet<T>() where T : AttributeSet => Attributes.GetSet<T>();

    public float? GetAttributeCurrentValue(in AttributeRef attrRef) => Attributes.GetCurrentValue(in attrRef);

    public float? GetAttributeBaseValue(in AttributeRef attrRef) => Attributes.GetBaseValue(in attrRef);

    public GameplayEffectContext MakeEffectContext(object? sourceAbility = null, GameObject? causer = null)
        => new() { Instigator = this, SourceAbility = sourceAbility, EffectCauser = causer ?? OwnerGameObject };

    public GameplayEffectSpec MakeOutgoingSpec(GameplayEffect effect, float? levelOverride = null, GameplayEffectContext? context = null)
        => new(effect, this, levelOverride ?? _level, context ?? MakeEffectContext());

    public GameplayEffectSpec? MakeOutgoingSpec(GameplayEffectAsset? effectAsset, float? levelOverride = null, GameplayEffectContext? context = null)
        => effectAsset is not null && !effectAsset.IsDisposed
            ? MakeOutgoingSpec(effectAsset.ToRuntimeEffect(), levelOverride, context)
            : null;

    public ActiveGameplayEffectHandle ApplyGameplayEffectSpecToTarget(GameplayEffectSpec spec, IAbilitySystemComponent target)
        => target != null ? target.Effects.ApplyEffectSpec(spec) : ActiveGameplayEffectHandle.Invalid;

    public ActiveGameplayEffectHandle ApplyGameplayEffectToTarget(
        GameplayEffect effect,
        IAbilitySystemComponent target,
        float? levelOverride = null,
        GameplayEffectContext? context = null)
    {
        return ApplyGameplayEffectSpecToTarget(MakeOutgoingSpec(effect, levelOverride, context), target);
    }

    public ActiveGameplayEffectHandle ApplyGameplayEffectToTarget(
        GameplayEffectAsset? effectAsset,
        IAbilitySystemComponent target,
        float? levelOverride = null,
        GameplayEffectContext? context = null)
    {
        return effectAsset is not null && !effectAsset.IsDisposed
            ? ApplyGameplayEffectToTarget(effectAsset.ToRuntimeEffect(), target, levelOverride, context)
            : ActiveGameplayEffectHandle.Invalid;
    }

    public ActiveGameplayEffectHandle ApplyGameplayEffectToSelf(
        GameplayEffect effect,
        float? levelOverride = null,
        GameplayEffectContext? context = null)
    {
        return ApplyGameplayEffectToTarget(effect, this, levelOverride, context);
    }

    public ActiveGameplayEffectHandle ApplyGameplayEffectToSelf(
        GameplayEffectAsset? effectAsset,
        float? levelOverride = null,
        GameplayEffectContext? context = null)
    {
        return effectAsset is not null && !effectAsset.IsDisposed
            ? ApplyGameplayEffectToTarget(effectAsset.ToRuntimeEffect(), this, levelOverride, context)
            : ActiveGameplayEffectHandle.Invalid;
    }

    public bool RemoveActiveGameplayEffect(ActiveGameplayEffectHandle handle, bool isPremature = true)
        => Effects.RemoveActiveEffect(handle, isPremature);

    public AbilitySpecHandle GrantAbility(GameplayAbility ability, int? level = null, int inputId = -1)
        => Abilities.GrantAbility(ability, level, inputId);

    public AbilitySpecHandle GrantAbility(AbilityAsset? asset, int? level = null, int inputId = -1)
        => Abilities.GrantAbility(asset, level, inputId);

    public bool TryActivateAbility(string abilityName, in AbilityActivationContext context = default)
        => Abilities.TryActivateAbility(abilityName, in context);

    public bool TryActivateAbility(AbilitySpecHandle handle, in AbilityActivationContext context = default)
        => Abilities.TryActivateAbility(handle, in context);

    public int TryActivateAbilitiesByTag(GameplayTag tag, in AbilityActivationContext context = default)
        => Abilities.TryActivateAbilitiesByTag(tag, in context);

    public void AbilityLocalInputPressed(int inputId, in AbilityActivationContext context = default)
        => Abilities.AbilityLocalInputPressed(inputId, in context);

    public void AbilityLocalInputReleased(int inputId)
        => Abilities.AbilityLocalInputReleased(inputId);

    public void SendGameplayEvent(GameplayTag eventTag, in GameplayEventData payload)
    {
        if (GasWorld.Current.HasDebugSink)
            GasWorld.Current.EmitDebug(GasDebugEventKind.GameplayEventSent, DisplayName, payload.Instigator?.DisplayName ?? "", eventTag.Name, $"Mag={payload.EventMagnitude:0.##}");
        Events.SendEvent(eventTag, in payload);
    }

    public void ExecuteGameplayCue(GameplayTag cueTag, in GameplayCueParameters parameters)
        => GameplayCueManager.Current.HandleCueTag(this, cueTag, GameplayCueTriggerPhase.OnExecute, in parameters);

    // ---- Internal Bridges from Effects & Abilities --------------------------------------

    public void NotifyGameplayEffectCue(GameplayEffectSpec spec, GameplayCueTriggerPhase phase, float deltaTime = 0f)
        => GameplayCueManager.Current.DispatchEffectCues(this, spec, phase, deltaTime);

    public void NotifyGameplayEffectCueTag(GameplayTag cueTag, GameplayEffectSpec spec, GameplayCueTriggerPhase phase)
        => NotifyGameplayEffectCueTag(cueTag, spec, phase, 0f);

    public void NotifyGameplayEffectCueTag(GameplayTag cueTag, GameplayEffectSpec spec, GameplayCueTriggerPhase phase, float rawMagnitude)
    {
        GameplayCueParameters p = GameplayCueParameters.FromEffectSpec(spec, cueTag);
        p.RawMagnitude = rawMagnitude;
        GameplayCueManager.Current.HandleCueTag(this, cueTag, phase, in p, sourceKey: spec);
    }

    public void NotifyAbilityCueAsset(ScriptableObject cueAsset, AbilitySpec spec, GameplayCueTriggerPhase phase, float deltaTime = 0f)
    {
        GameplayCueParameters p = GameplayCueParameters.FromAbilitySpec(spec);
        GameplayCueManager.Current.HandleCueAsset(this, cueAsset, phase, in p, sourceKey: spec, deltaTime: deltaTime);
    }

    public void NotifyAbilityCueTag(GameplayTag cueTag, AbilitySpec spec, GameplayCueTriggerPhase phase, float deltaTime = 0f)
    {
        GameplayCueParameters p = GameplayCueParameters.FromAbilitySpec(spec, cueTag);
        GameplayCueManager.Current.HandleCueTag(this, cueTag, phase, in p, sourceKey: spec, deltaTime: deltaTime);
    }

    public void NotifyEffectGrantedAbilitiesApplied(GameplayEffectSpec spec)
    {
        List<GrantedAbilityConfig> list = spec.Effect.GrantedAbilities;
        if (list.Count == 0)
            return;

        for (int i = 0; i < list.Count; i++)
        {
            GrantedAbilityConfig cfg = list[i];
            if (cfg == null || string.IsNullOrWhiteSpace(cfg.AbilityName))
                continue;

            AbilitySpec? existing = Abilities.FindByName(cfg.AbilityName);
            if (existing == null)
                continue;

            bool tracked = false;
            for (int j = 0; j < _effectGrantedAbilities.Count; j++)
            {
                if (ReferenceEquals(_effectGrantedAbilities[j].SourceSpec, spec) && _effectGrantedAbilities[j].Handle == existing.Handle)
                {
                    tracked = true;
                    break;
                }
            }
            if (!tracked)
                _effectGrantedAbilities.Add(new EffectGrantedAbilityEntry(spec, cfg, existing.Handle));

            if (cfg.ActivationPolicy == GrantedAbilityActivationPolicy.ActivateOnEffectActivated
                || cfg.ActivationPolicy == GrantedAbilityActivationPolicy.SyncWithEffect)
            {
                Abilities.TryActivateAbility(existing.Handle);
            }
        }
    }

    public void NotifyEffectGrantedAbilitiesDeactivated(GameplayEffectSpec spec)
    {
        for (int i = 0; i < _effectGrantedAbilities.Count; i++)
        {
            EffectGrantedAbilityEntry entry = _effectGrantedAbilities[i];
            if (!ReferenceEquals(entry.SourceSpec, spec))
                continue;
            if (entry.Config.ActivationPolicy == GrantedAbilityActivationPolicy.SyncWithEffect)
                Abilities.FindByHandle(entry.Handle)?.EndAbility();
        }
    }

    public void NotifyEffectGrantedAbilitiesRemoved(GameplayEffectSpec spec)
    {
        for (int i = _effectGrantedAbilities.Count - 1; i >= 0; i--)
        {
            EffectGrantedAbilityEntry entry = _effectGrantedAbilities[i];
            if (!ReferenceEquals(entry.SourceSpec, spec))
                continue;

            _effectGrantedAbilities.RemoveAt(i);
            if (entry.Config.RemovePolicy == GrantedAbilityRemovePolicy.CancelAndRemoveOnEffectRemoved)
                Abilities.RemoveAbility(entry.Handle);
        }
    }

    private static Type? ResolveAttributeSetType(string typeName)
    {
        Type? direct = Type.GetType(typeName, throwOnError: false);
        if (direct != null && typeof(AttributeSet).IsAssignableFrom(direct) && !direct.IsAbstract)
            return direct;

        var assemblies = AppDomain.CurrentDomain.GetAssemblies();
        for (int i = 0; i < assemblies.Length; i++)
        {
            Type? found = assemblies[i].GetType(typeName, throwOnError: false, ignoreCase: true);
            if (found != null && typeof(AttributeSet).IsAssignableFrom(found) && !found.IsAbstract)
                return found;
        }
        return null;
    }
}

/// <summary>Convenience extension methods for retrieving GAS components from any GameObject.</summary>
public static class GasGameObjectExtensions
{
    public static AbilitySystemComponent? GetAbilitySystemComponent(this GameObject? go, bool searchParents = true)
    {
        return GasComponentLookup.FindAsc(go, searchParents) as AbilitySystemComponent;
    }

    public static IAbilitySystemComponent? GetAbilitySystem(this GameObject? go, bool searchParents = true)
    {
        return GasComponentLookup.FindAsc(go, searchParents);
    }
}
