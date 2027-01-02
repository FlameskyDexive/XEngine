// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.GAS;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.RHI;

static void Check(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException(label);
    Console.WriteLine("PASS " + label);
}

static HitGroup2D Actor(Scene scene, float x, float y, int team)
{
    var root = new GameObject("Player");
    root.Transform.Position = new(x, y, 0);
    root.AddComponent<AbilitySystemComponent>().UpdateMode = GasUpdateMode.Manual;
    var actor = root.AddComponent<HitGroup2D>();
    actor.Clock = root.AddComponent<ActionClock2D>();
    actor.Team = team;
    var body = root.AddComponent<CircleCollider2D>();
    body.Radius = .05f;
    body.IsTrigger = true;
    root.AddComponent<Hurtbox2D>();
    scene.Add(root);
    return actor;
}

static void Geometry()
{
    using var scene = new Scene();
    var source = Actor(scene, 0, 0, 1);
    var box = source.GameObject.AddComponent<Hitbox2D>();
    box.HitStop = 0;
    box.Radius = .04f;
    box.Size = new(2, 1);
    box.Points = [new(-1, -1), new(1, -1), new(1, 1), new(-1, 1)];
    var enemy = Actor(scene, .6f, 0, 2);
    var zone = new GameObject("Shield");
    zone.SetParent(enemy.GameObject, false);
    zone.AddComponent<BoxCollider2D>().Size = new(.11f, .11f);
    zone.AddComponent<Hurtbox2D>();
    Actor(scene, .4f, 0, 1);
    var other = Actor(scene, -4, 0, 2);
    scene.Enable();
    int contacts = 0;
    enemy.Hit += _ => ++contacts;
    foreach (var shape in Enum.GetValues<AttackShape2D>())
    {
        int before = contacts;
        box.Shape = shape;
        box.Radius = shape == AttackShape2D.Circle ? 1 : .03f;
        box.Open();
        for (int i = 0; i < 5; ++i) box.Sample(i);
        Check(box.Hits == 1 && contacts == before + 1 && ReferenceEquals(box.LastHit?.Target, enemy) &&
            box.Rejected > 0 && !box.Saturated, shape + " team, self and multi-zone deduplication");
        box.Close();
    }
    box.Shape = AttackShape2D.Blade;
    source.Transform.LocalEulerAngles = new(0, 0, -80);
    box.Open();
    box.Sample(0);
    Check(box.Hits == 0, "blade starts clear");
    source.Transform.LocalEulerAngles = new(0, 0, 80);
    box.Sample(1);
    Check(box.Hits == 1 && box.Queries > 2, "160 degree swept blade interior");
    box.Open();
    box.TeleportDistance = .5f;
    source.Transform.LocalEulerAngles = Float3.Zero;
    source.Transform.Position = new(-6, 0, 0);
    box.Size = new(1, 1);
    box.Sample(2);
    Check(box.Hits == 0, "teleport does not sweep through remote target");
    source.Transform.Position = Float3.Zero;
    box.Open();
    enemy.Guard = Guard2D.Invulnerable;
    box.Sample(1);
    Check(box.Hits == 0, "invulnerability saves damage pulse");
    enemy.Guard = Guard2D.Block;
    box.Sample(2);
    Check(box.LastHit?.Guard == Guard2D.Block && box.Active, "blocked contact");
    enemy.Guard = Guard2D.Parry;
    box.Open();
    box.Sample(3);
    Check(!box.Active && box.LastHit?.Guard == Guard2D.Parry, "parry ends window");
    enemy.Guard = Guard2D.Open;
    box.Filter.LayerMask = LayerMask.Nothing;
    box.Open();
    box.Sample(1);
    Check(box.Hits == 0, "excluded layers");
    box.Filter.LayerMask = LayerMask.Everything;
    other.Transform.Position = new(.8f, 0, 0);
    box.Filter.MaxTargets = 1;
    box.Open();
    box.Sample(1);
    Check(box.Hits == 1 && ReferenceEquals(box.LastHit?.Target, enemy), "nearest victim");
    box.Open();
    box.Sample(2);
    box.Enabled = false;
    Check(!box.Active && box.Hits == 0 && box.LastHit is null, "disable releases contacts");
}

static void Timeline(int fps)
{
    using var scene = new Scene();
    var source = Actor(scene, 0, 0, 1);
    var target = Actor(scene, 1, 0, 2);
    var asc = source.GetComponent<AbilitySystemComponent>()!;
    var arm = new GameObject("Arm");
    arm.SetParent(source.GameObject, false);
    arm.AddComponent<Bone2D>();
    var box = source.GameObject.AddComponent<Hitbox2D>();
    box.Hilt = arm;
    box.HitStop = 0;
    var controller = source.GameObject.AddComponent<Combatant2D>();
    var animator = source.GameObject.AddComponent<Animator2D>();
    animator.PlayAutomatically = animator.FollowMotion = false;
    controller.Animator = animator;
    controller.Weapon = box;
    controller.Receiver = source;
    using var action = new AnimationClip { Name = "Slash", Duration = .2f };
    action.Bones.Add(new() { BoneName = "Arm", PosX = new([new(0, -3), new(1f / 60, 0), new(.2f, 0)]) });
    var window = new AttackWindow2D
    {
        Animation = action,
        Start = 1,
        End = 6,
        Repeat = 2,
        InvincibleEnd = 2,
        ComboStart = 1,
        ComboEnd = 3,
        CancelStart = 1,
        CancelEnd = 4
    };
    var ability = new TimelineAbility("Strike", 10, 60);
    ability.Tracks.Add(new OngoingTaskTrack { Clips = { new OngoingTaskClip { Task = window, EndFrame = 8 } } });
    scene.Enable();
    asc.GrantAbility(ability);
    if (fps == 60)
    {
        Float3 original = arm.Transform.LocalPosition;
        float preview = 0;
        animator.PreviewBones(action, 0, () => preview = arm.Transform.LocalPosition.X);
        Check(preview == -3 && arm.Transform.LocalPosition == original && !box.Active && !animator.TimelineControlled,
            "preview shows pose and restores actor without triggering gameplay");
    }
    int hits = 0, frames = 0;
    target.Hit += result => { hits++; frames = frames * 10 + result.Frame; };
    Check(asc.Abilities.TryActivateAbility("Strike") && controller.Frame == 0 && animator.TimelineControlled &&
        source.Protected && !box.Active, $"first pose {fps}");
    for (int i = 0; i < fps; ++i) asc.TickSimulation(1f / fps);
    Check(hits == 3 && frames == 135 && !source.Protected && !box.Active && !animator.TimelineControlled &&
        controller.Frame == -1, $"active frames 1/3/5 and cleanup at {fps}");
    box.HitStop = .05f;
    asc.Abilities.TryActivateAbility("Strike");
    asc.TickSimulation(.1f);
    Check(controller.Frame == 1 && controller.CanChain && controller.CanCancel &&
        ActionClock2D.Rate(source.Clock) == 0 && ActionClock2D.Rate(target.Clock) == 0,
        $"contact freezes catch-up, local clocks and combo at {fps}");
    asc.Abilities.CancelAllAbilities();
    Check(!source.Protected && !box.Active && !controller.CanChain && !controller.CanCancel &&
        !animator.TimelineControlled && controller.Frame == -1, "cancel restores animation and guard");
    asc.ClearHitStop();
    source.Clock!.Resume();
    target.Guard = Guard2D.Parry;
    asc.Abilities.TryActivateAbility("Strike");
    asc.TickSimulation(1f / 60);
    Check(controller.Frame < 0 && !box.Active && !source.Protected, "parry interrupts GAS");
}

static void Damage()
{
    using var scene = new Scene();
    var source = Actor(scene, 0, 0, 1);
    var target = Actor(scene, .5f, 0, 2);
    var box = source.GameObject.AddComponent<Hitbox2D>();
    box.HitStop = box.Knockback = 0;
    using var damage = new GameplayEffectAsset { EffectName = "Cut" };
    damage.Modifiers.Add(new GameplayEffectModifier
    {
        Attribute = new AttributeRef("Combat", "HP"),
        Operation = AttributeModifierOp.Add,
        Magnitude = new(-10)
    });
    box.Effect = damage;
    var exposed = new GameplayTag("Combat.Exposed");
    box.Filter.TargetTagRequirements.RequireTags = new GameplayTagSet(exposed);
    scene.Enable();
    var asc = target.GetComponent<AbilitySystemComponent>()!;
    var stats = asc.AddAttributeSet<TestStats>();
    box.Open();
    box.Sample(0);
    Check(box.Hits == 0 && stats.HP.CurrentValue == 100, "GAS tag prevents contact");
    asc.Tags.AddInnateTag(exposed);
    box.Sample(1);
    box.Sample(2);
    Check(box.Hits == 1 && stats.HP.CurrentValue == 90, "GAS melee effect applied once");
    target.Guard = Guard2D.Block;
    box.Open();
    box.Sample(3);
    Check(box.Hits == 1 && stats.HP.CurrentValue == 90, "melee block suppresses damage");
    var runner = new GasProjectileRunner();
    var shot = new GasProjectileDef
    {
        UseXY = true,
        Continuous2D = true,
        MoveSpeed = 60,
        DestroyOnImpact = true,
        TargetCatcher = new CatchCircle2D { Radius = .05f },
        Effects = { damage.ToRuntimeEffect() }
    };
    var owner = source.GetComponent<AbilitySystemComponent>()!;
    runner.Spawn(owner, shot, Float3.Zero, Float3.UnitX);
    runner.Tick(1f / 60);
    Check(runner.ActiveCount == 0 && stats.HP.CurrentValue == 90, "projectile block consumes shot without damage");
    target.Guard = Guard2D.Open;
    runner.Spawn(owner, shot, Float3.Zero, Float3.UnitX);
    runner.Tick(1f / 60);
    Check(runner.ActiveCount == 0 && stats.HP.CurrentValue == 80, "projectile applies same GAS effect");
}

static void Feedback()
{
    using var scene = new Scene();
    var attacker = Actor(scene, 0, 0, 1);
    var receiver = Actor(scene, .5f, 0, 2);
    var box = attacker.GameObject.AddComponent<Hitbox2D>();
    var target = receiver.GameObject;
    var skin = target.AddComponent<SpriteRenderer>();
    skin.Color = Color.Green;
    var lamp = new GameObject("Flash");
    var light = lamp.AddComponent<Light2D>();
    light.Enabled = false;
    lamp.Transform.Position = new(3, 3, 0);
    scene.Add(lamp);
    receiver.FlashLight = light;
    receiver.FlashSprite = skin;
    receiver.StunDuration = .1f;
    receiver.InvulnerabilityAfterHit = .2f;
    box.HitStop = 0;
    scene.Enable();
    box.Open();
    box.Sample(0);
    Check(light.Enabled && skin.Color == receiver.FlashColor && receiver.Invulnerable &&
        receiver.StunRemaining > 0, "hit triggers flash, local stun and protection");
    box.Open();
    box.Sample(1);
    Check(box.Hits == 0, "post-hit protection survives new damage pulses");
    for (int i = 0; i < 20; ++i) { receiver.FixedUpdate(); receiver.Update(); }
    Check(!light.Enabled && skin.Color == Color.Green && lamp.Transform.Position == new Float3(3, 3, 0) &&
        !receiver.Invulnerable && receiver.StunRemaining == 0, "restore original light and tint");
    receiver.SuperArmor = true;
    box.Sample(2);
    Check(box.Hits == 1 && receiver.StunRemaining == 0, "armor prevents interrupt but accepts contact");
    receiver.Enabled = false;
    Check(!light.Enabled && skin.Color == Color.Green && !receiver.Invulnerable, "disable restores feedback");

    var ability = new TimelineAbilityAsset { TotalFrames = 16, FrameRate = 60 };
    var animation = Guid.NewGuid();
    ability.Tracks.Add(new OngoingTaskTrack
    {
        Clips = { new OngoingTaskClip { Task = new AttackWindow2D
        { Animation = new AssetRef<AnimationClip>(animation), Start = 3, End = 6, ComboInput = 0, NextCombo = "Next" } } }
    });
    using var copy = Serializer.Deserialize<TimelineAbilityAsset>(Serializer.Serialize(ability))!;
    Check(copy.Tracks[0] is OngoingTaskTrack track && track.Clips[0].Task is AttackWindow2D
    {
        Start: 3,
        End: 6, ComboInput: 0, NextCombo: "Next"
    } task && task.Animation.AssetID == animation, "GAS asset round trip");
    ability.Dispose();
}

static void Crowd()
{
    using var scene = new Scene();
    var hero = Actor(scene, 0, 0, 1);
    var attack = hero.GameObject.AddComponent<Hitbox2D>();
    attack.HitStop = attack.Knockback = 0;
    attack.Shape = AttackShape2D.Circle;
    attack.Radius = 3;
    for (int i = 0; i < 100; ++i)
        Actor(scene, .2f + .12f * (i % 10), .1f + .1f * (i / 10), 2);
    scene.Enable();
    void Pulse() { attack.Open(); attack.Sample(1); attack.Sample(2); attack.Close(); }
    for (int i = 0; i < 32; ++i) Pulse();
    Check(attack.Hits == 100 && !attack.Saturated && attack.Queries == 2, "100 actors, exactly once each");
    long start = System.Diagnostics.Stopwatch.GetTimestamp();
    long allocated = GC.GetAllocatedBytesForCurrentThread();
    for (int i = 0; i < 100; ++i) Pulse();
    allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
    Console.WriteLine($"Crowd 100 pulses / 100 actors, {allocated} bytes, {System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2} ms");
    Check(allocated == 0, "no steady-state managed allocation during crowd queries");
    for (int i = 0; i < 35; ++i) Actor(scene, 1, .15f * i / 35, 2);
    Pulse();
    Check(attack.Saturated && attack.Hits <= 128, "overlap saturation visible");
}

static void Flight()
{
    using var scene = new Scene();
    var owner = Actor(scene, -5, 0, 1).GetComponent<AbilitySystemComponent>()!;
    var target = Actor(scene, 0, 1, 2).GetComponent<AbilitySystemComponent>()!;
    var wall = new GameObject("Wall") { LayerIndex = 5 };
    wall.Transform.Position = new(3, 0, 0);
    wall.AddComponent<BoxCollider2D>().Size = new(.1f, 6);
    scene.Add(wall);
    scene.Enable();
    var results = new List<IAbilitySystemComponent>();
    var circle = new CatchCircle2D { Radius = .06f };
    circle.CatchTargetsFromPose(owner, Float3.UnitY, Float3.UnitX, null, results);
    Check(results.Count == 1 && ReferenceEquals(results[0], target), "detached XY catcher pose");
    int hits = 0;
    var runner = new GasProjectileRunner();
    var shot = new GasProjectileDef
    {
        UseXY = true,
        Continuous2D = true,
        TargetCatcher = circle,
        MoveSpeed = 120,
        DamageEndSeconds = .3f,
        OnTarget2D = (_, _) => ++hits
    };
    var bolt = runner.Spawn(owner, shot, Float3.Zero, Float3.UnitY);
    runner.Tick(1f / 30);
    Check(hits == 1 && bolt.Origin.Y > 3.9f && bolt.Origin.Z == 0, "thin target at 120 units/s");
    runner.Tick(1f / 60);
    Check(hits == 1, "piercing deduplication");
    runner.Clear();
    var guard = target.GetComponent<HitGroup2D>()!;
    guard.Team = 1;
    runner.Spawn(owner, shot, Float3.Zero, Float3.UnitY);
    runner.Tick(1f / 30);
    guard.Team = 2;
    guard.Guard = Guard2D.Invulnerable;
    runner.Spawn(owner, shot, Float3.Zero, Float3.UnitY);
    runner.Tick(1f / 30);
    Check(hits == 1, "projectile uses receiver team and invulnerability");
    guard.Guard = Guard2D.Open;
    runner.Clear();
    shot.DamageEndSeconds = .002f;
    runner.Spawn(owner, shot, Float3.Zero, Float3.UnitY);
    runner.Tick(1f / 30);
    Check(hits == 1, "inactive tail of a sweep");
    runner.Clear();
    shot.DamageEndSeconds = .3f;
    shot.DamageStartSeconds = .02f;
    runner.Spawn(owner, shot, Float3.Zero, Float3.UnitY);
    runner.Tick(1f / 30);
    Check(hits == 1, "inactive lead of a sweep");
    runner.Clear();
    shot.Walls2D.SetLayer(5);
    shot.Bounces2D = 1;
    bolt = runner.Spawn(owner, shot, Float3.Zero, Float3.UnitX);
    runner.Tick(1f / 30);
    Check(bolt.Origin.X is > 2.8f and < 3 && bolt.Forward.X < 0, "reflect on wall");
    runner.Clear();
    shot.GravityY = -10;
    shot.MoveSpeed = 2;
    bolt = runner.Spawn(owner, shot, Float3.Zero, Float3.UnitX);
    runner.Tick(.2f);
    Check(MathF.Abs(bolt.Origin.Y + .2f) < .001f, "ballistic gravity");
    runner.Clear();
    shot.GravityY = 0;
    shot.MoveMode = GasProjectileMoveMode.Homing;
    bolt = runner.Spawn(owner, shot, Float3.Zero, Float3.UnitX, target: target);
    runner.Tick(.1f);
    Check(bolt.Forward.Y > 0 && bolt.Forward.X > 0, "XY steering");
    runner.Clear();
    shot.MoveMode = GasProjectileMoveMode.Linear;
    shot.ReturnAfter = .1f;
    runner.Spawn(owner, shot, new Float3(-5, 0, 0), Float3.UnitY);
    runner.Tick(.1f);
    runner.Tick(.11f);
    Check(runner.ActiveCount == 0, "XY returning projectile collected at owner");
    shot.ReturnAfter = 0;
    shot.MoveSpeed = 120;
    shot.DamageStartSeconds = 0;
    shot.MaxRange = .5f;
    runner.Spawn(owner, shot, Float3.Zero, Float3.UnitY);
    runner.Tick(1f / 30);
    Check(runner.ActiveCount == 0 && hits == 1, "max range clips sweep before next actor");
    shot.MaxRange = 0;
    Actor(scene, 0, .4f, 1);
    circle.Filter.MaxTargets = 1;
    Actor(scene, 0, 2, 2);
    IAbilitySystemComponent? picked = null;
    shot.OnTarget2D = (_, hit) => picked = hit;
    runner.Spawn(owner, shot, Float3.Zero, Float3.UnitY);
    runner.Tick(1f / 30);
    Check(ReferenceEquals(picked, target), "first eligible hit skips allies and respects travel order");
    runner.Clear();
    shot.UseXY = false;
    bolt = runner.Spawn(owner, shot, Float3.Zero, Float3.UnitZ);
    runner.Tick(.1f);
    Check(bolt.Origin.Z > 0 && bolt.Origin.Y == 0, "legacy XZ motion");
    runner.Clear();
}

static void HeadlessBattle()
{
    InputInjector.Reset();
    using var scene = new Scene();
    var eye = new GameObject("Eye");
    eye.AddComponent<Camera>();
    var sample = eye.AddComponent<BladeAndSpark2D>();
    scene.Add(eye);
    scene.Enable();
    for (int i = 0; i < 120; ++i)
    {
        if (i == 8 || i == 25) InputInjector.Tap(KeyCode.J);
        if (i == 75) InputInjector.Tap(KeyCode.L);
        InputInjector.NewFrame();
        scene.Update();
        scene.FixedUpdate();
    }
    Check(sample.Score >= 2, "headless 120 frames with no graphics device");
    InputInjector.Reset();
}

static void Demo(bool topDown)
{
    InputInjector.Reset();
    using var target = new RenderTexture(480, 320, true, [TextureImageFormat.Color4bSrgb]);
    using var pipeline = new StandardRenderPipeline { RendererKind = RendererKind.Renderer2D };
    using var scene = new Scene();
    var eye = new GameObject("Eye");
    var camera = eye.AddComponent<Camera>();
    camera.Pipeline = pipeline;
    camera.Target = target;
    var sample = eye.AddComponent<BladeAndSpark2D>();
    sample.TopDown = topDown;
    scene.Add(eye);
    scene.Enable();
    void Tick()
    {
        InputInjector.NewFrame();
        scene.Update();
        scene.FixedUpdate();
    }
    for (int i = 0; i < 24; ++i) Tick();
    var combatant = scene.FindObjectsOfType<Combatant2D>()[0]!;
    InputInjector.Tap(KeyCode.J);
    for (int i = 0; i < 15; ++i) Tick();
    Check(sample.Score > 0 && combatant.Weapon!.Hits > 0, $"sample melee topDown={topDown}");
    camera.UpdateRenderData();
    Graphics.BeginFrame();
    RenderStats.BeginFrame();
    try { camera.Render(); }
    finally { RenderStats.EndFrame(); Graphics.EndFrameAndWait(); }
    var pixels = new byte[480 * 320 * 4];
    target.MainTexture.GetData<byte>(pixels);
    int lit = 0;
    for (int i = 0; i < pixels.Length; i += 4)
        if (pixels[i + 1] > 140 && pixels[i + 2] > 170) lit++;
    Check(lit > 80 && RenderStats.Last.EffectRibbons2D >= 10 && RenderStats.Last.NormalLightGroups2D > 0,
        $"sample Metal light and blade topDown={topDown}");
    int first = sample.Score;
    InputInjector.Tap(KeyCode.J);
    bool chained = false;
    for (int i = 0; i < 50; ++i)
    {
        Tick();
        chained |= combatant.Animator?.Animation == "Reverse";
    }
    Check(chained, $"second strike is Reverse topDown={topDown}");
    Check(sample.Score > first && combatant.Frame < 0, $"buffered combo and release topDown={topDown}");
    first = sample.Score;
    InputInjector.Tap(topDown ? KeyCode.Space : KeyCode.L);
    for (int i = 0; i < 30; ++i) Tick();
    Check(sample.Score > first, topDown ? "chain lightning" : "side-scrolling projectile");
    InputInjector.Tap(KeyCode.K);
    Tick();
    Check(combatant.Receiver!.Guard == Guard2D.Invulnerable, "dash starts invulnerable");
    for (int i = 0; i < 20; ++i) Tick();
    Check(combatant.Receiver.Guard == Guard2D.Open, "dash ends vulnerable");
    InputInjector.Reset();
}

Application.IsPlaying = true;
static void Commands()
{
    using var map = new InputActionMap("Player");
    map.AddAction("Aim", InputActionType.Value).AddBinding(KeyCode.K);
    map.AddAction("Dodge").AddBinding(KeyCode.K);
    map.AddAction("Block").AddBinding(KeyCode.J);
    using var actions = new XEngine.InputSystem.InputActionAsset();
    actions.AddMap(map);
    using var scene = new Scene();
    var go = new GameObject("Player");
    go.AddComponent<AbilitySystemComponent>().UpdateMode = GasUpdateMode.Manual;
    var group = go.AddComponent<HitGroup2D>();
    go.AddComponent<Combatant2D>();
    var motor = go.AddComponent<CombatMotor2D>();
    var player = go.AddComponent<XEngine.InputSystem.PlayerInput>();
    player.Asset = new AssetRef<XEngine.InputSystem.InputActionAsset>(actions);
    var commands = go.AddComponent<CombatPlayer2D>();
    scene.Add(go);
    scene.Enable();
    InputInjector.Reset();
    try
    {
        Check(ReferenceEquals(player.Actions, map) && map.Enabled, "player action map attached");
        InputInjector.Press(KeyCode.K);
        map.UpdateActions(Input.Current, 0);
        commands.Update();
        InputInjector.Release(KeyCode.K);
        map.UpdateActions(Input.Current, .01f);
        commands.Update();
        commands.FixedUpdate();
        Check(motor.Facing == Float2.UnitX, "ignore a scalar aim mapping");
        Check(group.Invulnerable, "short tap between fixed updates starts dodge");
        for (int i = 0; i < 20; i++) motor.FixedUpdate();
        commands.FixedUpdate();
        Check(!group.Invulnerable, "tap consumed exactly once");
        InputInjector.Press(KeyCode.J);
        map.UpdateActions(Input.Current, .4f);
        commands.Update();
        commands.FixedUpdate();
        Check(group.Guard == Guard2D.Block, "held action blocks");
        commands.Enabled = false;
        Check(group.Guard == Guard2D.Open, "disabling player commands releases block");
    }
    finally { InputInjector.Reset(); }
}

static void Motor()
{
    using var scene = new Scene();
    var source = Actor(scene, 0, 0, 1);
    var victim = Actor(scene, 1, 0, 2);
    var driver = source.GameObject.AddComponent<Combatant2D>();
    var motor = source.GameObject.AddComponent<CombatMotor2D>();
    var asc = source.GetComponent<AbilitySystemComponent>()!;
    var box = source.GameObject.AddComponent<Hitbox2D>();
    driver.Weapon = box;
    var skill = new TimelineAbility("Strike", 12, 60);
    var action = new AttackWindow2D { Start = 4, End = 6, CancelStart = 1, CancelEnd = 3 };
    skill.Tracks.Add(new OngoingTaskTrack { Clips = { new OngoingTaskClip { Task = action, EndFrame = 12 } } });
    asc.GrantAbility(new TimelineAbility("Aura", 60, 60) { ActivationPolicy = AbilityActivationPolicy.OnSpawn });
    asc.GrantAbility(skill, inputId: 0);
    using var profile = new HitFeedbackProfile2D { FreezeSeconds = .1f, Tint = Color.Blue };
    victim.FlashSprite = victim.GameObject.AddComponent<SpriteRenderer>();
    box.Feedback = profile;
    scene.Enable();
    motor.LockTarget = victim;
    motor.Aim(-Float2.UnitX);
    Check(motor.Facing == Float2.UnitX && motor.Press(0) && !motor.Dodge(), "target lock and action lock");
    Check(asc.Abilities.FindByName("Aura")!.IsActive, "passive ability permits action input");
    asc.TickSimulation(1f / 60);
    Check(motor.Dodge() && source.Invulnerable && !motor.Attacking, "cancel to dodge");
    for (int i = 0; i < 20; i++) motor.FixedUpdate();
    Check(!source.Invulnerable, "dodge ends");
    box.Open();
    box.Sample(0);
    Check(victim.FlashSprite.Color == Color.Blue && asc.HitStopRemaining == .1f, "weapon feedback override");
    asc.Enabled = false;
    Check(ActionClock2D.Rate(source.Clock) == 1, "disable releases visual pause");
    var stats = victim.GetComponent<AbilitySystemComponent>()!.AddAttributeSet<TestStats>();
    var snapshot = new GameplayEffectSpec(new GameplayEffect(), victim.GetComponent<AbilitySystemComponent>()!);
    stats.HP.SetBaseValue(70);
    var hp = new AttributeRef("Combat", "HP");
    Check(snapshot.TryGetCapturedAttributeValue(hp, AttributeCaptureSource.Source, AttributeCaptureType.Snapshot,
        AttributeCaptureValueSource.CurrentValue, out var prior) && prior == 100, "snapshot retains pre-damage attribute");
}

static void ComboPolicy()
{
    foreach (var policy in Enum.GetValues<ComboPolicy2D>())
    {
        using var scene = new Scene();
        var go = Actor(scene, 0, 0, 1);
        var asc = go.GetComponent<AbilitySystemComponent>()!;
        var stats = asc.AddAttributeSet<TestStats>();
        var first = new TimelineAbility("Begin", 12, 60);
        var window = new AttackWindow2D { ComboInput = 2, ComboEnd = 5, NextCombo = "End", ComboPolicy = policy };
        first.Tracks.Add(new OngoingTaskTrack { Clips = { new OngoingTaskClip { EndFrame = 12, Task = window } } });
        var cd = new GameplayEffect { DurationPolicy = EffectsDurationPolicy.Duration, Duration = new(5) };
        cd.Tags.GrantedTags = new GameplayTagSet(new GameplayTag("Cooldown.Swipe"));
        var cost = new GameplayEffect();
        cost.Modifiers.Add(new GameplayEffectModifier { Attribute = new("Combat", "HP"), Operation = AttributeModifierOp.Add, Magnitude = new(-10) });
        var end = new TimelineAbility("End", 12, 60) { CostEffect = cost, CooldownEffect = cd };
        if (policy == ComboPolicy2D.Forced) end.Tags.ActivationRequiredTags = new GameplayTagSet(new GameplayTag("Locked"));
        end.Tracks.Add(new InstantTaskTrack { Marks = { new InstantTaskMark { Frame = 2, Tasks = { new CommitCostAndCooldownTask() } } } });
        scene.Enable();
        asc.GrantAbility(first);
        asc.GrantAbility(end);
        asc.Abilities.TryActivateAbility("Begin");
        Check(asc.Abilities.TryTriggerInput(2) && stats.HP.CurrentValue == 100, "combo defers commit " + policy);
        asc.TickSimulation(.05f);
        bool pays = policy is not (ComboPolicy2D.InheritCost or ComboPolicy2D.InheritBoth);
        bool cooldown = policy is not (ComboPolicy2D.ShareCooldown or ComboPolicy2D.InheritBoth);
        asc.Abilities.CancelAllAbilities();
        Check(stats.HP.CurrentValue == (pays ? 90 : 100) && asc.Abilities.GetAbilityCooldownRemaining("End").IsOnCooldown == cooldown,
            "combo cost and cooldown " + policy);
    }
}

static void ReviewEdgeCases()
{
    foreach (int hz in new[] { 30, 60, 120 })
    {
        using var scene = new Scene();
        var owner = Actor(scene, 0, 0, 1);
        var enemy = Actor(scene, .6f, 0, 2);
        var asc = owner.GetComponent<AbilitySystemComponent>()!;
        var blade = owner.GameObject.AddComponent<Hitbox2D>();
        blade.Shape = AttackShape2D.Blade;
        blade.HitStop = 0;
        blade.Radius = .03f;
        blade.Size = new(2, 1);
        var driver = owner.GameObject.AddComponent<Combatant2D>();
        driver.Weapon = blade;
        driver.Receiver = owner;
        var first = new TimelineAbility("Attack", 10, 60);
        var w = new AttackWindow2D { Start = 0, End = 5, ComboStart = 1, ComboEnd = 2, ComboInput = 7, NextCombo = "Follow" };
        first.Tracks.Add(new OngoingTaskTrack { Clips = { new OngoingTaskClip { Task = w, EndFrame = 9 } } });
        scene.Enable();
        asc.GrantAbility(first);
        asc.GrantAbility(new TimelineAbility("Follow", 10, 60));
        asc.Abilities.TryActivateAbility("Attack");
        asc.Abilities.TryTriggerInput(7);
        for (int i = 0; i < hz / 30; i++) asc.TickSimulation(1f / hz);
        Check(asc.Abilities.FindByName("Follow")!.IsActive, $"one frame buffered combo at {hz}Hz");
        if (hz != 60) continue;
        foreach (int repeat in new[] { 0, 1 })
        {
            asc.Abilities.CancelAllAbilities();
            w.Repeat = repeat;
            owner.Transform.LocalEulerAngles = new(0, 0, -80);
            asc.Abilities.TryActivateAbility("Attack");
            int hitsBefore = blade.Hits;
            owner.Transform.LocalEulerAngles = new(0, 0, 80);
            asc.TickSimulation(1f / 60);
            Check(hitsBefore == 0 && blade.Hits == 1, $"160 degree sweep repeat={repeat}");
        }
        asc.Abilities.CancelAllAbilities();
        var locked = new TimelineAbility("Sealed", 10, 60);
        locked.Tags.ActivationRequiredTags = new GameplayTagSet(new GameplayTag("Combat.Required"));
        asc.GrantAbility(locked);
        w.NextCombo = "Sealed";
        bool normal = asc.Abilities.TryActivateAbility("Sealed");
        asc.Abilities.TryActivateAbility("Attack");
        asc.TickSimulation(1f / 60);
        bool combo = asc.Abilities.TryTriggerInput(7);
        Check(!normal && !combo && !asc.Abilities.FindByName("Sealed")!.IsActive, "combo honors required tags");
        w.NextCombo = "Attack";
        first.Tags.ActivationRequiredTags = new GameplayTagSet(new GameplayTag("Combat.Required"));
        Check(!asc.Abilities.TryTriggerInput(7) && driver.Frame == 1, "failed self-combo preserves action");
        asc.Abilities.CancelAllAbilities();
        asc.TriggerHitStop(.1f);
        asc.Enabled = false;
        asc.Enabled = true;
        Check(asc.HitStopRemaining == 0, "reuse clears hit stop");
    }
    using var rangeScene = new Scene();
    var caster = Actor(rangeScene, -5, 0, 1).GetComponent<AbilitySystemComponent>()!;
    var target = Actor(rangeScene, 0, 1, 2).GetComponent<AbilitySystemComponent>()!;
    rangeScene.Enable();
    var runner = new GasProjectileRunner();
    var circle = new CatchCircle2D { Radius = .06f };
    int count = 0;
    var shot = new GasProjectileDef
    {
        UseXY = true,
        Continuous2D = true,
        TargetCatcher = circle,
        MoveSpeed = 120,
        DamageStartSeconds = .02f,
        DamageEndSeconds = .3f,
        MaxRange = 1.2f,
        OnTarget2D = (_, _) => count++
    };
    runner.Spawn(caster, shot, Float3.Zero, Float3.UnitY);
    runner.Tick(1f / 30);
    Check(count == 0, "range expires before damage");
    runner.Clear();
    shot.DamageStartSeconds = 0;
    shot.MaxRange = 0;
    shot.DestroyOnImpact = true;
    float impact = 0;
    shot.OnImpact = (s, _) => impact = s.Origin.Y;
    runner.Spawn(caster, shot, Float3.Zero, Float3.UnitY);
    runner.Tick(1f / 30);
    runner.Clear();
    Check(impact is > .85f and < 1.1f, "impact at target instead of step end");
    shot.OnImpact = null;
    shot.OnTarget2D = (s, _) =>
    {
        runner.CancelOwnedBy(caster);
        var fresh = runner.Spawn(caster, new GasProjectileDef { UseXY = true, MoveSpeed = 2 }, Float3.Zero, Float3.UnitX);
        Check(!ReferenceEquals(s, fresh), "no concurrent reuse");
    };
    runner.Spawn(caster, shot, Float3.Zero, Float3.UnitY);
    runner.Tick(1f / 30);
    Check(runner.ActiveCount == 1, "replacement survives");
    runner.Clear();
    count = 0;
    shot.OnTarget2D = (_, _) => count++;
    shot.DamageStartSeconds = .2f;
    shot.MoveMode = GasProjectileMoveMode.Homing;
    shot.ImpactRadius = 0;
    shot.Continuous2D = false;
    shot.MoveSpeed = 60;
    runner.Spawn(caster, shot, Float3.Zero, Float3.UnitY, target: target);
    runner.Tick(1f / 60);
    Check(count == 0, "no early homing impact");
    runner.Clear();
    using var arena = new Scene();
    var hero = Actor(arena, 0, 0, 1);
    var dummy = Actor(arena, .5f, 0, 2);
    var hit = hero.GameObject.AddComponent<Hitbox2D>();
    hit.Knockback = hit.HitStop = 0;
    using var damage = new GameplayEffectAsset { EffectName = "Cut" };
    damage.Modifiers.Add(new GameplayEffectModifier { Attribute = new AttributeRef("Combat", "HP"), Operation = AttributeModifierOp.Add, Magnitude = new(-.1f) });
    arena.Enable();
    var stats = dummy.GetComponent<AbilitySystemComponent>()!.AddAttributeSet<TestStats>();
    for (int j = 0; j < 2; j++)
    {
        if (j > 0) hit.Effect = damage;
        for (int i = 0; i < 32; i++) { hit.Open(); hit.Sample(1); hit.Close(); }
        float before = stats.HP.CurrentValue;
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) { hit.Open(); hit.Sample(1); hit.Close(); }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Check(j == 0 ? bytes == 0 : bytes <= 51200 && before - stats.HP.CurrentValue > 9, "instant damage allocation budget");
        Console.WriteLine($"Damage enabled={j} 100x single target hits bytes={bytes} deltaHP={before - stats.HP.CurrentValue}");
    }
}


Time.TimeStack.Push(new TimeData { DeltaTime = 1f / 60, UnscaledDeltaTime = 1f / 60 });
try
{
    EncounterProbe.Run();
    LevelProbe.Run();
    BeaconPackageProbe.Install();
    BeaconPackageProbe.Play("BeaconKeep", 0);
    BeaconPackageProbe.Play("BeaconKeepTopDown", 1);
    BeaconPackageProbe.Play("BeaconKeepDemo", 2);
    Commands();
    Motor();
    ComboPolicy();
    ReviewEdgeCases();
    Damage();
    Feedback();
    Crowd();
    Geometry();
    Timeline(30);
    Timeline(60);
    Timeline(120);
    Flight();
    HeadlessBattle();
    if (Array.IndexOf(args, "--metal") >= 0)
    {
        GraphicsBackendSelection.Preferred = GraphicsBackend.Metal;
        Graphics.Initialize(debug: false);
        try { Demo(false); Demo(true); EncounterProbe.Render(false); EncounterProbe.Render(true); BeaconPackageProbe.Play("BeaconKeepDemo", 2, render: true); }
        finally { InputInjector.Reset(); Graphics.FlushDeferredDisposes(); Graphics.Dispose(); }
    }
}
finally { Time.TimeStack.Pop(); GasWorld.Current.Clear(); }

sealed class TestStats : AttributeSet
{
    public readonly GameplayAttribute HP;
    public TestStats() : base("Combat") => HP = RegisterAttribute("HP", 100, minValue: 0);
}
