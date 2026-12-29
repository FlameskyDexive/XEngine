#!/usr/bin/env dotnet
#:project ../XEngine.Editor/XEngine.Editor.csproj
#:property AssemblyName=XEngine.Editor.Test
#:property PublishAot=false

// dotnet run --file Tools/validate_restart_scene.cs
using XEngine.Echo;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Projects;
using XEngine.Runtime.Resources;

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

var root = Directory.CreateTempSubdirectory("xengine-restart-");
try
{
    root.CreateSubdirectory("Assets/Scenes");
    var project = Project.Open(root.FullName);
    project.SetActive(addToRecent: false);
    var editor = new EditorApplication();
    using var scene = new Scene();
    string snapshot = Serializer.Serialize(scene)!.WriteToString();
    const string relative = "Scenes/Sample.scene";
    string source = Path.Combine(project.AssetsPath, relative);
    string recovery = project.AutoSaveScenePath;
    Guid id = Guid.NewGuid();

    // Match the sidecar written by ScriptAssemblyManager.SaveSceneForRestart.
    void WriteSnapshot(string path, string original)
    {
        File.WriteAllText(path, snapshot);
        File.WriteAllText(path + ".meta", $"{original}\n{id}");
    }

    WriteSnapshot(recovery, relative);
    editor.RestoreAutoSavedScene(recovery);
    Check(EditorSceneManager.CurrentScenePath == relative, "Restart lost the original scene path.");
    Check(Scene.Current?.AssetID == id, "Restart lost the original asset ID.");
    Check(!File.Exists(recovery) && !File.Exists(recovery + ".meta"), "Recovery pair was not consumed.");

    WriteSnapshot(recovery, "");
    editor.RestoreAutoSavedScene(recovery);
    Check(EditorSceneManager.CurrentScenePath == null, "An unsaved scene inherited the previous path.");

    // Explicit --restore-scene input is never disposable, even with a sidecar-shaped .meta.
    foreach (string path in new[]
    {
        source, Path.Combine(project.TempPath, "manual.scene"),
        Path.Combine(project.LibraryPath, "manual.scene"), Path.Combine(root.FullName, "~autosave.scene"),
        Path.Combine(project.AssetsPath, "~autosave.scene")
    })
    {
        WriteSnapshot(path, "Scenes/Wrong.scene");
        editor.RestoreAutoSavedScene(path);
        Check(File.ReadAllText(path) == snapshot && File.ReadAllText(path + ".meta") == $"Scenes/Wrong.scene\n{id}",
            $"Modified an explicit scene or its metadata: {path}");
        string? expected = path == source ? relative : path == Path.Combine(project.AssetsPath, "~autosave.scene")
            ? "~autosave.scene" : null;
        Check(EditorSceneManager.CurrentScenePath == expected, $"Incorrect scene path after opening {path}.");
    }

    File.WriteAllText(recovery, snapshot);
    editor.RestoreAutoSavedScene(recovery);
    Check(File.Exists(recovery), "Deleted a snapshot without its sidecar.");
    Check(EditorSceneManager.CurrentScenePath == null, "An incomplete snapshot inherited a save target.");
    foreach (string metadata in new[] { "invalid", $"../outside.scene\n{id}" })
    {
        editor.RestoreAutoSavedScene(source);
        File.WriteAllText(recovery + ".meta", metadata);
        editor.RestoreAutoSavedScene(recovery);
        Check(EditorSceneManager.CurrentScenePath == null, "Invalid metadata left a stale save target.");
        Check(File.ReadAllText(recovery) == snapshot && File.ReadAllText(recovery + ".meta") == metadata,
            "Consumed an invalid recovery pair.");
    }

    Console.WriteLine("Editor restart scene identity and explicit input preservation passed.");
}
finally
{
    Scene.Unload();
    Project.CloseCurrent();
    root.Delete(recursive: true);
}
