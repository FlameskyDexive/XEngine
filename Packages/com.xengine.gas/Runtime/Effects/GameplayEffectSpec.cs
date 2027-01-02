// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine;

namespace XEngine.GAS;

/// <summary>Versioned value-type handle identifying one active Duration/Infinite GameplayEffect instance.</summary>
public readonly struct ActiveGameplayEffectHandle : IEquatable<ActiveGameplayEffectHandle>
{
    public static readonly ActiveGameplayEffectHandle Invalid = default;

    public readonly int Id;
    public readonly int Generation;

    internal ActiveGameplayEffectHandle(int id, int generation)
    {
        Id = id;
        Generation = generation;
    }

    public bool IsValid => Id > 0;
    public bool Equals(ActiveGameplayEffectHandle other) => Id == other.Id && Generation == other.Generation;
    public override bool Equals(object? obj) => obj is ActiveGameplayEffectHandle other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Id, Generation);
    public static bool operator ==(ActiveGameplayEffectHandle a, ActiveGameplayEffectHandle b) => a.Equals(b);
    public static bool operator !=(ActiveGameplayEffectHandle a, ActiveGameplayEffectHandle b) => !a.Equals(b);
    public override string ToString() => IsValid ? $"GEHandle({Id}:{Generation})" : "GEHandle(Invalid)";
}

/// <summary>
/// Live instance of a <see cref="GameplayEffect"/> carrying SetByCaller values, attribute
/// snapshots, stack count, duration/period progress, and combat context.
/// Implements <see cref="IAggregatorModifierEvaluator"/> directly so <see cref="AttributeAggregator"/>
/// evaluates dynamic modifiers with zero closure allocations.
/// </summary>
public sealed class GameplayEffectSpec : IAggregatorModifierEvaluator
{
    private Dictionary<GameplayTag, float>? _setByCallerByTag;
    private Dictionary<string, float>? _setByCallerByName;
    // Effects can escape through cues and callbacks. Keep snapshots owned by the spec,
    // storing both values together and only allocating entries for actual attributes.
    private readonly record struct Capture(string Name, float Current, float Base);
    private Capture[] _source = Array.Empty<Capture>();
    private Capture[] _target = Array.Empty<Capture>();

    public GameplayEffectSpec(
        GameplayEffect effect,
        IAbilitySystemComponent? source,
        float level = 1f,
        GameplayEffectContext? context = null)
    {
        Effect = effect ?? throw new ArgumentNullException(nameof(effect));
        Source = source;
        Level = level;
        Context = context ?? new GameplayEffectContext { Instigator = source };
        DurationPolicy = effect.DurationPolicy;
        StackCount = 1;
        CaptureSourceSnapshot();
    }

    public GameplayEffect Effect { get; }
    public ActiveGameplayEffectHandle Handle { get; internal set; }
    public IAbilitySystemComponent? Source { get; private set; }
    public IAbilitySystemComponent? Owner { get; private set; }
    public GameplayEffectContext Context { get; }

    public float Level { get; set; }
    public EffectsDurationPolicy DurationPolicy { get; set; }
    public float Duration { get; internal set; }
    public float ElapsedTime { get; internal set; }
    public float PeriodElapsed { get; internal set; }
    public int StackCount { get; internal set; }

    public bool IsApplied { get; internal set; }
    public bool IsActive { get; internal set; }

    /// <summary>Runtime durational cue specs owned by this effect (populated by GameplayCueManager).</summary>
    internal List<object>? ActiveDurationalCues { get; set; }

    public event Action<GameplayEffectSpec, int, int>? OnStackCountChanged;

    public float TimeRemaining
    {
        get
        {
            if (DurationPolicy == EffectsDurationPolicy.Infinite)
                return -1f;
            if (DurationPolicy == EffectsDurationPolicy.Instant)
                return 0f;
            float rem = Duration - ElapsedTime;
            return rem > 0f ? rem : 0f;
        }
    }

    public void SetDuration(float duration)
    {
        Duration = duration < 0f ? 0f : duration;
    }

    public void RefreshDuration()
    {
        ElapsedTime = 0f;
    }

    public void ResetPeriodTimer()
    {
        PeriodElapsed = 0f;
    }

    internal void BindTarget(IAbilitySystemComponent owner)
    {
        Owner = owner;
        CaptureTargetSnapshot();
        if (Duration <= 0f && DurationPolicy == EffectsDurationPolicy.Duration)
            Duration = Effect.EvaluateDuration(this);
    }

    public GameplayEffectSpec SetByCaller(GameplayTag tag, float value)
    {
        if (!tag.IsValid) return this;
        _setByCallerByTag ??= new Dictionary<GameplayTag, float>(4);
        _setByCallerByTag[tag] = value;
        return this;
    }

    public GameplayEffectSpec SetByCaller(string key, float value)
    {
        if (string.IsNullOrEmpty(key)) return this;
        _setByCallerByName ??= new Dictionary<string, float>(4, StringComparer.OrdinalIgnoreCase);
        _setByCallerByName[key] = value;
        return this;
    }

    public bool TryGetSetByCallerValue(GameplayTag tag, out float value)
    {
        if (_setByCallerByTag != null && tag.IsValid)
            return _setByCallerByTag.TryGetValue(tag, out value);
        value = 0f;
        return false;
    }

    public bool TryGetSetByCallerValue(string key, out float value)
    {
        if (_setByCallerByName != null && !string.IsNullOrEmpty(key))
            return _setByCallerByName.TryGetValue(key, out value);
        value = 0f;
        return false;
    }

    private static Capture[] Snapshot(AttributeSetContainer attributes, Capture[] storage)
    {
        var sets = attributes.Sets;
        int count = 0;
        for (int i = 0; i < sets.Count; i++) count += sets[i].Attributes.Count;
        if (storage.Length != count) storage = count == 0 ? Array.Empty<Capture>() : new Capture[count];
        int entry = 0;
        for (int i = 0; i < sets.Count; i++)
        {
            var items = sets[i].Attributes;
            for (int j = 0; j < items.Count; j++)
            {
                var attribute = items[j];
                storage[entry++] = new Capture(attribute.FullName, attribute.CurrentValue, attribute.BaseValue);
            }
        }
        return storage;
    }

    public void CaptureSourceSnapshot()
    {
        if (Source != null) _source = Snapshot(Source.Attributes, _source);
    }

    public void CaptureTargetSnapshot()
    {
        if (Owner == null) return;
        if (ReferenceEquals(Owner, Source)) _target = _source;
        else _target = Snapshot(Owner.Attributes, ReferenceEquals(_target, _source) ? Array.Empty<Capture>() : _target);
    }

    public bool TryGetCapturedAttributeValue(
        in AttributeRef attrRef,
        AttributeCaptureSource captureSource,
        AttributeCaptureType captureType,
        AttributeCaptureValueSource valueSource,
        out float value)
    {
        value = 0f;
        if (!attrRef.IsValid)
            return false;

        if (captureType == AttributeCaptureType.Snapshot)
        {
            string fullName = attrRef.FullName;
            var values = captureSource == AttributeCaptureSource.Source ? _source : _target;
            for (int i = values.Length - 1; i >= 0; --i)
            {
                ref readonly var capture = ref values[i];
                if (!string.Equals(capture.Name, fullName, StringComparison.OrdinalIgnoreCase)) continue;
                switch (valueSource)
                {
                    case AttributeCaptureValueSource.CurrentValue: value = capture.Current; return true;
                    case AttributeCaptureValueSource.BaseValue: value = capture.Base; return true;
                    case AttributeCaptureValueSource.BonusValue: value = capture.Current - capture.Base; return true;
                }
            }
            return false;
        }

        // Live Track mode: query live participant attributes.
        IAbilitySystemComponent? participant = captureSource == AttributeCaptureSource.Source ? Source : Owner;
        if (participant == null || !participant.Attributes.TryGetAttribute(in attrRef, out GameplayAttribute? attr) || attr == null)
            return false;

        value = valueSource switch
        {
            AttributeCaptureValueSource.CurrentValue => attr.CurrentValue,
            AttributeCaptureValueSource.BaseValue => attr.BaseValue,
            AttributeCaptureValueSource.BonusValue => attr.CurrentValue - attr.BaseValue,
            _ => attr.CurrentValue,
        };
        return true;
    }

    internal void RaiseStackChanged(int oldCount, int newCount)
    {
        if (oldCount != newCount)
            OnStackCountChanged?.Invoke(this, oldCount, newCount);
    }

    [HotPath]
    float IAggregatorModifierEvaluator.EvaluateMagnitude(object source, int modifierIndex)
    {
        List<GameplayEffectModifier> mods = Effect.Modifiers;
        if ((uint)modifierIndex >= (uint)mods.Count)
            return 0f;
        return mods[modifierIndex].EvaluateMagnitude(this);
    }
}
