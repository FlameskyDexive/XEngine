# Game Ability System (`com.xengine.gas`) Manual

> Hierarchical Tags · Deterministic Attributes & Aggregators · GameplayEffects & GEEC · XTask Abilities & TimelineAbilities · GameplayCues · Native OrigamiUI Editor Suite.

---

## 1. Quick Start

1. Install **Game Ability System (GAS)** (`com.xengine.gas`) via Package Manager or `Packages/manifest.json`.
2. Attach **`AbilitySystemComponent`** (`Add Component ▸ GAS ▸ Ability System Component`) to any combatant `GameObject`.
3. Define your combat stats either by subclassing `AttributeSet` (code-first) or creating an `AttributeSetDefinitionAsset` (`Assets ▸ Create ▸ GAS ▸ Attribute Set Definition`).
4. Author `GameplayEffectAsset` / `TimelineAbilityAsset` / `AbilitySystemComponentPreset` assets in Echo text (or build them in C# with `GameplayEffectBuilder` and `TimelineAbility`).
5. Open **Window ▸ GAS ▸ Runtime Debugger** during Play Mode to inspect live Tags, Attributes, Active Effects, Abilities, and Combat Events.

---

## 2. Core Subsystems

### 2.1 GameplayTags (`Runtime/Tags`)

- `GameplayTag` wraps an interned dense `int` ID in `GameplayTagRegistry` and persists cleanly as its dot-separated string (e.g. `State.Debuff.Stun`) in Echo text.
- `Hash64` uses deterministic 64-bit FNV-1a (safe across .NET restarts and platforms).
- `GameplayTagCountContainer` tracks **explicit** and **rolled-up ancestor** counts in O(1), supporting:
  - Innate tags (`AddInnateTag` / `SetInnateTags`)
  - Ref-counted loose tags (`AddLooseTag` / `RemoveLooseTag`)
  - Source-attributed dynamic tags from active GameplayEffects and Abilities
  - Per-tag subscriptions (`RegisterTagEvent(tag, NewOrRemoved | AnyCountChange, callback)`)
- `GameplayTagRequirements` supports `RequireTags`, `IgnoreTags`, and composable boolean `GameplayTagQueryNode` trees.

### 2.2 Attributes, AttributeSets & Aggregator (`Runtime/Attributes`)

- `AttributeSet` supports UE-style hooks:
  - `PreAttributeBaseChange(attr, ref newBase)`
  - `PreAttributeChange(attr, ref newCurrent)`
  - `PreGameplayEffectExecute(in GameplayEffectModCallbackData data)`
  - `PostGameplayEffectExecute(in GameplayEffectModCallbackData data)`
- **Meta Attributes** (`isMetaAttribute: true`, e.g. `IncomingDamage` / `IncomingHealing`) accumulate transient combat deltas, are consumed inside `PostGameplayEffectExecute` (e.g. shield absorption → health clamp → hit/death event), and automatically reset to `0`.
- `AttributeAggregator` evaluates active Duration/Infinite modifiers deterministically regardless of buff application order:
  - `Stacking`: `((BaseValue + SumAdd) * (1 + SumAddPercent) * ProdMultiply / ProdDivide) + SumPostAdd` (or `Override` when present)
  - `MinValueOnly` / `MaxValueOnly`: min or max of active `Override` modifiers
  - Live `Track` dependencies auto-recalculate with cycle-guard protection.

### 2.3 GameplayEffects, MMCs & GEEC (`Runtime/Effects`)

- **Duration Policies**: `Instant`, `Duration` (`ScalableFloat` or MMC), `Infinite`.
- **Periodic Execution**: `Period > 0`, `ExecutePeriodicEffectOnApplication`, optional `PeriodExecutionEffect` sub-GE (if omitted, executes its own Modifiers & Executions on `BaseValue` each period).
- **Built-in MMCs**: `ScalableFloatMMC`, `AttributeBasedMMC` (Source/Target × Snapshot/Track × Current/Base/Bonus), `SetByCallerMMC` (Tag or string key), `StackCountMMC`.
- **Execution Calculation (GEEC)**: Subclass `GameplayEffectExecutionCalculation` to read multiple Source/Target attributes, tags, and `SetByCaller` values, set `GameplayEffectContext` flags (`IsCriticalHit`, `IsBlocked`), emit multiple attribute outputs, and trigger conditional Cue tags.
- **Stacking & Overflow**: `None`, `AggregateBySource`, `AggregateByTarget`, `StackCode`, `LimitCount`, `DurationRefreshPolicy`, `PeriodResetPolicy`, `ExpirationPolicy` (`ClearEntireStack`, `RemoveSingleStackAndRefreshDuration`, `RefreshDuration`), `DenyOverflowApplication`, `ClearStackOnOverflow`, and `OverflowEffects`.
- **Expiration Follow-Ups**: `RoutineExpirationEffects` (natural duration timeout) vs `PrematureExpirationEffects` (early dispel/removal).

### 2.4 Abilities, GameplayEvents, XTask Tasks & TimelineAbility (`Runtime/Abilities`, `Runtime/Events`)

- `AbilitySpec` provides `CanActivate`, `CheckCost`, `CheckCooldown`, `CommitAbility` (`CommitCheck` + `CommitExecute`), `EndAbility`, `CancelAbility`, and per-activation `CancellationToken`.
- `AbilityTriggerData` activates passive abilities automatically from `GameplayEvent`, `OnTagAdded`, or `OnTagPresent`.
- **`AbilityTask`** (`XEngine.Async.XTask` zero-alloc frame-loop awaitables):
  - `AbilityTask.Delay`, `AbilityTask.DelayFrame`
  - `AbilityTask.WaitGameplayEvent`
  - `AbilityTask.WaitTagAdded`, `AbilityTask.WaitTagRemoved`
  - `AbilityTask.WaitInputPress`, `AbilityTask.WaitInputRelease` (returns hold duration)
  - `AbilityTask.MoveTowards`
- **`TargetCatcherBase`**: `CatchSelf`, `CatchMainTarget`, 3D (`CatchSphere3D`, `CatchBox3D`, `CatchCapsule3D`, `CatchCone3D`, `CatchRaycast3D`), 2D (`CatchCircle2D`, `CatchBox2D`, `CatchRaycast2D`), with shared `TargetFilter`.
- **`TimelineAbility`**: Deterministic frame-stepped skill asset with 6 track types (`ReleaseEffectTrack`, `SelfBuffTrack`, `InstantCueTrack`, `DurationalCueTrack`, `InstantTaskTrack`, `OngoingTaskTrack`), optional `SpeedScaleAttribute`, and guaranteed cleanup on premature cancellation.

### 2.5 GameplayCues (`Runtime/Cues`)

- Strongly-typed `GameplayCueParameters` (zero boxing).
- Dual dispatch via `GameplayCueManager`:
  - Tag-routed (`GameplayCueTableAsset` or `IGameplayCueHandler`, with parent-tag fallback)
  - Direct asset references on GameplayEffects and TimelineAbilities
- Built-in XEngine cues: `CuePlayAnimationAsset`, `CueAnimationSpeedAsset`, `CuePlayAudioAsset`, `CueSpawnPrefabAsset`, `CueVisualPulseAsset`.

---

## 3. Editor Suite (`Window ▸ GAS`)

- **Project Settings ▸ GAS**: Configure paths, default Timeline FPS, optional codegen namespace, and quick launchers.
- **GAS Workbench**: Hierarchical Tag Tree + optional `GasTags.g.cs` generator, AttributeSet Designer + optional `GasAttributeSets.g.cs` generator, and Cue Table editor.
- **GAS Asset Aggregator**: Categorized browser with search, creation templates, and inline native `PropertyGrid` editing.
- **GAS Timeline Ability Editor**: Frame ruler, scrubbing, 6 color-coded track types, diamond marks, draggable/trimmable clips, `Undo` snapshots, and item inspector.
- **GAS Runtime Debugger**: Live inspection of Tags (counts + sources + add/remove loose tag), Attributes (Base/Current/Modifiers), Active Effects (stacks/timers/remove), Abilities (CD/status/activate/cancel), and Combat Event Log.

---

## 4. Performance & Deterministic Testing

- All hot-path methods (`GasWorld.Tick`, `GameplayTagCountContainer.HasTag*`, `AttributeAggregator.EvaluateFormula`, `GameplayEffectContainer.Tick`, `AbilityContainer.Tick`) are zero-allocation in steady state and verified by `GasPerformanceTests` (0 B across 100 active ASCs × 60 frames) and `XEngine.Analyzers` (PR0001–PR0011).
- Inject `ManualGasClock` via `GasWorld.ResetForTests(clock)` and call `GasWorld.Current.Tick(dt)` for fully deterministic headless simulation tests.
