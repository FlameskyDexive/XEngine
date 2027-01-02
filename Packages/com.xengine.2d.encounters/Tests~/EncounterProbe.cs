// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Echo;
using XEngine.GAS;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.RHI;
using XEngine.Runtime.Resources;
using XEngine.NodePlay;
using XEngine.NodePlay.BT;
using XEngine.NodePlay.Tasks;
using XEngine.Vector;

using Stopwatch = System.Diagnostics.Stopwatch;

internal static class EncounterProbe
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
        Console.WriteLine("PASS " + message);
    }

    public static void Run()
    {
        Perception();
        Wave();
        Lifecycle();
        Preservation();
        Tactics();
        Routes();
        Templates();
        Prefabs();
        for (int n = 10; n <= 100; n += n == 10 ? 40 : 50) Crowd(n);
        Battle(false);
        Battle(true);
    }

    private static CombatLife2D Actor(Scene scene, float x, int team, bool ai)
    {
        var go = new GameObject("Fighter");
        go.Transform.Position = new(x, 0, 0);
        var asc = go.AddComponent<AbilitySystemComponent>();
        asc.UpdateMode = GasUpdateMode.Manual;
        go.AddComponent<HitGroup2D>().Team = team;
        go.AddComponent<CircleCollider2D>().IsTrigger = true;
        go.AddComponent<Hurtbox2D>();
        var life = go.AddComponent<CombatLife2D>();
        go.AddComponent<Combatant2D>();
        go.AddComponent<CombatMotor2D>();
        if (ai)
        {
            go.AddComponent<Perception2D>().ViewAngle = 360;
            var brain = go.AddComponent<CombatBrain2D>();
            brain.Manual = true;
            brain.Range = 3;
            asc.GrantAbility(new TimelineAbility("Strike", 12, 60));
        }
        scene.Add(go);
        return life;
    }

    private static void Perception()
    {
        using var scene = new Scene();
        var owner = Actor(scene, 0, 1, true);
        var brain = owner.GetComponent<CombatBrain2D>()!;
        var ally = Actor(scene, .6f, 1, false).GetComponent<HitGroup2D>()!;
        var victim = Actor(scene, 2, 2, false);
        var near = victim.GetComponent<HitGroup2D>()!;
        var far = Actor(scene, 4, 2, false).GetComponent<HitGroup2D>()!;
        var wall = new GameObject("Wall");
        wall.Transform.Position = new(1, 0, 0);
        wall.LayerIndex = 5;
        wall.AddComponent<BoxCollider2D>().Size = new(.1f, 3);
        scene.Add(wall);
        scene.Enable();
        var s = brain.Senses;
        s.ViewAngle = 90;
        s.Facing = -Float2.UnitX;
        Check(!s.Scan() && s.Target is null, "view cone excludes the rear");
        s.Facing = Float2.UnitX;
        Check(s.Scan() && ReferenceEquals(s.Target, near), "nearest hostile over closer ally");
        s.Hear(ally, default, 10);
        Check(ReferenceEquals(s.Target, near) && s.Threat(ally) == 0, "ignore allied sound");
        owner.GetComponent<HitGroup2D>()!.Receive(new(far, owner.GetComponent<HitGroup2D>()!, default, default, Guard2D.Open, 1, 1), 0, 0);
        Check(s.Scan() && ReferenceEquals(s.Target, far) && s.Threat(far) > 2, "incoming damage updates threat priority");
        s.Occluders.SetLayer(5);
        Check(!s.Scan() && ReferenceEquals(s.Target, far) && s.Rays >= 2, "wall breaks visibility but preserves memory");
        far.Transform.Position = new(6, 0, 0);
        brain.Step(.2f);
        Check(s.LastKnown.X == 4 && brain.Decision == Decision2D.Investigate && !brain.Use("Strike"), "pursue last seen point without attacking through walls");
        s.Advance(3);
        Check(s.Target is null, "target expires outside sight");
        s.Hear(near, new(8, 0));
        Check(s.Target is null, "sound respects radius");
        s.Hear(near, new(1, 0));
        Check(ReferenceEquals(s.Target, near) && !s.Visible && s.LastKnown.X == 1, "investigate a noise");
        victim.Defeat();
        s.Advance(.01f);
        Check(s.Target is null && !brain.CanUse("Strike"), "dead targets leave memory and cannot be attacked");
        victim.Revive();
        s.Occluders = LayerMask.Nothing;
        brain.Tactic = Tactic2D.Graph;
        using var tree = new NPBehaviourTreeAsset();
        var blackboard = new NPBlackboardSource();
        var find = new FindTarget2D();
        Check(find.Bind(brain, blackboard, tree) == null && find.Check() && ReferenceEquals(s.Target, near), "NodePlay find target task");
        Check(!brain.CanUse("missing") && brain.Decision == Decision2D.InvalidSkill, "missing GAS ability is recoverable");
        var cast = new UseAbility2D();
        cast.Bind(brain, blackboard, tree);
        cast.Tick();
        Check(cast.Result == true && brain.Busy, "NodePlay casts using the combat motor");
        var wait = new WaitForActionEnd2D();
        wait.Bind(brain, blackboard, tree);
        wait.Tick();
        Check(wait.IsRunning, "NodePlay waits for timeline completion");
        owner.GetComponent<AbilitySystemComponent>()!.TickSimulation(.3f);
        wait.Tick();
        Check(wait.Result == true && !brain.CanUse("Strike"), "recovery outlasts skill completion");
        owner.GameObject.Enabled = false;
        Check(s.Target is null && !s.Visible, "pooling clears perception");
    }

    private static void Preservation()
    {
        using var scene = new Scene();
        var hero = Actor(scene, 1, 1, false);
        var a = Actor(scene, 0, 2, true);
        var b = Actor(scene, 0, 2, true);
        var asc = a.GetComponent<AbilitySystemComponent>()!;
        var probe = a.GetComponent<CombatBrain2D>()!;
        var other = b.GetComponent<CombatBrain2D>()!;
        var node = new GameObject("Director");
        var arena = node.AddComponent<Encounter2D>();
        arena.Player = hero;
        arena.ScanBudget = 1;
        arena.Waves = [new() { Delay = 0, Spawns = [new() { Actor = a }, new() { Actor = b }] }];
        scene.Add(node);
        scene.Enable();
        arena.Start();
        arena.FixedUpdate();
        using var potion = new GameplayEffectAsset { DurationPolicy = EffectsDurationPolicy.Infinite };
        var handle = asc.ApplyGameplayEffectToSelf(potion);
        a.ClearEffectsOnRevive = false;
        arena.Restart();
        arena.FixedUpdate();
        Check(asc.Effects.FindByHandle(handle) != null, "pooled effect preserved by policy");
        probe.Tactic = other.Tactic = Tactic2D.Graph;
        probe.RetargetSeconds = other.RetargetSeconds = 0;
        for (int n = 0; n < 20; n++) { probe.Step(.3f); other.Step(.3f); arena.FixedUpdate(); }
        Check(probe.Senses.Scans == 10 && other.Senses.Scans == 10 && arena.DeferredScans >= 10, "fair budget one scan per tick");
        var tag = new GameplayTag("Combat.Hidden");
        probe.Senses.Hidden = tag;
        hero.GetComponent<AbilitySystemComponent>()!.Tags.AddLooseTag(tag);
        Check(!probe.CanUse("Strike") && !probe.Senses.Scan(), "hidden target rejected");
        a.ClearEffectsOnRevive = true;
        arena.Restart();
        arena.FixedUpdate();
        Check(asc.ActiveEffectCount == 0, "clear effect policy on restart");
        arena.Defeated += _ => arena.Abort();
        a.Defeat();
        arena.FixedUpdate();
        Check(arena.State == EncounterState2D.Aborted && arena.Alive == 0, "abort from defeat callback");
    }

    private static void Lifecycle()
    {
        using var scene = new Scene();
        var player = Actor(scene, 5, 1, false);
        var enemy = Actor(scene, 0, 2, true);
        var asc = enemy.GetComponent<AbilitySystemComponent>()!;
        asc.GrantAbility(new TimelineAbility("Aura", 600, 60) { ActivationPolicy = AbilityActivationPolicy.OnSpawn });
        var brain = enemy.GetComponent<CombatBrain2D>()!;
        var gate = new GameObject("Gate");
        var node = new GameObject("Arena");
        var arena = node.AddComponent<Encounter2D>();
        arena.Player = player;
        arena.TriggerRadius = 1;
        arena.Gates = [gate];
        arena.Waves = [new() { Delay = 0, Spawns = [new() { Actor = enemy }] }];
        scene.Add(gate);
        scene.Add(node);
        scene.Enable();
        arena.Start();
        player.Transform.Position = new(.8f, 0, 0);
        arena.FixedUpdate();
        Check(asc.Abilities.FindByName("Aura")!.IsActive, "passive restored on first spawn");
        enemy.GameObject.Enabled = false;
        arena.FixedUpdate();
        Check(!enemy.Dead && arena.State == EncounterState2D.Invalid && !gate.Enabled, "disable cannot count as kill");
        arena.Restart();
        arena.FixedUpdate();
        Check(arena.State == EncounterState2D.Fighting && gate.Enabled && player.Transform.Position.X == 0, "retry inside gate");
        player.Transform.Position = new(1, 0, 0);
        brain.Tactic = Tactic2D.Boss;
        int phases = 0;
        brain.Enraged += _ => phases++;
        asc.GetAttributeSet<EncounterStats2D>()!.HP.SetBaseValue(35);
        brain.Step(.3f);
        Check(brain.LastSkill == "Strike" && phases == 1, "missing special falls back");
        arena.Restart();
        arena.FixedUpdate();
        asc.GetAttributeSet<EncounterStats2D>()!.HP.SetBaseValue(0);
        brain.Step(.3f);
        enemy.FixedUpdate();
        Check(phases == 1 && enemy.Dead, "lethal hit skips enrage");
        player.Defeat();
        arena.FixedUpdate();
        Check(arena.State == EncounterState2D.Lost, "simultaneous defeat prioritises player loss");
        arena.Abort();
        Check(gate.Enabled && arena.State == EncounterState2D.Aborted, "abort restores authored gate");
        arena.RetryFromCheckpoint(new(5, 0, 0));
        arena.FixedUpdate();
        Check(!player.Dead && !gate.Enabled && arena.State == EncounterState2D.Waiting, "checkpoint outside waits for entry");
        player.Transform.Position = new(.8f, 0, 0);
        arena.FixedUpdate();
        brain.Tactic = Tactic2D.Graph;
        brain.Step(.2f);
        var zone = player.GetComponent<Hurtbox2D>()!;
        zone.Enabled = false;
        Check(!brain.CanUse("Strike"), "disabled hurtbox cannot be targeted");
        brain.Step(.2f);
        Check(!brain.Senses.Visible, "tracking obeys selection filter");
        zone.Enabled = true;
        var find = new FindTarget2D();
        using var tree = new NPBehaviourTreeAsset();
        find.Bind(brain, new NPBlackboardSource(), tree);
        int scans = brain.Senses.Scans;
        for (int n = 0; n < 60; n++) { brain.Step(1f / 60); find.Check(); }
        Check(brain.Senses.Scans - scans < 8 && brain.Senses.Visible, "graph shares scheduled vision");
        int defeats = 0;
        arena.Defeated += _ => defeats++;
        for (int n = 0; n < 100; n++)
        {
            arena.Restart();
            arena.FixedUpdate();
            enemy.Defeat();
            enemy.Defeat();
            arena.FixedUpdate();
        }
        Check(defeats == 100 && arena.State == EncounterState2D.Won, "100 retries with one reward signal per death");
    }

    private static void Wave()
    {
        using var scene = new Scene();
        var player = Actor(scene, 2, 1, false);
        var a = Actor(scene, 0, 2, true);
        var b = Actor(scene, .5f, 2, true);
        var gate = new GameObject("Gate");
        scene.Add(gate);
        var root = new GameObject("Director");
        var arena = root.AddComponent<Encounter2D>();
        arena.Player = player;
        arena.TriggerRadius = 1;
        arena.Gates = [gate];
        arena.AttackSlots = 1;
        arena.Waves = [new() { Delay=0,Spawns=[new() { Actor=a },new() { Actor=b,Delay=.08f }] },
            new() { Delay=0,Spawns=[new() { Actor=a }] }];
        scene.Add(root);
        scene.Enable();
        arena.Start();
        arena.FixedUpdate();
        Check(arena.State == EncounterState2D.Waiting && !gate.Enabled && !a.EnabledInHierarchy, "park outside encounter radius");
        player.Transform.Position = new(.9f, 0, 0);
        arena.FixedUpdate();
        Check(arena.Alive == 1 && gate.Enabled && !b.EnabledInHierarchy, "enter and close gate before delayed spawn");
        for (int i = 0; i < 10; i++) arena.FixedUpdate();
        Check(arena.Alive == 2, "delayed enemy joins the battle");
        var first = a.GetComponent<CombatBrain2D>()!;
        var second = b.GetComponent<CombatBrain2D>()!;
        arena.Noise(player.GetComponent<HitGroup2D>()!);
        Check(first.Senses.Target is { IsDisposed: false } && second.Senses.Target is { IsDisposed: false }, "encounter-scoped alert");
        first.Step(.25f);
        second.Step(.25f);
        Check(first.Busy && !second.Busy && second.Decision == Decision2D.WaitSlot && arena.Admissions == 1, "one attack slot per victim");
        a.Transform.Position = new(5, 1, 0);
        a.Defeat();
        second.Step(.25f);
        Check(!first.Busy && second.Busy && arena.Admissions == 2, "death releases slot");
        b.Defeat();
        arena.FixedUpdate();
        arena.FixedUpdate();
        Check(arena.Wave == 1 && arena.Alive == 1 && !a.Dead && first.EnabledInHierarchy && a.Current == a.Maximum && a.Transform.Position == Float3.Zero, "second wave revives pooled enemy");
        a.Defeat();
        arena.FixedUpdate();
        Check(arena.State == EncounterState2D.Won && !gate.Enabled && arena.Alive == 0, "victory opens gate");
        arena.MaxAlive = 1;
        player.GetComponent<CombatMotor2D>()!.Dodge();
        arena.Restart();
        Check(player.GetComponent<CombatMotor2D>()!.Ready && !player.GetComponent<HitGroup2D>()!.Invulnerable, "live restart drops dodge protection");
        for (int i = 0; i < 10; i++) arena.FixedUpdate();
        Check(arena.Alive == 1 && !b.EnabledInHierarchy && player.Transform.Position.X == 0, "restart restores pose and enforces population cap");
        player.Defeat();
        arena.FixedUpdate();
        Check(arena.State == EncounterState2D.Lost && !gate.Enabled && !a.EnabledInHierarchy, "player death ends encounter");
        arena.Restart();
        Check(!player.Dead && player.GetComponent<CombatMotor2D>()!.Ready && arena.State == EncounterState2D.Fighting, "retry restores player control");
        arena.Waves[0].Spawns[1].Delay = float.NaN;
        Check(arena.ConfigurationError() is not null, "invalid delay is diagnosed before play");
        arena.Waves[0].Spawns[1].Delay = 0;
        arena.Gates = [player.GameObject];
        arena.Restart();
        Check(arena.State == EncounterState2D.Invalid && player.EnabledInHierarchy, "gate cannot disable player");
        arena.Gates = [gate];
        arena.Waves[0].Spawns[1].Actor = a;
        arena.Restart();
        Check(arena.State == EncounterState2D.Invalid && !gate.Enabled, "same actor twice in one wave fails safely");
        arena.Waves[0].Spawns[1].Actor = b;
        arena.Gates = [b.GameObject];
        arena.Restart();
        Check(arena.State == EncounterState2D.Invalid && !b.EnabledInHierarchy, "a gate cannot bypass the spawn schedule");
        var waves = arena.Waves;
        arena.Gates = null!;
        arena.Waves = null!;
        arena.Restart();
        Check(arena.State == EncounterState2D.Invalid, "missing wave data is recoverable");
        arena.Waves = waves;
        arena.Restart();
        Check(arena.State == EncounterState2D.Fighting, "resume after repairing setup");
    }

    private static void Tactics()
    {
        using var scene = new Scene();
        var guard = Actor(scene, 0, 1, true);
        var enemy = Actor(scene, 1, 2, false);
        var brain = guard.GetComponent<CombatBrain2D>()!;
        var asc = guard.GetComponent<AbilitySystemComponent>()!;
        asc.GrantAbility(new TimelineAbility("Nova", 10, 60));
        var warning = new GameObject("Signal");
        brain.Warning = warning;
        scene.Add(warning);
        scene.Enable();
        brain.Tactic = Tactic2D.Defender;
        brain.Step(.1f);
        Check(warning.Enabled && brain.Busy && brain.LastSkill == "Strike", "defender telegraphs an attack");
        asc.TickSimulation(.25f);
        brain.Step(.3f);
        Check(!warning.Enabled && brain.Decision == Decision2D.Block && guard.GetComponent<HitGroup2D>()!.Guard == Guard2D.Block,
            "defender blocks during recovery");
        brain.Tactic = Tactic2D.Archer;
        brain.Step(.15f);
        Check(brain.Decision == Decision2D.Retreat && guard.GetComponent<HitGroup2D>()!.Guard == Guard2D.Open, "archer retreats and releases guard");
        brain.Tactic = Tactic2D.Mage;
        brain.Step(.5f);
        Check(brain.Busy && brain.LastSkill == "Nova", "mage alternates granted spells");
        asc.TickSimulation(.25f);
        enemy.Transform.Position = new(5, 0, 0);
        brain.Tactic = Tactic2D.Boss;
        brain.SpecialRange = 8;
        asc.GetAttributeSet<EncounterStats2D>()!.HP.SetBaseValue(35);
        int phases = 0;
        brain.Enraged += _ => phases++;
        brain.Step(1);
        brain.Step(.05f);
        Check(phases == 1 && brain.PhaseTwo && brain.LastSkill == "Nova" && brain.Busy, "boss phase unlocks ranged special once");
        asc.TickSimulation(.25f);
        brain.Leash = 1;
        brain.Transform.Position = new(3, 0, 0);
        brain.Step(.3f);
        Check(brain.Decision == Decision2D.Return && brain.Senses.Target is null && brain.Motor.LockTarget is null, "leash drops focus and returns home");
        enemy.Defeat();
        brain.Transform.Position = Float3.Zero;
        brain.PatrolPoints = [warning];
        warning.Transform.Position = new(2, 0, 0);
        brain.Step(.4f);
        Check(brain.Decision == Decision2D.Patrol, "resume patrol after losing target");
        int scans = brain.Senses.Scans;
        GasWorld.Current.Pause();
        try { brain.Step(2); }
        finally { GasWorld.Current.Resume(); }
        Check(scans == brain.Senses.Scans && !brain.Busy, "global pause suspends AI");
    }

    private static void Prefabs()
    {
        using var scene = new Scene();
        var player = Actor(scene, 0, 1, false);
        var source = Actor(scene, 3, 2, false);
        var node = new GameObject("Director");
        var arena = node.AddComponent<Encounter2D>();
        arena.Player = player;
        arena.Waves = [new() { Delay = 0, Spawns = [new() { Actor = source }] }];
        scene.Add(node);
        using (var copy = Serializer.Deserialize<Scene>(Serializer.Serialize(scene))!)
        {
            var link = copy.FindObjectByIdentifier<Encounter2D>(arena.Identifier);
            Check(link is not null && link.Player?.Identifier == player.Identifier && link.Waves[0].Spawns[0].Actor?.Identifier == source.Identifier &&
                link.ConfigurationError() == null, "serialized encounter restores actor references");
        }
        using var prefab = new PrefabAsset { GameObjectData = Serializer.Serialize(source.GameObject) };
        var spawn = new EncounterSpawn2D { Prefab = prefab, Prewarm = 2 };
        arena.Waves = [new() { Delay = 0, Spawns = [spawn] }];
        scene.Enable();
        arena.Start();
        arena.FixedUpdate();
        Check(arena.Loading, "queued prefab batch");
        arena.Abort();
        Check(!arena.Loading && arena.Alive == 0, "cancel pending spawns");
        arena.Restart();
        arena.FixedUpdate();
        arena.PendingSpawn!.WaitForCompletion();
        arena.FixedUpdate();
        Check(spawn.Instance is { EnabledInHierarchy: true, Bound: true } && arena.Alive == 1, "activate staged prefab " + arena.LastError);
        var first = spawn.Instance!;
        first.Defeat();
        arena.FixedUpdate();
        arena.Restart();
        arena.FixedUpdate();
        Check(ReferenceEquals(first, spawn.Instance) && !first.Dead && arena.PoolHits == 1, "prefab pool reuse");
        Check(arena.Despawn(first, true) && !first.Dead && arena.Alive == 0, "scripted withdrawal skips defeat");
    }

    private static void Templates()
    {
        foreach (var role in Enum.GetValues<Tactic2D>())
        {
            if (role == Tactic2D.Graph) continue;
            using var scene = new Scene();
            var actor = Actor(scene, 0, 1, true);
            var b = actor.GetComponent<CombatBrain2D>()!;
            b.Tactic = Tactic2D.Graph;
            var runner = actor.GameObject.AddComponent<NPRunner>();
            using var template = CombatTree2D.Create(role);
            runner.SetOverrideGraph(template);
            Actor(scene, 1, 2, false);
            scene.Enable();
            b.Step(.2f);
            runner.StartBehaviour();
            runner.UpdateBehaviour(.2f);
            Check(b.Busy && b.LastSkill == "Strike", "NodePlay runner " + role);
        }
        using var arena = new Scene();
        var boss = Actor(arena, 0, 1, true);
        var brain = boss.GetComponent<CombatBrain2D>()!;
        using var profile = new EnemyProfile2D
        {
            Tactic = Tactic2D.Boss,
            Phases = [
            new() { HealthFraction=.8f, Armor=true, Speed=7 }, new() { HealthFraction=.25f, Invulnerable=1 }]
        };
        brain.Profile = profile;
        arena.Enable();
        int entered = 0, exited = 0;
        brain.EnterPhase += p => entered++;
        brain.ExitPhase += p => exited++;
        boss.GetComponent<AbilitySystemComponent>()!.GetAttributeSet<EncounterStats2D>()!.HP.SetBaseValue(50);
        brain.Step(.1f);
        Check(entered == 1 && brain.Motor.Speed == 7 && boss.GetComponent<HitGroup2D>()!.SuperArmor, "profile first phase");
        boss.GetComponent<AbilitySystemComponent>()!.GetAttributeSet<EncounterStats2D>()!.HP.SetBaseValue(20);
        brain.Step(.1f);
        Check(entered == 2 && exited == 1 && boss.GetComponent<HitGroup2D>()!.Invulnerable, "second phase protection");
    }

    private static void Routes()
    {
        using var scene = new Scene();
        var owner = Actor(scene, 0, 2, true);
        var brain = owner.GetComponent<CombatBrain2D>()!;
        var go = owner.GameObject;
        var shape = go.GetComponent<CircleCollider2D>()!;
        shape.IsTrigger = false;
        shape.Radius = .25f;
        var body = go.AddComponent<CharacterController2D>();
        var floor = new GameObject("Platform");
        floor.Transform.Position = new(0, -.5f, 0);
        floor.AddComponent<BoxCollider2D>().Size = new(8, .5f);
        floor.LayerIndex = 6;
        scene.Add(floor);
        var platforms = floor.AddComponent<PlatformGraph2D>();
        platforms.Ground.SetLayer(6);
        for (int n = 1; n <= 2; n++)
        {
            var shelf = new GameObject("Shelf") { LayerIndex = 6 };
            shelf.Transform.Position = new(2 + 4 * n, n - .5f, 0);
            shelf.AddComponent<BoxCollider2D>().Size = new(3, .5f);
            scene.Add(shelf);
        }
        var launch = new GameObject("Launch");
        var land = new GameObject("Land");
        land.Transform.Position = new(2, 1, 0);
        scene.Add(launch);
        scene.Add(land);
        brain.Links = [new() { From = launch, To = land }];
        var grid = launch.AddComponent<NavigationGrid2D>();
        grid.Origin = new(-2, -2);
        grid.Size = new(6, 6);
        var agent = go.AddComponent<NavMeshAgent2D>();
        agent.Grid = grid;
        scene.Enable();
        for (int n = 0; n < 4; n++) brain.Motor.FixedUpdate();
        Check(body.IsGrounded, "platform controller finds floor");
        platforms.Bake();
        Check(platforms.Count == 3 && platforms.Route(default, new(10, 2), brain.Motor, out _, out var landing, out _, out _) &&
            landing.X < 8, "platform graph plans multiple jumps");
        brain.Go(new(2, 1), Decision2D.Chase);
        for (int n = 0; n < 6; n++) brain.Motor.FixedUpdate();
        Check(go.Transform.Position.Y > .4f && go.Transform.Position.X > .1f && brain.Routes == 0, "platform link uses grounded jump");
        body.MotionMode = CharacterMotionMode2D.TopDown;
        brain.Go(new(15, 15), Decision2D.Chase);
        Check(brain.Decision == Decision2D.Blocked && !agent.HasPath, "invalid grid destination stops safely");
        brain.Step(.35f);
        brain.Go(new(2.5f, 2.5f), Decision2D.Chase);
        Check(agent.HasPath && brain.Motor.Navigating, "recover navigation after invalid route");
        brain.Stop();
        Check(agent.IsStopped && !brain.Motor.Navigating, "stop returns motion to motor");
    }

    private static void Crowd(int count)
    {
        using var scene = new Scene();
        var brains = new CombatBrain2D[count];
        Actor(scene, 0, 1, false);
        for (int i = 0; i < count; i++)
        {
            var b = brains[i] = Actor(scene, 4 + i * .02f, 2, true).GetComponent<CombatBrain2D>()!;
            b.ThinkSeconds = .15f;
            b.InitialDelay = (i % 9) / 60f;
        }
        scene.Enable();
        void Step()
        {
            for (int i = 0; i < count; i++) brains[i].Step(1f / 60);
        }
        for (int i = 0; i < 90; i++) Step();
        long[] ticks = new long[180];
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < ticks.Length; i++)
        {
            long t = Stopwatch.GetTimestamp();
            Step();
            ticks[i] = Stopwatch.GetTimestamp() - t;
        }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Array.Sort(ticks);
        Console.WriteLine($"AI count={count} steps=180 P95={ticks[170] * 1000d / Stopwatch.Frequency:F3} ms bytes={bytes} scans={brains[0].Senses.Scans} tracked={brains[0].Senses.Tracked}");
        Check(bytes == 0 && brains[^1].Decision == Decision2D.Chase && brains[0].Senses.Scans >= 5 && brains[0].Senses.Tracked > 12 && brains[0].Senses.Scans + brains[0].Senses.Tracked > 20, "steady pursuit allocation budget " + count);
    }

    private static void Tick(Scene scene)
    {
        InputInjector.NewFrame();
        scene.Update();
        scene.FixedUpdate();
    }

    private static void Battle(bool top)
    {
        InputInjector.Reset();
        using var scene = new Scene();
        var eye = new GameObject("Eye");
        eye.AddComponent<Camera>();
        var game = eye.AddComponent<TwinArenas2D>();
        game.TopDown = top;
        game.AutoPlay = true;
        scene.Add(eye);
        scene.Enable();
        for (int i = 0; i < 1200; i++)
        {
            Tick(scene);
            if (game.Arena.State != EncounterState2D.Fighting) break;
        }
        var arena = game.Arena;
        Console.WriteLine($"AI topDown={top} state={arena.State} contacts={game.Contacts} HP={arena.Player!.Current} wave={arena.Wave} phase={game.Transitions} admissions={arena.Admissions}");
        Check(game.Contacts >= 11 && arena.Player.Current < arena.Player.Maximum && arena.Wave == 1 && arena.Admissions > 0 && game.Transitions == 1 &&
            arena.State == EncounterState2D.Won, "two-wave auto battle including boss topDown=" + top);
        InputInjector.Tap(KeyCode.R);
        for (int i = 0; i < 20; i++) Tick(scene);
        Check(arena.State == EncounterState2D.Fighting && arena.Wave == 0 && arena.Alive > 0, "sample restart topDown=" + top);
    }

    public static void Render(bool top)
    {
        InputInjector.Reset();
        using var texture = new RenderTexture(480, 320, true, [TextureImageFormat.Color4bSrgb]);
        using var pipeline = new StandardRenderPipeline { RendererKind = RendererKind.Renderer2D };
        using var scene = new Scene();
        var eye = new GameObject("Eye");
        var camera = eye.AddComponent<Camera>();
        camera.Pipeline = pipeline;
        camera.Target = texture;
        var game = eye.AddComponent<TwinArenas2D>();
        game.TopDown = top;
        scene.Add(eye);
        scene.Enable();
        for (int i = 0; i < 100; i++) Tick(scene);
        camera.UpdateRenderData();
        Graphics.BeginFrame();
        RenderStats.BeginFrame();
        try { camera.Render(); }
        finally { RenderStats.EndFrame(); Graphics.EndFrameAndWait(); }
        var pixels = new byte[480 * 320 * 4];
        texture.MainTexture.GetData<byte>(pixels);
        int cold = 0, warm = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 1] > 140 && pixels[i + 2] > 180) cold++;
            if (pixels[i] > 180 && pixels[i + 1] < 160) warm++;
        }
        Check(cold > 30 && warm > 30 && RenderStats.Last.EffectRibbons2D >= 10 && game.Arena.Alive == 2,
              $"Twin Arenas Metal actors and telegraphs topDown={top} blue={cold} red={warm}");
        Check(game.Arena.Admissions > 0 && (!top || game.Arena.Waves[0].Spawns[0].Actor!.GetComponent<CombatBrain2D>()!.Routes > 0),
              "enemy pursuit and attack topDown=" + top);
    }
}
