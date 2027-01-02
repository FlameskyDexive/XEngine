// Generated from com.xengine.2d.encounters/Samples~/TwinArenas/TwinArenas2D.cs by Tests~/sync-beacon.py --sync
// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.GAS;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Samples.BeaconKeep;

/// <summary>Attach to a Renderer2D camera. Switch TopDown before play. WASD or arrows, J/K/L, Space, Shift, R.</summary>
[ExecutionOrder(-100), RequireComponent(typeof(Camera)), AddComponentMenu("Samples/Beacon Keep/Twin Arenas 2D")]
public sealed partial class TwinArenas2D : MonoBehaviour
{
    /// <summary>Courtyard navigation or side-view bridge.</summary>
    public bool TopDown;
    /// <summary>Enable the same command interface for automated play.</summary>
    public bool AutoPlay;
    public bool ExternalFlow;
    public bool Exploring { get; set; }
    public bool SideScroll { get; private set; }
    /// <summary>Active director for the current session.</summary>
    public Encounter2D Arena { get; private set; } = null!;
    /// <summary>Number of accepted damaging contacts.</summary>
    public int Contacts { get; private set; }
    /// <summary>Boss phase transition count.</summary>
    public int Transitions { get; private set; }
    private GameObject _room = null!;
    private CombatMotor2D _player = null!;
    private readonly GasProjectileRunner _shots = new();
    private readonly GameObject[] _lights = new GameObject[20];
    private readonly List<(CombatLife2D Life, EffectRibbon2D Bar)> _actors = new();
    private readonly List<IDisposable> _assets = new();
    private NavigationGrid2D? _grid;
    private Sprite? _disc;
    private LayerMask _walls;
    private Float2 _move, _aim;
    private Float2? _airTarget, _shotTarget;
    private float _observe;
    private CombatBrain2D _boss = null!;
    private bool _attack, _shot, _jump, _dodge, _block, _retry;
    private bool _wasControlling;
    private const int HeroRelease = 5, HeroDuration = 23, EnemyRelease = 18, EnemyDuration = 46;
    private static readonly Color Ice = new(.16f, .91f, 1, 1), Ember = new(1, .26f, .1f, 1), Slate = new(.09f, .23f, .36f, 1);

    public override void Start()
    {
        var camera = GetComponent<Camera>()!;
        camera.ProjectionMode = Camera.ProjectionType.Orthographic;
        camera.OrthographicSize = 8;
        camera.ClearFlags = CameraClearFlags.SolidColor;
        camera.ClearColor = new(.01f, .025f, .063f, 1);
        Transform.Position = new(0, 0, -10);
        Transform.Forward = Float3.UnitZ;
        _room = new GameObject(TopDown ? "Tide Court" : "Ember Bridge");
        var light = _room.AddComponent<Light2D>();
        light.LightType = Light2DType.Global;
        light.Color = new(.67f, .75f, .96f, 1);
        if (!Graphics.IsHeadless) _disc = CreateDisc();
        _walls.SetLayer(5);
        PrepareArena(camera);
        if (!SideScroll)
        {
            for (int n = -3; n <= 3; n++) Stroke(_room, new(-6, n), new(6, n), .012f, new(.07f, .14f, .25f, 1), -5);
            Wall(new(0, -3.25f), new(13, .5f));
            Wall(new(-6.25f, 0), new(.5f, 7));
            Wall(new(6.25f, 0), new(.5f, 7));
        }
        if (TopDown)
        {
            Wall(new(0, 3.25f), new(13, .5f));
            _grid = _room.AddComponent<NavigationGrid2D>();
            _grid.Origin = new(-6, -3);
            _grid.Size = new(12, 6);
            _grid.SetWalkable(0, 1, false);
            _grid.SetWalkable(-1, -2, false);
            Wall(new(.5f, 1.5f), new(.95f, .95f));
            Wall(new(-.5f, -1.5f), new(.95f, .95f));
        }
        else if (!SideScroll) Wall(new(-4.5f, -.8f), new(2, .2f));
        float y = TopDown ? .5f : -2.6f;
        var hero = Actor("Pilot", new(SideScroll ? -27 : -2.5f, y), null, 120);
        _player = hero.GetComponent<CombatMotor2D>()!;
        EncounterSpawn2D Spawn(Tactic2D type, float x, float health, float delay)
        {
            var point = new Float2(x, y);
            return new EncounterSpawn2D
            {
                Actor = Actor(type.ToString(), point, type, health),
                Point = Child(_room, "Spawn", point),
                Delay = delay
            };
        }
        var melee = Spawn(Tactic2D.Melee, 1.5f, 24, 0);
        var archer = Spawn(Tactic2D.Archer, 4.5f, 20, .65f);
        var boss = Spawn(Tactic2D.Boss, 3.5f, 72, 0);
        _boss = boss.Actor!.GetComponent<CombatBrain2D>()!;
        _boss.Enraged += Rage;
        Arena = _room.AddComponent<Encounter2D>();
        Arena.Player = hero;
        if (SideScroll)
        {
            var gate = Wall(new(-7.4f, 0), new(.3f, 7));
            gate.Enabled = false;
            Arena.Gates = [gate];
        }
        Arena.Waves = [new() { Spawns = [melee, archer], Delay = .15f }, new() { Spawns = [boss], Delay = .6f }];
        Arena.Changed += Changed;
        for (int i = 0; i < _lights.Length; i++)
        {
            var orb = Child(_room, "Spark", default);
            orb.Transform.LocalScale = new(.22f, .22f, 1);
            SpriteOn(orb, Color.Yellow);
            orb.Enabled = false;
            _lights[i] = orb;
        }
        Arena.ManualStart = ExternalFlow;
        GameObject.Scene!.Add(_room);
        if (ExternalFlow) Arena.ResetEncounter(); else Arena.Begin();
    }

    private void Changed(EncounterState2D state)
    {
        if (state is EncounterState2D.Lost or EncounterState2D.Won or EncounterState2D.Waiting or EncounterState2D.Aborted) _shots.Clear();
        if (state == EncounterState2D.Waiting)
        {
            _observe = 2.8f;
            _boss.GetComponent<HitGroup2D>()!.SuperArmor = false;
            _boss.GetComponent<CombatMotor2D>()!.Speed = 2.45f;
            if (_boss.GetComponent<NavMeshAgent2D>() is { } agent) agent.Speed = 2.45f;
        }
        if (GetComponent<Camera>() is not { IsDisposed: false } camera) return;
        camera.ClearColor = state switch
        {
            EncounterState2D.Won => new(.02f, .19f, .17f, 1),
            EncounterState2D.Lost => new(.24f, .02f, .035f, 1),
            _ => new(.01f, .025f, .063f, 1)
        };
    }

    private void Rage(CombatBrain2D boss)
    {
        Transitions++;
        boss.Motor.Speed = 4.5f;
        if (boss.GetComponent<NavMeshAgent2D>() is { } agent) agent.Speed = 4.5f;
        boss.GetComponent<HitGroup2D>()!.SuperArmor = true;
    }

    private CombatLife2D Actor(string name, Float2 position, Tactic2D? role, float hp)
    {
        var go = Child(_room, name, position);
        bool player = role == null;
        bool ranged = role == Tactic2D.Archer;
        bool boss = role == Tactic2D.Boss;
        Color tint = player ? Ice : boss ? new(.95f, .3f, 1, 1) : Ember;
        var face = Child(go, "Aim", default);
        var body = Child(go, "Shell", default);
        if (boss) body.Transform.LocalScale = new(1.3f, 1.3f, 1);
        var group = go.AddComponent<HitGroup2D>();
        group.Team = player ? 1 : 2;
        group.FlashSprite = SpriteOn(body, tint);
        group.Clock = go.AddComponent<ActionClock2D>();
        group.StunDuration = player ? .055f : .12f;
        group.InvulnerabilityAfterHit = .085f;
        group.Hit += OnHit;
        var halo = go.AddComponent<Light2D>();
        halo.OuterRadius = boss ? 4 : 2;
        halo.Color = tint;
        go.AddComponent<CircleCollider2D>().Radius = .38f;
        go.AddComponent<Rigidbody2D>().BodyType = RigidbodyType2D.Kinematic;
        var mover = go.AddComponent<CharacterController2D>();
        mover.CollisionLayerMask = _walls;
        mover.MotionMode = TopDown ? CharacterMotionMode2D.TopDown : CharacterMotionMode2D.Platformer;
        go.AddComponent<Hurtbox2D>().Group = group;
        var asc = go.AddComponent<AbilitySystemComponent>();
        asc.UpdateMode = GasUpdateMode.FixedUpdate;
        var life = go.AddComponent<CombatLife2D>();
        life.Maximum = hp;
        life.Died += OnDeath;
        var box = go.AddComponent<Hitbox2D>();
        box.Shape = AttackShape2D.Capsule;
        box.Hilt = face;
        box.Size = new(player ? 1.95f : 1.45f, 1);
        box.Radius = .27f;
        box.HitStop = .025f;
        box.Knockback = 1;
        var damage = new GameplayEffectAsset { EffectName = "Impact" };
        damage.Modifiers.Add(new GameplayEffectModifier
        {
            Attribute = new("Encounter", "HP"),
            Operation = AttributeModifierOp.Add,
            Magnitude = new(player ? -12 : boss ? -10 : -6)
        });
        _assets.Add(damage);
        box.Effect = damage;
        var combat = go.AddComponent<Combatant2D>();
        combat.Receiver = group;
        combat.Weapon = box;
        var motor = go.AddComponent<CombatMotor2D>();
        motor.Pivot = face;
        motor.Speed = player ? 4.6f : 2.45f;
        AnimationClip? strike = null, shot = null;
        BindFighter(body, motor, mover, combat, group, role, ref strike, ref shot);
        float barY = strike == null ? .8f : boss ? 1.32f : 1.02f;
        _actors.Add((life, Stroke(go, new(-.48f, barY), new(.48f, barY), .06f, tint, 6)));
        var warning = Child(face, "Telegraph", default);
        Stroke(warning, new(.4f, 0), new(ranged ? 4 : 1.6f, 0), .075f, Color.Yellow, 4);
        warning.Enabled = false;
        if (strike == null) Stroke(face, new(.2f, 0), new(.59f, 0), .14f, Color.White, 3);
        else if (TopDown && player)
        {
            var aim = Stroke(face, default, default, .045f, Ice, 3);
            aim.Points = [new(.8f, .12f), new(.94f, 0), new(.8f, -.12f)];
        }
        var sword = Child(face, "Strike", default);
        if (strike == null) Stroke(sword, new(.32f, 0), new(box.Size.X, 0), .14f, tint, 4);
        else
        {
            float reach = box.Size.X;
            var slash = Stroke(sword, default, default, .08f, tint, 4);
            slash.Points = [new(.5f, .48f), new(reach * .77f, .35f), new(reach, .08f),
                new(reach * .91f, -.12f), new(.75f, -.29f)];
            slash.Width = new(.025f, .11f);
            slash.EndColor = new(tint.R, tint.G, tint.B, 0);
        }
        sword.Enabled = false;
        var bolt = new GasProjectileDef
        {
            UseXY = true,
            Continuous2D = true,
            DestroyOnImpact = true,
            TargetCatcher = new CatchCircle2D { Radius = .14f },
            MoveSpeed = player ? 12 : 6,
            DamageEndSeconds = 1.6f,
            TotalLifetimeSeconds = 1.6f,
            Walls2D = _walls,
            OnTarget2D = Impact
        };
        bolt.Effects.Add(damage.ToRuntimeEffect());
        void Grant(string id, int input, bool shoot)
        {
            int release = player ? HeroRelease : EnemyRelease, length = player ? HeroDuration : EnemyDuration;
            var action = new TimelineAbility(id, length, 60);
            var window = new AttackWindow2D
            {
                Start = shoot ? length : release,
                End = shoot ? length : release + 6,
                CancelStart = release + 3,
                CancelEnd = length
            };
            if ((shoot ? shot : strike) is { } clip) window.Animation = clip;
            action.Tracks.Add(new OngoingTaskTrack { Clips = { new OngoingTaskClip { Task = window, EndFrame = length } } });
            if (shoot)
            {
                action.Tracks.Add(new InstantTaskTrack
                {
                    Marks ={ new InstantTaskMark { Frame=release,
                    Tasks={ new DelegateInstantTask { Callback=(spec,_)=>{
                        var p=go.Transform.Position;
                        var aim=spec.CurrentContext.AimDirection;
                        if (player && _shotTarget is { } target && Float2.Distance(target, p.XY) > .1f)
                        {
                            var direction = Float2.Normalize(target - p.XY);
                            aim = new(direction.X, direction.Y, 0);
                        }
                        _shots.Spawn(asc,bolt,p,aim);
                        if(boss)
                        {
                            var side=new Float3(-aim.Y,aim.X,0)*.32f;
                            _shots.Spawn(asc,bolt,p,aim+side);
                            _shots.Spawn(asc,bolt,p,aim-side);
                        }
                    } } } } }
                });
            }
            else action.Tracks.Add(new OngoingTaskTrack
            {
                Clips ={ new OngoingTaskClip {
                StartFrame=release,EndFrame=release+6,Task=new DelegateOngoingTask {
                    OnStartAction=(_,_,_)=>sword.Enabled=true,
                    OnEndAction=(_,_,_)=>sword.Enabled=false } } }
            });
            asc.GrantAbility(action, inputId: input);
        }
        Grant("Strike", 0, ranged);
        if (player || boss) Grant("Nova", 1, true);
        if (!player)
        {
            if (_grid is not null)
            {
                var agent = go.AddComponent<NavMeshAgent2D>();
                agent.Grid = _grid;
                agent.AvoidanceEnabled = true;
                agent.Speed = 2.45f;
            }
            var senses = go.AddComponent<Perception2D>();
            senses.Sight = 14;
            senses.ViewAngle = 360;
            senses.Occluders = _walls;
            var brain = go.AddComponent<CombatBrain2D>();
            brain.Tactic = role!.Value;
            brain.Range = ranged ? 7 : 1.65f;
            if (boss) brain.SpecialRange = 10;
            if (!TopDown && !ranged && !SideScroll)
                brain.Links = [new() { From = Child(_room, "Jump", new(-2.7f, -2.6f)), To = Child(_room, "Land", new(-4.5f, -.32f)) }];
            brain.Warning = warning;
            brain.Windup = .3f;
            brain.Recovery = boss ? 1 : 1.35f;
            go.Enabled = false;
        }
        return life;
    }

    // The full campaign supplies the sprite sheet. This teaching scene can also run on its own.
    partial void PrepareArena(Camera camera);
    partial void ReadPointer();
    partial void GuidePlayer();
    partial void BindFighter(GameObject body, CombatMotor2D motor, CharacterController2D mover,
        Combatant2D combat, HitGroup2D group, Tactic2D? role, ref AnimationClip? strike, ref AnimationClip? shot);
    partial void UpdateFighters();

    private void OnDeath(CombatLife2D life) => _shots.CancelOwnedBy(life.GetComponent<AbilitySystemComponent>()!);
    private void OnHit(HitResult2D hit) { if (hit.Guard == Guard2D.Open) Contacts++; }

    private static void Impact(GasProjectileSpec shot, IAbilitySystemComponent target)
    {
        if (shot.Owner?.OwnerGameObject?.GetComponent<HitGroup2D>() is not { } source ||
            target.OwnerGameObject?.GetComponent<HitGroup2D>() is not { } group) return;
        var hit = new HitResult2D(source, group, shot.Origin.XY, shot.ImpactNormal.XY, group.Guard, shot.PulseCount, 0);
        group.Receive(hit, 1, .025f);
    }

    public override void Update()
    {
        static int Held(KeyCode key, KeyCode arrow) => Input.GetKey(key) || Input.GetKey(arrow) ? 1 : 0;
        _move = new(Held(KeyCode.D, KeyCode.Right) - Held(KeyCode.A, KeyCode.Left),
            TopDown ? Held(KeyCode.W, KeyCode.Up) - Held(KeyCode.S, KeyCode.Down) : 0);
        // Keep a click's aim until FixedUpdate consumes its attack, even after release.
        if (!_attack && !_shot) _aim = _move;
        _attack |= Input.GetKeyDown(KeyCode.J);
        _shot |= Input.GetKeyDown(KeyCode.L);
        _jump |= !TopDown && (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.W) || Input.GetKeyDown(KeyCode.Up));
        _dodge |= Input.GetKeyDown(KeyCode.K);
        _block = Input.IsShiftPressed;
        if (AutoPlay && (_move != default || _jump || _attack || _shot || _dodge || _block ||
                         ExternalFlow && Input.GetKeyDown(KeyCode.E)))
            TakeControl();
        ReadPointer();
        if (!ExternalFlow) _retry |= Input.GetKeyDown(KeyCode.R);
    }

    private void TakeControl()
    {
        AutoPlay = false;
        if (_player != null) _player.LockTarget = null;
    }

    public override void FixedUpdate()
    {
        if (Arena is null) return;
        if (_retry)
        {
            _retry = false;
            _shots.Clear();
            Arena.Restart();
        }
        bool fighting = Arena.State == EncounterState2D.Fighting;
        if ((!fighting && !(ExternalFlow && Exploring)) || GasWorld.Current.IsPaused)
        {
            if (_wasControlling)
            {
                _player.Move(default);
                _player.Guard(Guard2D.Open);
                _player.LockTarget = null;
            }
            _wasControlling = false;
            _attack = _shot = _dodge = _jump = false;
            _airTarget = null;
            return;
        }
        _wasControlling = true;
        _shots.Tick(Time.FixedDeltaTime);
        GuidePlayer();
        if (AutoPlay && fighting)
        {
            float nearest = float.PositiveInfinity;
            _player.LockTarget = null;
            for (int i = 1; i < _actors.Count; i++)
            {
                var life = _actors[i].Life;
                if (!life.EnabledInHierarchy || life.Dead) continue;
                float distance = Float2.Distance(life.Transform.Position.XY, _player.Transform.Position.XY);
                if (distance >= nearest) continue;
                nearest = distance;
                _player.LockTarget = life.GetComponent<HitGroup2D>();
            }
            _observe -= Time.FixedDeltaTime;
            _attack = _observe <= 0 && nearest < 2;
            _shot = _observe <= 0 && !_attack && _player.LockTarget is not null;
        }
        _player.Move(_move, _jump);
        _player.Aim(_aim);
        _player.Guard(_block ? Guard2D.Block : Guard2D.Open);
        if (_dodge) _player.Dodge();
        if (_attack || _shot)
        {
            if (_shot) _shotTarget = _airTarget;
            if (_attack && SideScroll && !_player.Attacking)
            {
                var blade = _airTarget.HasValue ? _airTarget.Value - _player.Transform.Position.XY : _player.Facing;
                _player.Pivot!.Transform.LocalEulerAngles = new(0, 0, MathF.Atan2(blade.Y, blade.X) * Maths.Rad2Deg);
            }
            _player.Press(_attack ? 0 : 1);
            _airTarget = null;
        }
        _attack = _shot = _dodge = _jump = false;
    }

    public override void LateUpdate()
    {
        // A director added during Start can receive LateUpdate before its own Start.
        if (Arena is null) return;
        UpdateFighters();
        for (int i = 0; i < _actors.Count; i++)
        {
            var (life, bar) = _actors[i];
            bar.Points[1].X = -.48f + .96f * Math.Clamp(life.Current / life.Maximum, 0, 1);
        }
        for (int i = 0; i < _lights.Length; i++)
        {
            _lights[i].Enabled = i < _shots.ActiveCount;
            if (_lights[i].Enabled) _lights[i].Transform.Position = _shots.ActiveProjectiles[i].Origin;
        }
    }

    private GameObject Wall(Float2 point, Float2 size)
    {
        var wall = Child(_room, "Stone", point);
        wall.LayerIndex = 5;
        wall.AddComponent<BoxCollider2D>().Size = size;
        var extent = size.X >= size.Y ? new Float2(size.X * .5f, 0) : new Float2(0, size.Y * .5f);
        if (!SideScroll) Stroke(wall, -extent, extent, MathF.Min(size.X, size.Y), Slate, -2);
        return wall;
    }

    private static GameObject Child(GameObject root, string name, Float2 xy)
    {
        var node = new GameObject(name);
        node.SetParent(root, false);
        node.Transform.LocalPosition = new(xy.X, xy.Y, 0);
        return node;
    }

    private static EffectRibbon2D Stroke(GameObject parent, Float2 a, Float2 b, float width, Color color, int order)
    {
        var path = Child(parent, "Stroke", default).AddComponent<EffectRibbon2D>();
        path.Mode = RibbonMode2D.Path;
        path.Points = [a, b];
        path.Width = new(width, width);
        path.StartColor = path.EndColor = color;
        path.SortingOrder = order;
        return path;
    }

    private SpriteRenderer SpriteOn(GameObject go, Color tint)
    {
        var sprite = go.AddComponent<SpriteRenderer>();
        if (_disc is not null) sprite.Sprite = _disc;
        sprite.Color = tint;
        return sprite;
    }

    private Sprite CreateDisc()
    {
        byte[] rgba = new byte[32 * 32 * 4];
        for (int y = 0; y < 32; y++)
            for (int x = 0; x < 32; x++)
            {
                float dx = x - 15.5f, dy = y - 15.5f;
                float r = dx * dx + dy * dy;
                if (r > 230) continue;
                int index = 4 * (x + 32 * y);
                rgba[index] = rgba[index + 1] = rgba[index + 2] = (byte)(r is > 115 and < 158 ? 65 : 255);
                rgba[index + 3] = 255;
            }
        var texture = Texture2D.FromRgbaPixels(rgba, 32, 32, srgbSampling: true);
        var sprite = new Sprite { Texture = texture, Rect = new(0, 0, 32, 32), PixelsPerUnit = 32 };
        sprite.BuildQuadGeometry();
        _assets.Add(texture);
        _assets.Add(sprite);
        return sprite;
    }

    public override void OnDispose()
    {
        _shots.Clear();
        if (_room is { IsDisposed: false }) Destroy(_room);
        for (int i = _assets.Count - 1; i >= 0; --i) _assets[i].Dispose();
        base.OnDispose();
    }
}
