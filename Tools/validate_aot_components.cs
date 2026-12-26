#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property PublishAot=true

// dotnet publish Tools/validate_aot_components.cs -o Build/AotComponents
// Run the published executable. A JIT run alone cannot catch a trimmed constructor.
using XEngine.Runtime;
using XEngine.Runtime.Resources;

var go = new GameObject();
var owner = go.AddComponent<Owner>();
Check(go, 1);
owner.AddComponent<Owner>();
Check(go, 2);

var fromType = new GameObject();
fromType.AddComponent(typeof(Owner));
Check(fromType, 1);

var fromInstance = new GameObject();
fromInstance.AddComponent(new Owner());
Check(fromInstance, 1);
Console.WriteLine("Component dependencies passed.");

// Exercise the registry's reflection-based discovery, including an inherited override.
Application.IsPlaying = true;
var scene = new Scene();
scene.Add(go);
Scene.Load(scene);
try
{
    scene.Update();
    scene.Update();
    if (owner.Starts != 1 || owner.Updates != 2)
        throw new InvalidOperationException($"Expected one Start and two Updates, got {owner.Starts} and {owner.Updates}.");
    Console.WriteLine("Component lifecycle passed.");
}
finally
{
    Scene.Unload();
}

static void Check(GameObject gameObject, int expectedOwners)
{
    int dependencies = 0, owners = 0;
    foreach (var component in gameObject.GetComponents())
    {
        if (!ReferenceEquals(component.GameObject, gameObject))
            throw new InvalidOperationException("Component attached to the wrong object.");
        if (component is Dependency) dependencies++;
        if (component is Owner)
        {
            if (dependencies != 1) throw new InvalidOperationException("Dependency must be attached first.");
            owners++;
        }
    }
    if (dependencies != 1 || owners != expectedOwners || gameObject.GetComponent<Dependency>() is null)
        throw new InvalidOperationException("A required component was missing, duplicated or incorrectly attached.");
}

// The only reference to the constructor must come from the dependency declaration.
sealed class Dependency : MonoBehaviour { }

[RequireComponent(typeof(Dependency))]
abstract class OwnerBase : MonoBehaviour
{
    internal int Starts;
    public override void Start() => Starts++;
}

sealed class Owner : OwnerBase
{
    internal int Updates;
    public override void Update() => Updates++;
}
