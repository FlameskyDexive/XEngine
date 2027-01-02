// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>Single mapping from a <c>GameplayCue.*</c> tag to its visual/audio asset.</summary>
public sealed class GameplayCueTableEntry
{
    public GameplayTag CueTag;
    public AssetRef<GameplayCueAsset> CueAsset;
    public string Notes = "";
}

/// <summary>Project-wide Tag-to-Cue routing table persisted as Echo text.</summary>
[CreateAssetMenu("GAS/Gameplay Cue Table")]
public sealed class GameplayCueTableAsset : ScriptableObject
{
    [ListDrawerSettings(ShowItemCount = true)]
    public List<GameplayCueTableEntry> Entries = new();

    protected override void OnEnable()
    {
        GameplayCueManager.Current.RegisterCueTable(this);
    }

    public override void OnValidate()
    {
        Entries ??= new List<GameplayCueTableEntry>();
        GameplayCueManager.Current.RegisterCueTable(this);
    }
}

/// <summary>
/// Dual-mode GameplayCue dispatcher supporting BOTH UE-style Tag-routed cues (<c>GameplayCue.*</c>
/// looked up via registered assets/handlers with hierarchical fallback) AND direct-asset cues
/// attached to GameplayEffects or TimelineAbilities.
/// </summary>
public sealed class GameplayCueManager
{
    private readonly struct ActiveAbilityCueKey : IEquatable<ActiveAbilityCueKey>
    {
        public readonly IAbilitySystemComponent Owner;
        public readonly object SourceKey;
        public readonly int TagOrAssetHash;

        public ActiveAbilityCueKey(IAbilitySystemComponent owner, object sourceKey, int tagOrAssetHash)
        {
            Owner = owner;
            SourceKey = sourceKey;
            TagOrAssetHash = tagOrAssetHash;
        }

        public bool Equals(ActiveAbilityCueKey other)
            => ReferenceEquals(Owner, other.Owner)
            && ReferenceEquals(SourceKey, other.SourceKey)
            && TagOrAssetHash == other.TagOrAssetHash;

        public override bool Equals(object? obj) => obj is ActiveAbilityCueKey other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Owner, SourceKey, TagOrAssetHash);
    }

    private static GameplayCueManager? s_current;

    private readonly Dictionary<int, GameplayCueAsset> _tagToAsset = new(32);
    private readonly Dictionary<int, List<IGameplayCueHandler>> _tagToHandlers = new(32);
    private readonly Dictionary<ActiveAbilityCueKey, GameplayCueDurationalSpec> _activeAbilityDurationalSpecs = new(16);

    public static GameplayCueManager Current => s_current ??= new GameplayCueManager();

    public void RegisterCueAsset(GameplayTag cueTag, GameplayCueAsset asset)
    {
        if (!cueTag.IsValid || asset is null || asset.IsDisposed)
            return;
        _tagToAsset[cueTag.Id] = asset;
    }

    public void UnregisterCueAsset(GameplayTag cueTag)
    {
        if (cueTag.IsValid)
            _tagToAsset.Remove(cueTag.Id);
    }

    public void RegisterCueTable(GameplayCueTableAsset? table)
    {
        if (table is null || table.IsDisposed || table.Entries == null)
            return;

        for (int i = 0; i < table.Entries.Count; i++)
        {
            GameplayCueTableEntry entry = table.Entries[i];
            if (entry == null || !entry.CueTag.IsValid)
                continue;
            GameplayCueAsset? asset = entry.CueAsset.Res;
            if (asset is not null && !asset.IsDisposed)
                _tagToAsset[entry.CueTag.Id] = asset;
        }
    }

    public void RegisterHandler(GameplayTag cueTag, IGameplayCueHandler handler)
    {
        if (!cueTag.IsValid || handler == null)
            return;
        if (!_tagToHandlers.TryGetValue(cueTag.Id, out List<IGameplayCueHandler>? list))
        {
            list = new List<IGameplayCueHandler>(2);
            _tagToHandlers[cueTag.Id] = list;
        }
        for (int i = 0; i < list.Count; i++)
            if (ReferenceEquals(list[i], handler)) return;
        list.Add(handler);
    }

    public void UnregisterHandler(GameplayTag cueTag, IGameplayCueHandler handler)
    {
        if (!cueTag.IsValid || handler == null)
            return;
        if (_tagToHandlers.TryGetValue(cueTag.Id, out List<IGameplayCueHandler>? list))
            list.Remove(handler);
    }

    /// <summary>Triggers a single Tag-routed GameplayCue (with parent-tag hierarchical fallback).</summary>
    public void HandleCueTag(
        IAbilitySystemComponent target,
        GameplayTag cueTag,
        GameplayCueTriggerPhase phase,
        in GameplayCueParameters parameters,
        object? sourceKey = null,
        float deltaTime = 0f)
    {
        if (target == null || !cueTag.IsValid)
            return;

        GameplayCueParameters resolvedParams = parameters;
        resolvedParams.OriginalTag = cueTag;

        // Walk up tag hierarchy (e.g. GameplayCue.Hit.Crit -> GameplayCue.Hit) until a handler/asset matches.
        GameplayTag cursor = cueTag;
        while (cursor.IsValid)
        {
            bool handled = false;
            resolvedParams.MatchedTag = cursor;

            if (_tagToHandlers.TryGetValue(cursor.Id, out List<IGameplayCueHandler>? handlers) && handlers.Count > 0)
            {
                for (int i = 0; i < handlers.Count; i++)
                    handlers[i].HandleCue(target, phase, in resolvedParams, deltaTime);
                handled = true;
            }

            if (_tagToAsset.TryGetValue(cursor.Id, out GameplayCueAsset? asset) && asset is not null && !asset.IsDisposed)
            {
                HandleCueAsset(target, asset, phase, in resolvedParams, sourceKey ?? cursor, deltaTime);
                handled = true;
            }

            if (handled)
            {
                if (phase != GameplayCueTriggerPhase.OnTick && GasWorld.Current.HasDebugSink)
                    GasWorld.Current.EmitDebug(GasDebugEventKind.CueTriggered, target.DisplayName, parameters.Instigator?.DisplayName ?? "", cursor.Name, phase.ToString());
                return;
            }

            cursor = cursor.Parent;
        }
    }

    /// <summary>Executes a direct GameplayCueAsset (Instant or Durational).</summary>
    public void HandleCueAsset(
        IAbilitySystemComponent target,
        ScriptableObject? cueAssetObj,
        GameplayCueTriggerPhase phase,
        in GameplayCueParameters parameters,
        object? sourceKey = null,
        float deltaTime = 0f)
    {
        if (target == null || cueAssetObj is not GameplayCueAsset cueAsset || cueAsset.IsDisposed)
            return;

        if (cueAsset is GameplayCueInstantAsset instantAsset)
        {
            if (phase == GameplayCueTriggerPhase.OnTick || !instantAsset.CanTrigger(target))
                return;
            GameplayCueInstantSpec spec = instantAsset.CreateSpec(target, in parameters);
            if (spec.CanTrigger())
                spec.Trigger();
            return;
        }

        if (cueAsset is GameplayCueDurationalAsset durationalAsset)
        {
            var key = new ActiveAbilityCueKey(target, sourceKey ?? durationalAsset, durationalAsset.GetHashCode());
            switch (phase)
            {
                case GameplayCueTriggerPhase.OnAdd:
                {
                    if (!durationalAsset.CanTrigger(target))
                        return;
                    if (_activeAbilityDurationalSpecs.ContainsKey(key))
                        return;
                    GameplayCueDurationalSpec durSpec = durationalAsset.CreateSpec(target, in parameters);
                    durSpec.IsAdded = true;
                    _activeAbilityDurationalSpecs[key] = durSpec;
                    durSpec.OnAdd();
                    break;
                }
                case GameplayCueTriggerPhase.OnActivate:
                    if (_activeAbilityDurationalSpecs.TryGetValue(key, out GameplayCueDurationalSpec? actSpec))
                        actSpec.OnEffectActivated();
                    break;
                case GameplayCueTriggerPhase.OnDeactivate:
                    if (_activeAbilityDurationalSpecs.TryGetValue(key, out GameplayCueDurationalSpec? deactSpec))
                        deactSpec.OnEffectDeactivated();
                    break;
                case GameplayCueTriggerPhase.OnTick:
                    if (_activeAbilityDurationalSpecs.TryGetValue(key, out GameplayCueDurationalSpec? tickSpec))
                        tickSpec.OnTick(deltaTime);
                    break;
                case GameplayCueTriggerPhase.OnRemove:
                    if (_activeAbilityDurationalSpecs.Remove(key, out GameplayCueDurationalSpec? remSpec))
                    {
                        remSpec.IsAdded = false;
                        remSpec.OnRemove();
                    }
                    break;
            }
        }
    }

    /// <summary>Routes all Tag-based and Direct-Asset cues attached to a <see cref="GameplayEffectSpec"/>.</summary>
    public void DispatchEffectCues(IAbilitySystemComponent target, GameplayEffectSpec spec, GameplayCueTriggerPhase phase, float deltaTime = 0f)
    {
        if (target == null || spec == null)
            return;

        GameplayEffect effect = spec.Effect;
        GameplayCueParameters parameters = GameplayCueParameters.FromEffectSpec(spec);

        // 1. Tag-routed cues on the GE.
        GameplayTag[] cueTags = effect.CueTags.Tags;
        for (int i = 0; i < cueTags.Length; i++)
            HandleCueTag(target, cueTags[i], phase, in parameters, sourceKey: spec, deltaTime: deltaTime);

        // 2. Direct Instant cue assets by phase.
        List<ScriptableObject>? instantList = phase switch
        {
            GameplayCueTriggerPhase.OnExecute => effect.CueOnExecuteAssets,
            GameplayCueTriggerPhase.OnAdd => effect.CueOnAddAssets,
            GameplayCueTriggerPhase.OnRemove => effect.CueOnRemoveAssets,
            GameplayCueTriggerPhase.OnActivate => effect.CueOnActivateAssets,
            GameplayCueTriggerPhase.OnDeactivate => effect.CueOnDeactivateAssets,
            GameplayCueTriggerPhase.OnImmunity => effect.CueOnImmunityAssets,
            _ => null,
        };

        if (instantList != null)
        {
            for (int i = 0; i < instantList.Count; i++)
                HandleCueAsset(target, instantList[i], phase, in parameters, sourceKey: spec, deltaTime: deltaTime);
        }

        // 3. Direct Durational cue assets synced with the GE lifecycle.
        List<ScriptableObject> durList = effect.CueDurationalAssets;
        if (durList.Count > 0 && phase != GameplayCueTriggerPhase.OnExecute && phase != GameplayCueTriggerPhase.OnImmunity)
        {
            for (int i = 0; i < durList.Count; i++)
                HandleCueAsset(target, durList[i], phase, in parameters, sourceKey: spec, deltaTime: deltaTime);
        }
    }

    public void ClearForTests()
    {
        _tagToAsset.Clear();
        _tagToHandlers.Clear();
        _activeAbilityDurationalSpecs.Clear();
    }
}
