// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using Box2D.NET;
using XEngine.Vector;
using XEngine.Tilemaps;

namespace XEngine.Runtime;

public partial class TilemapCollider2D
{
    protected override bool IsOneWayShape(int shapeIndex)
        => _platforms.Contains(shapeIndex) || base.IsOneWayShape(shapeIndex);

    // Box2D has one pre-solve slot per world. Chain its original filter, including
    // PlatformEffector2D, from first platform use until the last such collider is detached.
    private sealed class PlatformFilter(B2WorldId id, b2PreSolveFcn? previous, object? context)
    {
        private static readonly b2PreSolveFcn Callback = Filter;
        private int _users;

        internal static PlatformFilter Acquire(B2WorldId id)
        {
            var world = B2Worlds.b2GetWorldFromId(id);
            if (world.preSolveFcn != Callback || world.preSolveContext is not PlatformFilter filter)
            {
                filter = new PlatformFilter(id, world.preSolveFcn, world.preSolveContext);
                B2Worlds.b2World_SetPreSolveCallback(id, Callback, filter);
            }
            filter._users++;
            return filter;
        }

        internal void Release()
        {
            if (--_users != 0 || !B2Worlds.b2World_IsValid(id)) return;
            var world = B2Worlds.b2GetWorldFromId(id);
            if (world.preSolveFcn == Callback && ReferenceEquals(world.preSolveContext, this))
                B2Worlds.b2World_SetPreSolveCallback(id, previous!, context!);
        }

        private static bool Filter(B2ShapeId a, B2ShapeId b, B2Vec2 point, B2Vec2 normal, object state)
            => ((PlatformFilter)state).Accept(a, b, point, normal);

        private bool Accept(B2ShapeId a, B2ShapeId b, B2Vec2 point, B2Vec2 normal)
        {
            if (previous != null && !previous(a, b, point, normal, context!)) return false;
            return Allows(a, b, point, normal) && Allows(b, a, point, new B2Vec2(-normal.X, -normal.Y));
        }

        private static bool Allows(B2ShapeId shape, B2ShapeId other, B2Vec2 point, B2Vec2 normal)
        {
            if (B2Shapes.b2Shape_GetUserData(shape).oValue is not TilemapCollider2D map ||
                !map._platforms.Contains(shape.index1)) return true;

            var body = B2Shapes.b2Shape_GetBody(shape);
            var velocity = B2Bodies.b2Body_GetLinearVelocity(body);
            var incoming = B2Bodies.b2Body_GetLinearVelocity(B2Shapes.b2Shape_GetBody(other));
            float angle = Maths.Deg2Rad * map.Transform.EulerAngles.Z;
            var (sin, cos) = MathF.SinCos(angle);
            if (normal.Y * cos - normal.X * sin < .01f ||
                (incoming.Y - velocity.Y) * cos - (incoming.X - velocity.X) * sin > .05f) return false;

            // A short jump may turn around inside a thick platform. Accept only
            // contacts at the supporting face, even if the normal already points up.
            var p = B2Bodies.b2Body_GetLocalPoint(body, point);
            var n = B2Bodies.b2Body_GetLocalVector(body, normal);
            var polygon = B2Shapes.b2Shape_GetPolygon(shape);
            float plane = p.X * n.X + p.Y * n.Y + .025f;
            for (int i = 0; i < polygon.count; i++)
            {
                var v = polygon.vertices[i];
                if (v.X * n.X + v.Y * n.Y > plane) return false;
            }
            return true;
        }
    }
}
