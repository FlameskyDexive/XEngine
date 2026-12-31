#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_source_import_cache.cs
using XEngine.Async;
using XEngine.Editor;
using XEngine.Editor.Build;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Packages;

XTaskLoopHelper.Initialize(Environment.CurrentManagedThreadId);
var root = Directory.CreateTempSubdirectory("xengine-source-scan-");
EditorAssetBackend? backend = null;
try
{
    var project = Project.Create(root.FullName, "Sources");
    string Source(string name) => Path.Combine(project.RootPath, "Assets", name);
    const string code = "Probe.cs", marker = "Thing.uid", asset = "Blob.bytes";
    File.WriteAllText(Source(code), "// one");
    File.WriteAllText(Source(marker), "a");
    File.WriteAllText(Source(asset), "content");
    PackageManager.RefreshMounts(project);
    project.SetActive(addToRecent: false);
    var db = backend = new EditorAssetBackend(project);
    db.Initialize();
    AssetEntry Entry(string name) => db.GetEntry(name) ?? throw new Exception("Missing " + name);
    void Check(bool ok, string what)
    {
        if (!ok) throw new InvalidOperationException(what);
    }

    var script = Entry(code);
    var uid = Entry(marker);
    var cached = Entry(asset);
    Check(script.ImporterType == "ScriptImporter" && uid.ImporterType == "DefaultImporter", "Unexpected dispatch");
    long previousScript = script.ImportRevision, previousUid = uid.ImportRevision;
    Check(previousScript > 0 && previousUid > 0, "Expected initial import");
    db.RefreshAll();
    Check(script.ImportRevision == previousScript && uid.ImportRevision == previousUid,
        "Unchanged sources with no output were imported again.");
    Check(!File.Exists(Path.Combine(project.CachePath, $"{script.Guid}.asset")), "Unexpected script cache");

    // A scan after restarting the editor must also be a no-op.
    db.Dispose();
    db = backend = new EditorAssetBackend(project);
    db.Initialize();
    script = Entry(code);
    uid = Entry(marker);
    cached = Entry(asset);
    Check(script.ImportRevision == 0 && uid.ImportRevision == 0, "Cold reload imported unchanged sources");
    File.WriteAllText(Source(code), "// two");
    File.SetLastWriteTimeUtc(Source(code), new DateTime(script.LastModifiedTicks, DateTimeKind.Utc).AddSeconds(2));
    db.RefreshAll();
    previousScript = script.ImportRevision;
    Check(previousScript > 0 && uid.ImportRevision == 0, "Changed script was skipped");
    Check(script.LastModifiedTicks == File.GetLastWriteTimeUtc(Source(code)).Ticks, "Changed script stamp not applied");
    string meta = Source(marker) + ".meta";
    var data = MetaFile.Read(meta);
    data.Labels = ["new"];
    MetaFile.Write(meta, data);
    db.RefreshAll();
    Check(uid.ImportRevision == 0 && uid.Labels.Contains("new"), "Labels must update without triggering an import");
    data.Settings = XEngine.Echo.EchoObject.NewCompound();
    data.Settings["option"] = new XEngine.Echo.EchoObject(42);
    MetaFile.Write(meta, data);
    db.RefreshAll();
    previousUid = uid.ImportRevision;
    Check(previousUid > 0 && script.ImportRevision == previousScript, "Missed a source import setting change");

    uid.ImporterVersion--;
    db.RefreshAll();
    Check(uid.ImportRevision > previousUid && uid.ImporterVersion == 1, "Missed importer change");
    previousUid = uid.ImportRevision;
    string path = Path.Combine(project.CachePath, $"{cached.Guid}.asset");
    Check(File.Exists(path), "Missing initial runtime cache");
    long previousAsset = cached.ImportRevision;
    File.Delete(path);
    db.RefreshAll();
    Check(cached.ImportRevision > previousAsset && File.Exists(path), "Deleted runtime cache was not repaired");
    Check(uid.ImportRevision == previousUid && script.ImportRevision == previousScript, "Unexpected source import after repair");
    db.Reimport(script.Guid);
    Check(script.ImportRevision > previousScript, "Explicit reimport was skipped");
    const string include = "Resources/Shared.hlsl", companion = "Editor/Keep.bytes", dependency = "Runtime.bytes";
    Directory.CreateDirectory(Source("Resources"));
    Directory.CreateDirectory(Source("Editor"));
    File.WriteAllText(Source(include), "float4 color;");
    File.WriteAllText(Source(companion), "required even though under Editor/");
    File.WriteAllText(Source(dependency), "ordinary dependency");
    db.RefreshAll();
    var header = Entry(include);
    var editorAsset = Entry(companion);
    var runtimeAsset = Entry(dependency);
    Check(header.ImporterType == "DefaultImporter", "Unexpected header importer");
    db.Dependencies.SetDependencies(cached.Guid, [header.Guid, runtimeAsset.Guid, editorAsset.Guid]);
    var closure = AssetCollector.CollectPlayerDependencies(db, [cached.Guid]);
    Check(!closure.Contains(header.Guid) && closure.Contains(runtimeAsset.Guid) && closure.Contains(editorAsset.Guid),
        "Bundle closure should exclude reimport-only inputs and preserve runtime dependencies");
    foreach (bool dependenciesOnly in new[] { true, false })
    {
        var player = AssetCollector.Collect([cached.Guid], dependenciesOnly);
        Check(!player.AllAssets.Contains(header.Guid) && !player.ResourcesMap.ContainsValue(header.Guid),
            "Compiler input leaked into the player manifest");
        Check(player.AllAssets.Contains(cached.Guid) && player.AllAssets.Contains(runtimeAsset.Guid)
            && player.AllAssets.Contains(editorAsset.Guid), "Lost a required player asset");
    }
    Check(db.Dependencies.GetDependents(header.Guid).Contains(cached.Guid), "Editor reimport edge was lost");
    Console.WriteLine("PASS player dependency closure, Resources map and reimport-only include");
    Console.WriteLine("PASS source-only scan, cold reload, changed script, metadata and version, missing runtime cache, explicit import");
}
finally
{
    backend?.Dispose();
    Project.CloseCurrent();
    root.Delete(recursive: true);
}
