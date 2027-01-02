// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Box2D.NET;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Tilemaps;
using XEngine.Vector;

Application.IsPlaying = true;
Time.TimeStack.Push(new TimeData());
try
{
    Console.WriteLine($"{RuntimeInformation.FrameworkDescription}, {RuntimeInformation.RuntimeIdentifier}, server GC {System.Runtime.GCSettings.IsServerGC}");
    if (Array.IndexOf(args, "--joints") >= 0)
    {
        JointChecks.Run(Measure);
        return;
    }
    var scene = new Scene();
    Scene.Load(scene);
    BoxCollider2D Block(float x, float y, float w, float h, bool sensor = false)
    {
        var obj = new GameObject("Block");
        obj.Transform.Position = new Float3(x, y, 0);
        var shape = obj.AddComponent<BoxCollider2D>();
        shape.Size = new Float2(w, h);
        shape.IsTrigger = sensor;
        scene.Add(obj);
        return shape;
    }

    var actor = new GameObject("Actor");
    var box = actor.AddComponent<BoxCollider2D>();
    var controller = actor.AddComponent<CharacterController2D>();
    var body = actor.GetComponent<Rigidbody2D>()!;
    scene.Add(actor);
    var hits = new RaycastHit2D[4];
    var obstacle = Block(3, 0, 1, 12);
    var sensor = Block(1.5f, 0, .2f, 1, true);
    var far = Block(7, 0, 1, 1);
    Check(body.BodyType == RigidbodyType2D.Kinematic && ReferenceEquals(box.AttachedRigidbody, body), "body setup");
    Check(Near(box.Distance(obstacle).Distance, 2) && Near(obstacle.ClosestPoint(default).X, 2.5f), "distance and closest");
    Check(box.Cast(new Float2(1, 0), default(ContactFilter2D), hits, 10) == 2 && ReferenceEquals(hits[0].Collider, obstacle)
        && ReferenceEquals(hits[1].Collider, far) && Near(hits[0].Distance, 2), "sorted cast");
    Check(body.Cast(new Float2(1, 0), ContactFilter2D.NoFilter, hits.AsSpan(0, 1), 10) == 1
        && ReferenceEquals(hits[0].Collider, sensor), "nearest trigger");
    var filter = new ContactFilter2D();
    filter.SetNormalAngle(170, 190);
    Check(Physics2D.CapsuleCast(default, new(1, 2), CapsuleDirection2D.Vertical, 0, new(1, 0), filter, hits, 10) == 2
        && ReferenceEquals(hits[0].Collider, obstacle), "capsule cast");
    filter.SetDepth(-.1f, .1f);
    Check(Physics2D.Raycast(new(.75f, 0), new(1, 0), filter, hits, 10) == 2
        && Physics2D.Linecast(new(.75f, 0), new(5, 0), filter, hits) == 1
        && Physics2D.BoxCast(new(.75f, 0), new(.1f, .1f), 0, new(1, 0), filter, hits, 10) == 2
        && Physics2D.CircleCast(new(.75f, 0), .1f, new(1, 0), filter, hits.AsSpan(0, 1), 10) == 1
        && ReferenceEquals(hits[0].Collider, obstacle), "filtered casts");
    filter.SetDepth(1, 2);
    Check(Physics2D.Raycast(new(.75f, 0), new(1, 0), filter, hits, 10) == 0, "depth");
    filter.SetLayerMask(LayerMask.Nothing);
    Check(body.Cast(new(1, 0), filter, hits, 10) == 0, "empty layer mask");
    Check(controller.MoveAndCollide(new(50, 1), out var hit) && ReferenceEquals(hit.Collider, obstacle)
        && Near(body.Position.X, 2) && body.Position.Y < .1f, "first hit only");
    body.Position = new(2, 0);
    controller.Move(new(2, 0));
    Check(controller.IsOnWall && Near(body.Position.X, 2), "flush start");
    body.Position = new(2.1f, 0);
    Check(Near(box.Distance(obstacle).Distance, -.1f), "signed overlap");
    controller.Move(new(2, 0));
    Check(controller.IsOnWall && Near(body.Position.X, 2), "recover overlap");
    controller.Move(new(0, 1));
    controller.Move(new(-1, 0));
    Check(Near(body.Position.X, 1) && Near(body.Position.Y, 1), "tangent and outward motion");
    body.Position = default;
    controller.Velocity = new(6, 2);
    controller.MoveAndSlide(1, hits.AsSpan(0, 1));
    Check(controller.IsOnWall && Near(body.Position.X, 2) && Near(body.Position.Y, 2)
        && Near(controller.Velocity.X, 0), "wall slide");

    var floor = Block(-4, -2, 14, 1);
    body.Position = default;
    controller.Move(new(5, -3), hits.AsSpan(0, 1));
    Check(controller.IsGrounded && controller.IsOnWall && controller.SlideCount == 2
        && controller.LastSlide.ResultsWritten == 1, "corner with short span");
    body.Position = new(-3, 0);
    controller.Move(new(0, -4));
    Check(ReferenceEquals(controller.GroundCollider, floor) && Near(body.Position.Y, -1), "land");
    floor.Transform.Position += new Float3(.25f, -.06f, 0);
    controller.Move(default);
    Check(Near(body.Position.X, -2.75f) && Near(body.Position.Y, -1.06f) && controller.IsGrounded, "moving floor");
    controller.FollowMovingPlatforms = false;
    floor.Transform.Position += new Float3(0, -.08f, 0);
    controller.Move(default);
    Check(controller.IsGrounded && Near(body.Position.Y, -1.14f), "floor snap");
    Block(-3, 2, 3, 1);
    controller.Move(new(0, 4));
    Check(controller.IsOnCeiling && !controller.IsGrounded && Near(body.Position.Y, 1), "jump and ceiling");

    var platform = Block(-12, 0, 4, .3f);
    platform.GameObject.AddComponent<PlatformEffector2D>();
    body.Position = new(-12, -2);
    controller.Move(new(0, 4));
    Check(Near(body.Position.Y, 2), "one-way from below");
    controller.Move(new(0, -4));
    Check(ReferenceEquals(controller.GroundCollider, platform), "one-way from above");
    controller.DropThrough();
    controller.Move(new(0, -2));
    Check(!controller.IsGrounded && body.Position.Y < -1, "drop through");

    var tiles = new GameObject("Tiles");
    var map = tiles.AddComponent<Tilemap>();
    var tileCollider = tiles.AddComponent<TilemapCollider2D>();
    tileCollider.Rules.Add(new TileCollisionRule { Id = 1, OneWay = true });
    map.SetCell(-21, 0, 1);
    map.SetCell(-23, 0, 2);
    scene.Add(tiles);
    controller.DropThrough(0);
    body.Position = new(-20.5f, -1);
    controller.Move(new(0, 4));
    Check(Near(body.Position.Y, 3), "one-way tile");
    controller.Move(new(0, -4));
    Check(ReferenceEquals(controller.GroundCollider, tileCollider), "land on tile");
    controller.DropThrough();
    body.Position = new(-22.5f, -1);
    controller.Move(new(0, 4));
    Check(controller.IsOnCeiling && Near(body.Position.Y, -.5f), "solid sibling tile");

    var ramp = Block(-32, 0, 8, .5f);
    ramp.Transform.EulerAngles = new(0, 0, 30);
    controller.DropThrough(0);
    controller.SlopeLimit = 45;
    body.Position = new(-32, 3);
    controller.MoveAndCollide(new(0, -5), out _);
    Check(controller.IsGrounded && controller.GroundNormal.Y > .8f, "walkable ramp");
    controller.SlopeLimit = 20;
    body.Position = new(-32, 3);
    controller.MoveAndCollide(new(0, -5), out _);
    Check(!controller.IsGrounded && controller.IsOnWall, "steep ramp");
    Console.WriteLine("Casts, distances, movement, platforms and slopes passed");

    var layer = new GameObject("Grid");
    layer.Transform.Position = new(20, 0, 0);
    var grid = layer.AddComponent<NavigationGrid2D>();
    grid.Size = new(5, 3);
    scene.Add(layer);
    var npc = new GameObject("Agent");
    npc.Transform.Position = new(20.5f, 1.5f, 8);
    npc.AddComponent<BoxCollider2D>().Size = new(.6f, .6f);
    npc.AddComponent<CharacterController2D>();
    var agent = npc.AddComponent<NavMeshAgent2D>();
    agent.Grid = grid;
    agent.Speed = 12;
    scene.Add(npc);
    Check(Math.Abs(agent.EffectiveRadius - .315f) < .0001f, "detect actor footprint and skin width");
    var destination = grid.GetCellCenterWorld(4, 1);
    var door = Block(22.5f, 1.5f, .9f, .9f);
    Span<Int2> path = stackalloc Int2[8];
    Check(agent.CalculatePath(destination, path[..2]) == -5 && agent.CalculatePath(destination, path) == 5
        && path[0] == new Int2(0, 1) && path[4] == new Int2(4, 1), "span path");
    Check(agent.SetDestination(destination), "destination");
    bool blocked = false, detour = false;
    for (int i = 0; i < 100 && agent.HasPath; i++)
    {
        agent.FixedUpdate();
        blocked |= agent.IsBlocked && ReferenceEquals(agent.LastHit.Collider, door);
        detour |= Math.Abs(npc.Transform.Position.Y - 1.5f) > .8f;
    }
    Check(blocked && detour && !agent.HasPath && Near(npc.Transform.Position.X, 24.5f)
        && npc.Transform.Position.Z == 8, "dynamic detour");
    npc.GetComponent<Rigidbody2D>()!.Position = new(20.5f, 1.5f);
    agent.AutoRepath = false;
    agent.SetDestination(destination);
    for (int i = 0; i < 32; i++) agent.FixedUpdate();
    Check(agent.IsBlocked && agent.HasPath && agent.RemainingDistance > 2 && Near(agent.Velocity.X, 0), "blocked route");
    door.Transform.Position += new Float3(0, 4, 0);
    for (int i = 0; i < 32; i++) agent.FixedUpdate();
    Check(!agent.HasPath && Near(npc.Transform.Position.X, 24.5f), "resume after door opens");
    Console.WriteLine("Span path, detour and blocked route passed");

    var capsuleActor = new GameObject("Default capsule");
    capsuleActor.Transform.Position = new(-3, .5f, 1);
    capsuleActor.AddComponent<CircleCollider2D>().IsTrigger = true;
    var capsule = capsuleActor.AddComponent<CharacterController2D>();
    scene.Add(capsuleActor);
    capsule.Move(new(0, -4));
    Check(capsuleActor.GetComponent<CapsuleCollider2D>() is not null && capsule.IsGrounded, "automatic capsule");

    var falling = new GameObject("Dynamic");
    falling.Transform.Position = new(-42, .45f, 0);
    var dynamicBody = falling.AddComponent<Rigidbody2D>();
    var dynamicBox = falling.AddComponent<BoxCollider2D>();
    var listener = falling.AddComponent<ProbeListener>();
    scene.Add(falling);
    var baseBox = Block(-42, -.5f, 3, 1);
    var area = Block(-42, 0, 2, 2, true);
    var contacts = new ContactPoint2D[2];
    int entered = 0;
    dynamicBox.CollisionEnter += _ => entered++;
    for (int i = 0; i < 5; i++) scene.Physics2D.Update();
    Check(entered == 1 && listener.Enter == 1 && listener.Stay > 0 && listener.TriggerEnter == 1
        && listener.TriggerStay > 0, "event and callback");
    Check(dynamicBox.IsTouching(baseBox) && dynamicBody.IsTouching(area) && baseBox.IsTouchingLayers(LayerMask.Everything)
        && dynamicBox.GetContacts(contacts) > 0 && contacts[0].Normal.Y > .9f && ReferenceEquals(contacts[0].OtherCollider, baseBox)
        && dynamicBody.GetContacts(contacts) > 0, "contacts");
    Check(Physics2D.GetContacts(baseBox, dynamicBox, contacts) > 0 && contacts[0].Normal.Y < -.9f
        && ReferenceEquals(contacts[0].Collider, baseBox) && Physics2D.GetContacts(dynamicBox, obstacle, contacts) == 0,
        "pair and reversed normal");
    Measure("GetContacts + IsTouching", () => { dynamicBody.GetContacts(contacts); dynamicBox.IsTouching(baseBox); });
    // Require zero independently at both layers. The original backend allocated
    // 408 B per settled step, which must never become a moving acceptance threshold.
    var id = (B2WorldId)typeof(PhysicsWorld2D).GetProperty("WorldId", BindingFlags.Instance | BindingFlags.NonPublic)!
        .GetValue(scene.Physics2D)!;
    Measure("Box2D.NET step only",
        () => B2Worlds.b2World_Step(id, Time.FixedDeltaTime, scene.Physics2D.SubstepCount));
    int stays = listener.Stay;
    Measure("Full physics step + collision and trigger stay", scene.Physics2D.Update);
    Check(listener.Stay > stays, "stay callbacks during measurement");
    dynamicBody.Position = new(-42, 6);
    for (int i = 0; i < 3; i++) scene.Physics2D.Update();
    Check(listener.Exit == 1 && listener.TriggerExit == 1, "contact exits");

    controller.MotionMode = CharacterMotionMode2D.TopDown;
    Measure("body cast + capsule + distance", () =>
    {
        body.Cast(new(1, 0), hits, 60);
        Physics2D.CapsuleCastNonAlloc(default, new(1, 2), CapsuleDirection2D.Vertical, 0, new(1, 0), hits, 10);
        box.Distance(obstacle);
    });
    Measure("reset + slide into wall", () =>
    {
        body.Position = default;
        controller.Move(new(5, 1), hits);
    });
    Measure("A* + agent move", () =>
    {
        Span<Int2> route = stackalloc Int2[8];
        bool right = npc.Transform.Position.X < 22;
        var end = grid.GetCellCenterWorld(right ? 4 : 0, 1);
        agent.CalculatePath(end, route);
        agent.SetDestination(end);
        agent.FixedUpdate();
    });
    NavigationChecks.Run(scene);
    Box2DStepChecks.Run(Measure, Array.IndexOf(args, "--large") >= 0);
    JointChecks.Run(Measure);
    Console.WriteLine("PhysicsProbe passed");
}
finally
{
    Scene.Unload();
    Time.TimeStack.Pop();
    Application.IsPlaying = false;
}

static bool Near(float a, float b) => MathF.Abs(a - b) < .04f;
static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

static void Measure(string label, Action action)
{
    for (int i = 0; i < 2048; i++) action();
    const int count = 10000;
    long peak = 0;
    for (int round = 0; round < 3; round++)
    {
        int gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1);
        long start = Stopwatch.GetTimestamp();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < count; i++) action();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        double ns = Stopwatch.GetElapsedTime(start).TotalNanoseconds / count;
        peak = Math.Max(peak, allocated);
        Console.WriteLine($"{label}: {ns:F0} ns/op, {allocated} B / {count} iterations, Gen0 {GC.CollectionCount(0) - gen0}, Gen1 {GC.CollectionCount(1) - gen1}");
    }
    Check(peak == 0, label);
}

public sealed class ProbeListener : MonoBehaviour
{
    public int Enter, Stay, Exit, TriggerEnter, TriggerStay, TriggerExit;
    public override void OnCollisionEnter2D(Collision2D collision) => Enter++;
    public override void OnCollisionStay2D(Collision2D collision) => Stay++;
    public override void OnCollisionExit2D(Collision2D collision) => Exit++;
    public override void OnTriggerEnter2D(Collider2D other) => TriggerEnter++;
    public override void OnTriggerStay2D(Collider2D other) => TriggerStay++;
    public override void OnTriggerExit2D(Collider2D other) => TriggerExit++;
}
