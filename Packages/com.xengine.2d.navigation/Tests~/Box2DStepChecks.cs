// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using Box2D.NET;

/// <summary>Exercise awake solver paths even after the main probe scene has gone to sleep.</summary>
internal static class Box2DStepChecks
{
    private const float Dt = 1f / 60;

    public static void Run(Action<string, Action> measure, bool large)
    {
        int count = large ? 256 : 16;
        float halfWidth = count * .5f;
        float firstX = .5f - halfWidth;
        var def = B2Types.b2DefaultWorldDef();
        def.enableSleep = false;
        var world = B2Worlds.b2CreateWorld(def);
        try
        {
            measure("Empty world", () => B2Worlds.b2World_Step(world, Dt, 4));
            var anchor = B2Bodies.b2CreateBody(world, B2Types.b2DefaultBodyDef());
            var shape = B2Types.b2DefaultShapeDef();
            shape.enableSensorEvents = true;
            shape.enableContactEvents = true;
            var rotation = B2MathFunction.b2MakeRot(0);
            var floor = B2Geometries.b2MakeOffsetBox(halfWidth + 4, .5f, new B2Vec2(0, -.5f), rotation);
            B2Shapes.b2CreatePolygonShape(anchor, shape, floor);

            var dynamicDef = B2Types.b2DefaultBodyDef();
            dynamicDef.type = B2BodyType.b2_dynamicBody;
            dynamicDef.enableSleep = false;
            dynamicDef.position = new B2Vec2(0, 4);
            dynamicDef.gravityScale = 0;
            var bob = B2Bodies.b2CreateBody(world, dynamicDef);
            var circle = new B2Circle { radius = .25f };
            B2Shapes.b2CreateCircleShape(bob, shape, circle);
            measure("Awake body", () => B2Worlds.b2World_Step(world, Dt, 4));
            Require(B2Bodies.b2Body_IsAwake(bob), "Expected an awake solver");

            var joint = B2Joints.b2DefaultDistanceJointDef();
            joint.@base.bodyIdA = anchor;
            joint.@base.bodyIdB = bob;
            joint.@base.localFrameA.p = new B2Vec2(0, 6);
            joint.length = 2;
            B2Joints.b2CreateDistanceJoint(world, joint);
            B2Bodies.b2Body_SetGravityScale(bob, 1);
            B2Bodies.b2Body_SetLinearVelocity(bob, new B2Vec2(2, 0));

            var bodies = new B2BodyId[count];
            dynamicDef.gravityScale = 1;
            for (int i = 0; i < count; ++i)
            {
                dynamicDef.position = new B2Vec2(firstX + i, 1 + i * (large ? .002f : .05f));
                bodies[i] = B2Bodies.b2CreateBody(world, dynamicDef);
                B2Shapes.b2CreateCircleShape(bodies[i], shape, circle);
            }

            shape.isSensor = true;
            var zone = B2Geometries.b2MakeOffsetBox(halfWidth + 2, .4f, new B2Vec2(0, .3f), rotation);
            var sensor = B2Shapes.b2CreatePolygonShape(anchor, shape, zone);
            int enters = 0;
            for (int i = 0; i < 120; i++)
            {
                B2Worlds.b2World_Step(world, Dt, 4);
                enters += B2Worlds.b2World_GetSensorEvents(world).beginCount;
            }
            Require(enters == count, "Sensor begins missing or duplicated");
            measure($"{count} awake contacts + sensor + distance joint", () => B2Worlds.b2World_Step(world, Dt, 4));
            Require(B2Shapes.b2Shape_GetSensorCapacity(sensor) == count, "Lost sensor visitors");
            foreach (var body in bodies)
            {
                Require(B2Bodies.b2Body_IsAwake(body) && B2Bodies.b2Body_GetContactCapacity(body) > 0,
                    "Expected all resting contacts to remain awake");
                Require(MathF.Abs(B2Bodies.b2Body_GetPosition(body).Y - .25f) < .02f, "Lost floor contact");
            }
            var p = B2Bodies.b2Body_GetPosition(bob);
            Require(MathF.Abs(MathF.Sqrt(p.X * p.X + (p.Y - 6) * (p.Y - 6)) - 2) < .05f, "Joint length drift");

            B2Bodies.b2Body_SetTransform(bodies[0], new B2Vec2(firstX, 3), rotation);
            B2Worlds.b2World_Step(world, Dt, 1);
            var events = B2Worlds.b2World_GetSensorEvents(world);
            Require(events.endCount == 1 && events.beginCount == 0, "Expected a single sensor exit");
            B2Worlds.b2World_Step(world, 0, 1);
            Require(B2Worlds.b2World_GetSensorEvents(world).endCount == 0, "Stale event after paused step");
        }
        finally
        {
            B2Worlds.b2DestroyWorld(world);
        }

        var fresh = B2Worlds.b2CreateWorld(def);
        try
        {
            B2Worlds.b2World_Step(fresh, Dt, 2);
            Require(B2Worlds.b2World_GetContactEvents(fresh).beginCount == 0 &&
                B2Worlds.b2World_GetSensorEvents(fresh).beginCount == 0, "Events leaked across worlds");
        }
        finally
        {
            B2Worlds.b2DestroyWorld(fresh);
        }
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}
