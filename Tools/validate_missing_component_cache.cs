#!/usr/bin/env dotnet
#:project ../XEngine.Runtime/XEngine.Runtime.csproj
#:property AssemblyName=XEngine.Runtime.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_missing_component_cache.cs
// Simulate import before the project assembly is available, followed by Play
// after recompilation. No graphics context or installed game is required.
using XEngine.Echo;
using XEngine.Runtime;

static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

static MonoBehaviour Only(GameObject item)
{
    using var components = item.GetComponents().GetEnumerator();
    Check(components.MoveNext(), "The cached scene dropped the script");
    var result = components.Current;
    Check(!components.MoveNext(), "The cached scene added duplicate scripts");
    return result;
}

static EchoObject Cache(GameObject item)
{
    using var stream = new MemoryStream();
    using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
    Serializer.Serialize(item)!.WriteToBinary(writer);
    writer.Flush();
    stream.Position = 0;
    return EchoObject.ReadFromBinary(new BinaryReader(stream));
}

using var source = new GameObject("Script registry probe");
var script = source.AddComponent<RecoveredScript>();
script.CustomValue = 721;
var authoring = Cache(source);
var tag = authoring["Components"][0];
string type = tag["$type"].StringValue!;
tag["$type"] = new EchoObject("MissingPackage.Script, UnavailableProject");
using var first = Serializer.Deserialize<GameObject>(authoring)!;
Check(Only(first) is MissingMonobehaviour, "Missing class did not create a placeholder");
var cached = Cache(first);
using var second = Serializer.Deserialize<GameObject>(cached)!;
var missing = Only(second) as MissingMonobehaviour;
Check(missing?.ComponentData?.Get("$type")?.StringValue == "MissingPackage.Script, UnavailableProject",
    "The cached scene dropped the script payload");
missing!.ComponentData["$type"] = new EchoObject(type);
var restored = Cache(second);
// Loading a standalone GameObject normally assigns fresh identities. Use
// the importer's identity-preserving entry point for the prefab assertion.
using var reloaded = GameObject.DeserializePreservingIdentifiers(restored)!;
Check(reloaded.GetComponent<RecoveredScript>()?.CustomValue == 721, "Script did not regain its fields");
Check(Only(reloaded).Identifier == script.Identifier, "Script ID changed");
Check(authoring["Components"][0]["$type"].StringValue != type, "Changed source document");
Console.WriteLine("PASS: unresolved script, cached placeholder, restored type, identifier and fields.");

public sealed class RecoveredScript : MonoBehaviour
{
    public int CustomValue;
}
