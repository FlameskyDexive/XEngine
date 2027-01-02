// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.GAS;

namespace XEngine.Runtime;

/// <summary>Optional default health set. Set the life component's attribute to reuse existing game stats.</summary>
public sealed class EncounterStats2D : AttributeSet
{
    /// <summary>Health used by the default encounter actors.</summary>
    public readonly GameplayAttribute HP;
    /// <summary>Creates Encounter.HP.</summary>
    public EncounterStats2D() : base("Encounter") => HP = RegisterAttribute("HP", 100, minValue: 0);
}

/// <summary>Observes GAS health after simulation. Death cleanup happens outside of effect callbacks.</summary>
[ExecutionOrder(200), AddComponentMenu("2D/Combat/Life")]
[RequireComponent(typeof(AbilitySystemComponent))]
public sealed class CombatLife2D : MonoBehaviour
{
    /// <summary>Leave empty to register the default Encounter.HP.</summary>
    public AttributeRef Health;
    /// <summary>Starting value for the default set, or restore value on explicit revival.</summary>
    public float Maximum = 100;
    /// <summary>Control whether this actor's transient GAS effects belong to the encounter.</summary>
    public bool ClearEffectsOnRevive = true;
    /// <summary>Live GAS attribute value.</summary>
    public float Current => _hp?.CurrentValue ?? 0;
    /// <summary>Health binding succeeded.</summary>
    public bool Dying => Dead || (Bound && Current <= 0);
    public bool Bound => _hp != null;
    /// <summary>Death has been resolved.</summary>
    public bool Dead { get; private set; }
    /// <summary>After action and projectile cleanup, before the director returns the actor to its pool.</summary>
    public event Action<CombatLife2D>? Died;
    private GameplayAttribute? _hp;
    private AbilitySystemComponent? _asc;
    private bool _restoreMotor, _restoreGroup, _restoreBrain;

    public event Action<CombatLife2D>? Revived;
    public bool RestorePassives = true;
    public bool ReapplyStartupEffects = true;

    public override void OnEnable() => Bind();

    internal void Park()
    {
        var asc = GetComponent<AbilitySystemComponent>();
        if (asc is null) { GameObject.Enabled = false; return; }
        bool saved = asc.SuspendEffectsOnDisable;
        asc.SuspendEffectsOnDisable = !ClearEffectsOnRevive;
        try { GameObject.Enabled = false; }
        finally { asc.SuspendEffectsOnDisable = saved; }
    }

    public override void Start()
    {
        // A sibling ASC can finish applying its attribute preset later in OnEnable.
        if (!Bound) Bind();
    }

    private void Bind()
    {
        _asc = GetComponent<AbilitySystemComponent>();
        _hp = null;
        if (_asc is null) return;
        if (Health.IsValid) _asc.Attributes.TryGetAttribute(Health, out _hp);
        else
        {
            var current = _asc.GetAttributeSet<EncounterStats2D>();
            _hp = (current ?? _asc.AddAttributeSet<EncounterStats2D>()).HP;
            if (current == null) _hp.InitValue(Maximum);
        }
    }

    public bool Damage(float amount)
    {
        if (Dying || _hp == null || !(amount > 0) || !float.IsFinite(amount) ||
            GetComponent<HitGroup2D>() is { Invulnerable: true }) return false;
        _hp.SetBaseValue(MathF.Max(0, _hp.BaseValue - amount));
        return true;
    }

    public override void FixedUpdate()
    {
        if (!Dead && Bound && Current <= 0) Defeat();
    }

    /// <summary>Resolve death once, including scripted deaths and environmental kills.</summary>
    public void Defeat()
    {
        if (Dead || _asc is null) return;
        Dead = true;
        _asc.Abilities.CancelAllAbilities();
        _asc.ClearHitStop();
        GasWorld.Current.Projectiles.CancelOwnedBy(_asc);
        GetComponent<NavMeshAgent2D>()?.ResetPath();
        if (GetComponent<CombatBrain2D>() is { Enabled: true } brain) { _restoreBrain = true; brain.Enabled = false; }
        if (GetComponent<CombatMotor2D>() is { Enabled: true } motor) { _restoreMotor = true; motor.Enabled = false; }
        if (GetComponent<HitGroup2D>() is { Enabled: true } group) { _restoreGroup = true; group.Enabled = false; }
        Died?.Invoke(this);
    }

    /// <summary>Reset an actor before replaying a wave.</summary>
    public void Revive()
    {
        Bind();
        if (_asc is null || _hp == null) return;
        _asc.Abilities.CancelAllAbilities();
        _asc.ClearHitStop();
        GasWorld.Current.Projectiles.CancelOwnedBy(_asc);
        if (ClearEffectsOnRevive)
        {
            _asc.Effects.ClearAllEffects();
            if (ReapplyStartupEffects && _asc.Preset.Res is { } preset)
                foreach (var reference in preset.StartupEffects)
                    if (reference.Res is { } asset && asset.ToRuntimeEffect().DurationPolicy != EffectsDurationPolicy.Instant)
                        _asc.ApplyGameplayEffectToSelf(asset);
        }
        GetComponent<NavMeshAgent2D>()?.ResetPath();
        _hp.InitValue(MathF.Max(.001f, Maximum));
        Dead = false;
        if (GetComponent<HitGroup2D>() is { } group)
        {
            if (_restoreGroup) group.Enabled = true;
            group.ResetTransient();
        }
        if (GetComponent<CombatMotor2D>() is { } motor)
        {
            motor.ResetCommands();
            if (_restoreMotor) motor.Enabled = true;
        }
        if (_restoreBrain && GetComponent<CombatBrain2D>() is { } brain) brain.Enabled = true;
        _restoreBrain = _restoreGroup = _restoreMotor = false;
        if (RestorePassives)
        {
            var specs = _asc.Abilities.Specs;
            for (int n = 0, count = specs.Count; n < count && n < specs.Count; n++)
                if (!specs[n].IsActive && specs[n].Ability.ActivationPolicy == AbilityActivationPolicy.OnSpawn)
                    specs[n].TryActivate(AbilityActivationContext.Empty);
        }
        Revived?.Invoke(this);
    }
}
