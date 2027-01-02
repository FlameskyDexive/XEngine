# Arena Combat Demo (`Samples~/ArenaCombat`)

Self-contained 3D combat arena demonstrating the full XEngine Game Ability System (`com.xengine.gas`) stack with zero external art dependencies.

## Quick Start

1. Install `com.xengine.gas` in your project (`Packages/manifest.json`).
2. Import this sample via Package Manager (or copy `Samples~/ArenaCombat/Scripts` into `Assets/Scripts/GasArena`).
3. Add `GasArenaDemoController` to an empty `GameObject` in a scene and press **Play**.
4. Open **Window ▸ GAS ▸ Runtime Debugger** to inspect live Tags, Attributes, Modifiers, Active Effects, Abilities, and Combat Logs.

## Controls & Demonstrated GAS Features

| Input | Skill / Action | GAS Capabilities Demonstrated |
|---|---|---|
| `WASD` | Move Hero | `MoveSpeed` attribute + `State.Debuff.Stun` movement gate |
| `LMB` / `1` | **Combo Slash** | Frame-accurate `TimelineAbility` + `AttackSpeed` scale + `CatchCone3D` + GEEC Damage (ATK/DEF/Crit/Shield) |
| `2` | **Fireball** | Cost/Cooldown + Stackable `GE_Burning` (`AggregateBySource`, periodic DoT, **Overflow >3 triggers `GE_IgniteExplosion`**) |
| `3` (Hold) | **Charged Slam** | `XTask` `AbilityTask.WaitInputRelease` + `SetByCaller(Data.ChargeRatio)` + `GE_Stun` interrupting Boss cast |
| `4` | **Battle Cry** | `RemoveEffectsWithTags` dispel + `AddPercent`/`Multiply` buffs + Shield + `State.Buff.Unstoppable` (Stun Immunity) |
| `5` | **Time Bomb** | `RoutineExpirationEffects` (3s countdown explosion) vs `PrematureExpirationEffects` (early dispel fizzle) |
| *(Passive)* | **Berserker Fury** | `AbilityTriggerSource.GameplayEvent` (`Event.Combat.HitTaken`) + `AttributeBasedMMC(Track)` Rage → ATK |
| `F` | Toggle Auto-Showcase | Cycles through all 5 skills automatically for live observation & screenshot capture |
| `R` | Respawn Enemies | Resets all ASCs cleanly |
