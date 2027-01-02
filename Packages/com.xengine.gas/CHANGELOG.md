# Changelog

All notable changes to `com.xengine.gas` are documented in this file.

## [0.4.1] - 2027-01-02

- Include stable script metadata for read-only npm installations.

## [0.4.0] - 2027-01-02

- Add AttackWindow2D to ability timelines, including combo input, cancellation windows and editor controls.
- Support 2D projectile targeting and impact handling for the 2D Combat and Encounters packages.
- Update ability activation, effect management and timeline tasks used by combat and progression.

## [0.3.0] - 2026-12-29

### Added
- `GasProjectileMoveMode.Homing` with `TurnRateDegPerSec`, `FreeFlyDelaySeconds`, `ImpactRadius`, `DestroyOnImpact`, `MaxRange`, and chained `ImpactChildProjectiles` + `OnImpact` callback (supporting ranged archers, piercing bolts, and `TrackerID`-style homing fireballs).
- `GasProjectileSpawnMode.SpawnAtTarget` for target-centered delayed AoE spells.
- `GasProjectileRunner.Spawn(..., IAbilitySystemComponent? target)` overload and `SpawnProjectileTask.SeekTargetRange` fallback lookup.
- Unit tests covering homing steering, free-fly delay, impact destruction, child explosion chaining, `MaxRange` despawn, and `SpawnAtTarget`.

## [0.2.0] - 2026-12-29

### Added
- `GasVersion.Version` aligned package version constant (`0.2.0`).
- `IGasTargetQueryProvider` hosted on `GasWorld.TargetQueryProvider`, `TargetCatcherBase.CatchTargetsFromPose`, and `CatchCenteredBox3D` (planar XZ oriented box with local `OffsetX/Z`) for collider-less ARPG crowds and detached hitboxes.
- Pooled zero-alloc `GasProjectileRunner` (`GasProjectileDef`, `GasProjectileSpec`, `GasProjectileMoveMode`, `SpawnProjectileTask`) supporting delayed spawn, linear/caster-bound movement, millisecond multi-pulse cadence, per-pulse deduplication, and owner-scoped HitStop freezing.
- `AbilityCancelRule`, 220ms input buffering (`AbilityContainer.InputBufferSeconds`), serial follow-up windows, `TryTriggerInput`, `TryForceActivateAbility`, `IgnoreCooldowns`/`IgnoreCosts` sandbox switches, and `GetAbilityCooldownRemaining(string)`.
- `TimelineAbility.AutoNextAbilityName`, `TimelineTimeScaleWindow`, and raised `FrameRate` clamp (`1000 Hz`).
- Per-owner `HitStopRemaining` / `TriggerHitStop` / `ClearHitStop` / `OnHitStopChanged` on `AbilitySystemComponent` (and default interface members on `IAbilitySystemComponent`).
- `ConditionalCueEntry` and `GameplayEffectExecutionOutput.AddConditionalCueTag(tag, magnitude)` forwarding `RawMagnitude` into `GameplayCueParameters`.

### Fixed
- Fixed `CatchSphere3D`, `CatchCone3D`, and `CatchBox3D` returning 0 targets when `UsePhysicsWhenAvailable == true` on collider-less actors by falling back to `GasWorld.TargetQueryProvider` / registered ASCs.
- Cleaned up double-negation in `AbilitySpec.CanActivate()` cooldown check.

## [0.1.0] - 2026-12-27

### Added
- Hierarchical, deterministic `GameplayTag` system with O(1) reference-counted `GameplayTagCountContainer` and per-tag event subscriptions.
- `AttributeSet`, Meta Attributes, `Pre/PostGameplayEffectExecute` hooks, and order-independent deterministic `AttributeAggregator`.
- `GameplayEffect` runtime & Echo assets supporting `Instant`/`Duration`/`Infinite`, `ScalableFloat` (`AnimationCurve`), built-in MMCs, full `GameplayEffectExecutionCalculation` (GEEC), `GameplayEffectContext`, stacking/overflow, immunity, ongoing/removal tags, and routine/premature expiration effects.
- `GameplayAbility` system with `CommitAbility`, `GameplayEventRouter`, event/tag passive triggers, zero-alloc `XTask` `AbilityTask`s, 2D + 3D `TargetCatcher`s, and frame-accurate `TimelineAbility`.
- Dual-mode `GameplayCue` system (Tag-routed `GameplayCueManager` + direct asset cues) with built-in XEngine Animation, Audio, Prefab, and VisualPulse cues.
- Native `OrigamiUI` editor tooling: GAS Project Settings, Workbench (Tag Tree, AttributeSet Designer, Cue Table, optional C# codegen), Asset Aggregator, Timeline Ability Editor, and live Runtime Debugger.
- Playable `Samples~/ArenaCombat` 3D combat arena sample and comprehensive xUnit + zero-allocation performance test suite.
