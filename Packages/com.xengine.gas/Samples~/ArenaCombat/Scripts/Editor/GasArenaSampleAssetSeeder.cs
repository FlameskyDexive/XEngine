// This file is part of the XEngine Game Engine (com.xengine.gas sample)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using XEngine.Echo;
using XEngine.Editor;
using XEngine.Editor.AssetsDatabase;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Projects;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.GAS.Samples.ArenaCombat.Editor;

/// <summary>
/// Generates authentic Echo text authoring assets under <c>Assets/GAS/</c> for the Arena Combat sample
/// so users can immediately inspect them in the GAS Workbench, Asset Aggregator, and Timeline Editor.
/// </summary>
public static class GasArenaSampleAssetSeeder
{
    [MenuItem("Window/GAS/Seed Arena Sample Assets", priority: 60)]
    public static void SeedAll()
    {
        if (Project.Current is null)
            return;

        // 1. Settings
        var settings = new GasSettingsAsset
        {
            Name = "GasSettings",
            ConfigRootPath = "Assets/GAS",
            DefaultTimelineFrameRate = 30,
            GeneratedScriptsPath = "Assets/Scripts/GAS/Generated",
            GeneratedNamespace = "XEngine.GAS.Samples.ArenaCombat.Generated",
            DebugLogCapacity = 512,
        };
        WriteAsset("Assets/GAS/GasSettings.asset", settings);

        // 2. Tag Registry
        var registry = new GameplayTagRegistryAsset { Name = "GameplayTagRegistry" };
        registry.AddTag("Team.Hero", "Player hero faction");
        registry.AddTag("Team.Enemy", "Arena enemy faction");
        registry.AddTag("State.Dead", "Actor defeated; blocks actions");
        registry.AddTag("State.Action.Casting", "Channeling or casting an ability");
        registry.AddTag("State.Action.Charging", "Holding input to charge an ability");
        registry.AddTag("State.Buff.HyperArmor", "Interrupt immunity during slash window");
        registry.AddTag("State.Buff.Unstoppable", "Immune to crowd control / stun");
        registry.AddTag("State.Buff.Berserk", "Bonus attack power when enraged");
        registry.AddTag("State.Debuff.Stun", "Stunned; cancels active casts");
        registry.AddTag("State.Debuff.Burn", "Periodic fire burn; overflows at 3 stacks");
        registry.AddTag("State.Debuff.TimeBomb", "Delayed detonation on routine expiration");
        registry.AddTag("Ability.Combat.MeleeSlash", "3-hit TimelineAbility combo slash");
        registry.AddTag("Ability.Combat.Fireball", "Ranged projectile applying Burning");
        registry.AddTag("Ability.Combat.ChargedSlam", "Hold-to-charge shockwave stun");
        registry.AddTag("Ability.Combat.BattleCry", "Dispel + Shield + ATK buff");
        registry.AddTag("Ability.Combat.TimeBomb", "Delayed bomb debuff");
        registry.AddTag("Ability.Combat.BerserkerPassive", "Event-driven rage gain on damage taken");
        registry.AddTag("Ability.Boss.ChannelCast", "Interruptible boss nova channel");
        registry.AddTag("Cooldown.Fireball", "Fireball cooldown tag");
        registry.AddTag("Cooldown.ChargedSlam", "Charged Slam cooldown tag");
        registry.AddTag("Cooldown.BattleCry", "Battle Cry cooldown tag");
        registry.AddTag("Cooldown.TimeBomb", "Time Bomb cooldown tag");
        registry.AddTag("Event.Combat.Damaged", "GameplayEvent sent when an actor receives damage");
        registry.AddTag("Cue.Combat.HitFlash", "Target hit scale flash cue");
        registry.AddTag("Cue.Combat.CritHit", "Critical hit highlight cue");
        registry.AddTag("Cue.Combat.IgniteExplosion", "Burning stack overflow explosion cue");
        registry.AddTag("Cue.Combat.BattleCry", "Battle Cry activation cue");
        registry.AddTag("Cue.Combat.BombDetonate", "Time Bomb detonation cue");
        registry.OnValidate();
        WriteAsset("Assets/GAS/GameplayTagRegistry.asset", registry);

        // 3. AttributeSet Definition
        var combatSet = new AttributeSetDefinitionAsset
        {
            Name = "AS_Combat",
            SetName = "Combat",
            Description = "Core Arena Combat vitals, offense/defense stats, and Meta damage/heal channels.",
        };
        combatSet.Attributes.Add(new AttributeDefinitionEntry { Name = "MaxHP", DefaultValue = 500f, ClampMin = true, MinValue = 1f });
        combatSet.Attributes.Add(new AttributeDefinitionEntry { Name = "HP", DefaultValue = 500f, ClampMin = true, MinValue = 0f });
        combatSet.Attributes.Add(new AttributeDefinitionEntry { Name = "MaxMP", DefaultValue = 120f, ClampMin = true, MinValue = 0f });
        combatSet.Attributes.Add(new AttributeDefinitionEntry { Name = "MP", DefaultValue = 120f, ClampMin = true, MinValue = 0f });
        combatSet.Attributes.Add(new AttributeDefinitionEntry { Name = "Rage", DefaultValue = 0f, ClampMin = true, MinValue = 0f, ClampMax = true, MaxValue = 100f });
        combatSet.Attributes.Add(new AttributeDefinitionEntry { Name = "ATK", DefaultValue = 45f, ClampMin = true, MinValue = 0f });
        combatSet.Attributes.Add(new AttributeDefinitionEntry { Name = "DEF", DefaultValue = 15f, ClampMin = true, MinValue = 0f });
        combatSet.Attributes.Add(new AttributeDefinitionEntry { Name = "CritRate", DefaultValue = 0.25f, ClampMin = true, MinValue = 0f, ClampMax = true, MaxValue = 1f });
        combatSet.Attributes.Add(new AttributeDefinitionEntry { Name = "CritDamage", DefaultValue = 1.75f, ClampMin = true, MinValue = 1f });
        combatSet.Attributes.Add(new AttributeDefinitionEntry { Name = "Shield", DefaultValue = 0f, ClampMin = true, MinValue = 0f });
        combatSet.Attributes.Add(new AttributeDefinitionEntry { Name = "MoveSpeed", DefaultValue = 6.5f, ClampMin = true, MinValue = 0f });
        combatSet.Attributes.Add(new AttributeDefinitionEntry { Name = "IncomingDamage", DefaultValue = 0f, IsMetaAttribute = true });
        combatSet.Attributes.Add(new AttributeDefinitionEntry { Name = "IncomingHeal", DefaultValue = 0f, IsMetaAttribute = true });
        WriteAsset("Assets/GAS/AttributeSets/AS_Combat.asset", combatSet);

        // 4. Gameplay Effects
        var geBurning = new GameplayEffectAsset
        {
            Name = "GE_Burning",
            EffectName = "Burning",
            Description = "Periodic fire DoT stacking up to 3x; 4th stack overflows into Ignite Explosion.",
            DurationPolicy = EffectsDurationPolicy.Duration,
            Duration = new ScalableFloat(6f),
            Period = 1f,
            ExecutePeriodicEffectOnApplication = true,
            Stacking = new GameplayEffectStacking
            {
                StackingType = StackingType.AggregateByTarget,
                StackCode = "Arena.Burning",
                LimitCount = 3,
                DurationRefreshPolicy = StackDurationRefreshPolicy.RefreshOnSuccessfulApplication,
                PeriodResetPolicy = StackPeriodResetPolicy.NeverReset,
                ExpirationPolicy = StackExpirationPolicy.ClearEntireStack,
                DenyOverflowApplication = true,
                ClearStackOnOverflow = true,
            },
        };
        geBurning.Tags.AssetTags = new GameplayTagSet(ArenaTags.StateDebuffBurn);
        geBurning.Tags.GrantedTags = new GameplayTagSet(ArenaTags.StateDebuffBurn);
        geBurning.Modifiers.Add(new GameplayEffectModifier
        {
            Attribute = new AttributeRef("Combat", "IncomingDamage"),
            Operation = AttributeModifierOp.Add,
            Magnitude = new ScalableFloat(18f),
            Calculation = new StackCountMMC { CoefficientPerStack = 1f, MultiplyWithBaseMagnitude = true },
        });
        WriteAsset("Assets/GAS/Effects/GE_Burning.asset", geBurning);

        var geBattleCry = new GameplayEffectAsset
        {
            Name = "GE_BattleCry",
            EffectName = "BattleCryBuff",
            Description = "Dispels all debuffs, grants Unstoppable, +30% ATK, and +60 Shield for 6 seconds.",
            DurationPolicy = EffectsDurationPolicy.Duration,
            Duration = new ScalableFloat(6f),
        };
        geBattleCry.Tags.GrantedTags = new GameplayTagSet(ArenaTags.StateBuffUnstoppable);
        geBattleCry.Tags.RemoveEffectsWithTags = new GameplayTagSet(ArenaTags.StateDebuff);
        geBattleCry.Modifiers.Add(new GameplayEffectModifier
        {
            Attribute = new AttributeRef("Combat", "ATK"),
            Operation = AttributeModifierOp.AddPercent,
            Magnitude = new ScalableFloat(0.30f),
        });
        geBattleCry.Modifiers.Add(new GameplayEffectModifier
        {
            Attribute = new AttributeRef("Combat", "Shield"),
            Operation = AttributeModifierOp.Add,
            Magnitude = new ScalableFloat(60f),
        });
        geBattleCry.CueTags = new GameplayTagSet(ArenaTags.CueBattleCry);
        WriteAsset("Assets/GAS/Effects/GE_BattleCry.asset", geBattleCry);

        var geTimeBomb = new GameplayEffectAsset
        {
            Name = "GE_TimeBomb",
            EffectName = "TimeBomb",
            Description = "Delayed detonation bomb: explodes on routine expiration, harmless if dispelled early.",
            DurationPolicy = EffectsDurationPolicy.Duration,
            Duration = new ScalableFloat(3f),
        };
        geTimeBomb.Tags.AssetTags = new GameplayTagSet(ArenaTags.StateDebuffTimeBomb);
        geTimeBomb.Tags.GrantedTags = new GameplayTagSet(ArenaTags.StateDebuffTimeBomb);
        WriteAsset("Assets/GAS/Effects/GE_TimeBomb.asset", geTimeBomb);

        // 5. Timeline Ability Asset (rich 5-track showcase for TimelineAbilityEditorWindow)
        var timelineSlash = new TimelineAbilityAsset
        {
            Name = "Timeline_ComboSlash",
            UniqueName = "ComboSlash",
            Description = "3-hit frame-accurate melee combo slash with HyperArmor window, hitboxes, and visual cues.",
            TotalFrames = 24,
            FrameRate = 30,
        };
        timelineSlash.Tags.AssetTags = new GameplayTagSet(ArenaTags.AbilityMeleeSlash);
        timelineSlash.Tags.ActivationOwnedTags = new GameplayTagSet(ArenaTags.StateActionCasting);
        timelineSlash.Tags.ActivationBlockedTags = new GameplayTagSet(ArenaTags.StateDebuffStun, ArenaTags.StateDead);
        timelineSlash.Tracks.Add(new ReleaseEffectTrack
        {
            Name = "Slash Hitboxes",
            Marks =
            {
                new ReleaseEffectMark
                {
                    Frame = 6,
                    Label = "Hit 1 (Light)",
                    TargetCatcher = new CatchCone3D { Range = 3.8f, AngleDegrees = 130f },
                },
                new ReleaseEffectMark
                {
                    Frame = 14,
                    Label = "Hit 2 (Cross)",
                    TargetCatcher = new CatchCone3D { Range = 4.0f, AngleDegrees = 140f },
                },
                new ReleaseEffectMark
                {
                    Frame = 20,
                    Label = "Hit 3 (Finisher)",
                    TargetCatcher = new CatchSphere3D { Radius = 4.5f },
                },
            },
        });
        timelineSlash.Tracks.Add(new SelfBuffTrack
        {
            Name = "HyperArmor",
            Clips =
            {
                new SelfBuffClip { StartFrame = 2, EndFrame = 18, Label = "HyperArmor Window" },
            },
        });
        timelineSlash.Tracks.Add(new InstantCueTrack
        {
            Name = "Swing Cues",
            Marks =
            {
                new InstantCueMark { Frame = 5, Label = "Slash Cue 1", CueTags = new GameplayTagSet(ArenaTags.CueHitFlash) },
                new InstantCueMark { Frame = 13, Label = "Slash Cue 2", CueTags = new GameplayTagSet(ArenaTags.CueHitFlash) },
                new InstantCueMark { Frame = 19, Label = "Finisher Crit Cue", CueTags = new GameplayTagSet(ArenaTags.CueCritHit) },
            },
        });
        timelineSlash.Tracks.Add(new DurationalCueTrack
        {
            Name = "Weapon Aura",
            Clips =
            {
                new DurationalCueClip { StartFrame = 1, EndFrame = 21, Label = "Slash Aura", CueTag = ArenaTags.CueHitFlash },
            },
        });
        timelineSlash.Tracks.Add(new OngoingTaskTrack
        {
            Name = "Combo Motion",
            Clips =
            {
                new OngoingTaskClip { StartFrame = 4, EndFrame = 16, Label = "Lunge Forward" },
            },
        });
        WriteAsset("Assets/GAS/Abilities/Timeline_ComboSlash.asset", timelineSlash);

        // 6. Cue Asset + Table
        var cuePulse = new CueVisualPulseAsset
        {
            Name = "Cue_HitPulse",
            ScaleMultiplier = new Float3(1.22f, 1.22f, 1.22f),
            PulseFrequencyHz = 8f,
        };
        WriteAsset("Assets/GAS/Cues/Cue_HitPulse.asset", cuePulse);

        var cueTable = new GameplayCueTableAsset { Name = "GameplayCueTable" };
        WriteAsset("Assets/GAS/GameplayCueTable.asset", cueTable);

        // 7. ASC Preset
        var heroPreset = new AbilitySystemComponentPreset
        {
            Name = "Preset_ArenaHero",
            PresetName = "Arena Hero",
            DefaultLevel = 1,
            BaseTags = new GameplayTagSet(ArenaTags.TeamHero),
        };
        heroPreset.AttributeSetTypeNames.Add("XEngine.GAS.Samples.ArenaCombat.ArenaCombatAttributeSet");
        heroPreset.InitialAttributeOverrides.Add(new InitialAttributeOverride { Attribute = new AttributeRef("Combat", "MaxHP"), Value = 500f });
        heroPreset.InitialAttributeOverrides.Add(new InitialAttributeOverride { Attribute = new AttributeRef("Combat", "HP"), Value = 500f });
        heroPreset.InitialAttributeOverrides.Add(new InitialAttributeOverride { Attribute = new AttributeRef("Combat", "ATK"), Value = 45f });
        WriteAsset("Assets/GAS/Presets/Preset_ArenaHero.asset", heroPreset);

        Debug.Log("[GAS] Seeded all Arena Combat Echo sample assets under Assets/GAS/");
        EditorSceneManager.OpenScene("Scenes/GasArenaDemo.scene");
    }

    [MenuItem("Window/GAS/Open Arena Demo Scene", priority: 61)]
    public static void OpenDemoScene()
    {
        EditorSceneManager.OpenScene("Scenes/GasArenaDemo.scene");
    }

    [MenuItem("Window/GAS/Capture GAS Editor Panels", priority: 62)]
    public static void CaptureEditorPanels()
    {
        string? outDir = Environment.GetEnvironmentVariable("GAS_SHOT_DIR");
        if (string.IsNullOrWhiteSpace(outDir))
            outDir = Path.Combine(Project.Current?.RootPath ?? ".", ".xengine", "screenshots");
        Directory.CreateDirectory(outDir);

        EditorSceneManager.OpenScene("Scenes/GasArenaDemo.scene");

        Capture("XEngine.GAS.Editor.GasWorkbenchWindow", 1140, 700, Path.Combine(outDir, "gas_workbench.png"));
        Capture("XEngine.GAS.Editor.GasAssetAggregatorWindow", 1180, 700, Path.Combine(outDir, "gas_aggregator.png"));
        Capture("XEngine.GAS.Editor.TimelineAbilityEditorWindow", 1240, 680, Path.Combine(outDir, "gas_timeline_editor.png"));
        Capture("XEngine.Editor.GUI.Panels.ProjectSettingsPanel:GAS", 920, 680, Path.Combine(outDir, "gas_project_settings.png"));
    }

    private static void Capture(string panelType, int width, int height, string path)
    {
        var result = EditorRuntimeTools.CapturePanelNow(panelType, width, height, path);
        if (!string.IsNullOrEmpty(result.Error))
            Debug.LogError($"[GAS Capture] {panelType} failed: {result.Error}");
        else
            Debug.Log($"[GAS Capture] Saved {panelType} -> {result.Path} ({result.Width}x{result.Height})");
    }

    private static void WriteAsset(string relativePath, ScriptableObject asset)
    {
        if (Project.Current is null) return;
        string absPath = Path.Combine(Project.Current.RootPath, relativePath.Replace('/', Path.DirectorySeparatorChar));
        string? dir = Path.GetDirectoryName(absPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        EchoObject echo = Serializer.Serialize(typeof(object), asset);
        File.WriteAllText(absPath, echo.WriteToString());
        EditorAssetBackend.Instance?.ImportFile(relativePath);
    }
}
