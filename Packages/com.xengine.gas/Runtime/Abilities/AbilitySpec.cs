// This file is part of the XEngine Game Engine (com.xengine.gas package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Threading;
using XEngine.Async;
using XEngine.Runtime;

namespace XEngine.GAS;

/// <summary>
/// Runtime per-actor instance of a <see cref="GameplayAbility"/>.
/// Manages activation gating, <see cref="CommitAbility"/> (Cost + Cooldown), dynamic
/// ActivationOwnedTags, input press/release notifications, and a per-activation
/// <see cref="CancellationToken"/> that automatically cancels all pending <see cref="XTask"/> tasks
/// when the ability ends or is cancelled.
/// </summary>
public abstract class AbilitySpec
{
    private CancellationTokenSource? _activationCts;
    private bool _isInputPressed;

    protected AbilitySpec(GameplayAbility ability, IAbilitySystemComponent owner)
    {
        Ability = ability ?? throw new ArgumentNullException(nameof(ability));
        Owner = owner ?? throw new ArgumentNullException(nameof(owner));
        Level = owner.Level;
        InputId = -1;
    }

    public GameplayAbility Ability { get; }
    public IAbilitySystemComponent Owner { get; }
    public AbilitySpecHandle Handle { get; internal set; }
    public int Level { get; set; }
    public int InputId { get; set; }
    public bool IsActive { get; private set; }
    public bool IsInputPressed => _isInputPressed;
    public int ActiveCount { get; private set; }
    public float ElapsedActiveSeconds { get; private set; }
    public AbilityActivationContext CurrentContext { get; private set; }
    public object? UserData { get; set; }

    /// <summary>
    /// Cancellation token valid for the current activation. Automatically cancelled whenever
    /// <see cref="EndAbility"/> or <see cref="CancelAbility"/> runs.
    /// </summary>
    public CancellationToken CancelToken => _activationCts?.Token ?? CancellationToken.None;

    public event Action<AbilitySpec, AbilityActivateResult>? OnActivateResult;
    public event Action<AbilitySpec>? OnEnded;
    public event Action<AbilitySpec>? OnCancelled;
    public event Action<AbilitySpec>? OnInputPressedEvent;
    public event Action<AbilitySpec>? OnInputReleasedEvent;

    public virtual AbilityActivateResult CanActivate(IAbilitySystemComponent? target = null) =>
        CheckActivation(target, allowRestart: false);

    // A looping timeline may transition to itself. Validate before retiring the live action.
    internal AbilityActivateResult CheckActivation(IAbilitySystemComponent? target, bool allowRestart)
    {
        if (IsActive && !allowRestart)
            return AbilityActivateResult.FailAlreadyActive;

        AbilityTagConfig tags = Ability.Tags;
        if (!tags.ActivationRequiredTags.IsEmpty && !Owner.Tags.HasAllTags(in tags.ActivationRequiredTags))
            return AbilityActivateResult.FailTagRequirement;
        if (!tags.ActivationBlockedTags.IsEmpty && Owner.Tags.HasAnyTags(in tags.ActivationBlockedTags))
            return AbilityActivateResult.FailTagRequirement;

        if (!tags.SourceTags.IsEmpty && !tags.SourceTags.RequirementsMet(Owner.Tags))
            return AbilityActivateResult.FailSourceOrTargetTags;
        if (!tags.TargetTags.IsEmpty && (target == null || !tags.TargetTags.RequirementsMet(target.Tags)))
            return AbilityActivateResult.FailSourceOrTargetTags;

        if (Owner.Abilities.IsAbilityBlockedByActiveAbilities(this))
            return AbilityActivateResult.FailBlockedByOtherAbility;

        if (CheckCooldown().IsOnCooldown)
            return AbilityActivateResult.FailCooldown;

        if (!CheckCost())
            return AbilityActivateResult.FailCost;

        return CheckCustomActivation(target);
    }

    protected virtual AbilityActivateResult CheckCustomActivation(IAbilitySystemComponent? target)
        => AbilityActivateResult.Success;

    internal ComboPolicy2D Continuation;
    private bool InheritCost => Continuation is ComboPolicy2D.InheritCost or ComboPolicy2D.InheritBoth;
    private bool ShareCooldown => Continuation is ComboPolicy2D.ShareCooldown or ComboPolicy2D.InheritBoth;

    public virtual CooldownTimer CheckCooldown()
    {
        if (ShareCooldown || Owner.Abilities.IgnoreCooldowns)
            return new CooldownTimer(0f, Ability.CooldownDurationOverride);
        GameplayEffect? cd = Ability.CooldownEffect;
        if (cd == null)
            return new CooldownTimer(0f, Ability.CooldownDurationOverride);
        return Owner.Effects.GetCooldownRemaining(in cd.Tags.GrantedTags);
    }

    public virtual bool CheckCost()
    {
        if (InheritCost || Owner.Abilities.IgnoreCosts)
            return true;
        GameplayEffect? cost = Ability.CostEffect;
        if (cost == null || cost.DurationPolicy != EffectsDurationPolicy.Instant)
            return true;

        var probeSpec = Owner.MakeOutgoingSpec(cost, Level);
        probeSpec.BindTarget(Owner);
        List<GameplayEffectModifier> mods = cost.Modifiers;
        for (int i = 0; i < mods.Count; i++)
        {
            GameplayEffectModifier mod = mods[i];
            if (!mod.Attribute.IsValid)
                continue;
            if (mod.Operation != AttributeModifierOp.Add && mod.Operation != AttributeModifierOp.PostAdd)
                continue;
            if (!Owner.Attributes.TryGetAttribute(in mod.Attribute, out GameplayAttribute? attr) || attr == null)
                continue;

            float delta = mod.EvaluateMagnitude(probeSpec);
            if (delta < 0f && attr.CurrentValue + delta < 0f)
                return false;
        }
        return true;
    }

    /// <summary>Checks both Cost and Cooldown before committing (UE <c>CommitCheck</c>).</summary>
    public virtual bool CommitCheck() => !CheckCooldown().IsOnCooldown && CheckCost();

    /// <summary>Applies Cost and Cooldown GameplayEffects (UE <c>CommitExecute</c>).</summary>
    public virtual void CommitExecute(float? cooldownDurationOverride = null)
    {
        if (!InheritCost && !Owner.Abilities.IgnoreCosts && Ability.CostEffect != null)
            Owner.ApplyGameplayEffectToSelf(Ability.CostEffect, Level, Owner.MakeEffectContext(this));

        if (!ShareCooldown && !Owner.Abilities.IgnoreCooldowns && Ability.CooldownEffect != null)
        {
            GameplayEffectSpec cdSpec = Owner.MakeOutgoingSpec(Ability.CooldownEffect, Level, Owner.MakeEffectContext(this));
            float overrideDur = cooldownDurationOverride ?? Ability.CooldownDurationOverride;
            if (overrideDur > 0f)
                cdSpec.SetDuration(overrideDur);
            Owner.ApplyGameplayEffectSpecToTarget(cdSpec, Owner);
        }
    }

    /// <summary>Standard UE commit helper: verifies Cost + Cooldown and executes both atomically.</summary>
    public bool CommitAbility(float? cooldownDurationOverride = null)
    {
        if (!CommitCheck())
            return false;
        CommitExecute(cooldownDurationOverride);
        return true;
    }

    public virtual bool TryActivate(in AbilityActivationContext context)
    {
        AbilityActivateResult result = CanActivate(context.Target);
        if (result != AbilityActivateResult.Success)
        {
            OnActivateResult?.Invoke(this, result);
            if (GasWorld.Current.HasDebugSink)
                GasWorld.Current.EmitDebug(GasDebugEventKind.AbilityActivationFailed, Owner.DisplayName, Owner.DisplayName, Ability.Name, result.ToString());
            return false;
        }

        // Cancel competing active abilities before granting our activation tags.
        if (!Ability.Tags.CancelAbilitiesWithTags.IsEmpty)
            Owner.Abilities.CancelAbilitiesWithTags(in Ability.Tags.CancelAbilitiesWithTags, ignoreSpec: this);

        CurrentContext = context;
        IsActive = true;
        ActiveCount++;
        ElapsedActiveSeconds = 0f;
        ResetCancellationSource();

        if (!Ability.Tags.ActivationOwnedTags.IsEmpty)
            Owner.Tags.AddDynamicTags(this, GameplayTagSourceKind.GameplayAbility, Ability.Name, in Ability.Tags.ActivationOwnedTags);

        OnActivateResult?.Invoke(this, AbilityActivateResult.Success);
        if (GasWorld.Current.HasDebugSink)
            GasWorld.Current.EmitDebug(GasDebugEventKind.AbilityActivated, Owner.DisplayName, Owner.DisplayName, Ability.Name, $"Level={Level}");

        OnActivate(in context);
        return true;
    }

    public void EndAbility()
    {
        if (!IsActive)
            return;
        FinishAbility(wasCancelled: false);
    }

    public void CancelAbility()
    {
        if (!IsActive)
            return;
        FinishAbility(wasCancelled: true);
    }

    public void NotifyInputPressed()
    {
        _isInputPressed = true;
        OnInputPressedEvent?.Invoke(this);
        if (IsActive)
            OnInputPressed();
    }

    public void NotifyInputReleased()
    {
        _isInputPressed = false;
        OnInputReleasedEvent?.Invoke(this);
        if (IsActive)
            OnInputReleased();
    }

    /// <summary>Activates bypassing tag/cooldown/cost gating checks (for AutoNext chains or direct test-sandbox triggers).</summary>
    internal bool ForceActivateInternal(in AbilityActivationContext context)
    {
        if (!Ability.Tags.CancelAbilitiesWithTags.IsEmpty)
            Owner.Abilities.CancelAbilitiesWithTags(in Ability.Tags.CancelAbilitiesWithTags, ignoreSpec: this);

        CurrentContext = context;
        IsActive = true;
        ActiveCount++;
        ElapsedActiveSeconds = 0f;
        ResetCancellationSource();

        if (!Ability.Tags.ActivationOwnedTags.IsEmpty)
            Owner.Tags.AddDynamicTags(this, GameplayTagSourceKind.GameplayAbility, Ability.Name, in Ability.Tags.ActivationOwnedTags);

        OnActivateResult?.Invoke(this, AbilityActivateResult.Success);
        if (GasWorld.Current.HasDebugSink)
            GasWorld.Current.EmitDebug(GasDebugEventKind.AbilityActivated, Owner.DisplayName, Owner.DisplayName, Ability.Name, $"Forced Level={Level}");

        OnActivate(in context);
        return true;
    }

    public void Tick(float deltaTime)
    {
        if (!IsActive)
            return;
        if (deltaTime > 0f)
            ElapsedActiveSeconds += deltaTime;
        OnTick(deltaTime);
    }

    /// <summary>
    /// Fires an async <see cref="XTask"/> workflow bound to this activation's <see cref="CancelToken"/>,
    /// cleanly swallowing expected <see cref="OperationCanceledException"/> when the ability ends or cancels.
    /// </summary>
    protected void RunAsync(Func<CancellationToken, XTask> workflow)
    {
        RunAsyncInternal(workflow, CancelToken).Forget();
    }

    private async XTaskVoid RunAsyncInternal(Func<CancellationToken, XTask> workflow, CancellationToken ct)
    {
        try
        {
            await workflow(ct);
        }
        catch (OperationCanceledException)
        {
            // Expected teardown when EndAbility/CancelAbility cancels pending AbilityTasks.
        }
        catch (Exception ex)
        {
            Debug.LogError($"[GAS] Ability '{Ability.Name}' async workflow threw: {ex}");
            if (IsActive)
                CancelAbility();
        }
    }

    protected abstract void OnActivate(in AbilityActivationContext context);
    protected virtual void OnTick(float deltaTime) { }
    protected virtual void OnEnd() { }
    protected virtual void OnCancel() { }
    protected virtual void OnInputPressed() { }
    protected virtual void OnInputReleased() { }

    public virtual void Dispose()
    {
        if (IsActive)
            CancelAbility();
        DisposeCancellationSource();
        OnActivateResult = null;
        OnEnded = null;
        OnCancelled = null;
        OnInputPressedEvent = null;
        OnInputReleasedEvent = null;
    }

    private void FinishAbility(bool wasCancelled)
    {
        IsActive = false;
        Continuation = default;

        // Cancel all awaiting AbilityTasks first so they tear down before tags/callbacks settle.
        CancelCurrentTasks();
        Owner.Tags.RemoveDynamicTagsFromSource(this);

        if (wasCancelled)
        {
            OnCancel();
            OnCancelled?.Invoke(this);
            if (GasWorld.Current.HasDebugSink)
                GasWorld.Current.EmitDebug(GasDebugEventKind.AbilityCancelled, Owner.DisplayName, Owner.DisplayName, Ability.Name, "Cancelled");
        }
        else
        {
            OnEnd();
            OnEnded?.Invoke(this);
            if (GasWorld.Current.HasDebugSink)
                GasWorld.Current.EmitDebug(GasDebugEventKind.AbilityEnded, Owner.DisplayName, Owner.DisplayName, Ability.Name, "Ended");
        }
    }

    private void ResetCancellationSource()
    {
        DisposeCancellationSource();
        _activationCts = new CancellationTokenSource();
    }

    private void CancelCurrentTasks()
    {
        CancellationTokenSource? cts = _activationCts;
        if (cts != null && !cts.IsCancellationRequested)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }

    private void DisposeCancellationSource()
    {
        CancellationTokenSource? cts = _activationCts;
        _activationCts = null;
        if (cts != null)
        {
            try { cts.Dispose(); }
            catch (ObjectDisposedException) { }
        }
    }
}

/// <summary>Strongly-typed convenience base linking a concrete <typeparamref name="TAbility"/>.</summary>
public abstract class AbilitySpec<TAbility> : AbilitySpec where TAbility : GameplayAbility
{
    protected AbilitySpec(TAbility ability, IAbilitySystemComponent owner) : base(ability, owner)
    {
        TypedAbility = ability;
    }

    public TAbility TypedAbility { get; }
}
