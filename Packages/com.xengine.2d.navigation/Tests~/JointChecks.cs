// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.SceneManagement;
using XEngine.Runtime.Resources;
using XEngine.Vector;

internal static class JointChecks
{
    public static void Run(Action<string, Action> measure)
    {
        Scene.Unload();
        var scene = new Scene();
        Scene.Load(scene);
        var world = scene.Physics2D;
        void Step(int steps = 1)
        {
            for (int i = 0; i < steps; i++) world.Update();
        }
        static void Check(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException("Joint2D: " + reason);
        }
        static bool Near(float actual, float expected, float tolerance = .05f) => MathF.Abs(actual - expected) < tolerance;
        T Make<T>(float x, float y, out Rigidbody2D body) where T : Joint2D, new()
        {
            var go = new GameObject(typeof(T).Name);
            go.Transform.Position = new(x, y, 0);
            var joint = go.AddComponent<T>();
            body = go.GetComponent<Rigidbody2D>()!;
            Check(body is not null, "RequireComponent");
            go.AddComponent<BoxCollider2D>();
            scene.Add(go);
            return joint;
        }

        var rope = Make<DistanceJoint2D>(0, -2, out var bob);
        rope.Distance = 2;
        bob.LinearVelocity = new(2, 0);
        var spring = Make<SpringJoint2D>(5, -3, out var mass);
        spring.ConnectedAnchor = new(5, 0);
        spring.Distance = 1;
        var pin = Make<HingeJoint2D>(10, 0, out var rotor);
        pin.UseLimits = pin.UseMotor = true;
        pin.UpperAngle = 40;
        pin.LowerAngle = -30;
        var slide = Make<SliderJoint2D>(15, 0, out var carriage);
        slide.UseLimits = slide.UseMotor = true;
        slide.MotorSpeed = 3;
        var wheel = Make<WheelJoint2D>(20, 0, out var axle);
        wheel.UseLimits = wheel.UseMotor = true;
        wheel.LowerTranslation = -.3f;
        var weld = Make<FixedJoint2D>(25, 0, out var box);
        box.Rotation = 35;
        Step();
        Check(world.JointCount == 6 && world.ActiveJointCount == 6, "six active constraints");
        Check(mass.Position.Y < -1.2f, "spring is compliant, not a rod");
        Step(119);
        Check(Near(MathF.Sqrt(Float2.DistanceSquared(default, bob.Position)), 2), "pendulum");
        Check(Near(mass.Position.Y, -1, .15f), $"spring equilibrium {mass.Position}");
        Check(Near(rotor.Rotation, 40, 2) && Near(rotor.Position.Y, 0), $"hinge upper {rotor.Rotation}");
        Check(Near(carriage.Position.X, 16) && Near(carriage.Position.Y, 0), $"slider stop {carriage.Position}");
        Check(Near(axle.Position.X, 20) && axle.Position.Y >= -.31f && axle.Position.Y < 0 && axle.AngularVelocity > 1,
            $"wheel travel {axle.Position}, velocity {axle.AngularVelocity}");
        Check(Near(box.Position.Y, 0) && Near(box.Rotation, 35, .5f), "weld initial reference angle");
        pin.MotorSpeed = -120;
        slide.MotorSpeed = -4;
        Step(90);
        Check(Near(rotor.Rotation, -30, 2) && Near(carriage.Position.X, 14), "live motor reversal");
        rope.Distance = 1;
        Step(45);
        Check(Near(MathF.Sqrt(Float2.DistanceSquared(default, bob.Position)), 1), "live length");
        world.DrawDebug(true, true, true);
        slide.DrawGizmosSelected();
        Console.WriteLine("PASS six joints, rest poses, limits, suspension, live edits and draw");

        var listener = box.GameObject.AddComponent<JointListener>();
        weld.BreakForce = .1f;
        Step(4);
        Check(!weld.IsBound && weld.IsBroken && listener.Breaks == 1 && MathF.Abs(weld.ReactionForce.Y) > .1f, "force break once");
        weld.BreakForce = 0;
        weld.Repair();
        Step();
        Check(weld.IsBound && !weld.IsBroken && world.BrokenJointCount == 0, "repair");
        var motorListener = rotor.GameObject.AddComponent<JointListener>();
        motorListener.DisableOnBreak = true;
        pin.UseLimits = false;
        pin.BreakTorque = .001f;
        pin.MotorSpeed = 300;
        Step(4);
        Check(pin.IsBroken, $"torque break (last substep {pin.ReactionTorque} N m)");
        Check(motorListener.Breaks == 1, $"break notifications: {motorListener.Breaks}");
        Check(!pin.Enabled && world.JointCount == 5, $"callback removal: {world.JointCount}");
        slide.Enabled = false;
        Check(!slide.IsBound, "disable");
        slide.Enabled = true;
        Step();
        Check(slide.IsBound, "reenable");

        var support = new GameObject("support");
        support.Transform.Position = new(28, 0, 0);
        var parent = support.AddComponent<Rigidbody2D>();
        parent.BodyType = RigidbodyType2D.Kinematic;
        scene.Add(support);
        weld.ConnectedBody = parent;
        Step();
        float old = box.Position.X;
        parent.Position = new(30, 0);
        Step(50);
        Check(Near(box.Position.X, old + 2), $"connected pose {box.Position}");
        parent.Simulated = false;
        Step();
        Check(!weld.IsBound, "unsimulated end");
        parent.Simulated = true;
        Step();
        Check(weld.IsBound, "simulated again");
        parent.Enabled = false;
        Step();
        Check(!weld.IsBound, "destroyed body handle");
        parent.Enabled = true;
        Step();
        Check(weld.IsBound, "regenerated body handle");
        weld.ConnectedBody = box;
        Step();
        Check(!weld.IsBound, "self-link");
        weld.ConnectedBody = parent;
        Step();
        Check(weld.IsBound, "valid after bad link");
        Console.WriteLine("PASS force/torque breaks, callback removal, repair, reconnect and body rebuild");

        // Never put every body to sleep: alternate the drive on each tick.
        measure("Joint2D mixed world + reverse motor", () =>
        {
            wheel.MotorSpeed = -wheel.MotorSpeed;
            world.Update();
        });
        Check(world.ActiveJointCount == 5 && wheel.IsBound && weld.IsBound, "stable solver");
        Scene.Unload();
        Check(!wheel.IsBound && !weld.IsBound && world.JointCount == 0, "scene disposal");

        scene = new Scene();
        Scene.Load(scene);
        world = scene.Physics2D;
        var linked = Make<HingeJoint2D>(2, 0, out var lever);
        lever.Transform.LocalScale = new(-2, 1, 1);
        linked.AutoConfigureConnectedAnchor = false;
        linked.Anchor = new(1, 0);
        linked.UseLimits = true;
        linked.LowerAngle = -50;
        linked.UpperAngle = 65;
        var post = new GameObject("Post");
        linked.ConnectedBody = post.AddComponent<Rigidbody2D>();
        linked.ConnectedBody.BodyType = RigidbodyType2D.Static;
        scene.Add(post);
        var jointId = linked.Identifier;
        var otherId = linked.ConnectedBody.Identifier;
        var snapshot = Serializer.Serialize(scene);
        Scene.Unload();
        var restored = Serializer.Deserialize<Scene>(snapshot)!;
        Scene.Load(restored);
        world = restored.Physics2D;
        var loaded = restored.FindObjectByIdentifier<HingeJoint2D>(jointId)!;
        var connected = restored.FindObjectByIdentifier<Rigidbody2D>(otherId);
        Check(connected is not null && loaded is not null && ReferenceEquals(loaded.ConnectedBody, connected), "restored body reference");
        Check(loaded!.UseLimits && loaded.LowerAngle == -50 && loaded.UpperAngle == 65 && !loaded.AutoConfigureConnectedAnchor,
            "restored inherited fields");
        Step(75);
        Check(loaded.IsBound && Float2.DistanceSquared(loaded.WorldAnchor, loaded.WorldConnectedAnchor) < .001f, "mirrored local anchor");
        var separate = SceneManager.CreateScene("Local 2D", LocalPhysicsMode.Physics2D);
        var foreign = new GameObject("Foreign");
        var foreignBody = foreign.AddComponent<Rigidbody2D>();
        separate.Add(foreign);
        loaded.ConnectedBody = foreignBody;
        Step();
        Check(!loaded.IsBound && !ReferenceEquals(world, separate.Physics2D), "reject foreign world");
        loaded.ConnectedBody = connected;
        Step();
        Check(loaded.IsBound, "reconnect original world");
        Console.WriteLine("PASS scene round trip, mirrored anchor and local world isolation");

        scene = restored;
        var pair = Make<FixedJoint2D>(40, 0, out var dynamicBody);
        var wall = new GameObject("Wall");
        wall.Transform.Position = new(40.9f, 0, 0);
        var wallBody = wall.AddComponent<Rigidbody2D>();
        wallBody.BodyType = RigidbodyType2D.Static;
        var wallCollider = wall.AddComponent<BoxCollider2D>();
        scene.Add(wall);
        pair.ConnectedBody = wallBody;
        Step(3);
        Check(!dynamicBody.IsTouching(wallCollider), "linked bodies ignore collision by default");
        pair.EnableCollision = true;
        Step(3);
        Check(dynamicBody.IsTouching(wallCollider), "live collision enable");
        world.DrawDebug(false, false, true);
        pair.EnableCollision = false;
        Step(3);
        Check(!dynamicBody.IsTouching(wallCollider), "live collision disable");
        Console.WriteLine("PASS collision filter on/off and contact-only debug draw");
    }
}

public sealed class JointListener : MonoBehaviour
{
    public int Breaks;
    public bool DisableOnBreak;
    public override void OnJointBreak2D(Joint2D joint)
    {
        Breaks++;
        if (DisableOnBreak) joint.Enabled = false;
    }
}
