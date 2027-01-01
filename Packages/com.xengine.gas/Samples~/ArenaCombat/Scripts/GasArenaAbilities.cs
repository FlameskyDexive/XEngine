// This file is part of the XEngine Game Engine (com.xengine.gas sample)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Threading;
using XEngine.Async;
using XEngine.GAS;
using XEngine.Vector;

namespace XEngine.GAS.Samples.ArenaCombat;

/// <summary>
/// Builds all GameplayEffects and Abilities for the Arena Combat sample, exercising every major
/// GAS feature: TimelineAbility, GEEC, Stacking + Overflow, XTask WaitInputRelease, Dispel/Immunity,
/// Routine vs Premature Expiration, and GameplayEvent passive triggers.
/// </summary>
public sealed class ArenaCombatKit
{
    public readonly GameplayEffect GeMpRegen;
    public readonly GameplayEffect GeSlashDamage;
    public readonly GameplayEffect GeFireballImpact;
    public readonly GameplayEffect GeIgniteExplosion;
    public readonly GameplayEffect GeBurning;
    public readonly GameplayEffect GeStun;
    public readonly GameplayEffect GeSlamDamage;
    public readonly GameplayEffect GeBattleCry;
    public readonly GameplayEffect GeTimeBombDetonate;
    public readonly GameplayEffect GeTimeBombFizzle;
    public readonly GameplayEffect GeTimeBomb;
    public readonly GameplayEffect GeBerserkerRageAura;

    public readonly GameplayEffect GeCostFireball;
    public readonly GameplayEffect GeCdFireball;
    public readonly GameplayEffect GeCostSlam;
    public readonly GameplayEffect GeCdSlam;
    public readonly GameplayEffect GeCostBattleCry;
    public readonly GameplayEffect GeCdBattleCry;
    public readonly GameplayEffect GeCostTimeBomb;
    public readonly GameplayEffect GeCdTimeBomb;

    public ArenaCombatKit(float? fixedCritRoll = null)
    {
        GeMpRegen = new GameplayEffectBuilder("GE_MpRegen")
            .Infinite()
            .Periodic(0.5f)
            .AddModifier(new AttributeRef("Combat", "MP"), AttributeModifierOp.Add, 4f)
            .Build();

        GeSlashDamage = new GameplayEffectBuilder("GE_SlashDamage")
            .Instant()
            .WithAssetTags("Effect.Damage.Physical")
            .AddExecution(new ArenaDamageExecution { BaseSkillRatio = 1.0f, FixedCritRoll = fixedCritRoll })
            .Build();

        GeFireballImpact = new GameplayEffectBuilder("GE_FireballImpact")
            .Instant()
            .WithAssetTags("Effect.Damage.Fire")
            .AddExecution(new ArenaDamageExecution { BaseSkillRatio = 0.85f, FixedCritRoll = fixedCritRoll })
            .Build();

        GeIgniteExplosion = new GameplayEffectBuilder("GE_IgniteExplosion")
            .Instant()
            .WithAssetTags("Effect.Damage.Fire.Explosion")
            .AddModifier(new AttributeRef("Combat", "IncomingDamage"), AttributeModifierOp.Add, 110f)
            .WithCueTags(ArenaTags.CueIgniteExplosion)
            .Build();

        GeBurning = new GameplayEffectBuilder("GE_Burning")
            .Duration(4.0f)
            .Periodic(0.5f, executeOnApplication: true)
            .AddModifier(
                new AttributeRef("Combat", "IncomingDamage"),
                AttributeModifierOp.Add,
                12f,
                new StackCountMMC { CoefficientPerStack = 1f })
            .WithAssetTags(ArenaTags.StateDebuffBurn)
            .WithGrantedTags(ArenaTags.StateDebuffBurn, ArenaTags.StateDebuffExposed)
            .WithStacking(
                StackingType.AggregateBySource,
                limitCount: 3,
                stackCode: "Arena.Burn",
                durationRefresh: StackDurationRefreshPolicy.RefreshOnSuccessfulApplication,
                periodReset: StackPeriodResetPolicy.NeverReset,
                expiration: StackExpirationPolicy.ClearEntireStack,
                denyOverflow: true,
                clearStackOnOverflow: true,
                overflowEffects: GeIgniteExplosion)
            .Build();

        GeStun = new GameplayEffectBuilder("GE_Stun")
            .Duration(2.0f)
            .WithAssetTags(ArenaTags.StateDebuffStun)
            .WithGrantedTags(ArenaTags.StateDebuffStun)
            .WithImmunityTags(ArenaTags.StateBuffUnstoppable)
            .Build();

        GeSlamDamage = new GameplayEffectBuilder("GE_SlamDamage")
            .Instant()
            .WithAssetTags("Effect.Damage.Slam")
            .AddExecution(new ArenaDamageExecution { BaseSkillRatio = 1.15f, FixedCritRoll = fixedCritRoll })
            .Build();

        GeBattleCry = new GameplayEffectBuilder("GE_BattleCry")
            .Duration(6.0f)
            .AddModifier(new AttributeRef("Combat", "ATK"), AttributeModifierOp.AddPercent, 0.30f)
            .AddModifier(new AttributeRef("Combat", "MoveSpeed"), AttributeModifierOp.Multiply, 1.25f)
            .WithAssetTags(ArenaTags.StateBuffBattleCry)
            .WithGrantedTags(ArenaTags.StateBuffBattleCry, ArenaTags.StateBuffUnstoppable)
            .WithRemoveEffectsWithTags(ArenaTags.StateDebuff)
            .WithCueTags(ArenaTags.CueBattleCry)
            .Build();

        GeTimeBombDetonate = new GameplayEffectBuilder("GE_TimeBombDetonate")
            .Instant()
            .AddModifier(new AttributeRef("Combat", "IncomingDamage"), AttributeModifierOp.Add, 145f)
            .WithCueTags(ArenaTags.CueBombDetonate)
            .Build();

        GeTimeBombFizzle = new GameplayEffectBuilder("GE_TimeBombFizzle")
            .Instant()
            .AddModifier(new AttributeRef("Combat", "IncomingDamage"), AttributeModifierOp.Add, 20f)
            .Build();

        GeTimeBomb = new GameplayEffectBuilder("GE_TimeBomb")
            .Duration(3.0f)
            .WithAssetTags(ArenaTags.StateDebuffTimeBomb)
            .WithGrantedTags(ArenaTags.StateDebuffTimeBomb)
            .WithRoutineExpirationEffect(GeTimeBombDetonate)
            .WithPrematureExpirationEffect(GeTimeBombFizzle)
            .Build();

        // Derived attribute aura: every 1 point of Rage grants +0.5 ATK dynamically via Track!
        GeBerserkerRageAura = new GameplayEffectBuilder("GE_BerserkerRageAura")
            .Infinite()
            .AddModifier(
                new AttributeRef("Combat", "ATK"),
                AttributeModifierOp.Add,
                0f,
                new AttributeBasedMMC
                {
                    BackingAttribute = new AttributeRef("Combat", "Rage"),
                    CaptureSource = AttributeCaptureSource.Target,
                    CaptureType = AttributeCaptureType.Track,
                    Coefficient = 0.5f,
                })
            .WithGrantedTags(ArenaTags.StateBuffRage)
            .Build();

        GeCostFireball = new GameplayEffectBuilder("GE_Cost_Fireball").Instant()
            .AddModifier(new AttributeRef("Combat", "MP"), AttributeModifierOp.Add, -15f).Build();
        GeCdFireball = new GameplayEffectBuilder("GE_CD_Fireball").Duration(1.5f)
            .WithGrantedTags(ArenaTags.CooldownFireball).Build();

        GeCostSlam = new GameplayEffectBuilder("GE_Cost_Slam").Instant()
            .AddModifier(new AttributeRef("Combat", "MP"), AttributeModifierOp.Add, -25f).Build();
        GeCdSlam = new GameplayEffectBuilder("GE_CD_Slam").Duration(4.0f)
            .WithGrantedTags(ArenaTags.CooldownSlam).Build();

        GeCostBattleCry = new GameplayEffectBuilder("GE_Cost_BattleCry").Instant()
            .AddModifier(new AttributeRef("Combat", "MP"), AttributeModifierOp.Add, -20f).Build();
        GeCdBattleCry = new GameplayEffectBuilder("GE_CD_BattleCry").Duration(8.0f)
            .WithGrantedTags(ArenaTags.CooldownBattleCry).Build();

        GeCostTimeBomb = new GameplayEffectBuilder("GE_Cost_TimeBomb").Instant()
            .AddModifier(new AttributeRef("Combat", "MP"), AttributeModifierOp.Add, -25f).Build();
        GeCdTimeBomb = new GameplayEffectBuilder("GE_CD_TimeBomb").Duration(6.0f)
            .WithGrantedTags(ArenaTags.CooldownTimeBomb).Build();
    }

    /// <summary>Creates Skill 1: Frame-accurate TimelineAbility melee cone slash with AttackSpeed scaling.</summary>
    public TimelineAbility CreateComboSlashAbility(GameplayTag targetTeamTag, float skillRatio = 1.15f)
    {
        var timeline = new TimelineAbility("ComboSlash", totalFrames: 14, frameRate: 30)
        {
            SpeedScaleAttribute = new AttributeRef("Combat", "AttackSpeed"),
        };
        timeline.Tags.AssetTags = new GameplayTagSet(ArenaTags.AbilityMeleeSlash);
        timeline.Tags.ActivationBlockedTags = new GameplayTagSet(ArenaTags.StateDebuffStun, ArenaTags.StateDead);
        timeline.Tags.ActivationOwnedTags = new GameplayTagSet("State.Action.Attacking");

        timeline.Tracks.Add(new InstantTaskTrack
        {
            Marks = { new InstantTaskMark { Frame = 3, Label = "Commit", Tasks = { new CommitCostAndCooldownTask() } } },
        });
        timeline.Tracks.Add(new OngoingTaskTrack
        {
            Clips =
            {
                new OngoingTaskClip { StartFrame = 1, EndFrame = 5, Label = "Lunge", Task = new DashMoveTask { LocalVelocity = new Float3(0f, 0f, 3.5f) } },
                new OngoingTaskClip { StartFrame = 6, EndFrame = 13, Label = "ComboWindow", Task = new ComboWindowTask { WindowTag = ArenaTags.StateComboWindow } },
            },
        });
        timeline.Tracks.Add(new ReleaseEffectTrack
        {
            Marks =
            {
                new ReleaseEffectMark
                {
                    Frame = 5,
                    Label = "Cone Hit",
                    TargetCatcher = new CatchCone3D
                    {
                        Range = 4.2f,
                        AngleDegrees = 120f,
                        UsePhysicsWhenAvailable = false,
                        Filter = new TargetFilter
                        {
                            ExcludeSelf = true,
                            TargetTagRequirements = new GameplayTagRequirements { RequireTags = new GameplayTagSet(targetTeamTag) },
                        },
                    },
                    RuntimeEffects = { GeSlashDamage },
                    SetByCallerValues = { new SetByCallerOverrideEntry { DataTag = ArenaTags.DataSkillRatio, Value = skillRatio } },
                },
            },
        });
        timeline.Tracks.Add(new InstantCueTrack
        {
            Marks = { new InstantCueMark { Frame = 4, Label = "Slash FX", CueTags = new GameplayTagSet("GameplayCue.Combat.Slash") } },
        });
        return timeline;
    }

    public FireballAbility CreateFireballAbility(GameplayTag targetTeamTag, Action<IAbilitySystemComponent, IAbilitySystemComponent>? onCastVisual = null)
    {
        return new FireballAbility(this, targetTeamTag, onCastVisual)
        {
            CostEffect = GeCostFireball,
            CooldownEffect = GeCdFireball,
        };
    }

    public ChargedSlamAbility CreateChargedSlamAbility(GameplayTag targetTeamTag)
    {
        return new ChargedSlamAbility(this, targetTeamTag)
        {
            CostEffect = GeCostSlam,
            CooldownEffect = GeCdSlam,
        };
    }

    public BattleCryAbility CreateBattleCryAbility()
    {
        return new BattleCryAbility(this)
        {
            CostEffect = GeCostBattleCry,
            CooldownEffect = GeCdBattleCry,
        };
    }

    public TimeBombAbility CreateTimeBombAbility(GameplayTag targetTeamTag)
    {
        return new TimeBombAbility(this, targetTeamTag)
        {
            CostEffect = GeCostTimeBomb,
            CooldownEffect = GeCdTimeBomb,
        };
    }

    public BerserkerPassiveAbility CreateBerserkerPassive() => new();
}

/// <summary>Skill 2: Applies instant fire impact + stackable Burning (overflow at >3 stacks triggers explosion).</summary>
public sealed class FireballAbility : GameplayAbility
{
    private readonly ArenaCombatKit _kit;
    private readonly GameplayTag _targetTeam;
    private readonly Action<IAbilitySystemComponent, IAbilitySystemComponent>? _onCastVisual;

    public FireballAbility(ArenaCombatKit kit, GameplayTag targetTeam, Action<IAbilitySystemComponent, IAbilitySystemComponent>? onCastVisual)
        : base("Fireball")
    {
        _kit = kit;
        _targetTeam = targetTeam;
        _onCastVisual = onCastVisual;
        Tags.AssetTags = new GameplayTagSet(ArenaTags.AbilityMagicFireball);
        Tags.ActivationBlockedTags = new GameplayTagSet(ArenaTags.StateDebuffStun, ArenaTags.StateDead);
    }

    public override AbilitySpec CreateSpec(IAbilitySystemComponent owner) => new Spec(this, owner);

    private sealed class Spec : AbilitySpec<FireballAbility>
    {
        private readonly List<IAbilitySystemComponent> _scratch = new(8);

        public Spec(FireballAbility ability, IAbilitySystemComponent owner) : base(ability, owner) { }

        protected override void OnActivate(in AbilityActivationContext context)
        {
            IAbilitySystemComponent? target = context.Target ?? FindNearestEnemy(Owner, TypedAbility._targetTeam, 18f, _scratch);
            if (target == null || !CommitAbility())
            {
                EndAbility();
                return;
            }

            TypedAbility._onCastVisual?.Invoke(Owner, target);
            Owner.ApplyGameplayEffectToTarget(TypedAbility._kit.GeFireballImpact, target, Level, Owner.MakeEffectContext(this));
            Owner.ApplyGameplayEffectToTarget(TypedAbility._kit.GeBurning, target, Level, Owner.MakeEffectContext(this));
            EndAbility();
        }
    }

    internal static IAbilitySystemComponent? FindNearestEnemy(
        IAbilitySystemComponent owner,
        GameplayTag teamTag,
        float maxRange,
        List<IAbilitySystemComponent> scratch)
    {
        var sphere = new CatchSphere3D
        {
            Radius = maxRange,
            UsePhysicsWhenAvailable = false,
            Filter = new TargetFilter
            {
                ExcludeSelf = true,
                SortByDistance = true,
                MaxTargets = 1,
                TargetTagRequirements = new GameplayTagRequirements
                {
                    RequireTags = new GameplayTagSet(teamTag),
                    IgnoreTags = new GameplayTagSet(ArenaTags.StateDead),
                },
            },
        };
        sphere.CatchTargets(owner, null, scratch);
        return scratch.Count > 0 ? scratch[0] : null;
    }
}

/// <summary>Skill 3: XTask WaitInputRelease charged slam that scales damage and Stuns + cancels enemy casts.</summary>
public sealed class ChargedSlamAbility : GameplayAbility
{
    private readonly ArenaCombatKit _kit;
    private readonly GameplayTag _targetTeam;

    public ChargedSlamAbility(ArenaCombatKit kit, GameplayTag targetTeam) : base("ChargedSlam")
    {
        _kit = kit;
        _targetTeam = targetTeam;
        Tags.AssetTags = new GameplayTagSet(ArenaTags.AbilityMeleeSlam);
        Tags.ActivationOwnedTags = new GameplayTagSet(ArenaTags.StateActionCharging);
        Tags.ActivationBlockedTags = new GameplayTagSet(ArenaTags.StateDebuffStun, ArenaTags.StateDead);
    }

    public override AbilitySpec CreateSpec(IAbilitySystemComponent owner) => new Spec(this, owner);

    public sealed class Spec : AbilitySpec<ChargedSlamAbility>
    {
        private readonly List<IAbilitySystemComponent> _scratch = new(8);
        public float LastChargeRatio { get; private set; }

        public Spec(ChargedSlamAbility ability, IAbilitySystemComponent owner) : base(ability, owner) { }

        protected override void OnActivate(in AbilityActivationContext context)
        {
            RunAsync(ChargeAndSlamAsync);
        }

        private async XTask ChargeAndSlamAsync(CancellationToken ct)
        {
            float heldSeconds = await AbilityTask.WaitInputRelease(this);
            LastChargeRatio = Math.Clamp(heldSeconds / 1.5f, 0f, 1f);

            if (!CommitAbility())
            {
                EndAbility();
                return;
            }

            var aoe = new CatchSphere3D
            {
                Radius = 4.5f,
                UsePhysicsWhenAvailable = false,
                Filter = new TargetFilter
                {
                    ExcludeSelf = true,
                    TargetTagRequirements = new GameplayTagRequirements
                    {
                        RequireTags = new GameplayTagSet(TypedAbility._targetTeam),
                        IgnoreTags = new GameplayTagSet(ArenaTags.StateDead),
                    },
                },
            };
            aoe.CatchTargets(Owner, null, _scratch);

            for (int i = 0; i < _scratch.Count; i++)
            {
                IAbilitySystemComponent enemy = _scratch[i];
                var dmgSpec = Owner.MakeOutgoingSpec(TypedAbility._kit.GeSlamDamage, Level, Owner.MakeEffectContext(this));
                dmgSpec.SetByCaller(ArenaTags.DataChargeRatio, LastChargeRatio);
                Owner.ApplyGameplayEffectSpecToTarget(dmgSpec, enemy);

                var stunHandle = Owner.ApplyGameplayEffectToTarget(TypedAbility._kit.GeStun, enemy, Level, Owner.MakeEffectContext(this));
                if (stunHandle.IsValid)
                    enemy.Abilities.CancelAbilitiesWithTags(new GameplayTagSet(ArenaTags.AbilityBossCast, ArenaTags.AbilityMelee));
            }

            EndAbility();
        }
    }
}

/// <summary>Skill 4: Dispels all State.Debuff.*, grants +30% ATK, +25% Speed, +60 Shield, and Stun Immunity.</summary>
public sealed class BattleCryAbility : GameplayAbility
{
    private readonly ArenaCombatKit _kit;

    public BattleCryAbility(ArenaCombatKit kit) : base("BattleCry")
    {
        _kit = kit;
        Tags.AssetTags = new GameplayTagSet(ArenaTags.AbilityBuffBattleCry);
        Tags.ActivationBlockedTags = new GameplayTagSet(ArenaTags.StateDead);
    }

    public override AbilitySpec CreateSpec(IAbilitySystemComponent owner) => new Spec(this, owner);

    private sealed class Spec : AbilitySpec<BattleCryAbility>
    {
        public Spec(BattleCryAbility ability, IAbilitySystemComponent owner) : base(ability, owner) { }

        protected override void OnActivate(in AbilityActivationContext context)
        {
            if (!CommitAbility())
            {
                EndAbility();
                return;
            }

            Owner.ApplyGameplayEffectToSelf(TypedAbility._kit.GeBattleCry, Level, Owner.MakeEffectContext(this));
            var set = Owner.Attributes.GetSet<ArenaCombatAttributeSet>();
            if (set != null)
                set.Shield.SetBaseValue(set.Shield.BaseValue + 60f);
            EndAbility();
        }
    }
}

/// <summary>Skill 5: Plants a 3-second delayed Time Bomb showcasing Routine vs Premature expiration effects.</summary>
public sealed class TimeBombAbility : GameplayAbility
{
    private readonly ArenaCombatKit _kit;
    private readonly GameplayTag _targetTeam;

    public TimeBombAbility(ArenaCombatKit kit, GameplayTag targetTeam) : base("TimeBomb")
    {
        _kit = kit;
        _targetTeam = targetTeam;
        Tags.AssetTags = new GameplayTagSet(ArenaTags.AbilityMagicTimeBomb);
        Tags.ActivationBlockedTags = new GameplayTagSet(ArenaTags.StateDebuffStun, ArenaTags.StateDead);
    }

    public override AbilitySpec CreateSpec(IAbilitySystemComponent owner) => new Spec(this, owner);

    private sealed class Spec : AbilitySpec<TimeBombAbility>
    {
        private readonly List<IAbilitySystemComponent> _scratch = new(8);

        public Spec(TimeBombAbility ability, IAbilitySystemComponent owner) : base(ability, owner) { }

        protected override void OnActivate(in AbilityActivationContext context)
        {
            IAbilitySystemComponent? target = context.Target ?? FireballAbility.FindNearestEnemy(Owner, TypedAbility._targetTeam, 18f, _scratch);
            if (target == null || !CommitAbility())
            {
                EndAbility();
                return;
            }

            Owner.ApplyGameplayEffectToTarget(TypedAbility._kit.GeTimeBomb, target, Level, Owner.MakeEffectContext(this));
            EndAbility();
        }
    }
}

/// <summary>Passive Ability: Automatically triggered by <see cref="ArenaTags.EventHitTaken"/> to build Rage.</summary>
public sealed class BerserkerPassiveAbility : GameplayAbility
{
    public BerserkerPassiveAbility() : base("BerserkerPassive")
    {
        Triggers.Add(new AbilityTriggerData
        {
            TriggerTag = ArenaTags.EventHitTaken,
            TriggerSource = AbilityTriggerSource.GameplayEvent,
        });
    }

    public override AbilitySpec CreateSpec(IAbilitySystemComponent owner) => new Spec(this, owner);

    private sealed class Spec : AbilitySpec
    {
        public Spec(GameplayAbility ability, IAbilitySystemComponent owner) : base(ability, owner) { }

        protected override void OnActivate(in AbilityActivationContext context)
        {
            var set = Owner.Attributes.GetSet<ArenaCombatAttributeSet>();
            if (set != null)
                set.Rage.SetBaseValue(MathF.Min(100f, set.Rage.BaseValue + 12f));
            EndAbility();
        }
    }
}
