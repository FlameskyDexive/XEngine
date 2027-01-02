// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.CameraRig;
using XEngine.GAS;
using XEngine.Runtime;
using XEngine.Runtime.ParticleSystem;
using XEngine.Runtime.ParticleSystem.Modules;
using XEngine.Runtime.Resources;
using XEngine.Vector;

/// <summary>Attach to an orthographic camera in an empty Renderer2D scene. J slash, K evade, L shoot, Space jump or discharge.</summary>
[RequireComponent(typeof(Camera))]
[AddComponentMenu("Samples/Blade and Spark 2D")]
public sealed class BladeAndSpark2D : MonoBehaviour
{
    /// <summary>False selects the side-scrolling practice room. True opens the overhead arena.</summary>
    public bool TopDown;
    private readonly List<IDisposable> _assets = new();
    private readonly GasProjectileRunner _shots = new();
    private readonly GasProjectileDef _bolt = new();
    private readonly HitGroup2D[] _bots = new HitGroup2D[4];
    private readonly EffectRibbon2D[] _arcs = new EffectRibbon2D[4];
    private readonly GameObject[] _orbs = new GameObject[12];
    private readonly int[] _life = new int[4];
    private readonly string[] _moves = ["Cut", "Reverse", "Finisher"];
    private GameObject _room = null!, _hero = null!, _aim = null!;
    private CharacterController2D _mover = null!;
    private AbilitySystemComponent _asc = null!;
    private Combatant2D _fighter = null!;
    private Sprite _disc = null!;
    private Float2 _input, _direction = new(1,0);
    private float _vertical, _dash, _zap, _ready;
    private bool _attack;
    private bool _jump, _evade, _shoot;
    private int _marks;
    /// <summary>Number of accepted target contacts in the current run.</summary>
    public int Score => _marks;

    public override void Start()
    {
        Camera camera = GetComponent<Camera>()!;
        camera.ProjectionMode = Camera.ProjectionType.Orthographic;
        camera.OrthographicSize = 8;
        camera.ClearFlags = CameraClearFlags.SolidColor;
        camera.ClearColor = new(.021f,.037f,.084f,1);
        Transform.Position = new(0,0,-10);
        Transform.Forward = Float3.UnitZ;
        _room = new GameObject(TopDown ? "Capacitor garden" : "Forge bridge");
        if (!Graphics.IsHeadless) _disc = Disc();
        var sun = _room.AddComponent<Light2D>();
        sun.LightType = Light2DType.Global;
        sun.Color = new(.56f,.65f,.86f,1);
        for (int y = -3; y <= 3; ++y)
            Line(_room, new(-7,y), new(7,y), .012f, new(.062f,.12f,.19f,1), -5);
        Wall(new(0,-3.35f), new(13,.5f));
        Wall(new(-6,0), new(.4f,7));
        Wall(new(6,0), new(.4f,7));
        if (TopDown)
        {
            Wall(new(0,3.35f), new(13,.5f));
            Wall(new(1,1.5f), new(1.3f,.35f));
            Wall(new(-1,-1.5f), new(1.3f,.35f));
        }
        else Wall(new(-3.8f,-1.1f), new(2,.25f));

        _hero = Child(_room, "Pilot", new(-1.7f,TopDown ? 0 : -2.5f));
        var receiver = Actor(_hero, 1, new(.09f,.85f,1,1));
        _asc = _hero.GetComponent<AbilitySystemComponent>()!;
        _mover = _hero.GetComponent<CharacterController2D>()!;
        _aim = Child(_hero, "Facing", Float2.Zero);
        var wrist = Child(_aim, "Wrist", new(.14f,0));
        var bone = wrist.AddComponent<Bone2D>();
        bone.Length = 2.45f;
        var tip = Child(wrist, "Tip", new(bone.Length,0));
        Line(wrist, new(-.15f,0), new(bone.Length,0), .085f, new(.38f,1,1,1), 3);
        var glow = tip.AddComponent<Light2D>();
        glow.OuterRadius = 4;
        glow.Color = new(.04f,.75f,1,1);
        var trail = wrist.AddComponent<EffectRibbon2D>();
        trail.Mode = RibbonMode2D.Slash;
        trail.EndSocket = tip;
        trail.EndOffset = Float2.Zero;
        trail.StartColor = new(.32f,1,1,.9f);
        trail.EndColor = new(.18f,.3f,1,0);
        trail.MaxSegmentLength = .12f;
        trail.TeleportDistance = 4;
        trail.Lifetime = .17f;
        trail.Samples = 96;
        trail.Clock = receiver.Clock;
        trail.Emitting = false;
        var box = _hero.AddComponent<Hitbox2D>();
        box.Hilt = wrist;
        box.Tip = tip;
        box.Radius = .15f;
        var animator = _hero.AddComponent<Animator2D>();
        animator.PlayAutomatically = animator.FollowMotion = false;
        animator.Clock = receiver.Clock;
        _fighter = _hero.AddComponent<Combatant2D>();
        _fighter.Receiver = receiver;
        _fighter.Weapon = box;
        _fighter.Animator = animator;
        _fighter.Slash = trail;
        _fighter.Burst = Burst(_hero);
        _fighter.Burst.EmissionBone = bone;
        _fighter.Burst.BoneOffset = new(bone.Length,0);
        _fighter.Burst.Clock = receiver.Clock;

        for (int i = 0; i < _bots.Length; ++i)
        {
            Float2 p = TopDown ? new Float2(i % 2 == 0 ? .25f : 3.6f, i < 2 ? -.8f : 2.1f)
                : new Float2(.25f + i * 1.35f,-2.5f);
            var bot = Child(_room, "Relay " + (i+1), p);
            _bots[i] = Actor(bot, 2, new(1,.24f,.13f,1));
            _bots[i].Hit += ScoreHit;
            _life[i] = 3;
            var arc = Child(_room, "Arc", Float2.Zero).AddComponent<EffectRibbon2D>();
            arc.Mode = RibbonMode2D.Lightning;
            arc.Emitting = false;
            arc.EndSocket = bot;
            arc.EndOffset = Float2.Zero;
            arc.Samples = 14;
            arc.Width = new(.065f,.018f);
            arc.SortingOrder = 4;
            _arcs[i] = arc;
        }
        for (int i = 0; i < _orbs.Length; ++i)
        {
            var go = Child(_room, "Spark", Float2.Zero);
            go.Transform.LocalScale = new(.28f,.28f,1);
            Sprite(go, new(.5f,1,.72f,1));
            go.Enabled = false;
            _orbs[i] = go;
        }
        _bolt.UseXY = _bolt.Continuous2D = _bolt.DestroyOnImpact = true;
        _bolt.MoveMode = TopDown ? GasProjectileMoveMode.Homing : GasProjectileMoveMode.Linear;
        _bolt.TotalLifetimeSeconds = _bolt.DamageEndSeconds = 1.2f;
        _bolt.MoveSpeed = 18;
        _bolt.TurnRateDegPerSec = 260;
        _bolt.TargetCatcher = new CatchCircle2D { Radius = .14f };
        _bolt.Walls2D.SetLayer(5);
        _bolt.Bounces2D = 1;
        _bolt.OnTarget2D = OnBolt;
        GameObject.Scene!.Add(_room);
        for (int i = 0; i < 3; ++i) Grant(i);
    }

    private void Grant(int stage)
    {
        float sign = stage == 1 ? -1 : 1;
        var clip = new AnimationClip { Name = _moves[stage], Duration = .5f, Wrap = AnimationWrapMode.Once };
        clip.Bones.Add(new()
        {
            BoneName = "Facing/Wrist",
            RotX = new([new(0,0)]), RotY = new([new(0,0)]),
            RotZ = new([new(0,0), new(.1f,.8f*sign), new(.25f,-.8f*sign), new(.5f,0)]),
            RotW = new([new(0,1), new(.1f,.6f), new(.25f,.6f), new(.5f,1)])
        });
        _assets.Add(clip);
        var skill = new TimelineAbility(_moves[stage], 30, 60);
        skill.Tracks.Add(new OngoingTaskTrack { Clips = { new OngoingTaskClip
        {
            EndFrame = 30, Task = new AttackWindow2D
            {
                Animation = clip, Start = 6, End = 16, ComboStart = 16, ComboEnd = 28,
                ComboInput = 0, NextCombo = _moves[(stage+1)%3],
                CancelStart = 14, CancelEnd = 30, Burst = 6, InvincibleEnd = stage == 2 ? 9 : 0
            }
        } } });
        _asc.GrantAbility(skill, inputId: stage);
    }

    private HitGroup2D Actor(GameObject actor, int team, Color tint)
    {
        actor.AddComponent<CircleCollider2D>().Radius = .45f;
        actor.AddComponent<Rigidbody2D>().BodyType = RigidbodyType2D.Kinematic;
        actor.AddComponent<CharacterController2D>().MotionMode = TopDown ? CharacterMotionMode2D.TopDown : CharacterMotionMode2D.Platformer;
        actor.AddComponent<AbilitySystemComponent>().UpdateMode = GasUpdateMode.FixedUpdate;
        var group = actor.AddComponent<HitGroup2D>();
        group.Team = team;
        group.Clock = actor.AddComponent<ActionClock2D>();
        group.FlashSprite = Sprite(actor == _hero ? actor : Child(actor, "Body", Float2.Zero), tint);
        group.Sparks = Burst(_room);
        group.Shake = actor.AddComponent<CameraRigImpulseSource>();
        group.Shake.DefaultVelocity = new(.11f,-.08f,0);
        var lamp = Child(_room,"Impact",Float2.Zero).AddComponent<Light2D>();
        lamp.OuterRadius = 2;
        lamp.Enabled = false;
        group.FlashLight = lamp;
        actor.AddComponent<Hurtbox2D>().Group = group;
        return group;
    }

    private ParticleSystemComponent Burst(GameObject parent)
    {
        var ps = Child(parent,"Burst",Float2.Zero).AddComponent<ParticleSystemComponent>();
        ps.PlayOnEnable = false;
        ps.SimulationSpace = SimulationSpace.World;
        ps.Emission.RateOverTime = new(0);
        ps.Emission.Shape = EmissionShape.Circle;
        ps.Emission.ShapeUsesZAxis = true;
        ps.Emission.Radius = 0;
        ps.Initial.StartSpeed = new(4);
        ps.Initial.StartLifetime = new(.55f);
        ps.Initial.StartSize = new(.075f);
        ps.Initial.GravityModifier = TopDown ? 0 : 1;
        ps.Collision.Enabled = true;
        ps.Collision.Mode = CollisionMode.World2D;
        ps.Collision.CollidesWith = _walls;
        ps.MaxParticles = 96;
        ps.SortingOrder = 5;
        return ps;
    }

    private LayerMask _walls;
    private void Wall(Float2 location, Float2 size)
    {
        _walls.SetLayer(5);
        var wall = Child(_room, "Bumper",location);
        wall.LayerIndex = 5;
        wall.AddComponent<BoxCollider2D>().Size = size;
        bool horizontal = size.X > size.Y;
        var end = horizontal ? new Float2(size.X/2,0) : new Float2(0,size.Y/2);
        Line(wall,-end,end,horizontal ? size.Y : size.X,new(.075f,.26f,.39f,1),-2);
    }

    private static GameObject Child(GameObject root, string name, Float2 xy)
    {
        var obj = new GameObject(name);
        obj.SetParent(root,false);
        obj.Transform.LocalPosition = new(xy.X,xy.Y,0);
        return obj;
    }

    private static void Line(GameObject parent, Float2 from, Float2 to, float width, Color color, int order)
    {
        var path = Child(parent,"Stroke",Float2.Zero).AddComponent<EffectRibbon2D>();
        path.Mode = RibbonMode2D.Path;
        path.Points = [from,to];
        path.Width = new(width,width);
        path.StartColor = path.EndColor = color;
        path.SortingOrder = order;
    }

    private SpriteRenderer Sprite(GameObject go, Color color)
    {
        var sr = go.AddComponent<SpriteRenderer>();
        if (_disc is not null) sr.Sprite = _disc;
        sr.Color = color;
        return sr;
    }

    private Sprite Disc()
    {
        byte[] pixels = new byte[32*32*4], normals = new byte[pixels.Length];
        for (int y = 0; y < 32; ++y)
        for (int x = 0; x < 32; ++x)
        {
            float u = (x - 15.5f)/15, v = (y - 15.5f)/15, z = 1-u*u-v*v;
            if (z < 0) continue;
            int i = (y*32+x)*4;
            byte value = (byte)(z is > .13f and < .32f || (y is >= 14 and <= 17 && x is > 12 and < 27) ? 43 : 255);
            pixels[i] = pixels[i+1] = pixels[i+2] = value;
            pixels[i+3] = normals[i+3] = 255;
            normals[i] = (byte)(128 + u*127);
            normals[i+1] = (byte)(128 + v*127);
            normals[i+2] = (byte)(128 + MathF.Sqrt(z)*127);
        }
        var tex = Texture2D.FromRgbaPixels(pixels,32,32,srgbSampling:true);
        var map = Texture2D.FromRgbaPixels(normals,32,32,srgbSampling:false);
        var disc = new Sprite { Texture = tex, Rect = new(0,0,32,32), PixelsPerUnit = 32 };
        disc.SecondaryTextures["_NormalMap"] = map;
        disc.BuildQuadGeometry();
        _assets.Add(tex);
        _assets.Add(map);
        _assets.Add(disc);
        return disc;
    }

    private void ScoreHit(HitResult2D hit)
    {
        if (hit.Guard != Guard2D.Open) return;
        ++_marks;
        int i = Array.IndexOf(_bots, hit.Target);
        if (i < 0) return;
        if (--_life[i] <= 0) _life[i] = 3;
        float scale = .7f + .1f * _life[i];
        hit.Target.FlashSprite!.GameObject.Transform.LocalScale = new(scale,scale,1);
    }

    private void OnBolt(GasProjectileSpec shot, IAbilitySystemComponent target)
    {
        if (target.OwnerGameObject?.GetComponent<HitGroup2D>() is { } victim)
            Strike(victim, shot.Forward.XY);
    }

    private void Strike(HitGroup2D victim, Float2 direction)
    {
        var hit = new HitResult2D(_fighter.Receiver!,victim,victim.Transform.Position.XY,-direction,victim.Guard,0,0);
        victim.Receive(in hit, 2, .035f);
    }

    private int Nearest(Float2 origin, int excluded)
    {
        int best = -1;
        float distance = float.MaxValue;
        for (int i = 0; i < _bots.Length; ++i)
        {
            float d = Float2.DistanceSquared(origin,_bots[i].Transform.Position.XY);
            if ((excluded & (1 << i)) != 0 || d >= distance) continue;
            best = i;
            distance = d;
        }
        return best;
    }

    public override void Update()
    {
        if (_hero is null) return;
        _input = new((Input.GetKey(KeyCode.D) ? 1 : 0) - (Input.GetKey(KeyCode.A) ? 1 : 0),
            TopDown ? (Input.GetKey(KeyCode.W) ? 1 : 0) - (Input.GetKey(KeyCode.S) ? 1 : 0) : 0);
        _attack |= Input.GetKeyDown(KeyCode.J);
        _jump |= Input.GetKeyDown(KeyCode.Space);
        _evade |= Input.GetKeyDown(KeyCode.K);
        _shoot |= Input.GetKeyDown(KeyCode.L);
    }

    public override void FixedUpdate()
    {
        if (_hero is null) return;
        float dt = Time.FixedDeltaTime;
        _shots.Tick(dt);
        if ((_zap -= dt) <= 0)
            for (int i = 0; i < _arcs.Length; i++) _arcs[i].Emitting = false;
        _ready -= dt;
        if (_asc.HitStopRemaining > 0) return;
        if (_input != Float2.Zero && _fighter.Frame < 0)
        {
            _direction = _input / Float2.Length(_input);
            _aim.Transform.LocalEulerAngles = new(0,0,MathF.Atan2(_direction.Y,_direction.X)*Maths.Rad2Deg);
        }
        if (_evade && (_fighter.Frame < 0 || _fighter.CanCancel) && _dash <= 0)
        {
            _asc.Abilities.CancelAllAbilities();
            _dash = .13f;
        }
        _evade = false;
        _fighter.Receiver!.Guard = _dash > 0 ? Guard2D.Invulnerable : Guard2D.Open;
        if (_attack && _dash <= 0) _asc.Abilities.TryTriggerInput(0);
        _attack = false;
        Float2 move = _dash > 0 ? _direction * 13 : _input * (4 / MathF.Max(1,Float2.Length(_input)));
        _dash -= dt;
        if (!TopDown)
        {
            if (_mover.IsGrounded) _vertical = _jump ? 9 : 0;
            _vertical -= 18*dt;
            move.Y = _vertical;
        }
        _mover.Move(move*dt,dt);
        if (_mover.IsOnCeiling) _vertical = 0;
        Float3 pos = _hero.Transform.Position;
        if (_shoot && _ready <= 0 && _shots.ActiveCount < _orbs.Length)
        {
            var target = _bots[Nearest(pos.XY,0)];
            _shots.Spawn(_asc,_bolt,pos,new Float3(_direction.X,_direction.Y,0),
                target: target.GetComponent<AbilitySystemComponent>());
            _ready = .18f;
        }
        if (_jump && TopDown && _ready <= 0)
        {
            GameObject start = _hero;
            int visited = 0;
            for (int i = 0; i < _arcs.Length; ++i)
            {
                int next = Nearest(start.Transform.Position.XY,visited);
                var target = _bots[next];
                Float2 diff = target.Transform.Position.XY - start.Transform.Position.XY;
                if (Float2.Length(diff) > 4.5f) break;
                _arcs[i].StartSocket = start;
                _arcs[i].EndSocket = target.GameObject;
                _arcs[i].Emitting = true;
                Strike(target,diff / MathF.Max(.001f, Float2.Length(diff)));
                start = target.GameObject;
                visited |= 1 << next;
            }
            _zap = .2f;
            _ready = .7f;
        }
        _jump = _shoot = false;
    }

    public override void LateUpdate()
    {
        if (_hero is null) return;
        for (int i = 0; i < _orbs.Length; ++i)
        {
            _orbs[i].Enabled = i < _shots.ActiveCount;
            if (_orbs[i].Enabled) _orbs[i].Transform.Position = _shots.ActiveProjectiles[i].Origin;
        }
        CameraRigImpulseManager.Advance(Time.DeltaTime);
        Float3 home = new(0,0,-10);
        CameraRigImpulseManager.Evaluate(home,1,true,out Float3 kick,out _);
        Transform.Position = home + kick;
    }

    public override void OnDispose()
    {
        _shots.Clear();
        if (_room is { IsDisposed:false }) Destroy(_room);
        for (int i = _assets.Count-1; i >= 0; --i) _assets[i].Dispose();
        _assets.Clear();
        base.OnDispose();
    }
}
