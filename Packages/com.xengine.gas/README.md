# XEngine Game Ability System (`com.xengine.gas`)

Data-driven combat and gameplay ability framework built natively for XEngine (.NET / CoreCLR + `XTask` + Echo text assets + `OrigamiUI`).

## Highlights

- **Deterministic Hierarchical `GameplayTag`s**: Interned dense integer IDs + deterministic 64-bit FNV-1a hashes (safe across .NET processes) with Echo canonical string persistence, `IEquatable<GameplayTag>` zero-boxing equality, and O(1) parent-rollup reference counting (`GameplayTagCountContainer`) with `NewOrRemoved` / `AnyCountChange` per-tag events.
- **Deterministic `AttributeSet` & `AttributeAggregator`**: Order-independent channel evaluation `((Base + Add) * (1 + AddPercent) * Mult / Div) + PostAdd` plus `Override` / `MinValueOnly` / `MaxValueOnly`, Meta Attributes (`IncomingDamage` / `IncomingHealing`), UE-style `Pre/PostGameplayEffectExecute` hooks, live `Track` derived attributes with cycle guards, and both code-first (`AttributeSet`) and data-driven (`DynamicAttributeSet`) workflows.
- **Full `GameplayEffect` Pipeline**: `Instant` / `Duration` / `Infinite`, `ScalableFloat` (`AnimationCurve`), built-in MMCs (`ScalableFloatMMC`, `AttributeBasedMMC`, `SetByCallerMMC`, `StackCountMMC`), full multi-attribute **`GameplayEffectExecutionCalculation` (GEEC)** + `GameplayEffectContext`, Stacking & Overflow (`AggregateBySource` / `AggregateByTarget`, decay & refresh policies), Immunity, Ongoing/Removal tags, and `RoutineExpirationEffects` vs `PrematureExpirationEffects`.
- **`GameplayAbility`, `GameplayEvent`, `XTask` Tasks & `TimelineAbility`**: `CommitAbility` (Cost + Cooldown), `GameplayEventRouter`, automatic `AbilityTriggerData` (`GameplayEvent` / `OnTagAdded` / `OnTagPresent`), zero-allocation `XTask` `AbilityTask`s (`Delay`, `DelayFrame`, `WaitGameplayEvent`, `WaitTagAdded/Removed`, `WaitInputPress/Release`, `MoveTowards`) bound to per-activation `CancellationToken`, 3D + 2D `TargetCatcher`s, and frame-accurate `TimelineAbility` tracks.
- **Dual-Mode `GameplayCue`s**: Tag-routed `GameplayCueManager` (with parent-tag fallback) + direct asset cues (`CuePlayAnimationAsset`, `CueAnimationSpeedAsset`, `CuePlayAudioAsset`, `CueSpawnPrefabAsset`, `CueVisualPulseAsset`).
- **Native `OrigamiUI` Editor Suite (Zero Third-Party Dependencies)**:
  - **Project Settings ▸ GAS** (`GasProjectSettings`)
  - **Window ▸ GAS ▸ Workbench** (`GasWorkbenchWindow` — Tag Tree, AttributeSet Designer, Cue Table, optional C# codegen)
  - **Window ▸ GAS ▸ Asset Aggregator** (`GasAssetAggregatorWindow`)
  - **Window ▸ GAS ▸ Timeline Ability Editor** (`TimelineAbilityEditorWindow`)
  - **Window ▸ GAS ▸ Runtime Debugger** (`GasRuntimeDebuggerWindow` — live Tags, Attributes + Modifiers, Active Effects, Abilities, Combat Event Log)

## Installation

Add `com.xengine.gas` to your project's `Packages/manifest.json` or install **Game Ability System (GAS)** from Package Manager.

## Documentation & Sample

- Full manual: [`Documentation~/index.md`](Documentation~/index.md)
- Playable 3D Arena Combat sample: [`Samples~/ArenaCombat/README.md`](Samples~/ArenaCombat/README.md)
