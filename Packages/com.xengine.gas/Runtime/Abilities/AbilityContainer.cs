// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine;

namespace XEngine.GAS;

/// <summary>
/// Manages all granted <see cref="AbilitySpec"/> instances on an ASC, handles input routing,
/// tag-based cancellation/blocking, and automatic <see cref="AbilityTriggerData"/> wiring.
/// </summary>
public sealed class AbilityContainer
{
    private readonly struct TriggerBinding
    {
        public readonly AbilitySpec Spec;
        public readonly AbilityTriggerData Trigger;
        public readonly GameplayEventRouter.GameplayEventHandler? EventHandler;
        public readonly Action<GameplayTag, int>? TagHandler;

        public TriggerBinding(
            AbilitySpec spec,
            AbilityTriggerData trigger,
            GameplayEventRouter.GameplayEventHandler? eventHandler,
            Action<GameplayTag, int>? tagHandler)
        {
            Spec = spec;
            Trigger = trigger;
            EventHandler = eventHandler;
            TagHandler = tagHandler;
        }
    }

    private readonly IAbilitySystemComponent _owner;
    private readonly List<AbilitySpec> _specs = new(8);
    private readonly Dictionary<string, AbilitySpec> _byName = new(8, StringComparer.OrdinalIgnoreCase);
    private readonly List<(AbilitySpec Spec, int Activation)> _tickScratch = new(8);
    private readonly List<TriggerBinding> _triggerBindings = new(8);
    private int _nextHandleId = 1;

    private int _bufferedInputId = -1;
    private float _bufferedInputTimer;
    private AbilityActivationContext _bufferedContext;

    private int _serialInputId = -1;
    private string _serialNextAbilityName = string.Empty;
    private float _serialWindowRemaining;

    public AbilityContainer(IAbilitySystemComponent owner)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
    }

    /// <summary>When true (sandbox/testing mode), bypasses cooldown checks and skips applying cooldown GEs.</summary>
    public bool IgnoreCooldowns { get; set; }

    /// <summary>When true (sandbox/testing mode), bypasses cost checks and skips applying cost GEs.</summary>
    public bool IgnoreCosts { get; set; }

    /// <summary>Window in seconds to buffer an action input pressed slightly before a cancel/combo window opens.</summary>
    public float InputBufferSeconds { get; set; } = 0.22f;

    public bool HasBufferedInput => _bufferedInputId >= 0 && _bufferedInputTimer > 0f;
    public int BufferedInputId => HasBufferedInput ? _bufferedInputId : -1;
    public string PendingSerialAbilityName => _serialWindowRemaining > 0f ? _serialNextAbilityName : string.Empty;

    public IReadOnlyList<AbilitySpec> Specs => _specs;
    public int Count => _specs.Count;

    public event Action<AbilitySpec>? OnAbilityGranted;
    public event Action<AbilitySpec>? OnAbilityRemoved;

    public AbilitySpecHandle GrantAbility(GameplayAbility ability, int? level = null, int inputId = -1)
    {
        if (ability == null)
            return AbilitySpecHandle.Invalid;

        if (_byName.TryGetValue(ability.Name, out AbilitySpec? existing))
        {
            if (level.HasValue) existing.Level = level.Value;
            if (inputId >= 0) existing.InputId = inputId;
            return existing.Handle;
        }

        AbilitySpec spec = ability.CreateSpec(_owner);
        spec.Handle = new AbilitySpecHandle(_nextHandleId++);
        spec.Level = level ?? _owner.Level;
        spec.InputId = inputId;

        _specs.Add(spec);
        _byName[ability.Name] = spec;
        RegisterTriggers(spec);

        OnAbilityGranted?.Invoke(spec);
        if (GasWorld.Current.HasDebugSink)
            GasWorld.Current.EmitDebug(GasDebugEventKind.AbilityGranted, _owner.DisplayName, _owner.DisplayName, ability.Name, $"Level={spec.Level}");

        if (ability.ActivationPolicy == AbilityActivationPolicy.OnSpawn)
            spec.TryActivate(AbilityActivationContext.Empty);

        return spec.Handle;
    }

    public AbilitySpecHandle GrantAbility(AbilityAsset? asset, int? level = null, int inputId = -1)
    {
        if (asset is null || asset.IsDisposed)
            return AbilitySpecHandle.Invalid;
        return GrantAbility(asset.CreateAbility(), level, inputId);
    }

    public bool RemoveAbility(AbilitySpecHandle handle)
    {
        AbilitySpec? spec = FindByHandle(handle);
        return spec != null && RemoveSpecInternal(spec);
    }

    public bool RemoveAbility(string abilityName)
    {
        if (string.IsNullOrEmpty(abilityName))
            return false;
        return _byName.TryGetValue(abilityName, out AbilitySpec? spec) && RemoveSpecInternal(spec);
    }

    public AbilitySpec? FindByName(string abilityName)
    {
        if (string.IsNullOrEmpty(abilityName))
            return null;
        return _byName.TryGetValue(abilityName, out AbilitySpec? spec) ? spec : null;
    }

    public AbilitySpec? FindByHandle(AbilitySpecHandle handle)
    {
        if (!handle.IsValid)
            return null;
        for (int i = 0; i < _specs.Count; i++)
        {
            if (_specs[i].Handle == handle)
                return _specs[i];
        }
        return null;
    }

    public bool TryActivateAbility(string abilityName, in AbilityActivationContext context = default)
    {
        AbilitySpec? spec = FindByName(abilityName);
        return spec != null && spec.TryActivate(in context);
    }

    /// <summary>
    /// Force-activates <paramref name="abilityName"/>, optionally cancelling currently active abilities
    /// (used for <c>AutoNextAbilityName</c> seamless transitions and sandbox direct triggers).
    /// </summary>
    public bool TryForceActivateAbility(string abilityName, in AbilityActivationContext context = default, bool cancelActive = true)
    {
        AbilitySpec? spec = FindByName(abilityName);
        if (spec == null)
            return false;

        if (cancelActive)
        {
            for (int i = _specs.Count - 1; i >= 0; i--)
            {
                if (_specs[i].IsActive && !ReferenceEquals(_specs[i], spec))
                    _specs[i].CancelAbility();
            }
            if (spec.IsActive)
                spec.CancelAbility();
        }
        else if (spec.IsActive)
        {
            return false;
        }

        RecordSerialStageFromSpec(spec);
        ClearInputBuffer();
        return spec.ForceActivateInternal(in context);
    }

    /// <summary>
    /// Combo/cancel-aware action input entry point: checks active cancel windows, then serial
    /// follow-up stages, then the canonical ability bound to <paramref name="inputId"/>.
    /// Buffers the input for <see cref="InputBufferSeconds"/> when locked.
    /// </summary>
    public bool TryTriggerInput(int inputId, in AbilityActivationContext context = default, bool allowBuffer = true)
    {
        // 1. Check active ability's CancelRules first.
        AbilitySpec? active = FindFirstActiveWithCancelRules();
        if (active != null)
        {
            AbilityCancelRule? rule = FindMatchingCancelRule(active, inputId);
            if (rule != null && !string.IsNullOrEmpty(rule.NextAbilityName))
            {
                AbilitySpec? nextSpec = FindByName(rule.NextAbilityName);
                if (nextSpec != null)
                {
                    if (!rule.IsChainContinuation && !nextSpec.CommitCheck())
                        return false;
                    return TryForceActivateAbility(rule.NextAbilityName, in context, cancelActive: true);
                }
            }

            // Authored frame windows follow the action's playback rate and local hit stop.
            if (active is TimelineAbilitySpec timeline && timeline.GetCombo(inputId) is { } combo)
                return Transition(timeline, combo, in context);

            if (allowBuffer && InputBufferSeconds > 0f)
            {
                _bufferedInputId = inputId;
                _bufferedInputTimer = InputBufferSeconds;
                _bufferedContext = context;
            }
            return false;
        }

        // 2. Check active serial follow-up window (e.g., s1_1 -> s1_2 -> s1_3).
        if (_serialWindowRemaining > 0f && inputId == _serialInputId && !string.IsNullOrEmpty(_serialNextAbilityName))
        {
            string followUp = _serialNextAbilityName;
            _serialWindowRemaining = 0f;
            _serialNextAbilityName = string.Empty;
            _serialInputId = -1;
            if (TryForceActivateAbility(followUp, in context, cancelActive: false))
                return true;
        }

        // 3. Activate default granted ability bound to inputId.
        for (int i = 0; i < _specs.Count; i++)
        {
            AbilitySpec spec = _specs[i];
            if (spec.InputId != inputId)
                continue;
            if (spec.TryActivate(in context))
            {
                RecordSerialStageFromSpec(spec);
                ClearInputBuffer();
                return true;
            }
            if (allowBuffer && InputBufferSeconds > 0f)
            {
                _bufferedInputId = inputId;
                _bufferedInputTimer = InputBufferSeconds;
                _bufferedContext = context;
            }
            return false;
        }

        return false;
    }

    public CooldownTimer GetAbilityCooldownRemaining(string abilityName)
    {
        AbilitySpec? spec = FindByName(abilityName);
        return spec != null ? spec.CheckCooldown() : default;
    }

    internal bool ConsumeCombo(TimelineAbilitySpec current, float elapsed)
    {
        if (_bufferedInputId < 0 || _bufferedInputTimer <= elapsed ||
            current.GetCombo(_bufferedInputId) is not { } action) return false;
        var context = _bufferedContext;
        return Transition(current, action, in context);
    }

    private bool Transition(TimelineAbilitySpec current, AttackWindow2D action, in AbilityActivationContext context)
    {
        var next = FindByName(action.NextCombo);
        if (next is null || (next.IsActive && !ReferenceEquals(next, current))) return false;
        bool forced = action.ComboPolicy == ComboPolicy2D.Forced;
        if (!forced)
        {
            var previous = next.Continuation;
            next.Continuation = action.ComboPolicy;
            try
            {
                var check = ReferenceEquals(next, current)
                    ? next.CheckActivation(context.Target, allowRestart: true)
                    : next.CanActivate(context.Target);
                if (check != AbilityActivateResult.Success) return false;
            }
            finally { next.Continuation = previous; }
        }
        ClearInputBuffer();
        current.CancelAbility();
        if (next.IsActive) return false;
        next.Continuation = action.ComboPolicy;
        try
        {
            return forced ? next.ForceActivateInternal(in context) : next.TryActivate(in context);
        }
        finally { if (!next.IsActive) next.Continuation = default; }
    }

    public void ClearInputBuffer()
    {
        _bufferedInputId = -1;
        _bufferedInputTimer = 0f;
        _bufferedContext = default;
    }

    public void ClearSerialFollowUp()
    {
        _serialInputId = -1;
        _serialNextAbilityName = string.Empty;
        _serialWindowRemaining = 0f;
    }

    public void NotifySerialStage(AbilitySpec spec) => RecordSerialStageFromSpec(spec);

    private void RecordSerialStageFromSpec(AbilitySpec spec)
    {
        List<AbilityCancelRule> rules = spec.Ability.CancelRules;
        for (int i = 0; i < rules.Count; i++)
        {
            AbilityCancelRule r = rules[i];
            if (r != null && r.SerialFollowUpWindowSeconds > 0f && r.InputId == spec.InputId && !string.IsNullOrEmpty(r.NextAbilityName))
            {
                _serialInputId = r.InputId;
                _serialNextAbilityName = r.NextAbilityName;
                _serialWindowRemaining = r.SerialFollowUpWindowSeconds;
                return;
            }
        }
    }

    private AbilitySpec? FindFirstActiveWithCancelRules()
    {
        for (int i = 0; i < _specs.Count; i++)
        {
            AbilitySpec s = _specs[i];
            if (s.IsActive && (s.Ability.ActivationPolicy != AbilityActivationPolicy.OnSpawn || s.Ability.CancelRules.Count != 0))
                return s;
        }
        return null;
    }

    private static AbilityCancelRule? FindMatchingCancelRule(AbilitySpec spec, int inputId)
    {
        List<AbilityCancelRule> rules = spec.Ability.CancelRules;
        float elapsed = spec.ElapsedActiveSeconds;
        for (int i = 0; i < rules.Count; i++)
        {
            AbilityCancelRule r = rules[i];
            if (r == null || r.InputId != inputId || string.IsNullOrEmpty(r.NextAbilityName))
                continue;
            if (elapsed >= r.MinTimeSeconds && elapsed <= r.MaxTimeSeconds)
                return r;
        }
        return null;
    }

    public bool TryActivateAbility(AbilitySpecHandle handle, in AbilityActivationContext context = default)
    {
        AbilitySpec? spec = FindByHandle(handle);
        return spec != null && spec.TryActivate(in context);
    }

    public int TryActivateAbilitiesByTag(GameplayTag tag, in AbilityActivationContext context = default)
    {
        if (!tag.IsValid)
            return 0;

        int activated = 0;
        for (int i = 0; i < _specs.Count; i++)
        {
            AbilitySpec spec = _specs[i];
            if (spec.Ability.Tags.AssetTags.HasTag(tag) && spec.TryActivate(in context))
                activated++;
        }
        return activated;
    }

    public void EndAbility(string abilityName) => FindByName(abilityName)?.EndAbility();

    public void CancelAbility(string abilityName) => FindByName(abilityName)?.CancelAbility();

    public int CancelAbilitiesWithTags(in GameplayTagSet tags, AbilitySpec? ignoreSpec = null)
    {
        if (tags.IsEmpty)
            return 0;

        int cancelled = 0;
        for (int i = _specs.Count - 1; i >= 0; i--)
        {
            AbilitySpec spec = _specs[i];
            if (!spec.IsActive || ReferenceEquals(spec, ignoreSpec))
                continue;
            if (spec.Ability.Tags.AssetTags.HasAny(in tags))
            {
                spec.CancelAbility();
                cancelled++;
            }
        }
        return cancelled;
    }

    public void CancelAllAbilities()
    {
        ClearInputBuffer();
        ClearSerialFollowUp();
        for (int i = _specs.Count - 1; i >= 0; i--)
        {
            if (_specs[i].IsActive)
                _specs[i].CancelAbility();
        }
    }

    public void ClearAllAbilities()
    {
        ClearInputBuffer();
        ClearSerialFollowUp();
        for (int i = _specs.Count - 1; i >= 0; i--)
            RemoveSpecInternal(_specs[i]);
    }

    public bool IsAbilityBlockedByActiveAbilities(AbilitySpec candidate)
    {
        GameplayTagSet candidateTags = candidate.Ability.Tags.AssetTags;
        if (candidateTags.IsEmpty)
            return false;

        for (int i = 0; i < _specs.Count; i++)
        {
            AbilitySpec other = _specs[i];
            if (!other.IsActive || ReferenceEquals(other, candidate))
                continue;
            GameplayTagSet blockTags = other.Ability.Tags.BlockAbilitiesWithTags;
            if (!blockTags.IsEmpty && candidateTags.HasAny(in blockTags))
                return true;
        }
        return false;
    }

    public void AbilityLocalInputPressed(int inputId, in AbilityActivationContext context = default)
    {
        for (int i = 0; i < _specs.Count; i++)
        {
            AbilitySpec spec = _specs[i];
            if (spec.InputId != inputId)
                continue;
            spec.NotifyInputPressed();
            if (!spec.IsActive && (spec.Ability.ActivationPolicy == AbilityActivationPolicy.OnInputTriggered
                || spec.Ability.ActivationPolicy == AbilityActivationPolicy.WhileInputActive))
            {
                spec.TryActivate(in context);
            }
        }
    }

    public void AbilityLocalInputReleased(int inputId)
    {
        for (int i = 0; i < _specs.Count; i++)
        {
            AbilitySpec spec = _specs[i];
            if (spec.InputId == inputId)
                spec.NotifyInputReleased();
        }
    }

    [HotPath]
    public void Tick(float deltaTime)
    {
        if (deltaTime > 0f)
        {
            if (_serialWindowRemaining > 0f)
            {
                _serialWindowRemaining -= deltaTime;
                if (_serialWindowRemaining <= 0f)
                {
                    _serialWindowRemaining = 0f;
                    _serialNextAbilityName = string.Empty;
                    _serialInputId = -1;
                }
            }

        }

        int count = _specs.Count;
        if (count == 0)
            return;

        _tickScratch.Clear();
        for (int i = 0; i < count; i++)
            _tickScratch.Add((_specs[i], _specs[i].ActiveCount));

        int iterCount = _tickScratch.Count;
        for (int i = 0; i < iterCount; i++)
        {
            var (spec, activation) = _tickScratch[i];
            if (spec.ActiveCount != activation) continue;
            if (spec.IsActive)
            {
                spec.Tick(deltaTime);
            }
            else if (spec.IsInputPressed && spec.Ability.ActivationPolicy == AbilityActivationPolicy.WhileInputActive)
            {
                spec.TryActivate(AbilityActivationContext.Empty);
            }
        }

        _tickScratch.Clear();

        if (_bufferedInputTimer > 0 && (_bufferedInputTimer -= deltaTime) <= 0) ClearInputBuffer();

        // Drain buffered input immediately once a cancel window opens or the previous ability ends.
        if (_bufferedInputId >= 0 && _bufferedInputTimer > 0f)
        {
            int pendingInput = _bufferedInputId;
            AbilityActivationContext pendingCtx = _bufferedContext;
            if (TryTriggerInput(pendingInput, in pendingCtx, allowBuffer: false))
                ClearInputBuffer();
        }
    }

    private bool RemoveSpecInternal(AbilitySpec spec)
    {
        UnregisterTriggers(spec);
        if (spec.IsActive)
            spec.CancelAbility();
        spec.Dispose();
        _specs.Remove(spec);
        _byName.Remove(spec.Ability.Name);
        OnAbilityRemoved?.Invoke(spec);
        if (GasWorld.Current.HasDebugSink)
            GasWorld.Current.EmitDebug(GasDebugEventKind.AbilityRemoved, _owner.DisplayName, _owner.DisplayName, spec.Ability.Name, "Removed");
        return true;
    }

    private void RegisterTriggers(AbilitySpec spec)
    {
        List<AbilityTriggerData> triggers = spec.Ability.Triggers;
        for (int i = 0; i < triggers.Count; i++)
        {
            AbilityTriggerData trigger = triggers[i];
            if (trigger == null || !trigger.TriggerTag.IsValid)
                continue;

            if (trigger.TriggerSource == AbilityTriggerSource.GameplayEvent)
            {
                GameplayEventRouter.GameplayEventHandler handler = (in GameplayEventData evt) =>
                {
                    var ctx = new AbilityActivationContext(target: evt.Target ?? evt.Instigator, triggerEvent: evt, payload: evt.OptionalObject);
                    spec.TryActivate(in ctx);
                };
                _owner.Events.Subscribe(trigger.TriggerTag, handler);
                _triggerBindings.Add(new TriggerBinding(spec, trigger, handler, null));
            }
            else
            {
                bool cancelOnRemoved = trigger.TriggerSource == AbilityTriggerSource.OnTagPresent;
                Action<GameplayTag, int> tagHandler = (tag, newCount) =>
                {
                    if (newCount > 0 && !spec.IsActive)
                        spec.TryActivate(AbilityActivationContext.Empty);
                    else if (cancelOnRemoved && newCount == 0 && spec.IsActive)
                        spec.CancelAbility();
                };
                _owner.Tags.RegisterTagEvent(trigger.TriggerTag, GameplayTagEventType.NewOrRemoved, tagHandler);
                _triggerBindings.Add(new TriggerBinding(spec, trigger, null, tagHandler));

                // If the tag is already present when granted under OnTagPresent, activate immediately.
                if (cancelOnRemoved && _owner.Tags.HasTag(trigger.TriggerTag) && !spec.IsActive)
                    spec.TryActivate(AbilityActivationContext.Empty);
            }
        }
    }

    private void UnregisterTriggers(AbilitySpec spec)
    {
        for (int i = _triggerBindings.Count - 1; i >= 0; i--)
        {
            TriggerBinding b = _triggerBindings[i];
            if (!ReferenceEquals(b.Spec, spec))
                continue;

            if (b.EventHandler != null)
                _owner.Events.Unsubscribe(b.Trigger.TriggerTag, b.EventHandler);
            if (b.TagHandler != null)
                _owner.Tags.UnregisterTagEvent(b.Trigger.TriggerTag, b.TagHandler);
            _triggerBindings.RemoveAt(i);
        }
    }
}
