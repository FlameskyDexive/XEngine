#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_world_import.cs
// Generate a model in a fresh directory so no game assets or running editor are needed.
using System.Text.Json;
using XEngine.Editor.Importers;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.VirtualGeometry;
using XEngine.Runtime.VirtualGeometry.Generation;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static void WriteModel(string path)
{
    // Two distinct meshes with the same authored name. One is instanced twice.
    const int side = 25;
    using var stream = new MemoryStream();
    using var writer = new BinaryWriter(stream);
    for (int y = 0; y < side; y++)
        for (int x = 0; x < side; x++)
        {
            writer.Write((float)x);
            writer.Write(MathF.Sin(x * .5f) * MathF.Cos(y * .4f));
            writer.Write((float)y);
        }

    int offset = (int)stream.Length;
    for (int y = 1; y < side; y++)
        for (int x = 1; x < side; x++)
        {
            int i = y * side + x;
            foreach (var corner in new[] { i, i - side, i - 1, i - 1, i - side, i - side - 1 })
                writer.Write((ushort)corner);
        }

    int size = (int)stream.Length;
    var primitive = new { attributes = new { POSITION = 0 }, indices = 1, material = 0 };
    var mesh = new { name = "Ridge", primitives = new[] { primitive } };
    File.WriteAllText(path, JsonSerializer.Serialize(new
    {
        asset = new { version = "2.0" },
        buffers = new[] { new { byteLength = size, uri = "data:application/octet-stream;base64," + Convert.ToBase64String(stream.ToArray()) } },
        bufferViews = new[]
        {
            new { buffer = 0, byteOffset = 0, byteLength = offset },
            new { buffer = 0, byteOffset = offset, byteLength = size - offset }
        },
        accessors = new object[]
        {
            new { bufferView = 0, componentType = 5126, count = side * side, type = "VEC3", min = new[] { 0, -1, 0 }, max = new[] { 24, 1, 24 } },
            new { bufferView = 1, componentType = 5123, count = (size - offset) / 2, type = "SCALAR" }
        },
        materials = new[] { new { name = "Ridge_virtualGeometry" } },
        meshes = new[] { mesh, mesh },
        nodes = new[]
        {
            new { name = "Hill", mesh = 0, translation = new[] { 0, 0, 0 } },
            new { name = "Dune", mesh = 1, translation = new[] { 28, 0, 0 } },
            new { name = "Mesa", mesh = 0, translation = new[] { 0, 0, 26 } }
        },
        scenes = new[] { new { nodes = new[] { 0, 1, 2 } } },
        scene = 0
    }));
}

using (var scene = new Scene())
{
    scene.Gi.Enable = true;
    scene.Gi.Method = GiMethod.SurfaceCache;
    scene.Gi.Quality = GiQuality.Ultra;
    scene.Gi.CacheSize = 43f;
    scene.Gi.CacheUpdatesPerFrame = 37;
    scene.Gi.MultiBounce = true;
    scene.Gi.ScreenDetail = .375f;
    var saved = EchoObject.ReadFromString(Serializer.Serialize(scene).WriteToString());
    using var loaded = Serializer.Deserialize<Scene>(saved) ?? throw new Exception("Scene load failed");
    var resolved = SurfaceCacheSettings.FromScene(in loaded.Gi);
    Check(resolved.Enabled && resolved.MultiBounce && resolved.CacheSize == 43f && resolved.UpdatesPerFrame == 37
        && resolved.Quality == GiQuality.Ultra && loaded.Gi.ScreenDetail == .375f, "Lost Surface Cache settings");
    Console.WriteLine("PASS Surface Cache scene round trip");
}

Guid guid = Guid.NewGuid();
string path = Path.Join(Path.GetTempPath(), $"world-import-{guid:N}.gltf");
try
{
    WriteModel(path);
    var importer = new EditorModelImporter();
    var settings = importer.DefaultSettings()!;
    settings["addColliders"] = new EchoObject(true);
    Guid[]? previous = null;
    foreach (bool enabled in new[] { false, true, true, false })
    {
        var vg = settings[VirtualGeometryFeatureSpec.KeyRoot];
        vg[VirtualGeometryFeatureSpec.Key_Enabled] = new EchoObject(enabled);
        vg[VirtualGeometryFeatureSpec.Key_ClusterTriangles] = new EchoObject(48);
        var ctx = new ImportContext(guid, path, settings);
        Check(importer.Import(ctx), ctx.Error ?? "GLTF import failed");
        var features = new Dictionary<Guid, VirtualGeometryData>();
        foreach (var asset in ctx.SubAssets)
            if (asset is VirtualGeometryData geometry) features.Add(geometry.AssetID, geometry);
        var prefab = (PrefabAsset)ctx.MainAsset!;
        using var go = prefab.Instantiate() ?? throw new Exception("Could not instantiate the imported model.");
        var standard = new List<MeshRenderer>(go.GetComponentsInChildren<MeshRenderer>(true, true));
        var renderers = new List<VirtualGeometryRenderer>(go.GetComponentsInChildren<VirtualGeometryRenderer>(true, true));
        var colliders = new List<MeshCollider>(go.GetComponentsInChildren<MeshCollider>(true, true));
        Check(colliders.Count == 3, "Missing collision bindings");
        Check(standard.Count == (enabled ? 0 : 3), "Double rendering or lost fallback renderer");
        Check(renderers.Count == (enabled ? 3 : 0), "Model renderer conversion mismatch");
        Check(features.Count == (enabled ? 2 : 0), "Unexpected feature count " + features.Count);
        if (!enabled) continue;

        Guid[] bindings = new Guid[renderers.Count];
        for (int i = 0; i < bindings.Length; i++) bindings[i] = renderers[i].Geometry.AssetID;
        Check(new HashSet<Guid>(bindings).Count == 2, "Instances failed to share their hierarchy");
        Check(previous == null || bindings.AsSpan().SequenceEqual(previous), "Feature identity changed on reimport");
        previous = bindings;
        foreach (var r in renderers)
        {
            Check(r.PixelError == 0, "Imported geometry should use the automatic camera budget.");
            Check(r.Materials.Count == 1 && !r.Materials[0].IsExplicitNull, "Lost render material");
            var id = r.Geometry.AssetID;
            Check(ctx.Dependencies.Contains(id), "Missing player dependency");
            var hierarchy = features[id];
            Check(hierarchy.Levels.Length > 1, "Missing hierarchy");
            foreach (var cluster in hierarchy.Clusters)
                Check(cluster.IndexCount <= 144, "Ignored cluster size");
            Check(hierarchy.Levels[0].TriangleCount == 1152, "Desktop source detail lost");
        }
    }
    Console.WriteLine("PASS GLTF, repeated mesh names, instancing, colliders, materials, hierarchy, prefab GUIDs and reimport");
}
finally
{
    File.Delete(path);
}
