#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_package_custom.cs
using System.Diagnostics;
using System.Text.Json;
using XEngine.Editor;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Packages;
using XEngine.OrigamiUI;
using XEngine.PackageRegistry;

Environment.SetEnvironmentVariable("XENGINE_NPM_DISABLE", "1");
var root = Directory.CreateTempSubdirectory("xengine-custom-");
try
{
    string builtIns = Path.Combine(root.FullName, "Editor", "Packages");
    PackageManager.BuiltInPackagesPathOverride = builtIns;
    string registry = Path.Combine(root.FullName, "Registry");
    string projectRoot = Path.Combine(root.FullName, "Game");
    Directory.CreateDirectory(Path.Combine(projectRoot, "Assets"));
    Project project = Project.Open(projectRoot);
    string manifest = Path.Combine(project.PackagesPath, "manifest.json");
    const string name = "com.test.tools";
    const string script = "Runtime/Test.cs";
    string original = Path.Combine(registry, name, "1.0.0");
    WritePackage(original, name, "1.0.0");
    WritePackage(Path.Combine(registry, name, "2.0.0"), name, "2.0.0");
    new ProjectPackageManifest
    {
        ScopedRegistries = new() { ["test"] = new() { Url = registry, Scopes = ["com.test"] } },
        Testables = [name],
        AdditionalProperties = new() { ["keepMe"] = JsonSerializer.SerializeToElement(42) }
    }.Write(manifest);
    Require(PackageOperations.Install(project, name, "registry:" + registry + "#1.0.0"));
    var entry = PackageCatalog.Build(project).Entries.Find(p => p.Name == name)!;
    Check(entry.State == PackageInstallState.UpdateAvailable, "Expected a newer registry version.");
    var installed = entry.Resolved!;
    Check(!project.TryGetEditableAssetPath(installed.LogicalRoot + "/" + script, out _), "Cache allowed editing.");
    var cachedScript = new FileInfo(Path.Combine(installed.ResolvedRoot, script));
    cachedScript.IsReadOnly = true;
    Require(PackageOperations.Customize(project, name));
    string destination = Path.Combine(project.PackagesPath, name);
    string editedFile = Path.Combine(destination, script);
    Check(!Directory.Exists(installed.ResolvedRoot), "Old project cache was retained.");
    Check(File.ReadAllText(editedFile) == "1.0.0" && !new FileInfo(editedFile).IsReadOnly, "Wrong or read-only copy.");
    Check(File.ReadAllText(editedFile + ".meta") == "original meta", "Asset identity was lost.");
    Check(File.Exists(Path.Combine(destination, "Samples~/Sample.txt")), "Missing sample.");
    Check(PackageLockFile.Read(project)!.Packages.Find(p => p.Name == name) is
        { Source: "embed", ResolvedPath: "Packages/com.test.tools" }, "Incorrect lock.");
    var pinned = ProjectPackageManifest.ReadOrDefault(manifest);
    Check(pinned.Dependencies[name] == "embed:" + name && pinned.Testables.Contains(name)
        && pinned.ScopedRegistries!.ContainsKey("test") && pinned.AdditionalProperties!["keepMe"].GetInt32() == 42,
        "Incorrect manifest.");

    File.WriteAllText(editedFile, "user edits");
    string before = File.ReadAllText(manifest);
    Check(!PackageOperations.Customize(project, name).Success && !PackageOperations.Remove(project, name).Success
        && !PackageOperations.Update(project, name, "2.0.0").Success
        && !PackageOperations.Install(project, name, "registry:" + registry + "#2.0.0").Success,
        "A package operation replaced a custom package.");
    Check(File.ReadAllText(manifest) == before, "Blocked operation changed the manifest.");
    WritePackage(Path.Combine(project.LibraryPath, "PackageCache", name + "@3.0.0"), name, "3.0.0");
    PackageManager.Invalidate();
    project = Project.Open(projectRoot);
    entry = PackageCatalog.Build(project).Entries.Find(p => p.Name == name)!;
    PackageCatalog.MergeRemote(new() { [name] = entry }, new NpmPackument
    {
        Name = name, Versions = [new() { Version = "4.0.0" }]
    });
    Check(entry.State == PackageInstallState.Installed && entry.Source == PackageSource.Embed
        && entry.Versions is [{ Version: "1.0.0" }] && !entry.Resolved!.Mount.ReadOnly, "Custom package became updatable.");
    Check(project.TryGetEditableAssetPath(installed.LogicalRoot + "/" + script, out string editable)
        && editable == editedFile && !project.TryGetEditableAssetPath(installed.LogicalRoot + "/../manifest.json", out _)
        && !project.TryGetEditableAssetPath(installed.LogicalRoot, out _)
        && !project.TryGetEditableAssetPath("../Packages/manifest.json", out _)
        && project.TryGetEditableAssetPath("Runtime/Test.cs", out string asset) && asset == Path.Combine(project.AssetsPath, script),
        "Editor did not restrict writes to the custom package.");
    Check(PackageManager.TryResolveLogicalAssetPath(project, installed.LogicalRoot + "/" + script, out string path)
        && path == editedFile && File.ReadAllText(path) == "user edits", "Lost edits on reopen.");
    Check(File.ReadAllText(Path.Combine(original, script)) == "1.0.0", "Registry content changed.");
    project.SetActive(addToRecent: false);
    string sample = installed.LogicalRoot + "/Runtime/Editable.txt";
    string moved = installed.LogicalRoot + "/Runtime/Renamed.txt";
    Check(!ProjectPanel.IsReadOnlyPackageAsset(sample) && ProjectPanel.IsReadOnlyPackageAsset(installed.LogicalRoot),
        "Project panel allowed changing the package root or blocked editing its contents.");
    string assetPath = Path.Combine(destination, "Runtime/Editable.txt");
    File.WriteAllText(assetPath, "edited");
    File.WriteAllText(assetPath + ".meta", "meta");
    var db = new EditorAssetBackend(project);
    Check(db.MoveAsset(sample, moved) && File.ReadAllText(Path.Combine(destination, "Runtime/Renamed.txt.meta")) == "meta"
        && db.MoveAsset(moved, sample) && File.ReadAllText(assetPath) == "edited", "Could not rename a custom asset.");
    db.Dispose();

    const string builtIn = "com.test.builtin";
    string shared = Path.Combine(builtIns, builtIn);
    WritePackage(shared, builtIn, "1.0.0");
    string collision = Path.Combine(project.PackagesPath, builtIn);
    Directory.CreateDirectory(collision);
    File.WriteAllText(Path.Combine(collision, "keep.txt"), "mine");
    Check(!PackageOperations.Customize(project, builtIn).Success
        && File.ReadAllText(Path.Combine(collision, "keep.txt")) == "mine", "Existing directory overwritten.");
    Directory.Move(collision, Path.Combine(root.FullName, "saved"));
    Require(PackageOperations.Customize(project, builtIn));
    File.WriteAllText(Path.Combine(collision, script), "local");
    Check(File.ReadAllText(Path.Combine(shared, script)) == "1.0.0", "Editor content changed.");
    Check(!PackageOperations.Customize(project, "../outside").Success, "Accepted an invalid package ID.");

    const string optional = "com.test.optional";
    string bundle = Path.Combine(builtIns, optional);
    WritePackage(bundle, optional, "1.0.0", installByDefault: false);
    Require(PackageOperations.Install(project, optional, "1.0.0"));
    var cached = PackageCatalog.Build(project).Entries.Find(p => p.Name == optional)!.Resolved!;
    Check(cached.Source == PackageSource.BuiltIn && cached.ResolvedRoot != bundle, "Expected an optional built-in cache.");
    Require(PackageOperations.Customize(project, optional));
    WritePackage(bundle, optional, "2.0.0", installByDefault: false);
    PackageManager.Invalidate();
    var custom = PackageCatalog.Build(project).Entries.Find(p => p.Name == optional)!;
    Check(custom.State == PackageInstallState.Installed && custom.InstalledVersion == "1.0.0"
        && !Directory.Exists(cached.ResolvedRoot), "An editor upgrade replaced a custom package.");

    const string gitName = "com.test.git";
    string repo = Path.Combine(root.FullName, "Repo");
    WritePackage(repo, gitName, "1.2.0");
    Git(repo, "init --quiet --initial-branch=main");
    Git(repo, "add .");
    Git(repo, "-c user.name=Test -c user.email=test@example.invalid commit --quiet -m initial");
    Require(PackageOperations.Install(project, gitName, "git@" + repo + "#main"));
    var git = PackageCatalog.Build(project).Entries.Find(p => p.Name == gitName)!.Resolved!;
    Require(PackageOperations.Customize(project, gitName));
    Check(File.Exists(Path.Combine(project.PackagesPath, gitName, script))
        && !Directory.Exists(Path.Combine(project.PackagesPath, gitName, ".git"))
        && !Directory.Exists(git.ResolvedRoot) && Directory.Exists(Path.Combine(repo, ".git")),
        "Git package was not detached from its cache.");

    var target = entry.Resolved!;
    const string consumer = "com.test.consumer";
    WritePackage(Path.Combine(registry, consumer, "1.0.0"), consumer, "1.0.0", new() { [name] = "1.0.0" });
    Require(PackageOperations.Install(project, consumer, "registry:" + registry + "#1.0.0"));
    var blocked = PackageOperations.RemoveCustom(project, target);
    Check(!blocked.Success && blocked.Message.Contains(consumer) && File.ReadAllText(editedFile) == "user edits",
        "Removed a required package.");
    Require(PackageOperations.Remove(project, consumer));

    int removals = 0;
    void Confirmed(Project active, ResolvedPackage reviewed)
    {
        removals++;
        Require(PackageOperations.RemoveCustom(active, reviewed));
    }
    before = File.ReadAllText(manifest);
    var cancel = CustomPackageActions.ConfirmRemoval(project, target, Confirmed);
    Check(Modal.Contains(cancel) && cancel.Buttons[0].Label == "Cancel" && cancel.Buttons[1].Label == "Remove"
        && cancel.CloseOnEscape && removals == 0, "Missing removal prompt.");
    cancel.Buttons[0].OnClick();
    cancel.Buttons[1].OnClick(); // A queued click on a dismissed modal must be inert.
    var escape = CustomPackageActions.ConfirmRemoval(project, target, Confirmed);
    Modal.DismissAt(Modal.Count - 1, ModalDismissReason.Escape);
    escape.Buttons[1].OnClick();
    var switched = CustomPackageActions.ConfirmRemoval(project, target, Confirmed);
    Project.CloseCurrent();
    switched.Buttons[1].OnClick();
    project.SetActive(addToRecent: false);
    Check(!Modal.Contains(cancel) && removals == 0 && File.ReadAllText(editedFile) == "user edits"
        && File.ReadAllText(manifest) == before, "Cancelling changed the package.");
    var confirm = CustomPackageActions.ConfirmRemoval(project, target, Confirmed);
    confirm.Buttons[1].OnClick();
    confirm.Buttons[1].OnClick();
    var after = ProjectPackageManifest.ReadOrDefault(manifest);
    string backups = Path.Combine(project.LibraryPath, "RemovedPackages");
    string[] saved = Directory.GetDirectories(backups, name + "-*");
    Check(removals == 1 && !Modal.IsOpen && !Directory.Exists(destination) && !after.Dependencies.ContainsKey(name)
        && !after.Testables.Contains(name) && after.Dependencies[gitName] == "embed:" + gitName
        && !PackageLockFile.Read(project)!.Packages.Exists(p => p.Name == name)
        && saved.Length == 1 && File.ReadAllText(Path.Combine(saved[0], script)) == "user edits"
        && File.ReadAllText(Path.Combine(saved[0], script) + ".meta") == "original meta",
        "Confirmed removal lost the backup or left a reference behind.");
    PackageManager.Invalidate();
    Check(PackageCatalog.Build(project).Entries.Find(p => p.Name == name)?.Resolved == null, "Removed package remounted.");
    Require(PackageOperations.Install(project, name, "registry:" + registry + "#2.0.0"));
    Check(!PackageOperations.RemoveCustom(project, target).Success && File.ReadAllText(Path.Combine(saved[0], script)) == "user edits",
        "Stale confirmation affected a reinstalled package.");
    Require(PackageOperations.Remove(project, name));

    var builtInCustom = PackageCatalog.Build(project).Entries.Find(p => p.Name == builtIn)!.Resolved!;
    Require(PackageOperations.RemoveCustom(project, builtInCustom));
    Check(!Directory.Exists(collision) && PackageCatalog.Build(project).Entries.Find(p => p.Name == builtIn)?.Source == PackageSource.BuiltIn
        && File.ReadAllText(Path.Combine(shared, script)) == "1.0.0", "Removing an override affected the shared package.");

    const string manual = "com.test.manual";
    string manualDir = Path.Combine(project.PackagesPath, manual);
    WritePackage(manualDir, manual, "1.0.0");
    PackageManager.Invalidate();
    Require(PackageOperations.RemoveCustom(project, PackageCatalog.Build(project).Entries.Find(p => p.Name == manual)!.Resolved!));
    Check(!Directory.Exists(manualDir) && Directory.GetDirectories(backups, manual + "-*").Length == 1,
        "Auto-discovered package not removed.");

    const string broken = "com.test.broken";
    WritePackage(Path.Combine(builtIns, broken), broken, "1.0.0", new() { ["org.test.absent"] = "1.0.0" });
    PackageManager.Resolve(project);
    before = File.ReadAllText(manifest);
    string previousLock = File.ReadAllText(PackageLockFile.GetPath(project));
    Check(!PackageOperations.Customize(project, broken).Success, "Broken dependency accepted.");
    Check(!Directory.Exists(Path.Combine(project.PackagesPath, broken)) && File.ReadAllText(manifest) == before
        && File.ReadAllText(PackageLockFile.GetPath(project)) == previousLock, "Customization did not roll back.");
    Check(!PackageOperations.RemoveCustom(project, custom.Resolved!).Success
        && Directory.Exists(custom.Resolved!.ResolvedRoot) && Directory.GetDirectories(backups, optional + "-*").Length == 0
        && File.ReadAllText(manifest) == before && File.ReadAllText(PackageLockFile.GetPath(project)) == previousLock,
        "Failed removal did not restore the custom package.");
    File.WriteAllText(manifest, "{");
    Check(!PackageOperations.Install(project, "com.test.another", "1.0.0").Success && File.ReadAllText(manifest) == "{",
        "An invalid manifest was overwritten.");
    Console.WriteLine("Package customization checks passed.");
}
finally
{
    Project.CloseCurrent();
    PackageManager.BuiltInPackagesPathOverride = null;
    PackageManager.Invalidate();
    root.Delete(recursive: true);
}

static void WritePackage(string path, string name, string version, Dictionary<string, string>? dependencies = null,
    bool installByDefault = true)
{
    Directory.CreateDirectory(Path.Combine(path, "Runtime"));
    File.WriteAllText(Path.Combine(path, "package.json"), JsonSerializer.Serialize(new { name, version, dependencies, installByDefault }));
    File.WriteAllText(Path.Combine(path, "Runtime/Test.cs"), version);
    File.WriteAllText(Path.Combine(path, "Runtime/Test.cs.meta"), "original meta");
    Directory.CreateDirectory(Path.Combine(path, "Samples~"));
    File.WriteAllText(Path.Combine(path, "Samples~/Sample.txt"), "sample");
}

static void Require(PackageOperationResult result) => Check(result.Success, result.Message);

static void Git(string directory, string arguments)
{
    using var process = Process.Start(new ProcessStartInfo("git", arguments) { WorkingDirectory = directory })!;
    process.WaitForExit();
    Check(process.ExitCode == 0, "Could not prepare the local Git fixture.");
}

static void Check(bool passed, string message)
{
    if (!passed) throw new InvalidOperationException(message);
}
