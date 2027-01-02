// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using Box2D.NET;
using XEngine.Vector;

namespace XEngine.Runtime;

public sealed partial class Rigidbody2D
{
    public struct SlideMovement
    {
        public int MaxIterations = 4;
        public float SkinWidth = .015f;
        public float SlopeLimit = 45f;
        public float FloorSnapLength;
        public LayerMask LayerMask = LayerMask.Everything;
        public bool UseLayerMask;
        public bool TopDown;
        public bool IgnoreOneWayPlatforms;
        public bool UseSimulationMove;
        internal bool StopOnHit;
        public SlideMovement() { }
    }

    public struct SlideResults
    {
        public Float2 Position;
        public Float2 RemainingVelocity;
        public RaycastHit2D SlideHit;
        public RaycastHit2D SurfaceHit;
        public int IterationsUsed;
        public int HitCount;
        public int ResultsWritten;
        public bool IsOnWall;
        public bool IsOnCeiling;
        public readonly bool IsGrounded => SurfaceHit.Hit;
    }

    /// <summary>Move by velocity times deltaTime. Hits are chronological. A short buffer never limits movement.</summary>
    [HotPath]
    public SlideResults Slide(Float2 velocity, float deltaTime, SlideMovement slideMovement,
        Span<RaycastHit2D> results = default)
    {
        if (GameObject?.Scene?.Physics2D is not { } world || !HasBody || !Simulated || !(deltaTime > 0))
            return new SlideResults { Position = Position };
        return world.Slide(this, velocity, deltaTime, slideMovement, results);
    }

    public SlideResults Slide(Float2 velocity, float deltaTime, Span<RaycastHit2D> results = default)
        => Slide(velocity, deltaTime, new SlideMovement(), results);
}

public sealed partial class PhysicsWorld2D
{
    [HotPath]
    internal Rigidbody2D.SlideResults Slide(Rigidbody2D body, Float2 velocity, float dt,
        in Rigidbody2D.SlideMovement settings, Span<RaycastHit2D> hits)
    {
        if (!float.IsFinite(dt) || !float.IsFinite(velocity.X) || !float.IsFinite(velocity.Y)
            || !PrepareQuery()) return new Rigidbody2D.SlideResults { Position = body.Position };
        var id = body.BodyId;
        var pose = B2Bodies.b2Body_GetTransform(id);
        var start = new Float2(pose.p.X, pose.p.Y);
        var result = new Rigidbody2D.SlideResults { Position = start, RemainingVelocity = velocity };
        var shapes = Shapes(id, ref _sourceShapes);
        _sweep = new Sweep
        {
            IgnoreBody = id, Moving = true, UseMatrix = true, DropThrough = settings.IgnoreOneWayPlatforms,
            Filter = new ContactFilter2D { LayerMask = settings.LayerMask, UseLayerMask = settings.UseLayerMask }
        };

        float skin = MathF.Max(0, settings.SkinWidth);
        float floorCos = MathF.Max(.001f, MathF.Cos(Math.Clamp(settings.SlopeLimit, 0, 90) * Maths.Deg2Rad));
        int iterations = Math.Clamp(settings.MaxIterations, 1, 32);
        Float2 offset = default;
        var motion = velocity * dt;
        for (int i = 0; i < iterations; i++)
        {
            float distance = MathF.Sqrt(Dot(motion, motion));
            if (distance < 1e-6f) break;
            result.IterationsUsed++;
            var direction = motion / distance;
            var hit = SweepMotion(shapes, pose, offset, direction, distance + skin, motion / dt);
            if (!hit.Hit) { offset += motion; break; }

            float travel = Math.Clamp(hit.Distance - skin, 0, distance);
            offset += direction * travel + hit.Normal * _sweep.Recovery;
            motion -= direction * travel;
            var n = hit.Normal;
            bool floor = !settings.TopDown && n.Y >= floorCos;
            if (floor) result.SurfaceHit = hit;
            else if (!settings.TopDown && n.Y <= -floorCos) result.IsOnCeiling = true;
            else result.IsOnWall = true;
            RecordHit(ref result, hit, hits);
            if (settings.StopOnHit) { result.RemainingVelocity = default; break; }

            // A steep uphill face must not turn horizontal input into a climb.
            if (!settings.TopDown && !floor && n.Y > 0 && motion.X * n.X < 0)
            {
                motion.X = 0;
                result.RemainingVelocity.X = 0;
            }
            motion -= n * MathF.Min(0, Dot(motion, n));
            result.RemainingVelocity -= n * MathF.Min(0, Dot(result.RemainingVelocity, n));
        }

        if (!settings.TopDown && !settings.StopOnHit && velocity.Y <= 0 && !result.IsGrounded)
        {
            float probe = skin + MathF.Max(.005f, settings.FloorSnapLength);
            var hit = SweepMotion(shapes, pose, offset, new Float2(0, -1), probe, new Float2(0, -probe / dt));
            if (hit.Hit && hit.Normal.Y >= floorCos)
            {
                offset.Y -= MathF.Max(0, hit.Distance - skin);
                offset += hit.Normal * _sweep.Recovery;
                result.SurfaceHit = hit;
                result.RemainingVelocity -= hit.Normal * MathF.Min(0, Dot(result.RemainingVelocity, hit.Normal));
                RecordHit(ref result, hit, hits);
            }
        }
        _sweep = default;
        result.Position += offset;
        if (offset.X != 0 || offset.Y != 0)
        {
            if (settings.UseSimulationMove) body.MovePosition(result.Position);
            else body.Teleport(result.Position);
        }
        return result;
    }

    private RaycastHit2D SweepMotion(ReadOnlySpan<B2ShapeId> shapes, in B2Transform pose,
        Float2 offset, Float2 direction, float length, Float2 velocity)
    {
        _sweep.Length = length;
        _sweep.Velocity = new B2Vec2(velocity.X, velocity.Y);
        _sweep.Nearest = default;
        _sweep.Recovery = 0;
        var translation = new B2Vec2(direction.X * length, direction.Y * length);
        SweepShapes(shapes, pose, offset, translation, null);
        return _sweep.Nearest;
    }

    private static void RecordHit(ref Rigidbody2D.SlideResults result, RaycastHit2D hit, Span<RaycastHit2D> hits)
    {
        result.SlideHit = hit;
        result.HitCount++;
        if (result.ResultsWritten < hits.Length) hits[result.ResultsWritten++] = hit;
    }
}
