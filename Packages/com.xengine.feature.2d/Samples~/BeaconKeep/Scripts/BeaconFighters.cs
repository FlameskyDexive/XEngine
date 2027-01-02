// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Samples.BeaconKeep;

public sealed partial class TwinArenas2D
{
    private sealed record Fighter(CombatMotor2D Motor, CharacterController2D Mover, HitGroup2D Group,
        SpriteRenderer Body, Animator2D Animator, AnimationClip Idle, AnimationClip Run,
        AnimationClip Jump, AnimationClip Guard);

    private readonly List<Fighter> _fighters = new(4);
    private Sprite[]? _frames;

    // Original PNG coordinates, measured from the top left. Each pose has its own
    // horizontal body anchor and foot line so a long weapon never shifts the actor.
    internal static Sprite[] Slice(Texture2D texture, List<IDisposable> assets, bool walkingOnly = false)
    {
        Sprite Cut(int left, int top, int right, int bottom, int anchor, int feet)
        {
            const float ppu = 148;
            var rect = new SpriteRect(left, 1254 - bottom, right - left, bottom - top);
            var pivot = new Float2((anchor - left) / (float)rect.Width, (bottom - feet + .38f * ppu) / rect.Height);
            var sprite = Sprite.Create(texture, rect, pivot, ppu);
            assets.Add(sprite);
            return sprite;
        }
        Sprite[] walk = [
            Cut(10, 28, 247, 235, 143, 225), Cut(263, 30, 498, 235, 393, 225),
            Cut(503, 30, 748, 235, 637, 225), Cut(754, 30, 996, 235, 887, 225),
            Cut(1001, 30, 1244, 235, 1137, 225)];
        if (walkingOnly) return walk;
        return [
            .. walk,
            Cut(4, 260, 219, 490, 126, 481), Cut(244, 300, 505, 490, 371, 481),
            Cut(510, 315, 752, 490, 626, 481), Cut(759, 264, 990, 451, 878, 442),
            Cut(999, 300, 1210, 490, 1116, 481),
            // Goblin, archer, knight: idle, stride, passing pose, windup, release.
            Cut(10, 538, 241, 728, 131, 712), Cut(258, 545, 497, 728, 378, 713),
            Cut(512, 535, 715, 728, 622, 712), Cut(754, 504, 953, 728, 863, 712),
            Cut(1000, 545, 1249, 728, 1117, 712),
            Cut(23, 755, 225, 964, 123, 951), Cut(260, 755, 481, 964, 367, 951),
            Cut(516, 755, 717, 964, 620, 951), Cut(756, 755, 980, 964, 843, 951),
            Cut(996, 755, 1222, 964, 1094, 951),
            Cut(0, 982, 242, 1230, 119, 1217), Cut(248, 988, 496, 1230, 376, 1217),
            Cut(499, 988, 736, 1230, 618, 1217), Cut(740, 971, 950, 1230, 851, 1217),
            Cut(955, 999, 1254, 1230, 1085, 1217)
        ];
    }

    private AnimationClip Clip(string name, int duration, params (int Tick, int Sprite)[] keys)
    {
        var clip = new AnimationClip { Name = name, Duration = duration / 60f, Wrap = AnimationWrapMode.Once };
        var track = new AnimationClip.SpriteTrack();
        foreach (var key in keys)
            track.Keys.Add(new AnimationClip.SpriteKeyframe(key.Tick / 60f, _frames![key.Sprite]));
        clip.SpriteTracks.Add(track);
        _assets.Add(clip);
        return clip;
    }

    partial void BindFighter(GameObject body, CombatMotor2D motor, CharacterController2D mover,
        Combatant2D combat, HitGroup2D group, Tactic2D? role, ref AnimationClip? strike, ref AnimationClip? shot)
    {
        if (Graphics.IsHeadless) return;
        if (_frames == null)
        {
            var texture = GameResources.Load<Texture2D>("BeaconKeep/Actors");
            if (texture is not { Width: 1254, Height: 1254 })
                throw new InvalidOperationException("Beacon Keep needs the original 1254 × 1254 Resources/BeaconKeep/Actors.png.");
            _frames = Slice(texture, _assets);
        }
        int first = role switch { null => 0, Tactic2D.Archer => 15, Tactic2D.Boss => 20, _ => 10 };
        var renderer = group.FlashSprite!;
        body.Transform.LocalScale = new(1, 1, 1);
        renderer.Color = Color.White;
        renderer.Sprite = _frames[first];
        renderer.FlipX = role != null;
        renderer.SortingOrder = role == null ? 2 : 1;
        var animator = body.AddComponent<Animator2D>();
        animator.PlayAutomatically = false;
        animator.FollowMotion = false;
        animator.Clock = group.Clock;
        combat.Animator = animator;

        var idle = Clip("Idle", 60, (0, first));
        var run = role == null
            ? Clip("Run", 20, (0, 1), (5, 2), (10, 3), (15, 4))
            : Clip("Run", 18, (0, first + 1), (7, first + 2), (13, first));
        run.Wrap = AnimationWrapMode.Loop;
        var jump = role == null ? Clip("Jump", 12, (0, 8)) : run;
        var guard = role == null ? Clip("Guard", 12, (0, 9)) : idle;
        // AttackWindow2D drives these clips at the same 60 Hz as the damage and projectile tracks.
        strike = role == null
            ? Clip("Slash", HeroDuration, (0, 5), (HeroRelease, 6), (HeroRelease + 6, 7), (18, 0))
            : Clip("Strike", EnemyDuration, (0, first + 3), (EnemyRelease, first + 4), (32, first));
        shot = role == null ? Clip("Cast", HeroDuration, (0, 9), (HeroRelease, 6), (14, 0)) : strike;
        _fighters.Add(new Fighter(motor, mover, group, renderer, animator, idle, run, jump, guard));
    }

    partial void UpdateFighters()
    {
        foreach (var f in _fighters)
        {
            if (!f.Motor.EnabledInHierarchy) continue;
            var animator = f.Animator;
            if (!animator.TimelineControlled)
            {
                var pose = f.Group.Guard switch
                {
                    Guard2D.Block or Guard2D.Parry => f.Guard,
                    Guard2D.Invulnerable => f.Jump,
                    _ when !TopDown && !f.Mover.IsGrounded => f.Jump,
                    _ when Float2.LengthSquared(f.Mover.RealVelocity) > .01f => f.Run,
                    _ => f.Idle
                };
                if (!ReferenceEquals(animator.CurrentClip, pose)) animator.Play(pose);
            }
            float x = f.Motor.Facing.X;
            if (MathF.Abs(x) > .001f) f.Body.FlipX = x < 0;
            // SpriteRenderer mirrors the UVs about the rectangle centre. Keep the
            // authored, off-centre pivot over the collider when facing left.
            float offset = f.Body.FlipX && f.Body.DisplayedSprite is { } frame
                ? (2 * frame.Pivot.X - 1) * frame.SizeInUnits.X : 0;
            if (f.Body.Transform.LocalPosition.X != offset)
                f.Body.Transform.LocalPosition = new(offset, 0, 0);
        }
    }
}
