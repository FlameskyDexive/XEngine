#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_package_asset_changes.cs
using XEngine.Async;
using XEngine.Editor;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Packages;
using XEngine.Runtime.Resources;

XTaskLoopHelper.Initialize(Environment.CurrentManagedThreadId);
var root = Directory.CreateTempSubdirectory("xengine-embedded-watcher-");
EditorAssetBackend? backend = null;
try
{
    var project = Project.Create(root.FullName, "Watcher");
    const string package = "Packages/com.example.data";
    const string folder = package + "/Data";
    const string file = folder + "/Levels.bytes";
    string Physical(string path) => Path.Combine(project.RootPath, path);
    Directory.CreateDirectory(Physical(package));
    File.WriteAllText(Physical(package + "/package.json"), """{"name":"com.example.data","version":"1.0.0"}""");
    PackageManager.RefreshMounts(project);
    project.SetActive(addToRecent: false);
    var db = backend = new EditorAssetBackend(project);
    db.Initialize();
    var imports = new List<string>();
    db.OnAssetsImported += imports.AddRange;
    void Pump(string step, Func<bool> ready)
    {
        long end = Environment.TickCount64 + 5000;
        while (Environment.TickCount64 < end)
        {
            db.ProcessFileChanges();
            if (ready()) return;
            Thread.Sleep(20);
        }
        throw new Exception("Embedded asset event timed out: " + step);
    }

    Directory.CreateDirectory(Physical(package + "/Hidden~"));
    File.WriteAllText(Physical(package + "/Hidden~/Ignore.bytes"), "ignored");
    Directory.CreateDirectory(Physical(folder));
    File.WriteAllText(Physical(file), "initial");
    Pump("create", () => db.GetEntry(folder) != null && imports.Contains(file));
    var id = db.PathToGuid(file);
    if (id == Guid.Empty || db.Get(id) is not TextAsset { Text: "initial" }) throw new Exception("Incorrect import");
    // Let a second debounced batch drain. The folder fallback must not import a
    // child a second time when the OS already delivered its own Created event.
    long settled = Environment.TickCount64 + 800;
    Pump("settle", () => Environment.TickCount64 >= settled);
    if (imports.FindAll(path => path == file).Count != 1) throw new Exception("Duplicate import on folder creation");
    imports.Clear();
    File.WriteAllText(Physical(file), "updated");
    Pump("modify", () => imports.Contains(file));
    if (db.Get(id) is not TextAsset { Text: "updated" }) throw new Exception("Stale asset");
    File.Move(Physical(file), Physical(folder + "/Data.bytes"));
    Pump("file rename", () => db.PathToGuid(folder + "/Data.bytes") == id && db.GetEntry(file) == null);
    const string moved = package + "/Moved";
    Directory.Move(Physical(folder), Physical(moved));
    Pump("folder rename", () => db.PathToGuid(moved + "/Data.bytes") == id && db.GetEntry(folder) == null);
    Directory.Delete(Physical(moved), recursive: true);
    Pump("delete", () => db.GetEntry(moved) == null && db.GetEntry(moved + "/Data.bytes") == null);
    string staging = Path.Combine(root.FullName, "incoming");
    Directory.CreateDirectory(Path.Combine(staging, "Sub"));
    File.WriteAllText(Path.Combine(staging, "Sub/Drop.bytes"), "dropped");
    Directory.Move(staging, Physical(folder));
    Pump("populated folder", () => db.GetEntry(folder + "/Sub/Drop.bytes") != null);
    if (File.Exists(Physical(package + "/Hidden~/Ignore.bytes.meta")) || db.GetEntry(package + "/Hidden~/Ignore.bytes") != null)
        throw new Exception("Ignored folder was indexed");
    Console.WriteLine("PASS embedded package import, edit, renames, delete, ignored folders");
}
finally
{
    backend?.Dispose();
    Project.CloseCurrent();
    root.Delete(recursive: true);
}
