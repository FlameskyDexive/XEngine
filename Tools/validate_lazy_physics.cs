#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_lazy_physics.cs
using System.Reflection;
using XEngine.Editor.Projects.Settings;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

static void Check(bool ok, string what)
{
    if (!ok) throw new InvalidOperationException(what);
}

static void Created(Scene scene, bool three, bool two)
{
    bool Has(string field) => typeof(Scene).GetField(field,
        BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(scene) != null;
    Check(Has("_physics") == three && Has("_physics2D") == two,
        $"Unexpected worlds, expected 3D={three}, 2D={two}");
}

var temp = Directory.CreateTempSubdirectory("xe-physics-");
try
{
    Application.IsPlaying = true;
    File.WriteAllText(Path.Combine(temp.FullName, "Physics.yaml"),
        "GravityX: 0\nGravityY: -4.5\nGravityZ: 0\nSolverIterations: 9\nRelaxIterations: 3\n" +
        "SubSteps: 3\nUseMultithreading: false\nAutoSyncTransforms: false\nQueriesHitTriggers: false\n");
    PlayerSettingsLoader.Apply(temp.FullName);
    var scene = new Scene();
    Scene.Load(scene);
    for (int i = 0; i < 4000; i++) scene.FixedUpdate();
    Created(scene, false, false);

    var prop = new GameObject("Falling prop");
    scene.Add(prop);
    prop.AddComponent<BoxCollider>();
    var body = prop.AddComponent<Rigidbody3D>();
    for (int i = 0; i < 10; i++) scene.FixedUpdate();
    Created(scene, true, false);
    var world = scene.Physics;
    Check(world.SolverIterations == 9 && world.RelaxIterations == 3 && world.Substep == 3 &&
        world.Gravity.Y == -4.5f && !world.AutoSyncTransforms && !world.QueriesHitTriggers &&
        !world.UseMultithreading && body.LinearVelocity.Y < -.1f, "3D settings or simulation missing");

    var other = new Scene();
    Scene.Load(other);
    Created(other, false, false);
    var sprite = new GameObject("Falling sprite");
    other.Add(sprite);
    var body2 = sprite.AddComponent<Rigidbody2D>();
    sprite.AddComponent<BoxCollider2D>();
    for (int i = 0; i < 10; i++) other.FixedUpdate();
    Created(other, false, true);
    var planar = other.Physics2D;
    Check(planar.Gravity.Y == -4.5f && !planar.AutoSyncTransforms && !planar.QueriesHitTriggers &&
        planar.StepCount == 10 && body2.LinearVelocity.Y < -.1f, "2D settings or simulation missing");

    var editor = new PhysicsSettings { GravityY = -13, SolverIterations = 5, UseMultithreading = false };
    editor.Apply();
    Created(other, false, true);
    editor.GravityY = -30;
    Check(ReferenceEquals(planar, other.Physics2D) && planar.Gravity.Y == -13 &&
        other.Physics.Gravity.Y == -13 && other.Physics.SolverIterations == 5, "Settings snapshot lost");
    editor.Apply();
    Check(planar.Gravity.Y == -30 && other.Physics.Gravity.Y == -30, "Existing worlds ignored project changes");
    Console.WriteLine("PASS 4000 empty fixed updates, deferred 3D and 2D worlds, both falling bodies and live settings");
}
finally
{
    Scene.Unload();
    Application.IsPlaying = false;
    if (temp.Parent?.FullName != new DirectoryInfo(Path.GetTempPath()).FullName.TrimEnd(Path.DirectorySeparatorChar)
        || !temp.Name.StartsWith("xe-physics-", StringComparison.Ordinal))
        throw new InvalidOperationException("Unexpected test directory");
    temp.Delete(recursive: true);
}
