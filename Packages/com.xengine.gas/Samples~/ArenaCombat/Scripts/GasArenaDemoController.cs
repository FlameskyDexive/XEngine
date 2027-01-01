// This file is part of the XEngine Game Engine (com.xengine.gas sample)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.GAS;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.GAS.Samples.ArenaCombat;

/// <summary>
/// Self-contained 3D Arena Combat demo controller showcasing the full XEngine GAS package.
/// Drop on an empty GameObject in any scene and enter Play Mode: builds the lit 3D arena,
/// Hero + Melee Grunt + Elite Boss actors (all driven by <see cref="AbilitySystemComponent"/>),
/// projectile/hit visual cues, AI behavior, keyboard controls (WASD + 1..5), optional AutoDemo
/// loop, and a live <see cref="Paper"/> combat HUD.
/// </summary>
[AddComponentMenu("GAS/Samples/Arena Combat Demo")]
public sealed class GasArenaDemoController : MonoBehaviour, IGameplayCueHandler
{
    private sealed class FloatingText
    {
        public string Text = "";
        public Color Color = Color.White;
        public float TimeRemaining;
    }

    private sealed class ProjectileVisual
    {
        public GameObject Go = null!;
        public Float3 Start;
        public Float3 End;
        public float Elapsed;
        public float Duration;
    }

    public bool AutoDemoMode = true;

    private ArenaCombatKit _kit = null!;
    private GameObject? _heroGo;
    private AbilitySystemComponent? _heroAsc;
    private ArenaCombatAttributeSet? _heroStats;

    private GameObject? _gruntGo;
    private AbilitySystemComponent? _gruntAsc;
    private ArenaCombatAttributeSet? _gruntStats;

    private GameObject? _bossGo;
    private AbilitySystemComponent? _bossAsc;
    private ArenaCombatAttributeSet? _bossStats;

    private readonly List<GameObject> _spawnedObjects = new();
    private readonly List<ProjectileVisual> _projectiles = new();
    private readonly List<FloatingText> _combatFeed = new();
    private readonly List<ActiveTagDebugInfo> _hudTagScratch = new(16);

    private float _autoDemoTimer;
    private int _autoDemoStep;
    private float _gruntAttackTimer;
    private float _bossCastTimer;
    private float _heroFlashTimer;
    private float _gruntFlashTimer;
    private float _bossFlashTimer;
    private bool _chargeKeyHeld;
    private float _autoChargeReleaseAt = -1f;

    public override void Start()
    {
        base.Start();
        Scene? scene = Scene;
        if (scene is null || scene.IsDisposed)
            return;

        _kit = new ArenaCombatKit();

        GameplayCueManager.Current.RegisterHandler(ArenaTags.CueHitFlash, this);
        GameplayCueManager.Current.RegisterHandler(ArenaTags.CueCritHit, this);
        GameplayCueManager.Current.RegisterHandler(ArenaTags.CueIgniteExplosion, this);
        GameplayCueManager.Current.RegisterHandler(ArenaTags.CueBattleCry, this);
        GameplayCueManager.Current.RegisterHandler(ArenaTags.CueBombDetonate, this);

        BuildArenaEnvironment(scene);
        SpawnCombatants(scene);
        PushFeed("GAS Arena Combat Ready! WASD Move | 1:Slash 2:Fireball 3:Hold-Slam 4:BattleCry 5:TimeBomb | F:AutoDemo", new Color(0.95f, 0.85f, 0.35f, 1f));
    }

    public override void Update()
    {
        if (_heroAsc is null || _heroStats == null)
            return;

        float dt = Time.DeltaTime;
        if (dt <= 0f) return;

        if (Input.GetKeyDown(KeyCode.F))
        {
            AutoDemoMode = !AutoDemoMode;
            PushFeed(AutoDemoMode ? "Auto-Showcase: ON" : "Auto-Showcase: OFF (Manual Controls)", new Color(0.5f, 0.9f, 1f, 1f));
        }

        if (Input.GetKeyDown(KeyCode.R))
            RespawnDeadEnemies();

        HandleHeroMovement(dt);
        HandleHeroInputs();
        UpdateAutoShowcase(dt);
        UpdateEnemies(dt);
        UpdateVisualEffects(dt);
    }

    public override void OnDisable()
    {
        GameplayCueManager.Current.UnregisterHandler(ArenaTags.CueHitFlash, this);
        GameplayCueManager.Current.UnregisterHandler(ArenaTags.CueCritHit, this);
        GameplayCueManager.Current.UnregisterHandler(ArenaTags.CueIgniteExplosion, this);
        GameplayCueManager.Current.UnregisterHandler(ArenaTags.CueBattleCry, this);
        GameplayCueManager.Current.UnregisterHandler(ArenaTags.CueBombDetonate, this);
        base.OnDisable();
    }

    public void HandleCue(IAbilitySystemComponent target, GameplayCueTriggerPhase phase, in GameplayCueParameters parameters, float deltaTime = 0f)
    {
        if (phase != GameplayCueTriggerPhase.OnExecute)
            return;

        if (ReferenceEquals(target, _heroAsc)) _heroFlashTimer = 0.14f;
        else if (ReferenceEquals(target, _gruntAsc)) _gruntFlashTimer = 0.16f;
        else if (ReferenceEquals(target, _bossAsc)) _bossFlashTimer = 0.16f;

        if (parameters.OriginalTag == ArenaTags.CueCritHit)
            PushFeed($"CRITICAL HIT on {target.DisplayName}!", new Color(1f, 0.78f, 0.15f, 1f));
        else if (parameters.OriginalTag == ArenaTags.CueIgniteExplosion)
            PushFeed($"IGNITE OVERFLOW EXPLOSION on {target.DisplayName}! (110 Fire Dmg)", new Color(1f, 0.35f, 0.15f, 1f));
        else if (parameters.OriginalTag == ArenaTags.CueBattleCry)
            PushFeed("BATTLE CRY! Debuffs dispelled + Unstoppable + Shield +30% ATK", new Color(0.35f, 0.92f, 0.55f, 1f));
        else if (parameters.OriginalTag == ArenaTags.CueBombDetonate)
            PushFeed($"TIME BOMB DETONATED on {target.DisplayName}! (145 Dmg)", new Color(0.95f, 0.35f, 0.95f, 1f));
    }

    public override void OnGui(Paper paper)
    {
        if (_heroAsc is null || _heroStats == null)
            return;

        var font = FontAsset.LoadDefault().FontFile;

        float vpW = paper.Width > 100f ? paper.Width : 1280f;
        float vpH = paper.Height > 100f ? paper.Height : 720f;

        // Top-left Hero Vital Panel
        DrawPanel(paper, "gas_hud_hero_bg", 16, 16, 360, 168, new Color(0.06f, 0.08f, 0.12f, 0.84f));
        DrawText(paper, "gas_hud_title", 28, 24, 340, 24, "XEngine GAS - Arena Combat Demo", font, 17, new Color(1f, 0.86f, 0.35f, 1f));
        DrawBar(paper, "gas_hud_hp", 28, 54, 332, 20, _heroStats.HP.CurrentValue, _heroStats.MaxHP.CurrentValue,
            $"HP  {_heroStats.HP.CurrentValue:0}/{_heroStats.MaxHP.CurrentValue:0}  (Shield {_heroStats.Shield.CurrentValue:0})",
            new Color(0.84f, 0.22f, 0.24f, 0.95f), font);
        DrawBar(paper, "gas_hud_mp", 28, 80, 332, 18, _heroStats.MP.CurrentValue, _heroStats.MaxMP.CurrentValue,
            $"MP  {_heroStats.MP.CurrentValue:0}/{_heroStats.MaxMP.CurrentValue:0}",
            new Color(0.20f, 0.52f, 0.92f, 0.95f), font);
        DrawBar(paper, "gas_hud_rage", 28, 104, 332, 16, _heroStats.Rage.CurrentValue, 100f,
            $"Rage {_heroStats.Rage.CurrentValue:0}/100  |  ATK {_heroStats.ATK.CurrentValue:0.0} (Base {_heroStats.ATK.BaseValue:0})",
            new Color(0.92f, 0.48f, 0.14f, 0.95f), font);

        string heroTags = FormatActiveTags(_heroAsc);
        DrawText(paper, "gas_hud_htags", 28, 128, 336, 44, $"Tags: {heroTags}", font, 12, new Color(0.75f, 0.92f, 1f, 1f));

        // Top-right Enemy Status Cards
        float rightX = MathF.Max(392f, vpW - 386f);
        DrawEnemyCard(paper, "grunt", rightX, 16, "Melee Grunt", _gruntAsc, _gruntStats, font);
        DrawEnemyCard(paper, "boss", rightX, 118, "Elite Boss (Caster)", _bossAsc, _bossStats, font);

        // Bottom Skill Bar (1-5)
        float skillY = MathF.Max(240f, vpH - 94f);
        DrawSkillSlot(paper, 1, 16, skillY, "1: Slash", "ComboSlash", ArenaTags.AbilityMeleeSlash, font);
        DrawSkillSlot(paper, 2, 160, skillY, "2: Fireball", "Fireball", ArenaTags.CooldownFireball, font);
        DrawSkillSlot(paper, 3, 304, skillY, "3: Slam(Hold)", "ChargedSlam", ArenaTags.CooldownSlam, font);
        DrawSkillSlot(paper, 4, 448, skillY, "4: BattleCry", "BattleCry", ArenaTags.CooldownBattleCry, font);
        DrawSkillSlot(paper, 5, 592, skillY, "5: TimeBomb", "TimeBomb", ArenaTags.CooldownTimeBomb, font);

        // Combat Event Feed
        float feedY = MathF.Max(194f, skillY - 164f);
        DrawPanel(paper, "gas_hud_feed_bg", 16, feedY, 520, 152, new Color(0.05f, 0.07f, 0.10f, 0.76f));
        DrawText(paper, "gas_hud_feed_h", 26, feedY + 6, 500, 18, $"Combat Log  [F: AutoDemo={(AutoDemoMode ? "ON" : "OFF")} | R: Respawn]", font, 12, new Color(0.72f, 0.78f, 0.88f, 1f));
        for (int i = 0; i < _combatFeed.Count && i < 6; i++)
        {
            FloatingText entry = _combatFeed[i];
            DrawText(paper, $"gas_hud_f{i}", 26, feedY + 28 + i * 20, 500, 18, entry.Text, font, 12, entry.Color);
        }
    }

    private void BuildArenaEnvironment(Scene scene)
    {
        // Floor
        GameObject floor = CreatePrimitive("ArenaFloor", Mesh.CreateCube(Float3.One), new Color(0.18f, 0.21f, 0.27f, 1f), scene);
        floor.Transform.Position = new Float3(0f, -0.5f, 0f);
        floor.Transform.LocalScale = new Float3(28f, 1f, 28f);

        // Arena Ring Accent
        GameObject ring = CreatePrimitive("ArenaCenterPad", Mesh.CreateCylinder(5.5f, 0.08f, 32), new Color(0.24f, 0.29f, 0.38f, 1f), scene);
        ring.Transform.Position = new Float3(0f, 0.02f, 0f);

        // Corner Pillars
        Float3[] pillarPositions =
        {
            new(-9f, 2f, -9f), new(9f, 2f, -9f), new(-9f, 2f, 9f), new(9f, 2f, 9f),
        };
        for (int i = 0; i < pillarPositions.Length; i++)
        {
            GameObject pillar = CreatePrimitive($"ArenaPillar_{i}", Mesh.CreateCube(Float3.One), new Color(0.32f, 0.36f, 0.44f, 1f), scene);
            pillar.Transform.Position = pillarPositions[i];
            pillar.Transform.LocalScale = new Float3(1.2f, 4f, 1.2f);
        }

        // Ensure a Light & Camera exist and frame the arena nicely.
        Camera? existingCamera = null;
        bool hasLight = false;
        foreach (GameObject obj in scene.AllObjects)
        {
            existingCamera ??= obj.GetComponent<Camera>();
            if (obj.GetComponent<DirectionalLight>() is not null) hasLight = true;
        }

        if (!hasLight)
        {
            var lightGo = new GameObject("Arena Directional Light");
            lightGo.AddComponent<DirectionalLight>();
            lightGo.Transform.LocalEulerAngles = new Float3(52f, -35f, 0f);
            scene.Add(lightGo);
            _spawnedObjects.Add(lightGo);
        }

        if (existingCamera is null)
        {
            var camGo = new GameObject("Arena Camera");
            camGo.Tag = "Main Camera";
            camGo.Transform.Position = new Float3(0f, 11.5f, -12.5f);
            camGo.Transform.LookAt(new Float3(0f, 0.5f, 0.5f));
            var cam = camGo.AddComponent<Camera>();
            cam.ClearColor = new Color(0.08f, 0.11f, 0.17f, 1f);
            cam.FieldOfView = 50f;
            scene.Add(camGo);
            _spawnedObjects.Add(camGo);
        }
        else if (existingCamera.GameObject is { IsDisposed: false } camGo)
        {
            camGo.Transform.Position = new Float3(0f, 11.5f, -12.5f);
            camGo.Transform.LookAt(new Float3(0f, 0.5f, 0.5f));
            existingCamera.ClearColor = new Color(0.08f, 0.11f, 0.17f, 1f);
            existingCamera.FieldOfView = 50f;
        }
    }

    private void SpawnCombatants(Scene scene)
    {
        // 1. Hero
        _heroGo = CreatePrimitive("Hero_ASC", Mesh.CreateCapsule(0.55f, 1.8f, 16, 4), new Color(0.22f, 0.62f, 0.96f, 1f), scene);
        _heroGo.Transform.Position = new Float3(0f, 0.9f, -2.5f);
        _heroAsc = _heroGo.AddComponent<AbilitySystemComponent>();
        _heroAsc.EnsurePrepared();
        _heroAsc.Attributes.Enable();
        _heroAsc.Effects.Enable();
        _heroStats = _heroAsc.AddAttributeSet<ArenaCombatAttributeSet>();
        _heroStats.OwnerAsc = _heroAsc;
        _heroAsc.Tags.AddInnateTag(ArenaTags.TeamHero);

        _heroAsc.ApplyGameplayEffectToSelf(_kit.GeMpRegen);
        _heroAsc.ApplyGameplayEffectToSelf(_kit.GeBerserkerRageAura);

        _heroAsc.GrantAbility(_kit.CreateComboSlashAbility(ArenaTags.TeamEnemy, 1.2f), inputId: 1);
        _heroAsc.GrantAbility(_kit.CreateFireballAbility(ArenaTags.TeamEnemy, SpawnFireballProjectile), inputId: 2);
        _heroAsc.GrantAbility(_kit.CreateChargedSlamAbility(ArenaTags.TeamEnemy), inputId: 3);
        _heroAsc.GrantAbility(_kit.CreateBattleCryAbility(), inputId: 4);
        _heroAsc.GrantAbility(_kit.CreateTimeBombAbility(ArenaTags.TeamEnemy), inputId: 5);
        _heroAsc.GrantAbility(_kit.CreateBerserkerPassive());

        // 2. Melee Grunt
        _gruntGo = CreatePrimitive("Enemy_Grunt", Mesh.CreateCapsule(0.55f, 1.7f, 16, 4), new Color(0.86f, 0.34f, 0.24f, 1f), scene);
        _gruntGo.Transform.Position = new Float3(-2.6f, 0.85f, 1.6f);
        _gruntAsc = _gruntGo.AddComponent<AbilitySystemComponent>();
        _gruntAsc.EnsurePrepared();
        _gruntAsc.Attributes.Enable();
        _gruntAsc.Effects.Enable();
        _gruntStats = _gruntAsc.AddAttributeSet<ArenaCombatAttributeSet>();
        _gruntStats.OwnerAsc = _gruntAsc;
        _gruntStats.MaxHP.InitValue(380f);
        _gruntStats.HP.InitValue(380f);
        _gruntStats.ATK.InitValue(22f);
        _gruntStats.DEF.InitValue(8f);
        _gruntAsc.Tags.AddInnateTag(ArenaTags.TeamEnemy);
        _gruntAsc.GrantAbility(_kit.CreateComboSlashAbility(ArenaTags.TeamHero, 0.85f));
        _gruntStats.OnDamageApplied += (dmg, crit, _) =>
            PushFeed($"Grunt took {dmg:0} dmg{(crit ? " (CRIT!)" : "")}  [HP {_gruntStats.HP.CurrentValue:0}]", crit ? new Color(1f, 0.82f, 0.2f, 1f) : Color.White);

        // 3. Elite Boss
        _bossGo = CreatePrimitive("Enemy_EliteBoss", Mesh.CreateCube(new Float3(1.4f, 2.2f, 1.4f)), new Color(0.68f, 0.24f, 0.82f, 1f), scene);
        _bossGo.Transform.Position = new Float3(2.4f, 1.1f, 2.2f);
        _bossAsc = _bossGo.AddComponent<AbilitySystemComponent>();
        _bossAsc.EnsurePrepared();
        _bossAsc.Attributes.Enable();
        _bossAsc.Effects.Enable();
        _bossStats = _bossAsc.AddAttributeSet<ArenaCombatAttributeSet>();
        _bossStats.OwnerAsc = _bossAsc;
        _bossStats.MaxHP.InitValue(720f);
        _bossStats.HP.InitValue(720f);
        _bossStats.Shield.InitValue(90f);
        _bossStats.ATK.InitValue(34f);
        _bossStats.DEF.InitValue(22f);
        _bossAsc.Tags.AddInnateTag(ArenaTags.TeamEnemy);

        var bossCast = new TimelineAbility("BossNovaCast", totalFrames: 60, frameRate: 30);
        bossCast.Tags.AssetTags = new GameplayTagSet(ArenaTags.AbilityBossCast);
        bossCast.Tags.ActivationOwnedTags = new GameplayTagSet(ArenaTags.StateActionCasting);
        bossCast.Tags.ActivationBlockedTags = new GameplayTagSet(ArenaTags.StateDebuffStun, ArenaTags.StateDead);
        bossCast.Tracks.Add(new ReleaseEffectTrack
        {
            Marks =
            {
                new ReleaseEffectMark
                {
                    Frame = 55,
                    Label = "Nova Burst",
                    TargetCatcher = new CatchSphere3D
                    {
                        Radius = 8f,
                        UsePhysicsWhenAvailable = false,
                        Filter = new TargetFilter { ExcludeSelf = true, TargetTagRequirements = new GameplayTagRequirements { RequireTags = new GameplayTagSet(ArenaTags.TeamHero) } },
                    },
                    RuntimeEffects = { _kit.GeSlashDamage, _kit.GeStun },
                },
            },
        });
        _bossAsc.GrantAbility(bossCast);
        _bossStats.OnDamageApplied += (dmg, crit, absorbed) =>
            PushFeed($"Boss took {dmg:0} dmg{(crit ? " (CRIT!)" : "")}{(absorbed ? " [SHIELDED]" : "")}  [HP {_bossStats.HP.CurrentValue:0}]", crit ? new Color(1f, 0.82f, 0.2f, 1f) : new Color(0.92f, 0.78f, 1f, 1f));
    }

    private void HandleHeroMovement(float dt)
    {
        if (_heroGo is null || _heroAsc is null || _heroStats == null)
            return;
        if (_heroAsc.HasTag(ArenaTags.StateDebuffStun) || _heroAsc.HasTag(ArenaTags.StateDead))
            return;

        float x = 0f;
        float z = 0f;
        if (Input.GetKey(KeyCode.W)) z += 1f;
        if (Input.GetKey(KeyCode.S)) z -= 1f;
        if (Input.GetKey(KeyCode.D)) x += 1f;
        if (Input.GetKey(KeyCode.A)) x -= 1f;

        if (x != 0f || z != 0f)
        {
            AutoDemoMode = false;
            Float3 dir = Float3.Normalize(new Float3(x, 0f, z));
            Float3 nextPos = _heroGo.Transform.Position + (dir * (_heroStats.MoveSpeed.CurrentValue * dt));
            nextPos.X = Math.Clamp(nextPos.X, -11f, 11f);
            nextPos.Z = Math.Clamp(nextPos.Z, -11f, 11f);
            _heroGo.Transform.Position = nextPos;
            _heroGo.Transform.LookAt(nextPos + dir);
        }
    }

    private void HandleHeroInputs()
    {
        if (_heroAsc is null) return;

        if (Input.GetKeyDown(KeyCode.Number1) || Input.GetMouseButtonDown(0))
            _heroAsc.AbilityLocalInputPressed(1);
        if (Input.GetKeyDown(KeyCode.Number2))
            _heroAsc.AbilityLocalInputPressed(2);
        if (Input.GetKeyDown(KeyCode.Number3))
        {
            _chargeKeyHeld = true;
            _heroAsc.AbilityLocalInputPressed(3);
        }
        if (_chargeKeyHeld && Input.GetKeyUp(KeyCode.Number3))
        {
            _chargeKeyHeld = false;
            _heroAsc.AbilityLocalInputReleased(3);
        }
        if (Input.GetKeyDown(KeyCode.Number4))
            _heroAsc.AbilityLocalInputPressed(4);
        if (Input.GetKeyDown(KeyCode.Number5))
            _heroAsc.AbilityLocalInputPressed(5);
    }

    private void UpdateAutoShowcase(float dt)
    {
        if (!AutoDemoMode || _heroGo is null || _heroAsc is null)
            return;

        if (_autoChargeReleaseAt >= 0f)
        {
            _autoChargeReleaseAt -= dt;
            if (_autoChargeReleaseAt <= 0f)
            {
                _autoChargeReleaseAt = -1f;
                _heroAsc.AbilityLocalInputReleased(3);
            }
        }

        // Face nearest living enemy automatically during showcase.
        GameObject? targetGo = (_gruntAsc is not null && !_gruntAsc.HasTag(ArenaTags.StateDead)) ? _gruntGo : _bossGo;
        if (targetGo is { IsDisposed: false })
        {
            Float3 toTarget = targetGo.Transform.Position - _heroGo.Transform.Position;
            toTarget.Y = 0f;
            float dist = Float3.Length(toTarget);
            if (dist > 0.1f)
            {
                _heroGo.Transform.LookAt(new Float3(targetGo.Transform.Position.X, _heroGo.Transform.Position.Y, targetGo.Transform.Position.Z));
                if (dist > 3.0f && !_heroAsc.HasTag(ArenaTags.StateDebuffStun))
                {
                    Float3 dir = toTarget / dist;
                    _heroGo.Transform.Position += dir * (_heroStats!.MoveSpeed.CurrentValue * 0.65f * dt);
                }
            }
        }

        _autoDemoTimer += dt;
        if (_autoDemoTimer < 1.15f)
            return;
        _autoDemoTimer = 0f;

        if (_gruntAsc is not null && _gruntAsc.HasTag(ArenaTags.StateDead) && _bossAsc is not null && _bossAsc.HasTag(ArenaTags.StateDead))
        {
            RespawnDeadEnemies();
            return;
        }

        // Cycle through all 5 GAS skills automatically to demonstrate every feature live.
        switch (_autoDemoStep % 8)
        {
            case 0: _heroAsc.AbilityLocalInputPressed(4); break; // Battle Cry buff + shield
            case 1: _heroAsc.AbilityLocalInputPressed(2); break; // Fireball stack 1
            case 2: _heroAsc.AbilityLocalInputPressed(1); break; // Timeline Combo Slash
            case 3: _heroAsc.AbilityLocalInputPressed(2); break; // Fireball stack 2
            case 4: _heroAsc.AbilityLocalInputPressed(5); break; // Time Bomb (Routine Expiration)
            case 5: _heroAsc.AbilityLocalInputPressed(2); break; // Fireball stack 3
            case 6:
                _heroAsc.AbilityLocalInputPressed(3); // Hold Charge Slam -> releases after 0.6s
                _autoChargeReleaseAt = 0.6f;
                break;
            case 7: _heroAsc.AbilityLocalInputPressed(2); break; // Fireball stack 4 -> OVERFLOW EXPLOSION!
        }
        _autoDemoStep++;
    }

    private void UpdateEnemies(float dt)
    {
        if (_heroGo is null || _heroAsc is null) return;

        // Grunt periodically slashes Hero to build Hero's Berserker Passive Rage!
        if (_gruntAsc is not null && !_gruntAsc.HasTag(ArenaTags.StateDead) && !_gruntAsc.HasTag(ArenaTags.StateDebuffStun))
        {
            _gruntGo!.Transform.LookAt(new Float3(_heroGo.Transform.Position.X, _gruntGo.Transform.Position.Y, _heroGo.Transform.Position.Z));
            _gruntAttackTimer += dt;
            if (_gruntAttackTimer >= 2.8f)
            {
                _gruntAttackTimer = 0f;
                _gruntAsc.TryActivateAbility("ComboSlash", new AbilityActivationContext(target: _heroAsc));
            }
        }

        // Boss periodically channels BossNovaCast (can be interrupted by Hero's Charged Slam!).
        if (_bossAsc is not null && !_bossAsc.HasTag(ArenaTags.StateDead) && !_bossAsc.HasTag(ArenaTags.StateDebuffStun))
        {
            _bossCastTimer += dt;
            if (_bossCastTimer >= 5.0f)
            {
                _bossCastTimer = 0f;
                if (_bossAsc.TryActivateAbility("BossNovaCast"))
                    PushFeed("Elite Boss is channeling NOVA! Use [3] Charged Slam to Stun & Interrupt!", new Color(1f, 0.45f, 0.85f, 1f));
            }
        }
    }

    private void UpdateVisualEffects(float dt)
    {
        UpdateScaleFlash(_heroGo, ref _heroFlashTimer, Float3.One, _heroAsc?.HasTag(ArenaTags.StateActionCharging) == true ? 1.18f : 1f, dt);
        UpdateScaleFlash(_gruntGo, ref _gruntFlashTimer, Float3.One, _gruntAsc?.HasTag(ArenaTags.StateDead) == true ? 0.35f : 1f, dt);
        UpdateScaleFlash(_bossGo, ref _bossFlashTimer, Float3.One, _bossAsc?.HasTag(ArenaTags.StateActionCasting) == true ? 1.25f : (_bossAsc?.HasTag(ArenaTags.StateDead) == true ? 0.35f : 1f), dt);

        for (int i = _projectiles.Count - 1; i >= 0; i--)
        {
            ProjectileVisual p = _projectiles[i];
            p.Elapsed += dt;
            float t = Math.Clamp(p.Elapsed / p.Duration, 0f, 1f);
            if (p.Go is { IsDisposed: false })
                p.Go.Transform.Position = p.Start + ((p.End - p.Start) * t);
            if (t >= 1f)
            {
                if (p.Go is { IsDisposed: false })
                {
                    p.Go.Scene?.Remove(p.Go);
                    p.Go.Dispose();
                }
                _projectiles.RemoveAt(i);
            }
        }

        for (int i = _combatFeed.Count - 1; i >= 0; i--)
        {
            _combatFeed[i].TimeRemaining -= dt;
            if (_combatFeed[i].TimeRemaining <= 0f)
                _combatFeed.RemoveAt(i);
        }
    }

    private void SpawnFireballProjectile(IAbilitySystemComponent source, IAbilitySystemComponent target)
    {
        Scene? scene = Scene;
        if (scene is null || scene.IsDisposed) return;
        Float3 start = source.OwnerGameObject is { IsDisposed: false } sgo ? sgo.Transform.Position + new Float3(0f, 0.5f, 0f) : default;
        Float3 end = target.OwnerGameObject is { IsDisposed: false } tgo ? tgo.Transform.Position + new Float3(0f, 0.5f, 0f) : start + new Float3(0f, 0f, 4f);
        GameObject orb = CreatePrimitive("FireballOrb", Mesh.CreateSphere(0.35f, 12, 12), new Color(1f, 0.45f, 0.1f, 1f), scene);
        orb.Transform.Position = start;
        _projectiles.Add(new ProjectileVisual { Go = orb, Start = start, End = end, Duration = 0.28f });
    }

    private void RespawnDeadEnemies()
    {
        ResetEnemy(_gruntAsc, _gruntStats, 380f, 0f);
        ResetEnemy(_bossAsc, _bossStats, 720f, 90f);
        if (_heroStats != null)
        {
            _heroStats.HP.InitValue(_heroStats.MaxHP.CurrentValue);
            _heroStats.MP.InitValue(_heroStats.MaxMP.CurrentValue);
            _heroAsc?.Tags.RemoveLooseTag(ArenaTags.StateDead, 10);
        }
        PushFeed("Arena Reset: All combatants restored!", new Color(0.45f, 0.95f, 0.65f, 1f));
    }

    private static void ResetEnemy(AbilitySystemComponent? asc, ArenaCombatAttributeSet? stats, float hp, float shield)
    {
        if (asc is null || stats == null) return;
        asc.Effects.ClearAllEffects(triggerExpirationEffects: false);
        asc.Tags.ClearDynamicAndLooseTags();
        stats.HP.InitValue(hp);
        stats.Shield.InitValue(shield);
    }

    private GameObject CreatePrimitive(string name, Mesh mesh, Color color, Scene scene)
    {
        var go = new GameObject(name);
        var mr = go.AddComponent<MeshRenderer>();
        mr.Mesh = mesh;
        var mat = new Material(Shader.LoadDefault(DefaultShader.Standard));
        mat.SetColor("_MainColor", color);
        mat.SetTexture("_MainTex", Texture2D.LoadDefault(DefaultTexture.White));
        mat.SetTexture("_NormalTex", Texture2D.LoadDefault(DefaultTexture.Normal));
        mat.SetTexture("_SurfaceTex", Texture2D.LoadDefault(DefaultTexture.Surface));
        mat.SetFloat("_Metallic", 0.08f);
        mat.SetFloat("_Roughness", 0.52f);
        mr.Material = mat;
        scene.Add(go);
        _spawnedObjects.Add(go);
        return go;
    }

    private static void UpdateScaleFlash(GameObject? go, ref float timer, Float3 baseScale, float stateMult, float dt)
    {
        if (go is null || go.IsDisposed) return;
        float flashScale = 1f;
        if (timer > 0f)
        {
            timer = MathF.Max(0f, timer - dt);
            flashScale = 1f + (timer * 1.4f);
        }
        go.Transform.LocalScale = baseScale * (stateMult * flashScale);
    }

    private void PushFeed(string message, Color color)
    {
        _combatFeed.Insert(0, new FloatingText { Text = message, Color = color, TimeRemaining = 7f });
        if (_combatFeed.Count > 8)
            _combatFeed.RemoveAt(_combatFeed.Count - 1);
    }

    private string FormatActiveTags(AbilitySystemComponent asc)
    {
        asc.Tags.FillDebugInfo(_hudTagScratch);
        if (_hudTagScratch.Count == 0) return "(none)";
        string result = "";
        int limit = Math.Min(_hudTagScratch.Count, 5);
        for (int i = 0; i < limit; i++)
        {
            if (i > 0) result += ", ";
            result += _hudTagScratch[i].Tag.ShortName;
        }
        return result;
    }

    private void DrawEnemyCard(Paper paper, string key, float x, float y, string title, AbilitySystemComponent? asc, ArenaCombatAttributeSet? stats, XEngine.Scribe.FontFile font)
    {
        if (asc is null || stats == null) return;
        DrawPanel(paper, $"gas_ec_{key}_bg", x, y, 370, 94, new Color(0.08f, 0.06f, 0.11f, 0.82f));
        string stateBadge = asc.HasTag(ArenaTags.StateDead) ? " [DEAD]"
            : asc.HasTag(ArenaTags.StateDebuffStun) ? " [STUNNED]"
            : asc.HasTag(ArenaTags.StateActionCasting) ? " [CASTING!]" : "";
        DrawText(paper, $"gas_ec_{key}_t", x + 12, y + 8, 346, 20, title + stateBadge, font, 14, new Color(1f, 0.65f, 0.65f, 1f));
        DrawBar(paper, $"gas_ec_{key}_hp", x + 12, y + 34, 346, 18, stats.HP.CurrentValue, stats.MaxHP.CurrentValue,
            $"HP {stats.HP.CurrentValue:0}/{stats.MaxHP.CurrentValue:0}   Shield {stats.Shield.CurrentValue:0}",
            new Color(0.86f, 0.25f, 0.28f, 0.95f), font);

        string effectSummary = "";
        var effects = asc.Effects.ActiveEffects;
        for (int i = 0; i < effects.Count && i < 3; i++)
        {
            if (i > 0) effectSummary += " | ";
            GameplayEffectSpec s = effects[i];
            effectSummary += s.Effect.Stacking.StackingType != StackingType.None
                ? $"{s.Effect.Name} x{s.StackCount} ({s.TimeRemaining:0.0}s)"
                : $"{s.Effect.Name} ({s.TimeRemaining:0.0}s)";
        }
        if (effectSummary.Length == 0) effectSummary = "No active effects";
        DrawText(paper, $"gas_ec_{key}_ef", x + 12, y + 60, 346, 22, effectSummary, font, 11, new Color(0.95f, 0.82f, 0.55f, 1f));
    }

    private void DrawSkillSlot(Paper paper, int slot, float x, float y, string label, string abilityName, GameplayTag cdTag, XEngine.Scribe.FontFile font)
    {
        if (_heroAsc is null) return;
        AbilitySpec? spec = _heroAsc.Abilities.FindByName(abilityName);
        CooldownTimer cd = spec?.CheckCooldown() ?? default;
        bool active = spec?.IsActive ?? false;
        bool ready = spec != null && spec.CanActivate() == AbilityActivateResult.Success;

        Color bg = active ? new Color(0.22f, 0.58f, 0.34f, 0.92f)
            : cd.IsOnCooldown ? new Color(0.16f, 0.16f, 0.20f, 0.88f)
            : ready ? new Color(0.14f, 0.26f, 0.44f, 0.90f)
            : new Color(0.28f, 0.14f, 0.16f, 0.85f);

        DrawPanel(paper, $"gas_sk_{slot}_bg", x, y, 136, 78, bg);
        DrawText(paper, $"gas_sk_{slot}_l", x + 8, y + 10, 120, 22, label, font, 14, Color.White);
        string status = active ? "ACTIVE"
            : cd.IsOnCooldown ? $"CD {cd.TimeRemaining:0.0}s"
            : ready ? "READY"
            : (spec?.CanActivate().ToString() ?? "N/A");
        DrawText(paper, $"gas_sk_{slot}_s", x + 8, y + 40, 120, 22, status, font, 12,
            ready ? new Color(0.55f, 1f, 0.72f, 1f) : new Color(1f, 0.75f, 0.42f, 1f));
    }

    private static void DrawPanel(Paper paper, string id, float x, float y, float w, float h, Color color)
    {
        paper.Box(id).PositionType(PositionType.SelfDirected).Position(x, y).Size(w, h)
            .IsNotInteractable().BackgroundColor(color);
    }

    private static void DrawText(Paper paper, string id, float x, float y, float w, float h, string text, XEngine.Scribe.FontFile font, int size, Color color)
    {
        paper.Box(id).PositionType(PositionType.SelfDirected).Position(x, y).Size(w, h)
            .IsNotInteractable().Text(text, font).FontSize(size).TextColor(color);
    }

    private static void DrawBar(Paper paper, string id, float x, float y, float w, float h, float cur, float max, string label, Color fillColor, XEngine.Scribe.FontFile font)
    {
        float ratio = max > 0f ? Math.Clamp(cur / max, 0f, 1f) : 0f;
        paper.Box(id + "_bg").PositionType(PositionType.SelfDirected).Position(x, y).Size(w, h)
            .IsNotInteractable().BackgroundColor(new Color(0.12f, 0.14f, 0.18f, 0.95f));
        if (ratio > 0.005f)
        {
            paper.Box(id + "_fill").PositionType(PositionType.SelfDirected).Position(x, y).Size(w * ratio, h)
                .IsNotInteractable().BackgroundColor(fillColor);
        }
        paper.Box(id + "_txt").PositionType(PositionType.SelfDirected).Position(x + 6, y).Size(w - 12, h)
            .IsNotInteractable().Text(label, font).FontSize(12).TextColor(Color.White);
    }
}
